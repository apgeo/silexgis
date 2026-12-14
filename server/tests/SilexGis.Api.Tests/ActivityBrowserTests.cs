// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Activity;
using SilexGis.Infrastructure.Activity;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// What the browser tells the activity log: the pages it opened, kept under the person's sitting
/// with the record each shows, and the errors it saw, stored once each and counted; and when
/// pages are not kept, the browser is told so and nothing is stored.
/// </summary>
public sealed class ActivityBrowserTests : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory standard;
    private readonly SilexGisApiFactory basic;

    public ActivityBrowserTests(PostgresFixture postgres)
    {
        standard = new SilexGisApiFactory(postgres.ConnectionString,
            new Dictionary<string, string?> { ["ActivityLog:Profile"] = "Standard" });
        basic = new SilexGisApiFactory(postgres.ConnectionString,
            new Dictionary<string, string?> { ["ActivityLog:Profile"] = "Basic" });
    }

    [Fact]
    public async Task A_page_opened_is_kept_with_its_record_and_the_tab_it_was_opened_in()
    {
        var (client, account) = await SignedInAsync(standard);
        var cave = Guid.NewGuid();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/activity/pages")
        {
            Content = JsonContent.Create(new { page = "/caves/:id", targetType = "caves", targetId = cave }),
        };
        request.Headers.Add("X-SilexGis-Tab", "7");
        using var answer = await client.SendAsync(request);
        answer.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("keep").GetBoolean().ShouldBeTrue();

        var act = (await ActsOfAsync(standard, account)).Single(e => e.Kind == ActivityKind.PageOpened);
        act.TargetId.ShouldBe(cave);
        act.TargetType.ShouldBe("caves");
        act.Tab.ShouldBe((short)7);
        JsonDocument.Parse(act.Data!).RootElement.GetProperty("page").GetString().ShouldBe("/caves/:id");
    }

    [Fact]
    public async Task When_pages_are_not_kept_the_browser_is_told_and_nothing_is_stored()
    {
        var (client, account) = await SignedInAsync(basic);
        using var answer = await client.PostAsJsonAsync("/api/v1/activity/pages", new { page = "/map" });
        (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("keep").GetBoolean().ShouldBeFalse();
        (await ActsOfAsync(basic, account)).ShouldNotContain(e => e.Kind == ActivityKind.PageOpened);

        (await client.PostAsJsonAsync("/api/v1/activity/pages", new { page = "not an address" }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_error_seen_twice_is_stored_once_and_counted_and_each_sighting_is_an_act()
    {
        var (client, account) = await SignedInAsync(standard);
        var fingerprint = Guid.NewGuid().ToString("N");
        var error = new
        {
            fingerprint,
            kind = "uncaught",
            name = "TypeError",
            message = "x is undefined",
            frame = "at Cave (Cave.tsx:10:5)",
            stack = "TypeError: x is undefined\n at Cave (Cave.tsx:10:5)",
            pageUrl = "http://localhost/caves/0193d6b2-0000-7000-8000-000000000001",
        };
        for (var i = 0; i < 2; i++)
        {
            (await client.PostAsJsonAsync("/api/v1/diagnostics/client-errors", new { errors = new[] { error } }))
                .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var acts = (await ActsOfAsync(standard, account)).Where(e => e.Kind == ActivityKind.BrowserError).ToList();
        acts.Count.ShouldBe(2);
        acts.Select(a => a.ErrorId).Distinct().ShouldHaveSingleItem().ShouldNotBeNull();

        await using var scope = standard.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ActivityErrors
            .AsNoTracking().SingleAsync(e => e.Fingerprint == fingerprint);
        stored.Count.ShouldBe(2);
        stored.Id.ShouldBe(acts[0].ErrorId!.Value);
        stored.Name.ShouldBe("TypeError");
    }

    public void Dispose()
    {
        standard.Dispose();
        basic.Dispose();
    }

    private static async Task<(HttpClient Client, Guid Account)> SignedInAsync(SilexGisApiFactory host)
    {
        var email = $"browser-{Guid.NewGuid():N}@t.local";
        var account = await AuthHelper.CreateUserAsync(host, GlobalRoles.Viewer, email);
        return (await AuthHelper.BearerClientAsync(host, email), account);
    }

    private static async Task<List<SilexGis.Domain.Entities.ActivityEvent>> ActsOfAsync(SilexGisApiFactory host, Guid account)
    {
        await host.Services.GetRequiredService<ActivityQueue>().FlushAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30));
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var sessions = db.ActivitySessions.Where(s => s.UserId == account).Select(s => s.Id);
        return await db.ActivityEvents.AsNoTracking().Where(e => sessions.Contains(e.SessionId)).ToListAsync();
    }
}
