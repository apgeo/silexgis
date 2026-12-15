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
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.Activity;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// What the activity log keeps is the deployment's default until an administrator saves it; the
/// answer says which profile the switches equal; the node holding the request takes the new
/// switches at once; and the save is in the change history like any other settings save.
/// </summary>
public sealed class ActivityLogSettingsTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Route = "/api/v1/admin/settings/activity-log";

    private readonly string connectionString;
    private readonly SilexGisApiFactory factory;
    private readonly SilexGisApiFactory configured;
    private HttpClient admin = null!;
    private HttpClient viewer = null!;
    private Guid adminId;

    public ActivityLogSettingsTests(PostgresFixture postgres)
    {
        connectionString = postgres.ConnectionString;
        factory = new SilexGisApiFactory(connectionString);
        configured = new SilexGisApiFactory(postgres.ConnectionString, new Dictionary<string, string?>
        {
            ["ActivityLog:Profile"] = "Full",
            ["ActivityLog:SearchWords"] = "false",
        });
    }

    public async ValueTask InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        adminId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"actlog-adm-{suffix}@t.local");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"actlog-view-{suffix}@t.local");
        admin = await AuthHelper.BearerClientAsync(factory, $"actlog-adm-{suffix}@t.local");
        viewer = await AuthHelper.BearerClientAsync(factory, $"actlog-view-{suffix}@t.local");
    }

    [Fact]
    public async Task The_deployments_configuration_is_where_the_switches_start()
    {
        // Only until somebody saves: a saved row wins, and the other tests of the class save one.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().AppSettings
                .Where(a => a.Key == AppSettingSections.ActivityLog).ExecuteDeleteAsync();
        }

        var s = configured.Services.GetRequiredService<ActivitySwitches>().Current;
        s.AnonymousVisits.ShouldBeTrue();
        s.SearchWords.ShouldBeFalse();
    }

    [Fact]
    public async Task A_save_is_answered_with_its_profile_taken_at_once_and_recorded()
    {
        try
        {
            using var saved = await admin.PutAsJsonAsync(Route, Body(full: true));
            saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
            var answer = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("activityLog");
            answer.GetProperty("profile").GetString().ShouldBe("full");
            answer.GetProperty("keepPagesDays").GetInt32().ShouldBe(90);

            factory.Services.GetRequiredService<ActivitySwitches>().Current.AnonymousVisits.ShouldBeTrue();

            var read = (await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/settings")).GetProperty("activityLog");
            read.GetProperty("profile").GetString().ShouldBe("full");

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.AuditEntries.AsNoTracking()
                .Where(a => a.EntityType == AuditEntityTypes.AppSetting && a.EntityId == AppSettingSections.ActivityLog)
                .OrderByDescending(a => a.Id).FirstAsync()).UserId.ShouldBe(adminId);
        }
        finally
        {
            (await admin.PutAsJsonAsync(Route, Body(full: false))).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task The_sign_in_page_is_told_what_is_kept_beyond_basic_and_for_how_long()
    {
        var anonymous = factory.CreateClient();
        try
        {
            (await admin.PutAsJsonAsync(Route, Body(full: false))).StatusCode.ShouldBe(HttpStatusCode.OK);
            var basic = await anonymous.GetFromJsonAsync<JsonElement>("/api/v1/auth/config");
            basic.TryGetProperty("activityNotice", out var none).ShouldBeTrue();
            none.ValueKind.ShouldBe(JsonValueKind.Null);

            (await admin.PutAsJsonAsync(Route, Body(full: true))).StatusCode.ShouldBe(HttpStatusCode.OK);
            var notice = (await anonymous.GetFromJsonAsync<JsonElement>("/api/v1/auth/config")).GetProperty("activityNotice");
            notice.GetProperty("kept").EnumerateArray().Select(k => k.GetString()).ShouldContain("networkAddress");
            notice.GetProperty("keepDays").GetInt32().ShouldBeGreaterThanOrEqualTo(90);
        }
        finally
        {
            (await admin.PutAsJsonAsync(Route, Body(full: false))).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task A_named_profile_is_its_switches_and_a_custom_one_is_taken_switch_by_switch()
    {
        try
        {
            var everythingOff = Body(full: false) with
            {
                Profile = "standard", SignIns = false, ChangingActions = false, Exports = false, RefusedAttempts = false,
                AppVersion = false,
            };
            using var standard = await admin.PutAsJsonAsync(Route, everythingOff);
            var shown = (await standard.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("activityLog");
            shown.GetProperty("profile").GetString().ShouldBe("standard");
            shown.GetProperty("pagesOpened").GetBoolean().ShouldBeTrue();
            shown.GetProperty("signIns").GetBoolean().ShouldBeTrue();

            using var custom = await admin.PutAsJsonAsync(Route, everythingOff with { Profile = "custom", PagesOpened = true });
            shown = (await custom.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("activityLog");
            shown.GetProperty("profile").GetString().ShouldBe("custom");
            shown.GetProperty("signIns").GetBoolean().ShouldBeFalse();
            shown.GetProperty("pagesOpened").GetBoolean().ShouldBeTrue();
        }
        finally
        {
            (await admin.PutAsJsonAsync(Route, Body(full: false))).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Another_node_takes_up_a_save_at_its_next_reread_and_one_told_not_to_reread_keeps_its_own()
    {
        try
        {
            (await admin.PutAsJsonAsync(Route, Body(full: false))).StatusCode.ShouldBe(HttpStatusCode.OK);
            using var rereading = new SilexGisApiFactory(connectionString, new Dictionary<string, string?>
            {
                ["ActivityLog:RefreshSeconds"] = "1",
            });
            using var once = new SilexGisApiFactory(connectionString, new Dictionary<string, string?>
            {
                ["ActivityLog:RefreshSeconds"] = "0",
            });
            var rereadingSwitches = rereading.Services.GetRequiredService<ActivitySwitches>();
            var onceSwitches = once.Services.GetRequiredService<ActivitySwitches>();
            rereadingSwitches.Current.AnonymousVisits.ShouldBeFalse();
            onceSwitches.Current.AnonymousVisits.ShouldBeFalse();

            // Saved through a third node, so neither of the two was told by its own request.
            (await admin.PutAsJsonAsync(Route, Body(full: true))).StatusCode.ShouldBe(HttpStatusCode.OK);

            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!rereadingSwitches.Current.AnonymousVisits && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }

            rereadingSwitches.Current.AnonymousVisits.ShouldBeTrue();
            // The rereading node has been through at least one interval by now, and this one never
            // looked again: it is what an installation of one node configured this way does.
            onceSwitches.Current.AnonymousVisits.ShouldBeFalse();
        }
        finally
        {
            (await admin.PutAsJsonAsync(Route, Body(full: false))).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Only_who_may_change_settings_may_change_these()
    {
        (await viewer.PutAsJsonAsync(Route, Body(full: true))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await factory.CreateClient().PutAsJsonAsync(Route, Body(full: true))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var refused = await admin.PutAsJsonAsync(Route, Body(full: true) with { KeepVisitsDays = 0 });
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        factory.Dispose();
        configured.Dispose();
    }

    private sealed record Switches(
        string Profile, bool SignIns, bool ChangingActions, bool Exports, bool RefusedAttempts, bool BackgroundJobs,
        bool BrowserErrors, bool PagesOpened, bool SensitiveReads, bool AnonymousVisits, bool SearchWords,
        bool NetworkAddress, bool BrowserDetails, bool AppVersion, bool SendToCollector, int KeepSignInsDays,
        int KeepActionsDays, int KeepExportsDays, int KeepJobsDays, int KeepErrorsDays, int KeepPagesDays,
        int KeepVisitsDays);

    // Full when asked, otherwise the Basic set a new installation has.
    private static Switches Body(bool full) => new(
        full ? "full" : "basic", true, true, true, true, full, full, full, full, full, full, full, full, true, false,
        365, 365, 365, 365, 365, full ? 90 : 365, 365);
}
