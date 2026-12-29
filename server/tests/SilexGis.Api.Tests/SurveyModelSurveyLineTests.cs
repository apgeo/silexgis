// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Features.Caves;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;

namespace SilexGis.Api.Tests;

/// <summary>
/// A cave's survey in the frame of one of its scans: every station at the point of the cloud it
/// stands at, whatever way the scan is turned; which line plot is answered for; what is refused while
/// there is no frame to answer in; and that a survey another cave has, and a scan whose position is
/// closed to the caller, are not to be told from ones that do not exist.
/// </summary>
/// <remarks>
/// The surveys are three invented stations written into the tables, standing where a placement of
/// this test's own puts three points of the cloud, so the expected answer is those three points.
/// </remarks>
public sealed class SurveyModelSurveyLineTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    /// <summary>Where the scan really stands.</summary>
    private static readonly ScanPlacement Truth = new(25.4472, 45.5312, 952, 40, ScanPlacementSource.Manual, PitchDeg: 3, RollDeg: -2);

    /// <summary>What the bench's tiling step says it subtracted.</summary>
    private const double Shift = 0.5;

    /// <summary>Points of the cloud, in the cloud's own metres, with the station standing at each.</summary>
    private static readonly (string Name, double X, double Y, double Z)[] Places =
        [("st.1", 2, 3, 1), ("st.2", 42, 5, -4), ("st.3", 60, 55, -12)];

    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private ScanBench bench = null!;
    private HttpClient reader = null!;
    private Guid readerId;

    public async ValueTask InitializeAsync()
    {
        bench = await ScanBench.StartAsync(postgres, "ssl");
        readerId = await AuthHelper.CreateUserAsync(bench.Factory, GlobalRoles.Viewer, $"ssl-read-{suffix}@t.local");
        reader = await AuthHelper.BearerClientAsync(bench.Factory, $"ssl-read-{suffix}@t.local");
    }

    public async ValueTask DisposeAsync() => await bench.DisposeAsync();

    [Fact]
    public async Task The_current_survey_is_answered_where_its_stations_stand_in_the_tiles()
    {
        var (caveId, scanId) = await TiledScanAsync();
        await PlaceAsync(scanId);
        var lineId = await LinePlotAsync(caveId, extra: true);

        var line = await LineAsync(bench.Owner, scanId);

        line.GetProperty("scanModelId").GetGuid().ShouldBe(scanId);
        line.GetProperty("lineModelId").GetGuid().ShouldBe(lineId);
        line.GetProperty("lineName").GetString().ShouldBe("the survey");
        line.GetProperty("fittedOnThisSurvey").GetBoolean().ShouldBeFalse();
        line.GetProperty("truncated").GetBoolean().ShouldBeFalse();
        var stations = line.GetProperty("stations").EnumerateArray().ToList();
        stations.Select(s => s.GetProperty("name").GetString()).ShouldBe(
            ["st.1", "st.2", "st.3"], "a station no leg reaches and the far end of a wall shot are not places in the passage");
        for (var i = 0; i < Places.Length; i++)
        {
            stations[i].GetProperty("x").GetDouble().ShouldBe(Places[i].X - Shift, tolerance: 0.002);
            stations[i].GetProperty("y").GetDouble().ShouldBe(Places[i].Y - Shift, tolerance: 0.002);
            stations[i].GetProperty("z").GetDouble().ShouldBe(Places[i].Z - Shift, tolerance: 0.002);
        }

        stations.Select(s => s.GetProperty("entrance").GetBoolean()).ShouldBe([true, false, false]);
        var legs = line.GetProperty("legs").EnumerateArray().ToList();
        legs.Select(l => (l.GetProperty("from").GetInt32(), l.GetProperty("to").GetInt32())).ShouldBe([(0, 1), (1, 2)]);
        legs.Select(l => l.GetProperty("surface").GetBoolean()).ShouldBe([false, true]);
        legs.Select(l => l.GetProperty("duplicate").GetBoolean()).ShouldBe([true, false]);
    }

    [Fact]
    public async Task A_line_plot_that_is_not_the_current_one_is_answered_when_it_is_named()
    {
        var (caveId, scanId) = await TiledScanAsync();
        await PlaceAsync(scanId);
        var older = await LinePlotAsync(caveId, current: false, name: "the older survey");

        // Nothing current, and none named: there is nothing to draw, which is said and not guessed.
        await RefusedAsync(await AskAsync(bench.Owner, scanId), HttpStatusCode.Conflict, "survey_model.no_line_plot");

        var line = await LineAsync(bench.Owner, scanId, older);
        line.GetProperty("lineModelId").GetGuid().ShouldBe(older);
        line.GetProperty("stations").GetArrayLength().ShouldBe(3);

        // One still being read is not a survey yet.
        var unread = await LinePlotAsync(caveId, current: false, status: SurveyModelStatus.Pending);
        await RefusedAsync(await AskAsync(bench.Owner, scanId, unread), HttpStatusCode.NotFound, "survey_model.not_found");
        // Nor is the scan its own survey.
        await RefusedAsync(await AskAsync(bench.Owner, scanId, scanId), HttpStatusCode.NotFound, "survey_model.not_found");
    }

    [Fact]
    public async Task Without_a_frame_there_is_no_answer_and_the_code_says_why()
    {
        var (caveId, scanId) = await TiledScanAsync();
        await LinePlotAsync(caveId);
        var facts = await bench.ReadAsync(db => db.SurveyModels.Where(m => m.Id == scanId).Select(m => m.PointCloud).SingleAsync());

        // A scan whose run has not come to its tiles has no zero point to count from.
        await SetFactsAsync(null);
        await RefusedAsync(await AskAsync(bench.Owner, scanId), HttpStatusCode.Conflict, "survey_model.not_tiled");
        await SetFactsAsync(facts);
        await RefusedAsync(await AskAsync(bench.Owner, scanId), HttpStatusCode.Conflict, "survey_model.not_placed");
        await PlaceAsync(scanId);
        (await LineAsync(bench.Owner, scanId)).GetProperty("stations").GetArrayLength().ShouldBe(3);

        Task SetFactsAsync(string? to) =>
            bench.ReadAsync(db => db.SurveyModels.Where(m => m.Id == scanId).ExecuteUpdateAsync(s => s.SetProperty(m => m.PointCloud, to)));
    }

    [Fact]
    public async Task Relative_heights_are_refused_unless_the_scan_was_placed_on_that_very_survey()
    {
        var (caveId, scanId) = await TiledScanAsync();
        await PlaceAsync(scanId);
        var lineId = await LinePlotAsync(caveId, relative: true);
        await RefusedAsync(await AskAsync(bench.Owner, scanId), HttpStatusCode.Conflict, "survey_model.line_heights_relative");

        await PlaceOnStationsAsync(scanId);

        var line = await LineAsync(bench.Owner, scanId);
        line.GetProperty("lineModelId").GetGuid().ShouldBe(lineId);
        line.GetProperty("fittedOnThisSurvey").GetBoolean().ShouldBeTrue();
        line.GetProperty("fittedPairs").GetInt32().ShouldBe(2);

        // Another survey with heights of its own zero has nothing to do with that fit.
        var other = await LinePlotAsync(caveId, relative: true, current: false);
        await RefusedAsync(await AskAsync(bench.Owner, scanId, other), HttpStatusCode.Conflict, "survey_model.line_heights_relative");
    }

    /// <summary>
    /// The scan's height is then of that survey's own zero, and nothing says how far that is from the sea:
    /// drawn at its altitudes, any other survey would lie wrong by an unknown height and look right.
    /// </summary>
    [Fact]
    public async Task A_scan_placed_on_relative_heights_has_no_height_for_any_other_survey()
    {
        var (caveId, scanId) = await TiledScanAsync();
        var relative = await LinePlotAsync(caveId, relative: true);
        await PlaceOnStationsAsync(scanId);
        var absolute = await LinePlotAsync(caveId, current: false, name: "the survey with altitudes");
        await RefusedAsync(await AskAsync(bench.Owner, scanId, absolute), HttpStatusCode.Conflict, "survey_model.line_heights_relative");

        // Kept with the placement: the survey it was placed on may be gone since.
        (await bench.Owner.DeleteAsync($"/api/v1/survey-models/{relative}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await RefusedAsync(await AskAsync(bench.Owner, scanId, absolute), HttpStatusCode.Conflict, "survey_model.line_heights_relative");

        // Placed by hand, it stands at an altitude again.
        await PlaceAsync(scanId);
        (await LineAsync(bench.Owner, scanId, absolute)).GetProperty("stations").GetArrayLength().ShouldBe(3);
    }

    /// <summary>One placed before that was kept: the survey it names is asked, and when it is gone nothing is known.</summary>
    [Fact]
    public async Task What_an_earlier_placement_did_not_keep_is_asked_of_its_survey()
    {
        var (caveId, scanId) = await TiledScanAsync();
        var placedOn = await LinePlotAsync(caveId, relative: true);
        await PlaceOnStationsAsync(scanId);
        var absolute = await LinePlotAsync(caveId, current: false);
        await bench.ReadAsync(async db =>
        {
            var scan = await db.SurveyModels.AsTracking().SingleAsync(m => m.Id == scanId);
            var record = ScanControlRecord.FromJson(scan.PlacementControlPoints).ShouldNotBeNull();
            record.LinePlotHeightsRelative.ShouldBe(true);
            record.LinePlotAsFitted.ShouldNotBeNull();
            scan.PlacementControlPoints = (record with { LinePlotHeightsRelative = null, LinePlotAsFitted = null }).ToJson();
            return await db.SaveChangesAsync();
        });

        await RefusedAsync(await AskAsync(bench.Owner, scanId, absolute), HttpStatusCode.Conflict, "survey_model.line_heights_relative");
        // Whether it is still the survey the scan was placed on is not known either.
        await RefusedAsync(await AskAsync(bench.Owner, scanId), HttpStatusCode.Conflict, "survey_model.line_heights_relative");

        await SetAsync(placedOn, relative: false);
        (await LineAsync(bench.Owner, scanId, absolute)).GetProperty("fittedOnThisSurvey").GetBoolean().ShouldBeFalse();
        (await LineAsync(bench.Owner, scanId)).GetProperty("fittedOnThisSurvey").GetBoolean().ShouldBeTrue("its stations stay set apart");

        (await bench.Owner.DeleteAsync($"/api/v1/survey-models/{placedOn}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await RefusedAsync(await AskAsync(bench.Owner, scanId, absolute), HttpStatusCode.Conflict, "survey_model.line_heights_relative");
    }

    /// <summary>The same row, and not the survey the scan was placed on any more: the scan did not follow it.</summary>
    [Fact]
    public async Task A_survey_changed_since_the_scan_was_placed_on_it_is_not_the_one_it_was_placed_on()
    {
        var (caveId, scanId) = await TiledScanAsync();
        var lineId = await LinePlotAsync(caveId, relative: true);
        await PlaceOnStationsAsync(scanId);
        (await LineAsync(bench.Owner, scanId)).GetProperty("fittedOnThisSurvey").GetBoolean().ShouldBeTrue();

        // Read again by a newer reader, it is still the same file standing in the same place.
        await bench.ReadAsync(db => db.SurveyModels.Where(m => m.Id == lineId).ExecuteUpdateAsync(s => s.SetProperty(m => m.ReaderVersion, 99)));
        (await LineAsync(bench.Owner, scanId)).GetProperty("fittedOnThisSurvey").GetBoolean().ShouldBeTrue();

        // Given its height afterwards, the survey rose and the scan stayed.
        await SetAsync(lineId, relative: false, heightM: 640);
        await RefusedAsync(await AskAsync(bench.Owner, scanId), HttpStatusCode.Conflict, "survey_model.line_heights_relative");
        await SetAsync(lineId, relative: true);
        (await LineAsync(bench.Owner, scanId)).GetProperty("fittedOnThisSurvey").GetBoolean().ShouldBeTrue();

        // Another file under the same row counts from another zero.
        await ReplaceFileAsync(lineId);
        await RefusedAsync(await AskAsync(bench.Owner, scanId), HttpStatusCode.Conflict, "survey_model.line_heights_relative");
    }

    [Fact]
    public async Task A_station_without_a_height_is_left_out_and_not_put_at_none()
    {
        var (caveId, scanId) = await TiledScanAsync();
        await PlaceAsync(scanId);
        var lineId = await LinePlotAsync(caveId);
        // Written by itself: a change of the height alone is none to the tracker, which compares on the map.
        (await bench.ReadAsync(db => db.Database.ExecuteSqlAsync(
            $"update survey_stations set position = ST_SetSRID(ST_MakePoint(ST_X(position), ST_Y(position), 'NaN'), 4326) where survey_model_id = {lineId} and name = 'st.2'"))).ShouldBe(1);

        var line = await LineAsync(bench.Owner, scanId);

        line.GetProperty("stations").EnumerateArray().Select(s => s.GetProperty("name").GetString()).ShouldBe(["st.1", "st.3"]);
        line.GetProperty("legs").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task A_survey_larger_than_one_answer_says_that_it_is_a_part()
    {
        var (caveId, scanId) = await TiledScanAsync();
        await PlaceAsync(scanId);
        var lineId = await LinePlotAsync(caveId);
        var wanted = SurveyModelSurveyLineEndpoints.MaxStations + 1;
        await bench.ReadAsync(async db =>
        {
            // A row of stations a metre apart, each joined to the one before it.
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO survey_stations (survey_model_id, name, position, flags, raw_flags)
                SELECT {lineId}, 'row.' || i, ST_SetSRID(ST_MakePoint({Truth.Longitude} + i * 0.00001, {Truth.Latitude}, 950), 4326), 2, 0
                FROM generate_series(1, {wanted}) AS i
                """);
            return await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO survey_shots (survey_model_id, from_station_name, to_station_name, geom, length_m, flags, raw_flags)
                SELECT {lineId}, 'row.' || i, 'row.' || (i + 1),
                       ST_SetSRID(ST_MakeLine(
                           ST_MakePoint({Truth.Longitude} + i * 0.00001, {Truth.Latitude}, 950),
                           ST_MakePoint({Truth.Longitude} + (i + 1) * 0.00001, {Truth.Latitude}, 950)), 4326), 1, 0, 0
                FROM generate_series(1, {wanted} - 1) AS i
                """);
        });

        var line = await LineAsync(bench.Owner, scanId);

        line.GetProperty("truncated").GetBoolean().ShouldBeTrue();
        line.GetProperty("stations").GetArrayLength().ShouldBe(SurveyModelSurveyLineEndpoints.MaxStations);
        line.GetProperty("legs").EnumerateArray()
            .Max(l => Math.Max(l.GetProperty("from").GetInt32(), l.GetProperty("to").GetInt32()))
            .ShouldBeLessThan(SurveyModelSurveyLineEndpoints.MaxStations, "no leg may point at a station that was left out");
    }

    [Fact]
    public async Task A_survey_is_nobodys_to_find_without_the_caves_exact_location()
    {
        var (caveId, scanId) = await TiledScanAsync(locationProtected: true);
        await PlaceAsync(scanId);
        var lineId = await LinePlotAsync(caveId);
        (await bench.Factory.CreateClient().GetAsync($"/api/v1/survey-models/{scanId}/survey-line")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var unknown = await RefusedAsync(await AskAsync(reader, Guid.NewGuid()), HttpStatusCode.NotFound, "survey_model.not_found");

        // The cave is not theirs to see at all; then it is, with its position closed, writing it included.
        foreach (var actions in new[] { null, "read", "read, write" })
        {
            await GrantAsync(caveId, actions);
            (await RefusedAsync(await AskAsync(reader, scanId), HttpStatusCode.NotFound, "survey_model.not_found")).ShouldBe(unknown);
            (await RefusedAsync(await AskAsync(reader, scanId, lineId), HttpStatusCode.NotFound, "survey_model.not_found")).ShouldBe(unknown);
        }

        await GrantAsync(caveId, "read, viewExactLocation");
        (await LineAsync(reader, scanId)).GetProperty("stations").GetArrayLength().ShouldBe(3);
    }

    [Fact]
    public async Task A_survey_of_another_cave_is_answered_as_one_that_does_not_exist()
    {
        var (_, scanId) = await TiledScanAsync();
        await PlaceAsync(scanId);
        // The caller may see that cave too: the scan's own cave is still the only one asked about.
        var elsewhere = await LinePlotAsync(await bench.CreatePrivateCaveAsync());

        var other = await RefusedAsync(await AskAsync(bench.Owner, scanId, elsewhere), HttpStatusCode.NotFound, "survey_model.not_found");
        var none = await RefusedAsync(await AskAsync(bench.Owner, scanId, Guid.NewGuid()), HttpStatusCode.NotFound, "survey_model.not_found");
        other.ShouldBe(none);
    }

    // ---- helpers ----

    private static Task<HttpResponseMessage> AskAsync(HttpClient client, Guid scanId, Guid? line = null) =>
        client.GetAsync($"/api/v1/survey-models/{scanId}/survey-line{(line is null ? "" : $"?line={line}")}");

    private static async Task<JsonElement> LineAsync(HttpClient client, Guid scanId, Guid? line = null)
    {
        var response = await AskAsync(client, scanId, line);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>Checks a refusal, and answers what it says apart from the request it names.</summary>
    private static async Task<string> RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, body);
        var problem = JsonDocument.Parse(body).RootElement;
        problem.GetProperty("code").GetString().ShouldBe(code, body);
        return string.Join('\n', problem.EnumerateObject()
            .Where(p => p.Name is not ("traceId" or "instance" or "requestId"))
            .Select(p => p.Name + "=" + p.Value));
    }

    private async Task<(Guid CaveId, Guid ScanId)> TiledScanAsync(bool locationProtected = false)
    {
        var caveId = await bench.CreatePrivateCaveAsync(locationProtected);
        return (caveId, (await bench.TiledScanAsync(caveId)).ScanId);
    }

    private Task PlaceAsync(Guid scanId) => bench.PlaceAsync(scanId, Truth);

    /// <summary>Places the scan on two stations of the cave's current survey.</summary>
    private async Task PlaceOnStationsAsync(Guid scanId)
    {
        var placed = await bench.Owner.PutAsJsonAsync($"/api/v1/survey-models/{scanId}/scan-placement/control-points", new
        {
            pairs = Places.Take(2).Select(p => new { scanX = p.X - Shift, scanY = p.Y - Shift, scanZ = p.Z - Shift, station = p.Name }),
        });
        placed.StatusCode.ShouldBe(HttpStatusCode.OK, await placed.Content.ReadAsStringAsync());
    }

    private Task SetAsync(Guid lineId, bool relative, double? heightM = null) =>
        bench.ReadAsync(db => db.SurveyModels.Where(m => m.Id == lineId).ExecuteUpdateAsync(s => s
            .SetProperty(m => m.AltitudesRelative, relative).SetProperty(m => m.AnchorHeightM, heightM)));

    /// <summary>Puts another file under a line plot's row, as sending it anew does.</summary>
    private Task ReplaceFileAsync(Guid lineId) => bench.ReplaceFileAsync(lineId);

    private Task GrantAsync(Guid caveId, string? actions) => bench.GrantAsync(caveId, readerId, actions);

    /// <summary>A line plot of the cave with a station at each place and a leg to each next one.</summary>
    /// <param name="extra">With a shot at the wall and a fixed point no leg reaches beside them.</param>
    private Task<Guid> LinePlotAsync(
        Guid caveId, bool current = true, bool relative = false, bool extra = false,
        string name = "the survey", SurveyModelStatus status = SurveyModelStatus.Ready)
    {
        var stations = Places
            .Select((p, i) => (p.Name, p.X, p.Y, p.Z, SurveyStationFlags.Underground | (i == 0 ? SurveyStationFlags.Entrance : 0)))
            .ToList();
        List<(string From, string To, SurveyShotFlags Flags)> legs =
            [("st.1", "st.2", SurveyShotFlags.Duplicate), ("st.2", "st.3", SurveyShotFlags.Surface)];
        if (extra)
        {
            stations.Add(("fixed.point", 5, 5, 5, SurveyStationFlags.Fixed));
            stations.Add(("st.1.wall", 2, 6, 1, SurveyStationFlags.Wall));
            legs.Add(("st.1", "st.1.wall", SurveyShotFlags.Splay));
        }

        return bench.LinePlotAsync(caveId, Truth, stations, legs, name, current, relative, status);
    }
}
