// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The administrator's messaging settings and message wording: who may see them, what happens to
/// the secrets, and the rules the template editor enforces.
/// </summary>
public sealed class AdminMessagingTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string connectionString;
    private string adminEmail = null!;
    private string editorEmail = null!;

    public AdminMessagingTests(PostgresFixture postgres)
    {
        connectionString = postgres.ConnectionString;
        factory = new SilexGisApiFactory(connectionString, new Dictionary<string, string?>
        {
            ["Auth:RateLimitPerMinute"] = "200",
        });
    }

    public async ValueTask InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        adminEmail = $"admin-msg-{suffix}@t.local";
        editorEmail = $"editor-msg-{suffix}@t.local";
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, adminEmail);
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, editorEmail);
    }

    [Fact]
    public async Task Only_an_administrator_may_read_or_change_the_settings()
    {
        var editor = await AuthHelper.BearerClientAsync(factory, editorEmail);

        (await editor.GetAsync("/api/v1/admin/settings/")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await editor.GetAsync("/api/v1/admin/message-templates/")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await editor.PutAsJsonAsync("/api/v1/admin/settings/security", Policy()))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await editor.PutAsJsonAsync("/api/v1/admin/settings/notifications", new { retentionDays = 30 }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await editor.PutAsJsonAsync(
                "/api/v1/admin/settings/announcements",
                new { paidChannelsEnabled = true, dailyPaidMessageCap = 500 }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using var anonymous = factory.CreateClient();
        (await anonymous.GetAsync("/api/v1/admin/settings/")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_saved_password_is_never_sent_back_and_survives_a_save_that_omits_it()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);

        var saved = await admin.PutAsJsonAsync("/api/v1/admin/settings/mail", Mail(password: "s3cret-relay-pass"));
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());

        var body = await saved.Content.ReadAsStringAsync();
        body.ShouldNotContain("s3cret-relay-pass");
        var mail = JsonDocument.Parse(body).RootElement.GetProperty("mail");
        mail.TryGetProperty("password", out _).ShouldBeFalse();
        mail.GetProperty("hasPassword").GetBoolean().ShouldBeTrue();

        // Saving again with no password — which is all the page can send — keeps the stored one.
        var resaved = await admin.PutAsJsonAsync("/api/v1/admin/settings/mail", Mail(password: null, fromName: "Renamed"));
        resaved.StatusCode.ShouldBe(HttpStatusCode.OK);
        var after = (await resaved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mail");
        after.GetProperty("hasPassword").GetBoolean().ShouldBeTrue();
        after.GetProperty("fromName").GetString().ShouldBe("Renamed");

        await AssertStoredPasswordAsync("s3cret-relay-pass");

        // An explicit empty string is the way to clear it.
        var cleared = await admin.PutAsJsonAsync("/api/v1/admin/settings/mail", Mail(password: string.Empty));
        (await cleared.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("mail").GetProperty("hasPassword").GetBoolean().ShouldBeFalse();
    }

    private static readonly string[] GatewaySecrets =
        ["Bearer gateway-token", "key-in-a-header", "key-in-the-address", "key-in-the-body"];

    private static object KeyedSms(Dictionary<string, string>? headers, string? authHeader) => new
    {
        enabled = true,
        url = "https://gateway.example.org/key-in-the-address/send",
        method = "POST",
        contentType = "application/json",
        bodyTemplate = """{"key":"key-in-the-body","to":"{to}","text":"{text}"}""",
        headers,
        authHeader,
        from = "+40700000000",
        timeoutSeconds = 15,
    };

    private async Task<string> StoredAsync(string section)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.AppSettings.AsNoTracking().Where(s => s.Key == section).Select(s => s.Value).SingleAsync();
    }

    /// <summary>
    /// A database dump travels: to a backup disk, to whoever helps with a fault. What it holds of
    /// these two sections opens neither the mail account nor the gateway's.
    /// </summary>
    [Fact]
    public async Task No_saved_secret_can_be_read_in_the_database_and_each_is_still_used()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);
        await SaveAsync(admin, "mail", Mail(password: "s3cret-relay-pass"));
        await SaveAsync(admin, "sms", KeyedSms(new() { ["X-Api-Key"] = "key-in-a-header" }, "Bearer gateway-token"));

        (await StoredAsync(AppSettingSections.Mail)).ShouldNotContain("s3cret-relay-pass");
        var sms = await StoredAsync(AppSettingSections.Sms);
        GatewaySecrets.ShouldAllBe(secret => !sms.Contains(secret, StringComparison.Ordinal));

        await using var scope = factory.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<IAppSettingsService>();
        (await settings.GetMailAsync()).Password.ShouldBe("s3cret-relay-pass");
        var used = await settings.GetSmsAsync();
        used.AuthHeader.ShouldBe("Bearer gateway-token");
        used.Headers["X-Api-Key"].ShouldBe("key-in-a-header");
        used.Url.ShouldBe("https://gateway.example.org/key-in-the-address/send");
        used.BodyTemplate.ShouldContain("key-in-the-body");

        // The change history names the change and never the value, in either direction.
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var recorded = await db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityId == AppSettingSections.Sms || a.EntityId == AppSettingSections.Mail)
            .Select(a => a.Changes).ToListAsync();
        recorded.ShouldNotBeEmpty();
        recorded.ShouldAllBe(changes => !GatewaySecrets.Append("s3cret-relay-pass")
            .Any(secret => changes!.Contains(secret, StringComparison.Ordinal)));

        // A save that changes nothing is not a change, although nothing is encrypted twice alike.
        var before = recorded.Count;
        await SaveAsync(admin, "mail", Mail(password: null));
        (await db.AuditEntries.AsNoTracking()
            .CountAsync(a => a.EntityId == AppSettingSections.Sms || a.EntityId == AppSettingSections.Mail))
            .ShouldBe(before);
    }

    /// <summary>
    /// An installation that saved its secrets before they were encrypted goes on working, and has
    /// them encrypted by starting, with nobody doing anything.
    /// </summary>
    [Fact]
    public async Task Secrets_already_stored_in_the_clear_are_encrypted_when_the_application_starts()
    {
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            db.AppSettings.Add(new AppSetting
            {
                Key = AppSettingSections.Mail,
                Value = """{"enabled":true,"host":"smtp.example.org","port":587,"username":"relay-user","password":"typed-long-ago","fromAddress":"a@example.org","fromName":"Old"}""",
            });
            db.AppSettings.Add(new AppSetting
            {
                Key = AppSettingSections.Sms,
                Value = """{"enabled":true,"url":"https://gateway.example.org/key-in-the-address/send","authHeader":"Bearer gateway-token","headers":{"protected":"key-in-a-header"},"bodyTemplate":"k=key-in-the-body"}""",
            });
            await db.SaveChangesAsync();

            // Before the next start the values in the clear are read as they are.
            var settings = scope.ServiceProvider.GetRequiredService<IAppSettingsService>();
            (await settings.GetMailAsync()).Password.ShouldBe("typed-long-ago");
        }

        // A setting nobody else uses, so that this is a start and not a host already running.
        await using var restarted = new SilexGisApiFactory(connectionString, new Dictionary<string, string?>
        {
            ["About:InstanceName"] = "Restarted",
        });
        await using var after = restarted.Services.CreateAsyncScope();

        (await StoredAsync(AppSettingSections.Mail)).ShouldNotContain("typed-long-ago");
        var sms = await StoredAsync(AppSettingSections.Sms);
        GatewaySecrets.ShouldAllBe(secret => !sms.Contains(secret, StringComparison.Ordinal));

        var used = after.ServiceProvider.GetRequiredService<IAppSettingsService>();
        (await used.GetMailAsync()).Password.ShouldBe("typed-long-ago");
        (await used.GetMailAsync()).FromName.ShouldBe("Old");
        (await used.GetSmsAsync()).AuthHeader.ShouldBe("Bearer gateway-token");
        (await used.GetSmsAsync()).Headers["protected"].ShouldBe("key-in-a-header");
    }

    /// <summary>
    /// The keys are not in a backup, so a database restored on another machine holds secrets
    /// nobody can read there. The application runs, says which must be typed again, sends nothing
    /// half-signed, and keeps what it cannot read in case the keys come back.
    /// </summary>
    [Fact]
    public async Task A_secret_whose_keys_are_gone_is_asked_for_again_and_nothing_else_is_lost()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);
        await SaveAsync(admin, "mail", Mail(password: "s3cret-relay-pass"));
        await SaveAsync(admin, "sms", KeyedSms(new() { ["X-Api-Key"] = "key-in-a-header" }, "Bearer gateway-token"));

        // The same database with a key ring of its own, which is what another machine has.
        await using var elsewhere = new SilexGisApiFactory(connectionString, new Dictionary<string, string?>
        {
            ["Auth:RateLimitPerMinute"] = "200",
            ["Keys:Path"] = Path.Combine(AppContext.BaseDirectory, "test-data", $"keys-{Guid.NewGuid():N}"),
        }, services =>
        {
            services.AddScoped<SilexGis.Domain.IEmailSender>(sp =>
                sp.GetRequiredService<SilexGis.Infrastructure.Email.SmtpEmailSender>());
        });
        var there = await AuthHelper.BearerClientAsync(elsewhere, adminEmail);
        var response = await there.GetAsync("/api/v1/admin/settings/");
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        payload.ShouldNotContain("CfDJ8", Case.Sensitive, "nor is the encrypted form sent");
        var page = JsonDocument.Parse(payload).RootElement;
        page.GetProperty("unreadableSecrets").EnumerateArray().Select(x => x.GetString()).ShouldBe(
            ["mail.password", "sms.authHeader", "sms.bodyTemplate", "sms.headers", "sms.url"], ignoreOrder: true);
        page.GetProperty("mail").GetProperty("hasPassword").GetBoolean().ShouldBeFalse();
        page.GetProperty("mail").GetProperty("host").GetString().ShouldBe("smtp.example.org");

        // Said as what it is, before any server is spoken to.
        var test = await there.PostAsJsonAsync("/api/v1/admin/settings/mail/test", new { recipient = "someone@example.org" });
        var tested = await test.Content.ReadFromJsonAsync<JsonElement>();
        tested.GetProperty("sent").GetBoolean().ShouldBeFalse();
        tested.GetProperty("error").GetString()!.ShouldContain("entered again");

        // A save there that types no password keeps the one that cannot be read, and still asks.
        var renamed = await SaveAsync(there, "mail", Mail(password: null, fromName: "Moved house"));
        renamed.GetProperty("unreadableSecrets").EnumerateArray().Select(x => x.GetString()).ShouldContain("mail.password");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<IAppSettingsService>();
            settings.Forget(AppSettingSections.Mail);
            (await settings.GetMailAsync()).Password.ShouldBe("s3cret-relay-pass");
            (await settings.GetMailAsync()).FromName.ShouldBe("Moved house");
        }

        // Typing it again is all it takes.
        var retyped = await SaveAsync(there, "mail", Mail(password: "typed-again"));
        retyped.GetProperty("mail").GetProperty("hasPassword").GetBoolean().ShouldBeTrue();
        retyped.GetProperty("unreadableSecrets").EnumerateArray().Select(x => x.GetString()).ShouldNotContain("mail.password");
    }

    /// <summary>The extra headers are where a gateway's key goes when it is not an authorisation header.</summary>
    [Fact]
    public async Task The_gateway_s_extra_headers_are_named_and_their_values_kept_from_the_browser()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);

        var saved = await SaveAsync(admin, "sms", KeyedSms(new() { ["X-Api-Key"] = "key-in-a-header" }, null));
        saved.ToString().ShouldNotContain("key-in-a-header");
        saved.GetProperty("sms").GetProperty("headerNames").EnumerateArray().Select(x => x.GetString())
            .ShouldBe(["X-Api-Key"]);

        // A save that says nothing about them keeps them, since the page has no values to send back.
        await SaveAsync(admin, "sms", KeyedSms(null, null));
        (await StoredHeadersAsync()).ShouldBe(["X-Api-Key"]);

        // Another gateway does not get them, for the reason it does not get the authorisation header.
        var moved = await SaveAsync(admin, "sms", Sms(url: "https://other-gateway.example.org/send"));
        moved.GetProperty("sms").GetProperty("headerNames").GetArrayLength().ShouldBe(0);
        Notices(moved).ShouldBe(["settings.sms_headers_cleared"]);
        (await StoredHeadersAsync()).ShouldBeEmpty();
    }

    private async Task<List<string>> StoredHeadersAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<IAppSettingsService>();
        settings.Forget(AppSettingSections.Sms);
        return [.. (await settings.GetSmsAsync()).Headers.Keys];
    }

    /// <summary>
    /// Saving a section takes it over from the deployment's configuration, so the page says of
    /// each whether that has happened.
    /// </summary>
    [Fact]
    public async Task The_page_says_which_sections_are_saved_here_and_which_the_deployment_decides()
    {
        await using var deployed = new SilexGisApiFactory(connectionString, new Dictionary<string, string?>
        {
            ["Auth:RateLimitPerMinute"] = "200",
            ["Mail:Enabled"] = "true",
            ["Mail:Host"] = "smtp.example.org",
            ["Mail:Username"] = "relay-user",
            ["Mail:Password"] = "from-the-environment",
            ["Mail:FromAddress"] = "a@example.org",
        });
        var admin = await AuthHelper.BearerClientAsync(deployed, adminEmail);

        var before = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/settings/");
        before.GetProperty("savedHere").GetProperty("mail").GetBoolean().ShouldBeFalse();
        before.GetProperty("mail").GetProperty("hasPassword").GetBoolean().ShouldBeTrue();

        var after = await SaveAsync(admin, "mail", Mail(password: null));
        after.GetProperty("savedHere").GetProperty("mail").GetBoolean().ShouldBeTrue();
        after.GetProperty("savedHere").GetProperty("sms").GetBoolean().ShouldBeFalse();

        // The save copied the environment's password, as the page says it will: encrypted.
        after.GetProperty("mail").GetProperty("hasPassword").GetBoolean().ShouldBeTrue();
        (await StoredAsync(AppSettingSections.Mail)).ShouldNotContain("from-the-environment");
    }

    /// <summary>
    /// A stored secret is for the server it was typed for. Pointing the mail settings at another
    /// host or port, or the SMS settings at another gateway address, without typing the secret
    /// again drops it, and the answer names what was dropped — otherwise whoever may edit the
    /// settings could send the stored credential to a server of their own with the test button.
    /// </summary>
    [Fact]
    public async Task Moving_the_mail_server_or_the_sms_gateway_drops_the_stored_secret_and_says_so()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);

        // Same server, no password sent: kept, and nothing to report.
        (await SaveAsync(admin, "mail", Mail(password: "relay-pass"))).GetProperty("mail").GetProperty("hasPassword").GetBoolean().ShouldBeTrue();
        var kept = await SaveAsync(admin, "mail", Mail(password: null, fromName: "Renamed"));
        kept.GetProperty("mail").GetProperty("hasPassword").GetBoolean().ShouldBeTrue();
        kept.GetProperty("notices").EnumerateArray().ShouldBeEmpty();

        // Another host: dropped.
        var moved = await SaveAsync(admin, "mail", Mail(password: null, host: "smtp.elsewhere.example.org"));
        moved.GetProperty("mail").GetProperty("hasPassword").GetBoolean().ShouldBeFalse();
        Notices(moved).ShouldBe(["settings.mail_password_cleared"]);
        await AssertStoredPasswordAsync(null);

        // Another port: dropped as well.
        await SaveAsync(admin, "mail", Mail(password: "relay-pass-2", host: "smtp.elsewhere.example.org"));
        var reported = await SaveAsync(admin, "mail", Mail(password: null, host: "smtp.elsewhere.example.org", port: 465));
        reported.GetProperty("mail").GetProperty("hasPassword").GetBoolean().ShouldBeFalse();
        Notices(reported).ShouldBe(["settings.mail_password_cleared"]);

        // A move that carries its own password keeps that one, with nothing to report.
        var retyped = await SaveAsync(admin, "mail", Mail(password: "relay-pass-3", host: "smtp.example.org"));
        retyped.GetProperty("mail").GetProperty("hasPassword").GetBoolean().ShouldBeTrue();
        Notices(retyped).ShouldBeEmpty();

        // The SMS gateway's authorisation header follows the same rule.
        (await SaveAsync(admin, "sms", Sms(authHeader: "Bearer gateway-token"))).GetProperty("sms").GetProperty("hasAuthHeader").GetBoolean().ShouldBeTrue();
        var sameGateway = await SaveAsync(admin, "sms", Sms(method: "GET"));
        sameGateway.GetProperty("sms").GetProperty("hasAuthHeader").GetBoolean().ShouldBeTrue();
        Notices(sameGateway).ShouldBeEmpty();
        var otherGateway = await SaveAsync(admin, "sms", Sms(url: "https://other-gateway.example.org/send"));
        otherGateway.GetProperty("sms").GetProperty("hasAuthHeader").GetBoolean().ShouldBeFalse();
        Notices(otherGateway).ShouldBe(["settings.sms_auth_header_cleared"]);
    }

    /// <summary>
    /// The SMS gateway is somebody else's service on the internet. An address on this machine,
    /// on a private network or on a link-local range (the cloud metadata service among them) is
    /// refused, so the settings page cannot be used to reach what only the server can reach —
    /// unless the installation says in its own configuration that its gateway lives there.
    /// </summary>
    [Theory]
    [InlineData("http://127.0.0.1:9000/send")]
    [InlineData("http://localhost/send")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://10.1.2.3/send")]
    [InlineData("http://192.168.0.10/send")]
    [InlineData("http://[::1]/send")]
    [InlineData("http://[fd00::5]/send")]
    public async Task An_sms_gateway_on_an_internal_address_is_refused_unless_the_installation_allows_it(string url)
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);

        var refused = await admin.PutAsJsonAsync("/api/v1/admin/settings/sms", Sms(url: url));
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await refused.Content.ReadAsStringAsync());
        (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()
            .ShouldBe("settings.sms_gateway_internal");

        // A public gateway is accepted by the same installation.
        (await admin.PutAsJsonAsync("/api/v1/admin/settings/sms", Sms(url: "https://93.184.215.14/send")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        using var allowing = new SilexGisApiFactory(connectionString, new Dictionary<string, string?>
        {
            ["Auth:RateLimitPerMinute"] = "200",
            ["SmsGateway:AllowInternalAddresses"] = "true",
        });
        var allowedAdmin = await AuthHelper.BearerClientAsync(allowing, adminEmail);
        var allowed = await allowedAdmin.PutAsJsonAsync("/api/v1/admin/settings/sms", Sms(url: url));
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK, await allowed.Content.ReadAsStringAsync());
    }

    private static async Task<JsonElement> SaveAsync(HttpClient client, string section, object body)
    {
        var response = await client.PutAsJsonAsync($"/api/v1/admin/settings/{section}", body);
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        return JsonDocument.Parse(payload).RootElement.Clone();
    }

    private static List<string> Notices(JsonElement settings) =>
        [.. settings.GetProperty("notices").EnumerateArray().Select(x => x.GetString()!)];

    [Fact]
    public async Task Saved_settings_replace_the_configured_ones_for_the_next_request()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);

        await admin.PutAsJsonAsync("/api/v1/admin/settings/security", Policy() with
        {
            SmsTwoFactorEnabled = true,
            TwoFactorCodeLifetimeMinutes = 9,
        });

        var read = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/settings/");
        var security = read.GetProperty("security");
        security.GetProperty("smsTwoFactorEnabled").GetBoolean().ShouldBeTrue();
        security.GetProperty("twoFactorCodeLifetimeMinutes").GetInt32().ShouldBe(9);
    }

    [Fact]
    public async Task An_out_of_range_policy_is_rejected()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);

        (await admin.PutAsJsonAsync("/api/v1/admin/settings/security", Policy() with { TwoFactorCodeLifetimeMinutes = 0 }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.PutAsJsonAsync("/api/v1/admin/settings/sms", Sms(url: "not-a-url")))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.PutAsJsonAsync("/api/v1/admin/settings/sms", Sms(method: "DELETE")))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // "Keep for nothing" is refused at the form rather than silently turned into the default:
        // the pruner's own fallback exists for a mistyped environment variable, which nobody is
        // standing in front of to be told.
        (await admin.PutAsJsonAsync("/api/v1/admin/settings/notifications", new { retentionDays = 0 }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.PutAsJsonAsync("/api/v1/admin/settings/notifications", new { retentionDays = 4000 }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_saved_retention_window_is_what_the_page_reads_back()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);

        var saved = await admin.PutAsJsonAsync("/api/v1/admin/settings/notifications", new { retentionDays = 45 });
        saved.StatusCode.ShouldBe(HttpStatusCode.OK);

        var settings = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/settings/");
        settings.GetProperty("notifications").GetProperty("retentionDays").GetInt32().ShouldBe(45);
    }

    [Fact]
    public async Task An_installation_spends_nothing_on_announcements_until_somebody_says_otherwise()
    {
        // Asserted over what the page actually reads back, because that is the number an operator
        // would act on. A default that only holds inside the settings record and not out here is
        // the kind of guard that looks present and is not.
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);

        var settings = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/settings/");
        var announcements = settings.GetProperty("announcements");

        announcements.GetProperty("paidChannelsEnabled").GetBoolean().ShouldBeFalse();
        announcements.GetProperty("dailyPaidMessageCap").GetInt32().ShouldBe(100);
    }

    [Fact]
    public async Task What_an_announcement_may_cost_is_what_the_page_reads_back()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);

        var saved = await admin.PutAsJsonAsync(
            "/api/v1/admin/settings/announcements",
            new { paidChannelsEnabled = true, dailyPaidMessageCap = 250 });
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());

        var settings = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/settings/");
        var announcements = settings.GetProperty("announcements");
        announcements.GetProperty("paidChannelsEnabled").GetBoolean().ShouldBeTrue();
        announcements.GetProperty("dailyPaidMessageCap").GetInt32().ShouldBe(250);

        // Saving it replaces its own section and nothing else: the retention window an operator
        // set from another form is still there. That is the whole reason this is a section of its
        // own rather than another key on the notification one.
        settings.GetProperty("notifications").GetProperty("retentionDays").GetInt32().ShouldBe(365);
    }

    [Fact]
    public async Task What_the_deployment_says_about_announcements_is_what_an_installation_starts_from()
    {
        // Every other test here goes through the form, which writes a row and never reads
        // configuration at all. So this one stands the application up with the two keys set in the
        // deployment's own configuration and nothing saved, because a key that binds to nothing
        // fails exactly like a key that works: the shipped defaults go on being returned and the
        // suite stays green while the documented environment variable does nothing.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await db.AppSettings.Where(a => a.Key == AppSettingSections.Announcements).ExecuteDeleteAsync();

        await using var deployed = new SilexGisApiFactory(connectionString, new Dictionary<string, string?>
        {
            ["Auth:RateLimitPerMinute"] = "200",
            ["Announcements:PaidChannelsEnabled"] = "true",
            ["Announcements:DailyPaidMessageCap"] = "250",
        });

        using var admin = await AuthHelper.BearerClientAsync(deployed, adminEmail);
        var announcements = (await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/settings/"))
            .GetProperty("announcements");

        // Both values, and neither of them a default: true is not the shipped false, and 250 is
        // not the shipped 100, so a section name or a property name spelled wrong shows up here.
        announcements.GetProperty("paidChannelsEnabled").GetBoolean().ShouldBeTrue();
        announcements.GetProperty("dailyPaidMessageCap").GetInt32().ShouldBe(250);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1001)]
    public async Task A_daily_ceiling_nobody_could_have_meant_is_refused_at_the_form(int cap)
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);

        (await admin.PutAsJsonAsync(
                "/api/v1/admin/settings/announcements",
                new { paidChannelsEnabled = true, dailyPaidMessageCap = cap }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Every_message_is_listed_with_the_wording_that_ships_with_it()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);

        var templates = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/message-templates/");
        var keys = templates.EnumerateArray().Select(x => x.GetProperty("key").GetString()).ToList();

        keys.Count.ShouldBe(MessageTemplateCatalog.All.Count);
        keys.ShouldContain(MessageTemplateCatalog.EmailTwoFactorCode);
        keys.ShouldContain(MessageTemplateCatalog.SmsVerifyPhone);

        var first = templates.EnumerateArray().First();
        first.GetProperty("locales").EnumerateArray().Count().ShouldBe(MessageTemplateCatalog.Locales.Count);
        first.GetProperty("locales").EnumerateArray()
            .All(l => !l.GetProperty("customised").GetBoolean()).ShouldBeTrue();
    }

    [Fact]
    public async Task A_rewritten_message_is_the_one_that_actually_gets_sent()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);
        // This test sends the same message twice on purpose; the resend throttle is not what is
        // under test here, so it is turned off rather than waited out.
        await admin.PutAsJsonAsync(
            "/api/v1/admin/settings/security", Policy() with { TwoFactorResendIntervalSeconds = 0 });

        var save = await admin.PutAsJsonAsync(
            $"/api/v1/admin/message-templates/{MessageTemplateCatalog.EmailTwoFactorCode}/en",
            new { subject = "Your club code", body = "Cod: {code}. Expires in {expiresMinutes} minutes." });
        save.StatusCode.ShouldBe(HttpStatusCode.NoContent, await save.Content.ReadAsStringAsync());

        factory.Messages.Clear();
        var user = await AuthHelper.BearerClientAsync(factory, adminEmail);
        (await user.PostAsync("/api/v1/me/mfa/methods/email/challenge", null))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var sent = factory.Messages.LastTo(adminEmail);
        sent.Subject.ShouldBe("Your club code");
        sent.Body.ShouldStartWith("Cod: ");

        // Resetting brings the shipped wording back.
        (await admin.DeleteAsync($"/api/v1/admin/message-templates/{MessageTemplateCatalog.EmailTwoFactorCode}/en"))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        factory.Messages.Clear();
        await user.PostAsync("/api/v1/me/mfa/methods/email/challenge", null);
        factory.Messages.LastTo(adminEmail).Subject.ShouldNotBe("Your club code");
    }

    [Fact]
    public async Task A_placeholder_the_message_never_receives_is_refused()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);

        var response = await admin.PutAsJsonAsync(
            $"/api/v1/admin/message-templates/{MessageTemplateCatalog.SmsTwoFactorCode}/en",
            new { body = "Your code {code} for {caveName}." });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe("admin.template_placeholder_unknown");
        // The message names the offender rather than leaving the operator to guess.
        problem.GetProperty("detail").GetString()!.ShouldContain("{caveName}");
    }

    [Fact]
    public async Task An_unknown_message_or_language_is_a_not_found()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);

        (await admin.PutAsJsonAsync("/api/v1/admin/message-templates/email.invented/en", new { subject = "x", body = "y" }))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await admin.PutAsJsonAsync(
                $"/api/v1/admin/message-templates/{MessageTemplateCatalog.EmailPasswordReset}/de",
                new { subject = "x", body = "y" }))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_email_template_must_keep_a_subject()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);

        var response = await admin.PutAsJsonAsync(
            $"/api/v1/admin/message-templates/{MessageTemplateCatalog.EmailPasswordReset}/en",
            new { subject = "   ", body = "Open {url}." });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("code").GetString().ShouldBe("admin.template_subject_required");
    }

    [Fact]
    public async Task The_test_send_reports_the_failure_rather_than_hiding_it()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);

        try
        {
            // Aimed at the address the test send goes to, so the failure cannot be spent by a
            // delivery some other class drains at the same moment.
            factory.Messages.FailSendsTo = adminEmail;
            var failed = await admin.PostAsJsonAsync("/api/v1/admin/settings/mail/test", new { recipient = adminEmail });
            failed.StatusCode.ShouldBe(HttpStatusCode.OK);
            var body = await failed.Content.ReadFromJsonAsync<JsonElement>();
            body.GetProperty("sent").GetBoolean().ShouldBeFalse();
            body.GetProperty("error").GetString().ShouldNotBeNullOrWhiteSpace();
        }
        finally
        {
            factory.Messages.FailSendsTo = null;
        }

        var succeeded = await admin.PostAsJsonAsync("/api/v1/admin/settings/mail/test", new { recipient = adminEmail });
        (await succeeded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sent").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task A_test_send_on_an_unconfigured_channel_says_so()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);
        factory.Messages.SmsConfigured = false;
        try
        {
            var response = await admin.PostAsJsonAsync("/api/v1/admin/settings/sms/test", new { recipient = "+40712345678" });

            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await response.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("code").GetString().ShouldBe("admin.sms_not_configured");
        }
        finally
        {
            factory.Messages.SmsConfigured = true;
        }
    }

    [Fact]
    public async Task A_second_test_text_is_refused_by_a_cooldown_the_caller_cannot_clear()
    {
        // The per-address request budget is not the bound here. It is shared with the sign-in
        // routes, it resets every minute, a second replica of the application has a second copy
        // of it, and every call this route lets through sends a text the operator pays for. This
        // asserts the shipped default rather than a budget forced small for the test.
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);

        var first = await admin.PostAsJsonAsync("/api/v1/admin/settings/sms/test", new { recipient = "+40712345678" });
        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());

        var second = await admin.PostAsJsonAsync("/api/v1/admin/settings/sms/test", new { recipient = "+40712345679" });

        second.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await second.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("code").GetString().ShouldBe("admin.sms_test_too_soon");
    }

    /// <summary>
    /// Resetting a message in a language the catalogue does not carry is refused like saving one,
    /// and leaves the rewrites that do exist alone.
    /// </summary>
    /// <remarks>
    /// The store files every language under the one it falls back to, so an unchecked "de" used
    /// to land on English: the reset answered 204 and the English rewrite was gone.
    /// </remarks>
    [Fact]
    public async Task Resetting_a_message_in_an_unknown_language_leaves_the_english_rewrite_alone()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);
        var key = MessageTemplateCatalog.EmailTwoFactorCode;
        var saved = await admin.PutAsJsonAsync(
            $"/api/v1/admin/message-templates/{key}/en",
            new { subject = "Club code", body = "Code {code}, {expiresMinutes} minutes." });
        saved.StatusCode.ShouldBe(HttpStatusCode.NoContent, await saved.Content.ReadAsStringAsync());

        var unknown = await admin.DeleteAsync($"/api/v1/admin/message-templates/{key}/de");
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await unknown.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("code").GetString().ShouldBe("admin.template_locale_unknown");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.MessageTemplates.CountAsync(t => t.Key == key && t.Locale == "en")).ShouldBe(1);
        }

        // The language the rewrite was saved in still resets it.
        (await admin.DeleteAsync($"/api/v1/admin/message-templates/{key}/en"))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    /// <summary>
    /// A switched-off channel may be saved half filled, and a text field the form leaves null is
    /// stored blank rather than failing the save.
    /// </summary>
    [Fact]
    public async Task A_switched_off_channel_saved_with_its_text_fields_null_is_stored_blank()
    {
        var admin = await AuthHelper.BearerClientAsync(factory, adminEmail);

        var mail = await admin.PutAsJsonAsync("/api/v1/admin/settings/mail", new
        {
            enabled = false,
            host = (string?)null,
            port = 587,
            security = "auto",
            username = (string?)null,
            password = (string?)null,
            fromAddress = (string?)null,
            fromName = (string?)null,
            replyTo = (string?)null,
            timeoutSeconds = 30,
            acceptInvalidCertificate = false,
        });
        mail.StatusCode.ShouldBe(HttpStatusCode.OK, await mail.Content.ReadAsStringAsync());

        var sms = await admin.PutAsJsonAsync("/api/v1/admin/settings/sms", SmsWithNulls(enabled: false));
        sms.StatusCode.ShouldBe(HttpStatusCode.OK, await sms.Content.ReadAsStringAsync());

        var stored = JsonDocument.Parse(await sms.Content.ReadAsStringAsync()).RootElement;
        stored.GetProperty("mail").GetProperty("host").GetString().ShouldBe(string.Empty);
        stored.GetProperty("mail").GetProperty("fromAddress").GetString().ShouldBe(string.Empty);
        stored.GetProperty("mail").GetProperty("fromName").GetString().ShouldBe(string.Empty);
        stored.GetProperty("sms").GetProperty("url").GetString().ShouldBe(string.Empty);
        stored.GetProperty("sms").GetProperty("contentType").GetString().ShouldBe(string.Empty);
        stored.GetProperty("sms").GetProperty("bodyTemplate").GetString().ShouldBe(string.Empty);

        // Switched on, the missing address is what the validator refuses.
        var enabled = await admin.PutAsJsonAsync("/api/v1/admin/settings/sms", SmsWithNulls(enabled: true));
        enabled.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await enabled.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("code").GetString().ShouldBe("validation.failed");
    }

    private static object SmsWithNulls(bool enabled) => new
    {
        enabled,
        url = (string?)null,
        method = "POST",
        contentType = (string?)null,
        bodyTemplate = (string?)null,
        headers = (Dictionary<string, string>?)null,
        authHeader = (string?)null,
        from = (string?)null,
        timeoutSeconds = 15,
    };

    private static SecuritySettingsBody Policy() => new(false, true, true, true, false, 5, 60);

    private static object Mail(
        string? password, string fromName = "SilexGIS", string host = "smtp.example.org", int port = 587) => new
    {
        enabled = true,
        host,
        port,
        security = "auto",
        username = "relay-user",
        password,
        fromAddress = "silexgis@example.org",
        fromName,
        replyTo = (string?)null,
        timeoutSeconds = 30,
        acceptInvalidCertificate = false,
    };

    private static object Sms(
        string url = "https://gateway.example.org/send", string method = "POST", string? authHeader = null) => new
    {
        enabled = true,
        url,
        method,
        contentType = "application/x-www-form-urlencoded",
        bodyTemplate = "To={to}&Body={text}",
        headers = (Dictionary<string, string>?)null,
        authHeader,
        from = "+40700000000",
        timeoutSeconds = 15,
    };

    /// <summary>Reads the stored section straight from the database, past the redacting DTO.</summary>
    private async Task AssertStoredPasswordAsync(string? expected)
    {
        using var scope = factory.Services.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<IAppSettingsService>();
        (await settings.GetMailAsync()).Password.ShouldBe(expected);
    }

    public async ValueTask DisposeAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await db.AppSettings.ExecuteDeleteAsync();
        await db.MessageTemplates.ExecuteDeleteAsync();
        Dispose();
    }

    public void Dispose() => factory.Dispose();
}

/// <summary>Mirrors the security DTO so a test can build one with <c>with</c>.</summary>
public sealed record SecuritySettingsBody(
    bool RequireConfirmedEmail,
    bool SendConfirmationOnRegistration,
    bool AuthenticatorTwoFactorEnabled,
    bool EmailTwoFactorEnabled,
    bool SmsTwoFactorEnabled,
    int TwoFactorCodeLifetimeMinutes,
    int TwoFactorResendIntervalSeconds);
