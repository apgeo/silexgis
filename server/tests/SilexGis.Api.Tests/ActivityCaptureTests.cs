// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Activity;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Activity;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The activity log as requests fill it: a change is kept with who made it, from where, on what,
/// how it ended and the change set it wrote; a refusal and an export are kept; a read and the
/// chatter around a screen are not; what the switches leave out is not stored; and with the log
/// off nothing is.
/// </summary>
public sealed class ActivityCaptureTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Firefox = "Mozilla/5.0 (X11; Linux x86_64; rv:133.0) Gecko/20100101 Firefox/133.0";

    private readonly string connectionString;
    private readonly SilexGisApiFactory full;
    private readonly SilexGisApiFactory basic;
    private readonly SilexGisApiFactory off;
    private string adminEmail = null!;
    private string viewerEmail = null!;
    private Guid adminId;

    public ActivityCaptureTests(PostgresFixture postgres)
    {
        connectionString = postgres.ConnectionString;
        full = new SilexGisApiFactory(postgres.ConnectionString,
            new Dictionary<string, string?> { ["ActivityLog:Profile"] = "Full" });
        basic = new SilexGisApiFactory(postgres.ConnectionString,
            new Dictionary<string, string?> { ["ActivityLog:Profile"] = "Basic" });
        off = new SilexGisApiFactory(postgres.ConnectionString);
    }

    public async ValueTask InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        adminEmail = $"capture-adm-{suffix}@t.local";
        viewerEmail = $"capture-view-{suffix}@t.local";
        adminId = await AuthHelper.CreateUserAsync(full, GlobalRoles.Admin, adminEmail);
        await AuthHelper.CreateUserAsync(full, GlobalRoles.Viewer, viewerEmail);
    }

    [Fact]
    public async Task A_change_is_kept_with_who_where_what_how_it_ended_and_what_it_wrote()
    {
        using var admin = await AuthHelper.BearerClientAsync(full, adminEmail);
        var trace = NewTrace();
        using var request = Traced(HttpMethod.Post, "/api/v1/cavers", trace);
        request.Headers.UserAgent.ParseAdd(Firefox);
        request.Headers.Add("X-SilexGis-Tab", "4");
        request.Content = JsonContent.Create(new { fullName = $"Capture {Guid.NewGuid():N}" });
        using var created = await admin.SendAsync(request);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var caverId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var act = await OneActAsync(full, trace);
        act.Event.Kind.ShouldBe(ActivityKind.Action);
        act.Operation.ShouldBe("caverCreate");
        act.Event.TargetType.ShouldBe("cavers");
        act.Event.TargetId.ShouldBe(caverId);
        act.Event.Status.ShouldBe((short)201);
        act.Event.Tab.ShouldBe((short)4);
        act.Event.DurationMs.ShouldNotBeNull();
        act.Session.UserId.ShouldBe(adminId);
        act.Session.SignInSession.ShouldBe(SignInOf(admin));
        act.Context.Client.ShouldBe(ActivityClient.Web);
        act.Context.Browser.ShouldBe("Firefox");
        act.Context.Os.ShouldBe("Linux");

        await using var scope = full.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var written = await db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == nameof(Caver) && a.EntityId == caverId.ToString())
            .Select(a => a.ChangeSetId).FirstAsync();
        act.Event.ChangeSetId.ShouldNotBeNull();
        act.Event.ChangeSetId.ShouldBe(written);
    }

    [Fact]
    public async Task A_refusal_is_kept_with_the_code_it_was_answered_with()
    {
        using var viewer = await AuthHelper.BearerClientAsync(full, viewerEmail);
        var trace = NewTrace();
        using var request = Traced(HttpMethod.Post, "/api/v1/cavers", trace);
        request.Content = JsonContent.Create(new { fullName = "Refused" });
        using var refused = await viewer.SendAsync(request);
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var act = await OneActAsync(full, trace);
        act.Event.Kind.ShouldBe(ActivityKind.Refused);
        act.Event.Status.ShouldBe((short)403);
        act.Event.ProblemCode.ShouldNotBeNullOrEmpty();
        act.Event.ChangeSetId.ShouldBeNull();
    }

    [Fact]
    public async Task An_export_is_kept_and_a_read_and_a_preference_are_not()
    {
        using var admin = await AuthHelper.BearerClientAsync(full, adminEmail);
        var export = NewTrace();
        using (var exported = await admin.SendAsync(Traced(HttpMethod.Get, "/api/v1/export/caves?format=geojson", export)))
        {
            exported.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var read = NewTrace();
        (await admin.SendAsync(Traced(HttpMethod.Get, "/api/v1/cavers", read))).StatusCode.ShouldBe(HttpStatusCode.OK);
        var preference = NewTrace();
        using var merge = Traced(HttpMethod.Patch, "/api/v1/me/preferences", preference);
        merge.Content = JsonContent.Create(new Dictionary<string, object> { ["activity.test"] = 1 });
        using (await admin.SendAsync(merge))
        {
        }

        (await OneActAsync(full, export)).Event.Kind.ShouldBe(ActivityKind.Export);
        (await CountAsync(full, read)).ShouldBe(0);
        (await CountAsync(full, preference)).ShouldBe(0);
    }

    [Fact]
    public async Task What_the_switches_leave_out_is_not_stored()
    {
        using var admin = await AuthHelper.BearerClientAsync(basic, adminEmail);
        var trace = NewTrace();
        using var request = Traced(HttpMethod.Post, "/api/v1/cavers", trace);
        request.Headers.UserAgent.ParseAdd(Firefox);
        request.Content = JsonContent.Create(new { fullName = $"Basic {Guid.NewGuid():N}" });
        (await admin.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.Created);

        var act = await OneActAsync(basic, trace);
        act.Context.Ip.ShouldBeNull();
        act.Context.Browser.ShouldBeNull();
        act.Context.Language.ShouldBeNull();
    }

    [Fact]
    public async Task With_the_log_off_nothing_is_kept()
    {
        using var admin = await AuthHelper.BearerClientAsync(off, adminEmail);
        var trace = NewTrace();
        using var request = Traced(HttpMethod.Post, "/api/v1/cavers", trace);
        request.Content = JsonContent.Create(new { fullName = $"Off {Guid.NewGuid():N}" });
        (await admin.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.Created);

        (await CountAsync(off, trace)).ShouldBe(0);
    }

    [Fact]
    public async Task A_read_given_a_protected_place_exactly_is_kept_and_one_of_an_open_cave_is_not()
    {
        using var admin = await AuthHelper.BearerClientAsync(full, adminEmail);
        var guarded = await CreateCaveAsync(admin, locationProtected: true);
        var open = await CreateCaveAsync(admin, locationProtected: false);

        var guardedRead = NewTrace();
        (await admin.SendAsync(Traced(HttpMethod.Get, $"/api/v1/caves/{guarded}", guardedRead))).StatusCode.ShouldBe(HttpStatusCode.OK);
        var openRead = NewTrace();
        (await admin.SendAsync(Traced(HttpMethod.Get, $"/api/v1/caves/{open}", openRead))).StatusCode.ShouldBe(HttpStatusCode.OK);

        var act = await OneActAsync(full, guardedRead);
        act.Event.Kind.ShouldBe(ActivityKind.SensitiveRead);
        act.Event.TargetId.ShouldBe(guarded);
        (await CountAsync(full, openRead)).ShouldBe(0);
    }

    [Fact]
    public async Task A_visitor_opening_a_page_again_soon_is_one_visit()
    {
        var visitor = Guid.NewGuid().ToString("N");
        using var anonymous = full.CreateClient();
        for (var i = 0; i < 3; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/config");
            request.Headers.Add("X-SilexGis-Visitor", visitor);
            (await anonymous.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await full.Services.GetRequiredService<ActivityQueue>().FlushAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30));
        await using var scope = full.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var session = await db.ActivitySessions.AsNoTracking().SingleAsync(s => s.VisitorKey == visitor);
        session.UserId.ShouldBeNull();
        var kinds = await db.ActivityEvents.AsNoTracking().Where(e => e.SessionId == session.Id).Select(e => e.Kind).ToListAsync();
        kinds.ShouldBe([ActivityKind.Visit]);
    }

    [Fact]
    public async Task A_search_being_typed_is_kept_once_with_the_words_it_came_to()
    {
        using var viewer = await AuthHelper.BearerClientAsync(full, viewerEmail);
        foreach (var typed in new[] { "avr", "avram", "avram i", "avra", "horea" })
        {
            (await viewer.GetAsync($"/api/v1/cavers?search={Uri.EscapeDataString(typed)}")).EnsureSuccessStatusCode();
        }

        // The next page of the same results, and a filter's own words, which travel in its body.
        (await viewer.GetAsync("/api/v1/cavers?search=horea&page=2")).EnsureSuccessStatusCode();
        using var filtered = await viewer.PostAsync("/api/v1/filters/query", new StringContent(
            """{"document":{"version":1,"scope":[{"world":"feature","where":{"node":"condition","field":"name","op":"contains","values":[{"type":"text","value":"urs"}]}}]}}""",
            Encoding.UTF8, "application/json"));
        filtered.StatusCode.ShouldBe(HttpStatusCode.OK, await filtered.Content.ReadAsStringAsync());

        var words = await SearchesAsync(full, viewer);
        words.ShouldContain("avram i");
        words.ShouldContain("urs");
        words.ShouldContain("horea");
        words.ShouldNotContain("avr");
        words.ShouldNotContain("avra");
        words.Count.ShouldBe(3);
    }

    [Fact]
    public async Task Search_words_are_not_kept_when_their_switch_is_off()
    {
        using var viewer = await AuthHelper.BearerClientAsync(basic, viewerEmail);
        (await viewer.GetAsync("/api/v1/cavers?search=closani")).EnsureSuccessStatusCode();

        (await SearchesAsync(basic, viewer)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("  peștera  ", "peștera")]
    [InlineData("a\u0000b", "a b")]
    [InlineData("\u0001 ", null)]
    [InlineData("", null)]
    public void Searched_words_are_one_clean_line(string typed, string? kept) =>
        SilexGis.Api.ActivityLog.ActivitySearches.WordsOf(typed).ShouldBe(kept);

    [Fact]
    public void Searched_words_are_cut_between_characters_never_inside_one()
    {
        var kept = SilexGis.Api.ActivityLog.ActivitySearches.WordsOf(new string('a', 199) + "🦇🦇");
        kept.ShouldBe(new string('a', 199));
    }

    [Fact]
    public async Task One_address_is_told_apart_into_so_many_visitors_and_no_more()
    {
        using var host = new SilexGisApiFactory(
            connectionString, new Dictionary<string, string?> { ["ActivityLog:Profile"] = "Full" });
        using var anonymous = host.CreateClient();
        var run = Guid.NewGuid().ToString("N")[..12];
        const int limit = SilexGis.Api.ActivityLog.ActivityVisitors.VisitorsPerAddress;
        for (var i = 0; i < limit + 10; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/config");
            request.Headers.Add("X-SilexGis-Visitor", $"{run}{i:0000}");
            request.Headers.UserAgent.ParseAdd($"Script/{i}.0");
            (await anonymous.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await host.Services.GetRequiredService<ActivityQueue>().FlushAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30));
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        (await db.ActivitySessions.CountAsync(s => s.VisitorKey!.StartsWith(run))).ShouldBe(limit);
        // The rest are one visitor of that address, who opened the page once.
        var crowd = await db.ActivitySessions.AsNoTracking().Where(s => s.VisitorKey!.StartsWith("crowd-")).ToListAsync();
        var shared = crowd.ShouldHaveSingleItem();
        (await db.ActivityEvents.CountAsync(e => e.SessionId == shared.Id)).ShouldBe(1);
    }

    [Theory]
    [InlineData(500, ActivityKind.Failed)]
    [InlineData(401, null)]
    [InlineData(404, ActivityKind.Failed)]
    [InlineData(200, ActivityKind.Action)]
    public void A_changing_routes_answer_decides_what_it_is_kept_as(int status, ActivityKind? kind)
    {
        SilexGis.Api.ActivityLog.ActivityCaptureMiddleware
            .Decide(SilexGis.Api.ActivityLog.ActivityRouteClass.Changing, status, ActivitySwitchSet.Basic)
            .ShouldBe(kind);
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        full.Dispose();
        basic.Dispose();
        off.Dispose();
    }

    private async Task<Guid> CreateCaveAsync(HttpClient client, bool locationProtected)
    {
        long caveTypeId;
        await using (var scope = full.Services.CreateAsyncScope())
        {
            caveTypeId = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().CaveTypes
                .Where(t => t.Code == "cave").Select(t => t.Id).SingleAsync();
        }

        using var response = await client.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Capture cave {Guid.NewGuid():N}",
            caveTypeId,
            visibility = "authenticated",
            locationProtected,
            explorationStatus = "unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static string NewTrace() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    private static HttpRequestMessage Traced(HttpMethod method, string url, string trace)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Add("traceparent", $"00-{trace}-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))}-01");
        return request;
    }

    private static Guid SignInOf(HttpClient client)
    {
        var payload = client.DefaultRequestHeaders.Authorization!.Parameter!.Split('.')[1];
        var json = JsonDocument.Parse(Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(payload))).RootElement;
        return Guid.Parse(json.GetProperty("oi_au_id").GetString()!);
    }

    private sealed record Act(ActivityEvent Event, string Operation, ActivitySession Session, ActivityContext Context);

    private static async Task<Act> OneActAsync(SilexGisApiFactory host, string trace)
    {
        await host.Services.GetRequiredService<ActivityQueue>().FlushAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30));
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var id = Guid.ParseExact(trace, "N");
        var e = await db.ActivityEvents.AsNoTracking().SingleAsync(x => x.TraceId == id);
        var session = await db.ActivitySessions.AsNoTracking().SingleAsync(s => s.Id == e.SessionId);
        return new Act(
            e,
            await db.ActivityOperations.Where(o => o.Id == e.OperationId).Select(o => o.Name).SingleAsync(),
            session,
            await db.ActivityContexts.AsNoTracking().SingleAsync(c => c.Id == session.ContextId));
    }

    private static async Task<List<string>> SearchesAsync(SilexGisApiFactory host, HttpClient client)
    {
        host.Services.GetRequiredService<SilexGis.Api.ActivityLog.ActivitySearches>().SettleAll();
        await host.Services.GetRequiredService<ActivityQueue>().FlushAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30));
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var signIn = SignInOf(client);
        var kept = await db.ActivityEvents.AsNoTracking()
            .Where(e => e.Kind == ActivityKind.Search
                && db.ActivitySessions.Any(s => s.Id == e.SessionId && s.SignInSession == signIn))
            .Select(e => e.Data!).ToListAsync();
        return [.. kept.Select(d => JsonDocument.Parse(d).RootElement.GetProperty("words").GetString()!)];
    }

    private static async Task<int> CountAsync(SilexGisApiFactory host, string trace)
    {
        await host.Services.GetRequiredService<ActivityQueue>().FlushAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30));
        await using var scope = host.Services.CreateAsyncScope();
        var id = Guid.ParseExact(trace, "N");
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>()
            .ActivityEvents.CountAsync(x => x.TraceId == id);
    }
}
