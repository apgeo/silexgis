// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Events;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Events;

namespace SilexGis.Api.Tests;

/// <summary>
/// The administrators' outside addresses: defining, changing, pausing, resuming and removing one; its
/// secret answered once and kept protected; the whole address answered only to whoever may change it;
/// a new secret with and without the old one kept for a day, and a new one at a change of host; the
/// audit trail, which names the host and never a secret, a path or a query; and the checks of the
/// address at save.
/// </summary>
/// <remarks>
/// Every address is a literal of a documentation range or of this machine, so that saving one looks
/// up no name. Nothing here sends anything; every account and club is invented.
/// </remarks>
public sealed class PipelineWebhookAdminTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Route = "/api/v1/admin/pipelines/webhooks";
    private const string SecretPath = "/hook/path-credential";
    private const string SecretQuery = "token=query-credential";
    private const string Address = "https://203.0.113.10" + SecretPath + "?" + SecretQuery;

    private PipelineRightsWorld world = null!;

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString);

        // The class's tests share one database: each starts from no address at all.
        await world.DbAsync(db => db.PipelineWebhookEndpoints.ExecuteDeleteAsync());
        await world.AddAsync("reader", GlobalRoles.Editor);
        await world.AddAsync("stranger", GlobalRoles.Editor);
        await GrantSettingsAsync(world["reader"].Id, AccessAction.Read);
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task An_endpoint_is_made_with_its_secret_answered_once_and_kept_protected()
    {
        var created = await CreateAsync("club-site", Address);
        var secret = created.GetProperty("secret").GetString()!;
        secret.ShouldStartWith(WebhookSecrets.Marker);
        var endpoint = created.GetProperty("endpoint");
        endpoint.GetProperty("key").GetString().ShouldBe("club-site");
        endpoint.GetProperty("url").GetString().ShouldBe(Address);
        endpoint.GetProperty("active").GetBoolean().ShouldBeTrue();
        endpoint.TryGetProperty("secret", out _).ShouldBeFalse();
        endpoint.TryGetProperty("protectedCaves", out _).ShouldBeFalse();

        var row = await RowAsync("club-site");
        row.ProtectedSecret.ShouldNotBe(secret);
        row.ProtectedSecret.ShouldNotContain(secret);
        Protector().Unprotect(row.ProtectedSecret).ShouldBe(secret);

        // No later answer carries it: not the list, not a change that keeps the host, not a resume.
        var id = endpoint.GetProperty("id").GetGuid();
        (await TextAsync(await Admin.GetAsync(Route))).ShouldNotContain(secret);
        var changed = await Admin.PutAsJsonAsync($"{Route}/{id}", Body("club-site", "https://203.0.113.10/other", name: "Renamed"));
        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
        var changedText = await TextAsync(changed);
        changedText.ShouldNotContain(secret);
        (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").ValueKind.ShouldBe(JsonValueKind.Null);
        (await TextAsync(await Admin.PostAsync($"{Route}/{id}/resume", null))).ShouldNotContain(secret);
    }

    [Fact]
    public async Task A_reader_of_the_settings_is_answered_the_host_and_not_the_address()
    {
        await CreateAsync("club-site", Address);

        var read = await world["reader"].Client.GetAsync(Route);
        read.StatusCode.ShouldBe(HttpStatusCode.OK, await read.Content.ReadAsStringAsync());
        var text = await TextAsync(read);
        text.ShouldNotContain(SecretPath);
        text.ShouldNotContain(SecretQuery);
        var one = (await read.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().Single();
        one.GetProperty("host").GetString().ShouldBe("203.0.113.10");
        one.GetProperty("hasPath").GetBoolean().ShouldBeTrue();
        one.GetProperty("hasQuery").GetBoolean().ShouldBeTrue();
        one.GetProperty("url").ValueKind.ShouldBe(JsonValueKind.Null);

        // The writer is answered the whole address.
        var all = await Admin.GetFromJsonAsync<JsonElement>(Route);
        all.EnumerateArray().Single().GetProperty("url").GetString().ShouldBe(Address);

        // A reader changes nothing, and an account without the settings reads nothing.
        var id = one.GetProperty("id").GetGuid();
        (await world["reader"].Client.PostAsJsonAsync(Route, Body("another", "https://203.0.113.11/")))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await world["reader"].Client.PutAsJsonAsync($"{Route}/{id}", Body("club-site", "https://203.0.113.11/")))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await world["reader"].Client.PostAsync($"{Route}/{id}/secret?immediately=true", null))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await world["reader"].Client.DeleteAsync($"{Route}/{id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await world["stranger"].Client.GetAsync(Route)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await world.Anonymous.GetAsync(Route)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task No_route_sets_the_protected_caves_column()
    {
        var created = await Admin.PostAsJsonAsync(Route, new
        {
            key = "club-site",
            name = "Club site",
            url = Address,
            events = new[] { PipelineEventTypes.ReleasePublished },
            scope = "installation",
            cavingGroupId = (Guid?)null,
            protectedCaves = true,
        });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("endpoint").GetProperty("id").GetGuid();
        (await RowAsync("club-site")).ProtectedCaves.ShouldBeFalse();

        var changed = await Admin.PutAsJsonAsync($"{Route}/{id}", new
        {
            key = "club-site",
            name = "Club site",
            url = Address,
            events = new[] { PipelineEventTypes.ReleasePublished },
            scope = "installation",
            protectedCaves = true,
        });
        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
        (await RowAsync("club-site")).ProtectedCaves.ShouldBeFalse();
    }

    [Fact]
    public async Task A_new_secret_keeps_the_old_one_for_a_day_unless_asked_to_stop_it_at_once()
    {
        var created = await CreateAsync("club-site", Address);
        var first = created.GetProperty("secret").GetString()!;
        var id = created.GetProperty("endpoint").GetProperty("id").GetGuid();

        var renewed = await Admin.PostAsJsonAsync($"{Route}/{id}/secret", new { });
        renewed.StatusCode.ShouldBe(HttpStatusCode.OK, await renewed.Content.ReadAsStringAsync());
        var second = (await renewed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString()!;
        second.ShouldNotBe(first);
        var row = await RowAsync("club-site");
        Protector().Unprotect(row.ProtectedSecret).ShouldBe(second);
        Protector().Unprotect(row.ProtectedPreviousSecret!).ShouldBe(first);
        row.PreviousSecretUntil.ShouldNotBeNull();
        (row.PreviousSecretUntil!.Value - DateTimeOffset.UtcNow).ShouldBeInRange(TimeSpan.FromHours(23), TimeSpan.FromHours(25));
        (await Admin.GetFromJsonAsync<JsonElement>(Route)).EnumerateArray().Single()
            .GetProperty("previousSecretInUse").GetBoolean().ShouldBeTrue();

        var now = await Admin.PostAsync($"{Route}/{id}/secret?immediately=true", null);
        now.StatusCode.ShouldBe(HttpStatusCode.OK);
        var third = (await now.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString()!;
        row = await RowAsync("club-site");
        Protector().Unprotect(row.ProtectedSecret).ShouldBe(third);
        row.ProtectedPreviousSecret.ShouldBeNull();
        row.PreviousSecretUntil.ShouldBeNull();
    }

    [Fact]
    public async Task A_change_of_host_makes_a_new_secret_and_clears_the_old_at_once()
    {
        var created = await CreateAsync("club-site", Address);
        var first = created.GetProperty("secret").GetString()!;
        var id = created.GetProperty("endpoint").GetProperty("id").GetGuid();

        // A secret left signing for a day is cleared as well: neither is carried to the new server.
        (await Admin.PostAsJsonAsync($"{Route}/{id}/secret", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var moved = await Admin.PutAsJsonAsync($"{Route}/{id}", Body("club-site", "https://198.51.100.20/hook"));
        moved.StatusCode.ShouldBe(HttpStatusCode.OK, await moved.Content.ReadAsStringAsync());
        var fresh = (await moved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString();
        fresh.ShouldNotBeNull();
        fresh.ShouldStartWith(WebhookSecrets.Marker);
        fresh.ShouldNotBe(first);
        var row = await RowAsync("club-site");
        Protector().Unprotect(row.ProtectedSecret).ShouldBe(fresh);
        row.ProtectedPreviousSecret.ShouldBeNull();
        row.PreviousSecretUntil.ShouldBeNull();
    }

    [Fact]
    public async Task A_change_of_port_makes_a_new_secret_and_a_change_of_path_does_not()
    {
        var created = await CreateAsync("club-site", "https://203.0.113.10/hook");
        var id = created.GetProperty("endpoint").GetProperty("id").GetGuid();

        // Another port of the same host can be another server, run by somebody else.
        var ported = await Admin.PutAsJsonAsync($"{Route}/{id}", Body("club-site", "https://203.0.113.10:8443/hook"));
        ported.StatusCode.ShouldBe(HttpStatusCode.OK, await ported.Content.ReadAsStringAsync());
        var fresh = (await ported.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString();
        fresh.ShouldNotBeNull();
        fresh.ShouldNotBe(created.GetProperty("secret").GetString());

        var pathed = await Admin.PutAsJsonAsync($"{Route}/{id}", Body("club-site", "https://203.0.113.10:8443/other"));
        pathed.StatusCode.ShouldBe(HttpStatusCode.OK, await pathed.Content.ReadAsStringAsync());
        (await pathed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").ValueKind.ShouldBe(JsonValueKind.Null);
        Protector().Unprotect((await RowAsync("club-site")).ProtectedSecret).ShouldBe(fresh);
    }

    [Fact]
    public async Task The_audit_trail_names_each_act_with_the_host_and_never_a_secret_or_the_path()
    {
        var created = await CreateAsync("club-site", Address);
        var secrets = new List<string> { created.GetProperty("secret").GetString()! };
        var id = created.GetProperty("endpoint").GetProperty("id").GetGuid();
        var renewed = await Admin.PostAsJsonAsync($"{Route}/{id}/secret", new { });
        secrets.Add((await renewed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString()!);
        var moved = await Admin.PutAsJsonAsync($"{Route}/{id}", Body("club-site", "https://198.51.100.20" + SecretPath + "?" + SecretQuery, active: false));
        secrets.Add((await moved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString()!);
        (await Admin.PostAsync($"{Route}/{id}/resume", null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Admin.DeleteAsync($"{Route}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var rows = await world.DbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == nameof(PipelineWebhookEndpoint) && a.EntityId == id.ToString())
            .OrderBy(a => a.Id).ToListAsync());
        rows.Select(r => r.Action).Distinct().ShouldBe([AuditActions.WebhookEndpointChanged]);
        rows.Count.ShouldBe(5);
        rows.ShouldAllBe(r => r.UserId == world["admin"].Id);
        var acts = rows.Select(r => JsonDocument.Parse(r.Changes!).RootElement.GetProperty("act").GetString()).ToList();
        acts.ShouldBe(["created", "secret", "changed", "resumed", "deleted"]);
        rows[0].Changes!.ShouldContain("203.0.113.10");
        rows[2].Changes!.ShouldContain("198.51.100.20");
        foreach (var row in rows)
        {
            row.Changes!.ShouldNotContain(SecretPath);
            row.Changes!.ShouldNotContain(SecretQuery);
            row.Changes!.ShouldNotContain("credential");
            foreach (var secret in secrets)
            {
                row.Changes!.ShouldNotContain(secret);
            }
        }

        // Deleted, it is not there for anything any more.
        (await Admin.DeleteAsync($"{Route}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Admin.PostAsync($"{Route}/{id}/resume", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("https://127.0.0.1/hook", "pipeline_webhook.address_internal")]
    [InlineData("https://10.0.0.5/hook", "pipeline_webhook.address_internal")]
    [InlineData("https://[::1]/hook", "pipeline_webhook.address_internal")]
    [InlineData("http://203.0.113.10/hook", "pipeline_webhook.address_invalid")]
    [InlineData("https://someone:pass@203.0.113.10/hook", "pipeline_webhook.address_invalid")]
    [InlineData("https://203.0.113.10/hook#part", "pipeline_webhook.address_invalid")]
    [InlineData("ftp://203.0.113.10/hook", "pipeline_webhook.address_invalid")]
    [InlineData("not an address", "pipeline_webhook.address_invalid")]
    public async Task An_address_of_the_wrong_form_or_inside_is_refused_at_save(string url, string code)
    {
        var refused = await Admin.PostAsJsonAsync(Route, Body("club-site", url));
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync());
        (await PipelineRightsWorld.CodeAsync(refused)).ShouldBe(code);
        (await world.DbAsync(db => db.PipelineWebhookEndpoints.CountAsync())).ShouldBe(0);
    }

    [Fact]
    public async Task An_address_longer_than_two_thousand_characters_is_refused()
    {
        var refused = await Admin.PostAsJsonAsync(Route, Body("club-site", "https://203.0.113.10/" + new string('a', WebhookAddress.MaxLength)));
        (await PipelineRightsWorld.CodeAsync(refused)).ShouldBe(DataOutCodes.Webhook.AddressInvalid);
    }

    [Fact]
    public async Task The_key_the_scope_and_the_events_are_checked()
    {
        await CreateAsync("club-site", Address);
        var taken = await Admin.PostAsJsonAsync(Route, Body("club-site", "https://203.0.113.11/"));
        taken.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(taken)).ShouldBe(DataOutCodes.Webhook.KeyTaken);

        var clubWithout = await Admin.PostAsJsonAsync(Route, Body("other", "https://203.0.113.11/", scope: "club"));
        clubWithout.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await PipelineRightsWorld.CodeAsync(clubWithout)).ShouldBe(DataOutCodes.Webhook.ScopeInvalid);
        var installationWith = await Admin.PostAsJsonAsync(Route, Body("other", "https://203.0.113.11/", club: world.ClubId));
        (await PipelineRightsWorld.CodeAsync(installationWith)).ShouldBe(DataOutCodes.Webhook.ScopeInvalid);
        var unknownClub = await Admin.PostAsJsonAsync(Route, Body("other", "https://203.0.113.11/", scope: "club", club: Guid.NewGuid()));
        (await PipelineRightsWorld.CodeAsync(unknownClub)).ShouldBe(DataOutCodes.Webhook.ScopeInvalid);

        var club = await Admin.PostAsJsonAsync(Route, Body("other", "https://203.0.113.11/", scope: "club", club: world.ClubId));
        club.StatusCode.ShouldBe(HttpStatusCode.Created, await club.Content.ReadAsStringAsync());
        var made = (await club.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("endpoint");
        made.GetProperty("scope").GetString().ShouldBe("club");
        made.GetProperty("cavingGroupName").GetString().ShouldNotBeNullOrEmpty();

        // The body's own rules: a key of the file's form, events a non-empty set of the kinds an
        // address may take — a check is sent by hand, never subscribed to.
        foreach (var body in new object[]
        {
            Body("Not A Key", "https://203.0.113.12/"),
            Body("third", "https://203.0.113.12/", events: []),
            Body("third", "https://203.0.113.12/", events: [PipelineEventTypes.Ping]),
            Body("third", "https://203.0.113.12/", scope: "everyone"),
        })
        {
            (await Admin.PostAsJsonAsync(Route, body)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        // A change to a key another address holds is refused as well.
        var otherId = made.GetProperty("id").GetGuid();
        var clash = await Admin.PutAsJsonAsync($"{Route}/{otherId}", Body("club-site", "https://203.0.113.11/", scope: "club", club: world.ClubId));
        (await PipelineRightsWorld.CodeAsync(clash)).ShouldBe(DataOutCodes.Webhook.KeyTaken);
        (await Admin.PutAsJsonAsync($"{Route}/{Guid.NewGuid()}", Body("x", "https://203.0.113.11/")))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_endpoint_is_paused_resumed_and_deleted_with_its_deliveries()
    {
        var created = await CreateAsync("club-site", Address);
        var id = created.GetProperty("endpoint").GetProperty("id").GetGuid();

        var off = await Admin.PutAsJsonAsync($"{Route}/{id}", Body("club-site", Address, active: false));
        off.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await RowAsync("club-site")).Active.ShouldBeFalse();

        // Stopped by itself after failures: resuming clears the pause and the count, and leaves the
        // administrator's own switch as it is.
        await world.DbAsync(db => db.PipelineWebhookEndpoints.Where(e => e.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(e => e.PausedCode, DataOutCodes.Webhook.Gone)
            .SetProperty(e => e.PausedSince, DateTimeOffset.UtcNow)
            .SetProperty(e => e.ConsecutiveFailures, 20)));
        var resumed = await Admin.PostAsync($"{Route}/{id}/resume", null);
        resumed.StatusCode.ShouldBe(HttpStatusCode.OK, await resumed.Content.ReadAsStringAsync());
        var row = await RowAsync("club-site");
        row.PausedCode.ShouldBeNull();
        row.PausedSince.ShouldBeNull();
        row.ConsecutiveFailures.ShouldBe(0);
        row.Active.ShouldBeFalse();

        // A secret that cannot be read any more cannot be resumed with: a new one is made first.
        var foreign = world.Factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("another purpose").Protect("x");
        await world.DbAsync(db => db.PipelineWebhookEndpoints.Where(e => e.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(e => e.ProtectedSecret, foreign)
            .SetProperty(e => e.PausedCode, DataOutCodes.Webhook.SecretUnreadable)));
        var unreadable = await Admin.PostAsync($"{Route}/{id}/resume", null);
        unreadable.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(unreadable)).ShouldBe(DataOutCodes.Webhook.SecretUnreadable);
        var renewed = await Admin.PostAsJsonAsync($"{Route}/{id}/secret", new { });
        renewed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await RowAsync("club-site")).ProtectedPreviousSecret.ShouldBeNull();
        (await Admin.PostAsync($"{Route}/{id}/resume", null)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await world.DbAsync(async db =>
        {
            var endpoint = await db.PipelineWebhookEndpoints.SingleAsync(e => e.Id == id);
            var ping = await DataOutTestData.PingAsync(db, endpoint);
            await DataOutTestData.DeliveryAsync(db, ping, endpoint);
        });
        (await Admin.DeleteAsync($"{Route}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await world.DbAsync(db => db.PipelineWebhookDeliveries.CountAsync(d => d.PipelineWebhookEndpointId == id))).ShouldBe(0);
        (await Admin.GetFromJsonAsync<JsonElement>(Route)).GetArrayLength().ShouldBe(0);
    }

    private HttpClient Admin => world["admin"].Client;

    private static object Body(
        string key, string url, string name = "Club site", string scope = "installation", Guid? club = null,
        string[]? events = null, bool? active = null) => new
        {
            key,
            name,
            url,
            events = events ?? [PipelineEventTypes.ReleasePublished, PipelineEventTypes.RunFinished],
            scope,
            cavingGroupId = club,
            active,
        };

    private async Task<JsonElement> CreateAsync(string key, string url)
    {
        var response = await Admin.PostAsJsonAsync(Route, Body(key, url));
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Task<string> TextAsync(HttpResponseMessage response) => response.Content.ReadAsStringAsync();

    private Task<PipelineWebhookEndpoint> RowAsync(string key) =>
        world.DbAsync(db => db.PipelineWebhookEndpoints.AsNoTracking().SingleAsync(e => e.Key == key));

    private IWebhookSecretProtector Protector() => world.Factory.Services.GetRequiredService<IWebhookSecretProtector>();

    private Task GrantSettingsAsync(Guid userId, AccessAction actions) => world.DbAsync(async db =>
    {
        db.AccessEntries.Add(new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User,
            SubjectId = userId,
            Effect = AccessEffect.Allow,
            Domain = AccessDomain.Settings,
            Actions = actions,
            ScopeKind = AccessScopeKind.All,
        });
        await db.SaveChangesAsync();
    });
}
