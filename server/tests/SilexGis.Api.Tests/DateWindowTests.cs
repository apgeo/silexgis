// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// What the routes over dated records make of days: a window that ends before it begins, which day
/// the caller says it is, and the order a list falls in around today.
/// </summary>
public sealed class DateWindowTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Box = "20,44,28,49";

    private readonly SilexGisApiFactory factory;
    private readonly string marker = Guid.NewGuid().ToString("N")[..8];

    private HttpClient reader = null!;
    private Guid ownerId;

    public DateWindowTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString, configureServices: JobWorkers.RemoveFrom);

    public async ValueTask InitializeAsync()
    {
        ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"dw-own-{marker}@t.local");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"dw-read-{marker}@t.local");
        reader = await AuthHelper.BearerClientAsync(factory, $"dw-read-{marker}@t.local");
    }

    /// <summary>
    /// Every route that takes a window of days refuses one that ends before it begins, all with
    /// one code — and the single day, which is the shortest window there is, is answered by all.
    /// </summary>
    [Theory]
    [InlineData("/api/v1/trip-logs/?")]
    [InlineData("/api/v1/trip-logs/facets?")]
    [InlineData("/api/v1/trip-logs/facets/values?facet=area&q=a&")]
    [InlineData("/api/v1/trip-logs/grouping?groupBy=year&")]
    [InlineData("/api/v1/trip-logs/stats?")]
    [InlineData("/api/v1/trip-logs/export?")]
    [InlineData("/api/v1/trip-logs/mine?")]
    [InlineData("/api/v1/expeditions/?")]
    [InlineData("/api/v1/events/?")]
    [InlineData("/api/v1/calendar?")]
    [InlineData($"/api/v1/map/trip-logs?bbox={Box}&")]
    [InlineData($"/api/v1/map/expeditions?bbox={Box}&")]
    [InlineData($"/api/v1/map/calendar-trips?bbox={Box}&")]
    public async Task A_window_that_ends_before_it_begins_is_refused(string route)
    {
        (await TripFixtures.RefusalAsync(reader, $"{route}from=2036-03-02&to=2036-03-01")).ShouldBe("date_window.inverted");
        (await reader.GetAsync($"{route}from=2036-03-01&to=2036-03-01")).StatusCode.ShouldBe(HttpStatusCode.OK, route);
    }

    /// <summary>
    /// "Not before today" is cut at the caller's own day where they name it, and a day no caller
    /// can be in is refused rather than obeyed.
    /// </summary>
    [Fact]
    public async Task Today_is_the_callers_own_day_within_a_day_of_the_servers()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await EventAsync("Yesterday", today.AddDays(-1));
        await EventAsync("Today", today);
        await EventAsync("Tomorrow", today.AddDays(1));
        var window = $"/api/v1/calendar?from={Day(today.AddDays(-7))}&to={Day(today.AddDays(7))}&includePast=false";

        (await TitlesAsync(window, "entries")).ShouldBe(["Today", "Tomorrow"]);
        (await TitlesAsync($"{window}&today={Day(today)}", "entries")).ShouldBe(["Today", "Tomorrow"]);
        (await TitlesAsync($"{window}&today={Day(today.AddDays(-1))}", "entries"))
            .ShouldBe(["Yesterday", "Today", "Tomorrow"]);
        (await TitlesAsync($"{window}&today={Day(today.AddDays(1))}", "entries")).ShouldBe(["Tomorrow"]);

        // Two days and a bit, so that a midnight passing between the lines above and here cannot
        // bring the day back into range.
        foreach (var days in new[] { -3, 3 })
        {
            var stated = $"today={Day(today.AddDays(days))}";
            (await TripFixtures.RefusalAsync(reader, $"{window}&{stated}")).ShouldBe("caller_day.out_of_range");
            (await TripFixtures.RefusalAsync(reader, $"/api/v1/events/?{stated}")).ShouldBe("caller_day.out_of_range");
        }
    }

    /// <summary>
    /// The events list opens with what is next: coming ones soonest first, then the ones that are
    /// over, most recent first. One still running is coming, however long ago it began.
    /// </summary>
    [Fact]
    public async Task Events_list_what_is_coming_first_and_then_what_is_over()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await EventAsync("Long over", today.AddDays(-400));
        await EventAsync("In a year", today.AddDays(365));
        await EventAsync("Just over", today.AddDays(-9), today.AddDays(-5));
        await EventAsync("Running", today.AddDays(-20), today.AddDays(5));
        await EventAsync("Next week", today.AddDays(7));
        await EventAsync("Same week too", today.AddDays(7));
        await EventAsync("Over the same day", today.AddDays(-9));

        string[] expected =
        [
            "Running", "Next week", "Same week too", "In a year",
            "Over the same day", "Just over", "Long over",
        ];
        var route = $"/api/v1/events/?from={Day(today.AddDays(-500))}&to={Day(today.AddDays(500))}";
        (await TitlesAsync($"{route}&pageSize=100", "items")).ShouldBe(expected);

        // Page by page it is the same list: nothing twice, nothing missing, across the turn from
        // coming to over and between the two that share a day.
        var paged = new List<string>();
        var total = (await TripFixtures.JsonAsync(reader, $"{route}&pageSize=2")).GetProperty("totalItems").GetInt32();
        for (var page = 1; (page - 1) * 2 < total; page++)
        {
            paged.AddRange(await TitlesAsync($"{route}&pageSize=2&page={page}", "items"));
        }

        paged.ShouldBe(expected);

        // The caller's day decides which side of the turn an event stands on.
        await EventAsync("On the edge", today.AddDays(-1));
        (await TitlesAsync($"{route}&pageSize=100&today={Day(today.AddDays(-1))}", "items"))
            .IndexOf("On the edge").ShouldBe(1);
        (await TitlesAsync($"{route}&pageSize=100&today={Day(today)}", "items"))
            .IndexOf("On the edge").ShouldBe(4);
    }

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The titles of this test's own events, in the order the answer has them.</summary>
    private async Task<List<string>> TitlesAsync(string url, string rows) =>
        [.. (await TripFixtures.JsonAsync(reader, url)).GetProperty(rows).EnumerateArray()
            .Select(x => x.GetProperty("title").GetString()!)
            .Where(title => title.EndsWith(marker, StringComparison.Ordinal))
            .Select(title => title[..^(marker.Length + 1)])];

    private async Task EventAsync(string title, DateOnly start, DateOnly? end = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.Events.Add(new Event
        {
            Title = $"{title} {marker}",
            StartDate = start,
            EndDate = end,
            State = ActivityState.Planned,
            Visibility = Visibility.Authenticated,
            OwnerUserId = ownerId,
        });
        await db.SaveChangesAsync();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        reader?.Dispose();
        factory.Dispose();
    }
}
