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
using SilexGis.Infrastructure.Settings;

namespace SilexGis.Api.Tests;

/// <summary>
/// A save of the installation's settings or of a message's wording is in the change history:
/// who, when, and which members changed — a credential as "set" or cleared, never its value.
/// </summary>
public sealed class SettingsHistoryTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Password = "pa55-never-in-history";

    private readonly SilexGisApiFactory factory;
    private HttpClient admin = null!;
    private Guid adminId;

    public SettingsHistoryTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString);

    public async ValueTask InitializeAsync()
    {
        var email = $"settings-history-{Guid.NewGuid():N}@t.local";
        adminId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, email);
        admin = await AuthHelper.BearerClientAsync(factory, email);
    }

    [Fact]
    public async Task A_mail_save_records_the_members_it_changed_and_never_the_password()
    {
        (await admin.PutAsJsonAsync("/api/v1/admin/settings/mail", Mail(host: "smtp.one.test", password: Password)))
            .ShouldSucceed();
        (await admin.PutAsJsonAsync("/api/v1/admin/settings/mail", Mail(host: "smtp.two.test", password: null)))
            .ShouldSucceed();

        var rows = await RowsAsync(AppSettingSections.Mail);
        rows.Count.ShouldBe(2);
        rows.ShouldAllBe(r => r.UserId == adminId);
        rows.ShouldAllBe(r => !r.Changes!.Contains(Password));

        var first = Changes(rows[0]);
        rows[0].Action.ShouldBe(AuditActions.Created);
        first.GetProperty("password").GetProperty("new").GetString().ShouldBe(AppSettingChanges.SecretSet);
        first.GetProperty("host").GetProperty("new").GetString().ShouldBe("smtp.one.test");

        // The second save left the password blank and moved the server, which drops the stored
        // password rather than sending it to a new host: the history says it was cleared.
        var second = Changes(rows[1]);
        rows[1].Action.ShouldBe(AuditActions.Updated);
        second.EnumerateObject().Select(p => p.Name).ShouldBe(["host", "password"]);
        second.GetProperty("password").GetProperty("old").GetString().ShouldBe(AppSettingChanges.SecretSet);
        second.GetProperty("password").GetProperty("new").ValueKind.ShouldBe(JsonValueKind.Null);
        second.GetProperty("host").GetProperty("old").GetString().ShouldBe("smtp.one.test");
        second.GetProperty("host").GetProperty("new").GetString().ShouldBe("smtp.two.test");
    }

    [Fact]
    public async Task A_save_that_changes_nothing_writes_no_row()
    {
        var body = new { retentionDays = 200 };
        (await admin.PutAsJsonAsync("/api/v1/admin/settings/notifications", body)).ShouldSucceed();
        (await admin.PutAsJsonAsync("/api/v1/admin/settings/notifications", body)).ShouldSucceed();

        (await RowsAsync(AppSettingSections.Notifications)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_message_rewrite_and_its_reset_are_in_the_history_under_key_and_language()
    {
        var key = MessageTemplateCatalog.EmailTwoFactorCode;
        var route = $"/api/v1/admin/message-templates/{key}/en";
        (await admin.PutAsJsonAsync(route, new { subject = "Your code", body = "Code: {code}" }))
            .ShouldSucceed();
        (await admin.DeleteAsync(route)).StatusCode.ShouldBeOneOf(HttpStatusCode.NoContent, HttpStatusCode.OK);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var rows = await db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == nameof(MessageTemplate) && a.EntityId == $"{key}:en")
            .OrderBy(a => a.Id)
            .ToListAsync();

        rows.Select(r => r.Action).ShouldBe([AuditActions.Created, AuditActions.Deleted]);
        rows.ShouldAllBe(r => r.UserId == adminId);
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose() => factory.Dispose();

    private static object Mail(string host, string? password) => new
    {
        enabled = false,
        host,
        port = 587,
        security = "auto",
        username = "mailer",
        password,
        fromAddress = "noreply@club.test",
        fromName = "Club",
        replyTo = (string?)null,
        timeoutSeconds = 30,
        acceptInvalidCertificate = false,
    };

    private static JsonElement Changes(AuditEntry row) => JsonSerializer.Deserialize<JsonElement>(row.Changes!);

    private async Task<List<AuditEntry>> RowsAsync(string section)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == AuditEntityTypes.AppSetting && a.EntityId == section)
            .OrderBy(a => a.Id)
            .ToListAsync();
    }
}

internal static class SettingsHistoryResponses
{
    public static void ShouldSucceed(this HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new ShouldAssertException(
                $"{(int)response.StatusCode}: {response.Content.ReadAsStringAsync().GetAwaiter().GetResult()}");
        }
    }
}
