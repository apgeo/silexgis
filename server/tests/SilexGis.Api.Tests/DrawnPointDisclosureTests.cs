// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml.Packaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// A point somebody drew on a trip or a camp, asked of every door it leaves by: exact for a reader
/// who may place what the record is about, on the protection grid for everybody else, and never put
/// back over the exact one by somebody who was only shown the coarse one.
/// </summary>
/// <remarks>
/// The readers who are refused are a Viewer, and an editor who may read and change everything and
/// was never told where a protected cave is. Every place here is invented.
/// </remarks>
public sealed class DrawnPointDisclosureTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const double Lon = 22.71357;
    private const double Lat = 46.51357;
    private const double MeetLon = 22.73579;
    private const double MeetLat = 46.52468;
    private const string Day = "2036-05-10";
    private const string World = "20,44,28,49";

    // What an exact position is recognised by in any answer whatever its shape, long enough to be
    // nothing else and short enough to be found in a document that prints five decimals.
    private static readonly string[] ExactDigits = ["22.71357", "46.51357", "22.73579", "46.52468"];

    private readonly SilexGisApiFactory factory;
    private readonly string marker = Guid.NewGuid().ToString("N")[..8];

    private HttpClient owner = null!;
    private HttpClient editor = null!;
    private HttpClient stranger = null!;
    private Guid ownerId;
    private Guid strangerId;
    private double grid;
    private TripFixtures fixtures = null!;

    public DrawnPointDisclosureTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString, configureServices: JobWorkers.RemoveFrom);

    public async ValueTask InitializeAsync()
    {
        ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"dp-own-{marker}@t.local");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"dp-ed-{marker}@t.local");
        strangerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"dp-str-{marker}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"dp-own-{marker}@t.local");
        editor = await AuthHelper.BearerClientAsync(factory, $"dp-ed-{marker}@t.local");
        stranger = await AuthHelper.BearerClientAsync(factory, $"dp-str-{marker}@t.local");
        fixtures = new TripFixtures(factory, owner, ownerId);
        grid = factory.Services.GetRequiredService<LocationProtectionGrid>().Meters;
    }

    [Fact]
    public async Task A_trip_that_names_a_protected_cave_shows_its_points_coarse_through_every_door()
    {
        var cave = await GuardedCaveAsync();
        var trip = await TripAsync();
        await fixtures.NameAsync(trip, cave, "trip-visited");

        // The fixture, from the side that may place the cave: every door does carry the position.
        foreach (var door in Doors(trip))
        {
            (await owner.GetStringAsync(door)).ShouldContain(ExactDigits[0], customMessage: door);
        }

        foreach (var client in new[] { stranger, editor })
        {
            foreach (var door in Doors(trip))
            {
                var answer = await client.GetStringAsync(door);
                answer.ShouldContain(trip.ToString(), customMessage: door);
                ShouldNotGiveAway(About(trip, door, answer), door);
            }

            var read = await TripFixtures.JsonAsync(client, $"/api/v1/trip-logs/{trip}");
            read.GetProperty("geomApproximate").GetBoolean().ShouldBeTrue();
            read.GetProperty("meetingGeomApproximate").GetBoolean().ShouldBeTrue();
            ShouldStandAt(read.GetProperty("geom"), OnTheGrid(Lon, Lat));
            ShouldStandAt(read.GetProperty("meetingGeom"), OnTheGrid(MeetLon, MeetLat));
        }

        var drawn = Drawn(await MapAsync(stranger, World), trip);
        drawn.Count.ShouldBe(2);
        drawn.ShouldAllBe(f => f.GetProperty("properties").GetProperty("approximate").GetBoolean());

        // Told where the cave is, the same reader is told where the points are.
        await fixtures.EntryAsync(
            strangerId, AccessEffect.Allow, AccessAction.Read | AccessAction.ViewExactLocation, AccessScopeKind.Subtree, cave);
        var told = await TripFixtures.JsonAsync(stranger, $"/api/v1/trip-logs/{trip}");
        told.GetProperty("geomApproximate").GetBoolean().ShouldBeFalse();
        ShouldStandAt(told.GetProperty("geom"), (Lon, Lat));
        ShouldStandAt(told.GetProperty("meetingGeom"), (MeetLon, MeetLat));
        Drawn(await MapAsync(stranger, World), trip)
            .Count(f => f.GetProperty("properties").TryGetProperty("approximate", out _)).ShouldBe(0);
    }

    /// <summary>
    /// The question the rule must not answer. Two trips that name nothing, one with its point on a
    /// protected entrance and one nowhere near any: were they shown differently, a reader could
    /// draw points until the answers told them where the entrance is.
    /// </summary>
    [Fact]
    public async Task A_trip_that_names_nothing_never_says_whether_a_protected_cave_is_near_it()
    {
        await GuardedCaveAsync();
        var near = await TripAsync();
        var far = await fixtures.TripAsync($"Far {marker}", Day, at: (27.12345, 44.54321));

        foreach (var trip in new[] { near, far })
        {
            var read = await TripFixtures.JsonAsync(stranger, $"/api/v1/trip-logs/{trip}");
            read.GetProperty("geomApproximate").GetBoolean().ShouldBeTrue();
        }

        // Nor does the reader's own trip: they see their own points as they drew them, and the
        // other account they could ask with sees both the same way.
        ShouldStandAt(
            (await TripFixtures.JsonAsync(owner, $"/api/v1/trip-logs/{near}")).GetProperty("geom"), (Lon, Lat));
    }

    [Fact]
    public async Task A_trip_that_names_only_places_the_reader_may_place_shows_its_points_as_drawn()
    {
        await GuardedCaveAsync();
        var open = await fixtures.FeatureAsync($"Open {marker}", FeatureKind.Cave);
        var trip = await TripAsync();
        await fixtures.NameAsync(trip, open, "trip-visited");

        var read = await TripFixtures.JsonAsync(stranger, $"/api/v1/trip-logs/{trip}");
        read.GetProperty("geomApproximate").GetBoolean().ShouldBeFalse();
        ShouldStandAt(read.GetProperty("geom"), (Lon, Lat));

        // A cave nobody protects and this reader may not open is named to nobody of their standing,
        // so its trip's points are not shown them either.
        var shut = await fixtures.FeatureAsync($"Shut {marker}", FeatureKind.Cave, visibility: Visibility.Private);
        await fixtures.NameAsync(trip, shut, "trip-visited");
        (await TripFixtures.JsonAsync(stranger, $"/api/v1/trip-logs/{trip}"))
            .GetProperty("geomApproximate").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task A_line_and_an_area_are_shown_as_drawn_to_every_reader()
    {
        var cave = await GuardedCaveAsync();
        var trip = await TripAsync();
        await fixtures.NameAsync(trip, cave, "trip-visited");
        await EditAsync(owner, trip, body =>
        {
            body["geom"] = JsonNode.Parse($$"""{"type":"LineString","coordinates":[[{{Num(Lon)}},{{Num(Lat)}}],[22.8,46.6]]}""");
            body["meetingGeom"] = JsonNode.Parse(
                $$"""{"type":"Polygon","coordinates":[[[{{Num(MeetLon)}},{{Num(MeetLat)}}],[22.8,46.5],[22.8,46.6],[{{Num(MeetLon)}},{{Num(MeetLat)}}]]]}""");
        });

        var read = await TripFixtures.JsonAsync(stranger, $"/api/v1/trip-logs/{trip}");
        read.GetProperty("geomApproximate").GetBoolean().ShouldBeFalse();
        read.GetProperty("geom").GetProperty("coordinates")[0][0].GetDouble().ShouldBe(Lon, 1e-9);
        read.GetProperty("meetingGeom").GetProperty("coordinates")[0][0][0].GetDouble().ShouldBe(MeetLon, 1e-9);
    }

    /// <summary>
    /// A window is answered by where a point is shown. Asked over the exact position it holds
    /// nothing, and asked over the grid point it holds the trip: anything else would let a reader
    /// find the exact position by halving a window.
    /// </summary>
    [Fact]
    public async Task A_window_finds_a_coarse_point_where_it_is_shown_and_not_where_it_is()
    {
        var cave = await GuardedCaveAsync();
        var trip = await TripAsync();
        await fixtures.NameAsync(trip, cave, "trip-visited");
        var shown = OnTheGrid(Lon, Lat);

        // The fixture: the two are apart by more than the windows below are wide.
        Math.Max(Math.Abs(shown.Lon - Lon), Math.Abs(shown.Lat - Lat)).ShouldBeGreaterThan(0.004);

        Drawn(await MapAsync(owner, Around((Lon, Lat))), trip).ShouldNotBeEmpty();
        Drawn(await MapAsync(stranger, Around((Lon, Lat))), trip).ShouldBeEmpty();
        Drawn(await MapAsync(stranger, Around(shown)), trip).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task An_editor_shown_the_coarse_point_cannot_save_it_over_the_exact_one()
    {
        var cave = await GuardedCaveAsync();
        var trip = await TripAsync();
        await fixtures.NameAsync(trip, cave, "trip-visited");

        // Exactly what a form does: everything it was handed goes back with one thing changed.
        await EditAsync(editor, trip, body => body["results"] = "Read the pitch heads again");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>()
                .TripLogs.AsNoTracking().SingleAsync(t => t.Id == trip);
            stored.Results.ShouldBe("Read the pitch heads again");
            ((Point)stored.Geom!).X.ShouldBe(Lon, 1e-9);
            ((Point)stored.MeetingGeom!).Y.ShouldBe(MeetLat, 1e-9);
        }

        // As the writer, still coarse; as the owner, still exact.
        ShouldNotGiveAway(await editor.GetStringAsync($"/api/v1/trip-logs/{trip}"), "the editor's own reading");
        ShouldStandAt(
            (await TripFixtures.JsonAsync(owner, $"/api/v1/trip-logs/{trip}")).GetProperty("geom"), (Lon, Lat));

        // Moving one is still moving it, and the other stays where it was.
        await EditAsync(editor, trip, body =>
            body["geom"] = JsonNode.Parse("""{"type":"Point","coordinates":[22.91234,46.61234]}"""));
        var after = await TripFixtures.JsonAsync(owner, $"/api/v1/trip-logs/{trip}");
        ShouldStandAt(after.GetProperty("geom"), (22.91234, 46.61234));
        ShouldStandAt(after.GetProperty("meetingGeom"), (MeetLon, MeetLat));
    }

    [Fact]
    public async Task A_trips_timeline_and_its_document_give_no_more_than_its_page()
    {
        var cave = await GuardedCaveAsync();
        var trip = await TripAsync();
        await fixtures.NameAsync(trip, cave, "trip-visited");
        await EditAsync(owner, trip, body =>
            body["geom"] = JsonNode.Parse("""{"type":"LineString","coordinates":[[22.6,46.4],[22.65,46.45]]}"""));

        var timeline = $"/api/v1/history?entityType=tripLog&entityId={trip}";
        (await owner.GetStringAsync(timeline)).ShouldContain(ExactDigits[0]);
        foreach (var client in new[] { stranger, editor })
        {
            // The point is gone from the trip and still in the change that replaced it.
            ShouldNotGiveAway(await client.GetStringAsync(timeline), timeline);
        }

        var exact = await DocumentAsync(owner, $"/api/v1/trip-logs/{trip}/report");
        exact.ShouldContain("46.52468");
        exact.ShouldNotContain("coarse grid");
        var coarse = await DocumentAsync(stranger, $"/api/v1/trip-logs/{trip}/report");
        ShouldNotGiveAway(coarse, "the document");
        coarse.ShouldContain(OnTheGrid(MeetLon, MeetLat).Lat.ToString("F5", CultureInfo.InvariantCulture));
        coarse.ShouldContain("moved to a coarse grid");
    }

    [Fact]
    public async Task A_camp_marked_by_a_point_follows_the_places_its_trips_name()
    {
        var cave = await GuardedCaveAsync();
        var trip = await TripAsync();
        await fixtures.NameAsync(trip, cave, "trip-visited");
        var camp = await CampAsync();
        (await owner.PostAsJsonAsync($"/api/v1/expeditions/{camp}/trips", new { tripLogId = trip }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        string[] doors =
        [
            $"/api/v1/expeditions/{camp}",
            "/api/v1/expeditions/?pageSize=100",
            $"/api/v1/expeditions/{camp}/map",
            $"/api/v1/map/expeditions?bbox={World}&from=2036-05-01&to=2036-05-31",
        ];
        foreach (var door in doors)
        {
            (await owner.GetStringAsync(door)).ShouldContain(ExactDigits[0], customMessage: door);
            foreach (var client in new[] { stranger, editor })
            {
                var answer = await client.GetStringAsync(door);
                answer.ShouldContain(camp.ToString(), customMessage: door);
                ShouldNotGiveAway(About(camp, door, answer), door);
            }
        }

        ShouldNotGiveAway(
            await DocumentAsync(stranger, $"/api/v1/expeditions/{camp}/report"), "the camp's document");
        ShouldNotGiveAway(
            await stranger.GetStringAsync($"/api/v1/history?entityType=expedition&entityId={camp}"), "the camp's timeline");

        // Deleting the trip that named the cave hands nothing over.
        (await owner.DeleteAsync($"/api/v1/trip-logs/{trip}")).IsSuccessStatusCode.ShouldBeTrue();
        ShouldNotGiveAway(await stranger.GetStringAsync($"/api/v1/expeditions/{camp}"), "the camp without its trip");

        // And an editor's correction leaves the point where it was.
        var body = JsonNode.Parse(await editor.GetStringAsync($"/api/v1/expeditions/{camp}"))!.AsObject();
        body["description"] = "Corrected";
        var saved = await editor.PutWithIfMatchAsync($"/api/v1/expeditions/{camp}", body);
        saved.StatusCode.ShouldBe(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        var read = await TripFixtures.JsonAsync(owner, $"/api/v1/expeditions/{camp}");
        read.GetProperty("description").GetString().ShouldBe("Corrected");
        ShouldStandAt(read.GetProperty("geom"), (Lon, Lat));
    }

    // ---- helpers ---------------------------------------------------------------------------

    /// <summary>Every read that carries a trip's own positions.</summary>
    private static string[] Doors(Guid trip) =>
    [
        $"/api/v1/trip-logs/{trip}",
        "/api/v1/trip-logs/?pageSize=100",
        $"/api/v1/map/trip-logs?bbox={World}",
        $"/api/v1/map/calendar-trips?bbox={World}&from={Day}&to={Day}&zoom=14",
    ];

    private Task<Guid> GuardedCaveAsync() => fixtures.FeatureAsync(
        $"Guarded {Guid.NewGuid():N}"[..24], FeatureKind.Cave, locationProtected: true, entranceAt: (Lon, Lat));

    private async Task<Guid> TripAsync()
    {
        var id = await fixtures.TripAsync(
            $"Drawn {Guid.NewGuid():N}"[..20], Day, at: (Lon, Lat), meetingAt: (MeetLon, MeetLat));

        // Planned, because a calendar leaves drafts out and its map is one of the doors.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await db.TripLogs.Where(t => t.Id == id)
            .ExecuteUpdateAsync(t => t.SetProperty(x => x.State, ActivityState.Planned));
        return id;
    }

    private async Task<Guid> CampAsync()
    {
        var response = await owner.PostAsJsonAsync("/api/v1/expeditions/", new
        {
            name = $"Camp {Guid.NewGuid():N}"[..20],
            startDate = "2036-05-08",
            endDate = "2036-05-12",
            geom = new { type = "Point", coordinates = new[] { Lon, Lat } },
            visibility = "authenticated",
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>Sends a trip back the way a form does: whole, as it was read, with one change.</summary>
    private static async Task EditAsync(HttpClient client, Guid trip, Action<JsonObject> change)
    {
        var body = JsonNode.Parse(await client.GetStringAsync($"/api/v1/trip-logs/{trip}"))!.AsObject();
        // Which caves the trip is about goes unsaid, as every surface that is not the picker leaves it.
        body["caveIds"] = null;
        change(body);
        var response = await client.PutWithIfMatchAsync($"/api/v1/trip-logs/{trip}", body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static Task<JsonElement> MapAsync(HttpClient client, string bbox) =>
        TripFixtures.JsonAsync(client, $"/api/v1/map/trip-logs?bbox={bbox}");

    private static List<JsonElement> Drawn(JsonElement collection, Guid trip) =>
        [.. collection.GetProperty("features").EnumerateArray()
            .Where(f => f.GetProperty("properties").GetProperty("id").GetGuid() == trip)];

    private (double Lon, double Lat) OnTheGrid(double lon, double lat)
    {
        var snapped = LocationProtection.Snap(new Point(lon, lat) { SRID = 4326 }, grid);
        return (snapped.X, snapped.Y);
    }

    private static string Around((double Lon, double Lat) at) =>
        string.Join(',', new[] { at.Lon - 0.002, at.Lat - 0.002, at.Lon + 0.002, at.Lat + 0.002 }.Select(Num));

    private static string Num(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static void ShouldStandAt(JsonElement geometry, (double Lon, double Lat) at)
    {
        geometry.GetProperty("type").GetString().ShouldBe("Point");
        geometry.GetProperty("coordinates")[0].GetDouble().ShouldBe(at.Lon, 1e-6);
        geometry.GetProperty("coordinates")[1].GetDouble().ShouldBe(at.Lat, 1e-6);
    }

    /// <summary>
    /// What an answer says of one record. Lists and maps also carry the records of this class's
    /// other tests, which stand at the same place and are rightly exact for some readers.
    /// </summary>
    private static string About(Guid id, string door, string answer)
    {
        if (door.Contains(id.ToString(), StringComparison.Ordinal))
        {
            return answer;
        }

        var root = JsonDocument.Parse(answer).RootElement;
        var parts = root.TryGetProperty("items", out var items)
            ? items.EnumerateArray().Where(i => i.GetProperty("id").GetGuid() == id)
            : root.GetProperty("features").EnumerateArray()
                .Where(f => f.GetProperty("properties").GetProperty("id").GetGuid() == id);
        var said = string.Concat(parts.Select(p => p.GetRawText()));
        said.ShouldNotBeEmpty();
        return said;
    }

    private static void ShouldNotGiveAway(string answer, string door)
    {
        foreach (var digits in ExactDigits)
        {
            answer.ShouldNotContain(digits, customMessage: door);
        }
    }

    private static async Task<string> DocumentAsync(HttpClient client, string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.AcceptLanguage.ParseAdd("en");
        using var response = await client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var bytes = new MemoryStream(await response.Content.ReadAsByteArrayAsync());
        using var document = WordprocessingDocument.Open(bytes, false);
        return document.MainDocumentPart!.Document!.InnerText;
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        owner?.Dispose();
        editor?.Dispose();
        stranger?.Dispose();
        factory.Dispose();
    }
}
