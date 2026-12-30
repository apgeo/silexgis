// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The map under the calendar, seen from far out: trips standing close together come back as one
/// point with a number on it. A number is an answer like any other, so what is asserted is that it
/// counts exactly the trips the same reader would be shown one by one, and that a trip or a place
/// they are not shown leaves no trace in any of it.
/// </summary>
/// <remarks>The withheld side is a Viewer: the seeded editors read past visibility by design.</remarks>
public sealed class CalendarMapTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    // Two corners of the world of this class's own, some 200 km apart: far more than one cell at
    // the zoom asked for below, where a cell is about 0.7 of a degree.
    private const double West = 22.30;
    private const double East = 25.60;
    private const double Lat = 46.50;
    private const string Box = "20,44,28,49";
    private const int FarOut = 7;
    private const int CloseIn = 14;

    private readonly SilexGisApiFactory factory;
    private readonly string marker = Guid.NewGuid().ToString("N")[..8];

    private HttpClient owner = null!;
    private HttpClient stranger = null!;
    private Guid ownerId;
    private TripFixtures fixtures = null!;

    public CalendarMapTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString, configureServices: JobWorkers.RemoveFrom);

    public async ValueTask InitializeAsync()
    {
        ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"cm-own-{marker}@t.local");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"cm-str-{marker}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"cm-own-{marker}@t.local");
        stranger = await AuthHelper.BearerClientAsync(factory, $"cm-str-{marker}@t.local");
        fixtures = new TripFixtures(factory, owner, ownerId);
    }

    [Fact]
    public async Task Trips_standing_together_are_one_numbered_point_from_far_out_and_themselves_close_in()
    {
        const string Day = "2035-01-10";
        // A trip that names no place shows its point exactly only where the installation protects
        // nothing, and the tests of this class share a database. So something is protected here
        // from the start, whichever test came first, and every trip names a cave open to all.
        await fixtures.FeatureAsync(
            $"Guarded elsewhere {marker}", FeatureKind.Cave, locationProtected: true, entranceAt: (West, Lat + 1.5));
        var open = await fixtures.FeatureAsync($"Open {marker}", FeatureKind.Cave);
        var together = new[]
        {
            await TripAsync(Day, at: (West, Lat)),
            await TripAsync(Day, at: (West + 0.02, Lat + 0.02)),
            // Both of its own positions, and still one trip.
            await TripAsync(Day, at: (West + 0.04, Lat), meetingAt: (West + 0.05, Lat)),
        };
        var alone = await TripAsync(Day, at: (East, Lat), meetingAt: (East + 0.01, Lat));

        foreach (var trip in together.Append(alone))
        {
            await fixtures.NameAsync(trip, open, "trip-visited");
        }

        var far = await MapAsync(stranger, Day, FarOut);
        var cluster = Clusters(far).ShouldHaveSingleItem();
        cluster.GetProperty("properties").GetProperty("count").GetInt32().ShouldBe(together.Length);

        // The one that stands alone is drawn as itself, both its positions and all.
        Ids(far).ShouldBe([alone, alone]);

        // A group says where it is and how many it holds, and names none of them.
        cluster.GetProperty("properties").EnumerateObject().Select(p => p.Name)
            .ShouldBe(["cluster", "count", "cell"], ignoreOrder: true);
        var at = cluster.GetProperty("geometry").GetProperty("coordinates");
        at[0].GetDouble().ShouldBe(West + 0.02, 1e-6);
        at[1].GetDouble().ShouldBe(Lat + (0.02 / 3), 1e-6);
        var cell = cluster.GetProperty("properties").GetProperty("cell").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        cell[0].ShouldBeLessThan(West);
        cell[2].ShouldBeGreaterThan(West + 0.04);

        var near = await MapAsync(stranger, Day, CloseIn);
        Clusters(near).ShouldBeEmpty();
        Ids(near).Distinct().ShouldBe([.. together, alone], ignoreOrder: true);
    }

    /// <summary>
    /// The one that matters. A trip this reader may not open and a trip placed only by a cave they
    /// may not place stand among the ones they are shown: the number leaves both out, the point
    /// does not lean towards either, and the answer is the very answer they would get if neither
    /// existed but for the figure of trips with no position, which already said so.
    /// </summary>
    [Fact]
    public async Task Nothing_withheld_is_counted_or_moves_the_point()
    {
        const string Day = "2035-02-10";
        // There first: a trip that names no place shows its point exactly only where the
        // installation protects nothing, which is not what is asked about here.
        var guarded = await fixtures.FeatureAsync(
            $"Guarded {marker}", FeatureKind.Cave, locationProtected: true, entranceAt: (West + 0.12, Lat + 0.12));
        await TripAsync(Day, at: (West, Lat));
        await TripAsync(Day, at: (West + 0.02, Lat));
        var before = await MapAsync(stranger, Day, FarOut);
        Clusters(before).ShouldHaveSingleItem().GetProperty("properties").GetProperty("count").GetInt32().ShouldBe(2);

        await TripAsync(Day, at: (West + 0.1, Lat + 0.1), visibility: "private");
        var unreadable = await fixtures.FeatureAsync(
            $"Shut {marker}", FeatureKind.Cave, visibility: Visibility.Private, entranceAt: (West + 0.13, Lat + 0.13));
        await fixtures.NameAsync(await TripAsync(Day), guarded, "trip-visited");
        await fixtures.NameAsync(await TripAsync(Day), unreadable, "trip-visited");
        // Alone in a cell of its own, where one dot would be as good as the coordinate.
        var guardedFar = await fixtures.FeatureAsync(
            $"Guarded far {marker}", FeatureKind.Cave, locationProtected: true, entranceAt: (East, Lat));
        await fixtures.NameAsync(await TripAsync(Day), guardedFar, "trip-visited");

        // The fixture, from the side that may read and place all of it.
        var whole = await MapAsync(owner, Day, FarOut);
        Clusters(whole).Single().GetProperty("properties").GetProperty("count").GetInt32().ShouldBe(5);
        Ids(whole).Count.ShouldBe(1);

        var after = await MapAsync(stranger, Day, FarOut);
        after.GetProperty("features").GetRawText().ShouldBe(before.GetProperty("features").GetRawText());
        after.GetProperty("unlocatedCount").GetInt32().ShouldBe(3);

        // Close in they are no nearer to being told.
        Ids(await MapAsync(stranger, Day, CloseIn)).Distinct().Count().ShouldBe(2);
    }

    /// <summary>
    /// The groups hold the calendar's trips and nobody else's: whatever the calendar leaves out of
    /// its rows is left out of the numbers under them.
    /// </summary>
    [Fact]
    public async Task The_numbers_follow_the_calendars_own_narrowings()
    {
        const string Day = "2035-03-10";
        Guid club;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var group = new CavingGroup { Name = $"Map club {marker}", Slug = $"map-club-{marker}" };
            db.CavingGroups.Add(group);
            await db.SaveChangesAsync();
            club = group.Id;
            await RosterHelper.AddMemberAsync(db, club, ownerId);
        }

        var ownCaver = await RosterHelper.CaverIdForAsync(factory, ownerId);
        await TripAsync(Day, at: (West, Lat));
        await TripAsync(Day, at: (West + 0.01, Lat), group: club);
        await TripAsync(Day, at: (West + 0.02, Lat), group: club, participants: [new { caverId = ownCaver }]);
        await TripAsync(Day, at: (West + 0.03, Lat), state: ActivityState.Cancelled, participants: [new { caverId = ownCaver }]);
        await TripAsync(Day, at: (West + 0.04, Lat), state: ActivityState.Draft);

        foreach (var narrowing in new[]
            {
                string.Empty, "includeCancelled=false", $"cavingGroupId={club}", "mine=true",
                "mine=true&includeCancelled=false", "includePast=false",
            })
        {
            var rows = await TripFixtures.JsonAsync(
                owner, $"/api/v1/calendar?from={Day}&to={Day}&source=tripLog&{narrowing}");
            var expected = rows.GetProperty("entries").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToList();

            CountOf(await MapAsync(owner, Day, FarOut, narrowing)).ShouldBe(expected.Count, narrowing);
            Ids(await MapAsync(owner, Day, CloseIn, narrowing)).Distinct()
                .ShouldBe(expected, ignoreOrder: true, narrowing);
        }

        // Written out for one of them, so the comparison is not two empty answers agreeing.
        CountOf(await MapAsync(owner, Day, FarOut)).ShouldBe(4);
        CountOf(await MapAsync(owner, Day, FarOut, "mine=true&includeCancelled=false")).ShouldBe(1);
    }

    [Fact]
    public async Task A_window_it_cannot_read_is_refused_and_so_is_a_caller_without_an_account()
    {
        const string Route = $"/api/v1/map/calendar-trips?bbox={Box}";
        (await TripFixtures.RefusalAsync(stranger, Route)).ShouldBe("map.calendar_window_required");
        (await TripFixtures.RefusalAsync(stranger, $"{Route}&from=2035-02-01&to=2035-01-01")).ShouldBe("date_window.inverted");
        (await TripFixtures.RefusalAsync(stranger, $"{Route}&from=2035-01-01&to=2035-01-01&today=2001-01-01"))
            .ShouldBe("caller_day.out_of_range");
        (await TripFixtures.RefusalAsync(stranger, "/api/v1/map/calendar-trips?bbox=x&from=2035-01-01&to=2035-01-01"))
            .ShouldBe("map.invalid_bbox");

        using var anonymous = factory.CreateClient();
        (await anonymous.GetAsync($"{Route}&from=2035-01-01&to=2035-01-01")).StatusCode
            .ShouldBe(HttpStatusCode.Unauthorized);
    }

    private async Task<Guid> TripAsync(
        string day,
        (double Lon, double Lat)? at = null,
        (double Lon, double Lat)? meetingAt = null,
        string visibility = "authenticated",
        Guid? group = null,
        ActivityState state = ActivityState.Planned,
        object[]? participants = null)
    {
        var id = await fixtures.TripAsync(
            $"Calendar map {Guid.NewGuid():N}"[..28], day, visibility: visibility, at: at, meetingAt: meetingAt,
            organizingCavingGroupId: group, participants: participants);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await db.TripLogs.Where(t => t.Id == id).ExecuteUpdateAsync(t => t.SetProperty(x => x.State, state));
        return id;
    }

    private static Task<JsonElement> MapAsync(HttpClient client, string day, int zoom, string narrowing = "") =>
        TripFixtures.JsonAsync(
            client, $"/api/v1/map/calendar-trips?bbox={Box}&from={day}&to={day}&zoom={zoom}&{narrowing}");

    private static List<JsonElement> Clusters(JsonElement answer) =>
        [.. answer.GetProperty("features").EnumerateArray()
            .Where(f => f.GetProperty("properties").TryGetProperty("cluster", out _))];

    private static List<Guid> Ids(JsonElement answer) =>
        [.. answer.GetProperty("features").EnumerateArray()
            .Where(f => f.GetProperty("properties").TryGetProperty("id", out _))
            .Select(f => f.GetProperty("properties").GetProperty("id").GetGuid())];

    private static int CountOf(JsonElement answer) =>
        Clusters(answer).Sum(c => c.GetProperty("properties").GetProperty("count").GetInt32())
        + Ids(answer).Distinct().Count();

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        owner?.Dispose();
        stranger?.Dispose();
        factory.Dispose();
    }
}
