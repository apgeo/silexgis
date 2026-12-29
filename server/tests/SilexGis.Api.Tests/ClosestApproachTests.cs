// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Common;
using SilexGis.Api.Features.Caves;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// How close two caves come to each other, and who is allowed to be told.
///
/// <para>
/// The fixture caves are two straight pieces of passage running north, one directly north of the
/// other, at altitudes a hundred and fifty metres apart. Their closest approach is therefore
/// between two known ends, and its horizontal and vertical parts are separately known before any
/// query runs — which is what makes the measurement able to fail rather than merely able to
/// return.
/// </para>
/// </summary>
public sealed class ClosestApproachTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const double Longitude = 24.0;

    /// <summary>Where the southern cave's passage starts, and where it ends.</summary>
    private const double SouthStartLatitude = 46.0;
    private const double SouthEndLatitude = 46.001;

    /// <summary>Where the northern cave's passage starts — the gap is the closest approach.</summary>
    private const double NorthStartLatitude = 46.003;
    private const double NorthEndLatitude = 46.004;

    /// <summary>
    /// The two-thousandth of a degree of latitude between the two nearest ends, in metres.
    /// A degree of latitude is about 111 132 m at this latitude and the working system's grid
    /// stretches that by well under a part in a thousand, so 222 m is the figure to a metre.
    /// </summary>
    private const double ExpectedHorizontalM = 222.3;

    private const double SouthAltitude = 100d;
    private const double NorthAltitude = -50d;
    private const double ExpectedVerticalM = 150d;

    /// <summary>Pythagoras over the two above: sqrt(222.3² + 150²).</summary>
    private const double ExpectedDistanceM = 268.2;

    /// <summary>
    /// A window over every latitude any test here builds at. The table tests do not rely on the
    /// window being theirs alone — they read the answer through <see cref="Own"/>, which keeps
    /// only pairs both of whose caves the test itself made — so another test is free to put
    /// caves anywhere in it. The row limit is at its ceiling so a crowd of other pairs, which
    /// the table sorts nearest first, cannot push the test's own off the end.
    /// </summary>
    private const string Window = "west=23.9&south=45.9&east=24.1&north=46.2&limit=200";

    private readonly SilexGisApiFactory factory;
    private readonly string filesRoot;
    private readonly int workingSrid = new SpatialOptions().WorkingSrid;

    private HttpClient owner = null!;
    private HttpClient viewer = null!;
    private HttpClient anonymous = null!;
    private Guid ownerId;
    private Guid viewerId;
    private long caveTypeId;

    public ClosestApproachTests(PostgresFixture postgres)
    {
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-files-{Guid.NewGuid():N}");
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>
            {
                ["Files:Root"] = filesRoot,
                ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
            },
            // No drain in this host: one would claim the jobs these tests queue and run them on its
            // own schedule, a second writer beside the tests that run each job by hand.
            JobWorkers.RemoveFrom);
    }

    public async ValueTask InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"ca-own-{suffix}@t.local");

        // A Viewer, deliberately: the seeded editors group reads past visibility everywhere by
        // design, so a negative assertion made with an editor would pass for the wrong reason.
        viewerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"ca-read-{suffix}@t.local");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            caveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();
        }

        owner = await AuthHelper.BearerClientAsync(factory, $"ca-own-{suffix}@t.local");
        viewer = await AuthHelper.BearerClientAsync(factory, $"ca-read-{suffix}@t.local");
        anonymous = factory.CreateClient();
    }

    /// <summary>
    /// A measurement that runs past its budget is stopped by the database and answered as "too
    /// costly", not left to the command timeout to end as a bare server error. Driven with a
    /// statement that sleeps, because two surveys large enough to run past twenty seconds are not
    /// something a test should build; the same wrapper carries both routes' statements. Beside it,
    /// a statement inside the budget answers its value.
    /// </summary>
    [Fact]
    public async Task A_measurement_that_outruns_its_budget_is_reported_as_too_costly_and_one_inside_it_answers()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();

        var stopped = await ClosestApproachSql.WithinBudgetAsync(
            db,
            100,
            (connection, transaction) => connection.ExecuteScalarAsync<int>(
                new CommandDefinition("SELECT 1 FROM pg_sleep(2)", transaction: transaction)),
            CancellationToken.None);
        stopped.TooCostly.ShouldBeTrue();

        var answered = await ClosestApproachSql.WithinBudgetAsync(
            db,
            ClosestApproachSql.StatementBudgetMs,
            (connection, transaction) => connection.ExecuteScalarAsync<int>(
                new CommandDefinition("SELECT 7", transaction: transaction)),
            CancellationToken.None);
        answered.ShouldBe((false, 7));

        // The budget was local to its transaction: the connection the next request borrows has
        // no timeout left on it.
        var setting = await db.Database.GetDbConnection().ExecuteScalarAsync<string>("SHOW statement_timeout");
        setting.ShouldBe("0");
    }

    /// <summary>
    /// The test this whole feature stands or falls on. Three-dimensional distance is cartesian: it
    /// adds the three ordinates as it finds them, so over stored longitude, latitude and metres of
    /// altitude it returns a number that is mostly the height difference and is not a distance at
    /// all. The same pair is measured twice — once through the working system, once with the
    /// transform deliberately made a no-op — and the second must fail every assertion the first
    /// passes, or nothing here would notice degrees being used as metres.
    /// </summary>
    /// <summary>
    /// Two neighbouring surveys of thirty thousand legs each — nine hundred million leg pairs,
    /// which compared whole run past the budget (about forty seconds on the machine this was
    /// written on) — are measured inside it, to the same distance the whole comparison gives.
    /// </summary>
    [Fact]
    public async Task Two_surveys_of_thirty_thousand_legs_each_are_measured_inside_the_budget()
    {
        var (south, north) = await CreatePairAsync();
        await ReplaceLineWorkAsync(south, eastM: 0, altitudeM: 500);
        await ReplaceLineWorkAsync(north, eastM: 650, altitudeM: 460);

        var response = await owner.GetAsync($"/api/v1/caves/{south}/closest-approach/{north}");
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        var answer = JsonDocument.Parse(payload).RootElement;

        // The distance the whole comparison of the two generated surveys gives.
        answer.GetProperty("distanceM").GetDouble().ShouldBe(57.6078, 0.01);
        answer.GetProperty("from").ValueKind.ShouldBe(JsonValueKind.Object);
        answer.GetProperty("to").ValueKind.ShouldBe(JsonValueKind.Object);
    }

    /// <summary>
    /// Replaces a cave's default line work with a generated survey of thirty thousand legs: a snake
    /// of rows 600 m long, 4 m legs, rows 3 m apart, its height rising and falling 10 m, laid out
    /// in the working system <paramref name="eastM"/> metres east of a fixed origin — outside the
    /// window the table tests ask about, as the class shares one database.
    /// </summary>
    private async Task ReplaceLineWorkAsync(Guid caveId, double eastM, double altitudeM)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var connection = db.Database.GetDbConnection();
        var updated = await connection.ExecuteAsync(
            """
            WITH origin AS (
                SELECT ST_X(o) AS x, ST_Y(o) AS y
                FROM ST_Transform(ST_SetSRID(ST_MakePoint(24.5, 45.5), 4326), @srid) AS o
            ),
            walk AS (
                SELECT ST_Transform(ST_SetSRID(ST_Collect(ST_MakeLine(
                    ST_MakePoint(
                        origin.x + @east + CASE WHEN (i / 150) % 2 = 0 THEN (i % 150) * 4 ELSE (149 - i % 150) * 4 END,
                        origin.y + (i / 150) * 3,
                        @altitude + 10 * sin(i / 50.0)),
                    ST_MakePoint(
                        origin.x + @east + CASE WHEN ((i + 1) / 150) % 2 = 0 THEN ((i + 1) % 150) * 4 ELSE (149 - (i + 1) % 150) * 4 END,
                        origin.y + ((i + 1) / 150) * 3,
                        @altitude + 10 * sin((i + 1) / 50.0))) ORDER BY i), @srid), 4326) AS g
                FROM origin, generate_series(0, 29999) AS i
                GROUP BY origin.x, origin.y
            )
            UPDATE features f SET geom = walk.g
            FROM walk, centerlines c
            WHERE c.id = f.id AND c.cave_feature_id = @cave AND c.is_default
            """,
            new { srid = workingSrid, east = eastM, altitude = altitudeM, cave = caveId });
        updated.ShouldBe(1);
    }

    [Fact]
    public async Task The_distance_is_measured_in_metres_and_a_variant_measured_in_degrees_fails_it()
    {
        var (south, north) = await CreatePairAsync();

        var metric = await MeasureAsync(Admin(), south, north);
        metric.ShouldNotBeNull();
        metric.HasAltitudes.ShouldBeTrue();
        metric.HorizontalDistanceM.ShouldNotBeNull().ShouldBe(ExpectedHorizontalM, 2d);
        metric.VerticalDistanceM.ShouldNotBeNull().ShouldBe(ExpectedVerticalM, 0.01d);
        metric.DistanceM.ShouldNotBeNull().ShouldBe(ExpectedDistanceM, 2d);

        // Due north, and read off the spheroid rather than off the projected grid.
        metric.BearingDegrees.ShouldNotBeNull().ShouldBe(0d, 0.5d);

        var degrees = await MeasureAsync(Admin(), south, north, srid: 4326);
        degrees.ShouldNotBeNull();

        // Two thousandths of a degree, reported as though it were a length. This is the whole
        // failure: it is not a few percent out, it is three orders of magnitude out, and it is the
        // number every figure on this feature would carry if the projection were dropped.
        degrees.HorizontalDistanceM.ShouldNotBeNull().ShouldBeLessThan(1d);
        Should.Throw<ShouldAssertException>(() =>
            degrees.HorizontalDistanceM!.Value.ShouldBe(ExpectedHorizontalM, 2d));

        // And the distance collapses onto the height difference, because the horizontal ordinates
        // contribute almost nothing once they are degrees being added to metres.
        degrees.DistanceM.ShouldNotBeNull().ShouldBe(ExpectedVerticalM, 0.1d);
        Should.Throw<ShouldAssertException>(() =>
            degrees.DistanceM!.Value.ShouldBe(ExpectedDistanceM, 2d));
    }

    /// <summary>
    /// The case the whole gate exists for. A viewer who may read a protected cave, and is shown its
    /// record when they ask for it, still gets no distance from it to anything — because a distance
    /// and a bearing from a cave they can already place would put the protected one on the map to
    /// the metre. The open pair is measured for the same viewer in the same test, so a gate that
    /// had simply stopped answering would not pass this.
    /// </summary>
    [Fact]
    public async Task A_viewer_who_may_read_a_cave_but_not_place_it_is_given_no_distance_at_all()
    {
        var (south, north) = await CreatePairAsync();
        var guarded = await CreateCaveAsync(locationProtected: true);
        await UploadCenterlineAsync(guarded, Passage(46.006, 46.007, 20d));

        // The viewer can measure the open pair, so the machinery is running.
        var open = await viewer.GetAsync($"/api/v1/caves/{south}/closest-approach/{north}");
        open.StatusCode.ShouldBe(HttpStatusCode.OK, await open.Content.ReadAsStringAsync());
        (await open.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("distanceM").GetDouble().ShouldBe(ExpectedDistanceM, 2d);

        // And the viewer can read the guarded cave's own record — which is what makes this the
        // readable-but-not-placeable case rather than an unreadable one.
        (await viewer.GetAsync($"/api/v1/caves/{guarded}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // But no distance to it, in either direction, and no distance that is merely rounded or
        // snapped: the route answers as though the cave did not exist.
        foreach (var url in new[]
        {
            $"/api/v1/caves/{north}/closest-approach/{guarded}",
            $"/api/v1/caves/{guarded}/closest-approach/{north}",
        })
        {
            var refused = await viewer.GetAsync(url);
            refused.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await refused.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("code").GetString().ShouldBe("cave.not_found");
        }

        // A cave that never existed answers identically, which is the point of spelling the
        // refusal this way.
        var absent = await viewer.GetAsync($"/api/v1/caves/{north}/closest-approach/{Guid.NewGuid()}");
        absent.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // The owner, who may place it, gets the measurement — so the refusal above is a rule about
        // the caller and not the guarded cave quietly having no line work.
        var allowed = await owner.GetAsync($"/api/v1/caves/{north}/closest-approach/{guarded}");
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK, await allowed.Content.ReadAsStringAsync());
        (await allowed.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("distanceM").GetDouble().ShouldBeGreaterThan(0d);
    }

    /// <summary>
    /// The kept answer is written by one reader's request and read by another's, so this is the test
    /// that keeping it is safe. The owner's request fills the store for a guarded cave; the viewer,
    /// who may read that cave but not place it, then gets word for word what a cave that never
    /// existed gets. Beside it, the kept answer of an open pair is given to the viewer, so the
    /// refusal is the rule and not a store nobody reads.
    /// </summary>
    [Fact]
    public async Task An_answer_kept_for_one_reader_tells_nothing_to_one_who_may_not_place_the_cave()
    {
        var (south, north) = await CreatePairAsync();
        var guarded = await CreateCaveAsync(locationProtected: true);
        await UploadCenterlineAsync(guarded, Passage(46.006, 46.007, 20d));

        var filled = await Read(owner.GetAsync($"/api/v1/caves/{north}/closest-approach/{guarded}"));
        filled.GetProperty("computedAt").ValueKind.ShouldBe(JsonValueKind.String);
        (await KeptAsync(north, guarded)).ShouldNotBeNull();

        (await viewer.GetAsync($"/api/v1/caves/{guarded}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var absent = await RefusalAsync(viewer, north, Guid.NewGuid());
        (await RefusalAsync(viewer, north, guarded)).ShouldBe(absent);
        (await RefusalAsync(viewer, guarded, north)).ShouldBe(absent);

        // And the control: a pair the viewer may place, kept by the owner's request.
        await Read(owner.GetAsync($"/api/v1/caves/{south}/closest-approach/{north}"));
        await MarkKeptAsync(south, north, 7.5);
        (await Read(viewer.GetAsync($"/api/v1/caves/{south}/closest-approach/{north}")))
            .GetProperty("distanceM").GetDouble().ShouldBe(7.5);
    }

    /// <summary>
    /// The rights are applied on every read, not when the answer was kept: a viewer who had the
    /// answer before and is barred now gets nothing, first when only the line work is closed to
    /// them and then when the cave's place is.
    /// </summary>
    [Fact]
    public async Task A_reader_whose_rights_are_taken_away_no_longer_gets_the_kept_answer()
    {
        var (south, north) = await CreatePairAsync();
        var url = $"/api/v1/caves/{south}/closest-approach/{north}";
        (await Read(viewer.GetAsync(url))).GetProperty("absence").GetString().ShouldBe("none");
        (await KeptAsync(south, north)).ShouldNotBeNull();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var line = await db.Centerlines.Where(c => c.CaveFeatureId == north).Select(c => c.Id).SingleAsync();
            db.AccessEntries.Add(new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User,
                SubjectId = viewerId,
                Effect = AccessEffect.Deny,
                Domain = AccessDomain.Features,
                Actions = AccessAction.Read,
                ScopeKind = AccessScopeKind.Subtree,
                ScopeFeatureId = line,
            });
            await db.SaveChangesAsync();
        }

        var withoutLine = await Read(viewer.GetAsync(url));
        withoutLine.GetProperty("absence").GetString().ShouldBe("noLineWork");
        foreach (var name in new[] { "distanceM", "from", "to", "computedAt", "inputs" })
        {
            withoutLine.GetProperty(name).ValueKind.ShouldBe(JsonValueKind.Null, name);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.Features.Where(f => f.Id == north || f.AncestorIds.Contains(north))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(f => f.LocationProtected, true)
                    .SetProperty(f => f.IsProtectedEffective, true));
        }

        (await RefusalAsync(viewer, south, north)).ShouldBe(await RefusalAsync(viewer, south, Guid.NewGuid()));
        (await KeptAsync(south, north)).ShouldNotBeNull();
    }

    /// <summary>
    /// A kept answer is given while nothing changed, and never after the line work did, whatever
    /// wrote the change. It is told from a fresh one by a figure no measurement gives, put in the
    /// kept row by hand. The names are not part of what is kept, so a renamed cave shows its new one.
    /// </summary>
    [Fact]
    public async Task A_kept_answer_is_given_until_the_line_work_changes_and_then_replaced()
    {
        var (south, north) = await CreatePairAsync();
        var url = $"/api/v1/caves/{north}/closest-approach/{south}";
        var first = await Read(owner.GetAsync(url));
        first.GetProperty("distanceM").GetDouble().ShouldBe(ExpectedDistanceM, 2d);
        var inputs = first.GetProperty("inputs").EnumerateArray().ToArray();
        inputs.Select(i => i.GetProperty("caveId").GetGuid()).ShouldBe(
            [first.GetProperty("caveAId").GetGuid(), first.GetProperty("caveBId").GetGuid()]);
        inputs.ShouldAllBe(i => !i.GetProperty("fromSurvey").GetBoolean()
            && i.GetProperty("lineWorkName").ValueKind == JsonValueKind.String);

        // Asked again with nothing changed: the same answer in every field, the date included.
        (await Read(owner.GetAsync(url))).GetRawText().ShouldBe(first.GetRawText());

        await MarkKeptAsync(south, north, 7.5);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.Features.Where(f => f.Id == south).ExecuteUpdateAsync(s => s.SetProperty(f => f.Name, "Renamed"));
        }

        var kept = await Read(owner.GetAsync(url));
        kept.GetProperty("distanceM").GetDouble().ShouldBe(7.5);
        new[] { kept.GetProperty("caveAName").GetString(), kept.GetProperty("caveBName").GetString() }
            .ShouldContain("Renamed");

        // Ten metres up, written past the application.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.Database.GetDbConnection().ExecuteAsync(
                """
                UPDATE features f SET geom = ST_Translate(f.geom, 0, 0, 10)
                FROM centerlines c WHERE c.id = f.id AND c.cave_feature_id = @north
                """,
                new { north })).ShouldBe(1);
        }

        var before = await KeptAsync(south, north);
        var again = await Read(owner.GetAsync(url));
        again.GetProperty("verticalDistanceM").GetDouble().ShouldBe(ExpectedVerticalM - 10d, 0.01d);
        var after = await KeptAsync(south, north);
        after!.Fingerprint.ShouldNotBe(before!.Fingerprint);
        after.Id.ShouldBe(before.Id, "a pair has one row, which the new answer replaces");
    }

    /// <summary>
    /// Everything the figures depend on is in the mark: each cave's line, whether its heights are
    /// absolute, which cave is which, and the working system.
    /// </summary>
    [Fact]
    public void Every_input_of_a_pair_changes_its_mark()
    {
        var a = new ClosestApproachInputRow(Guid.NewGuid(), "one", true, false, "aa");
        var b = new ClosestApproachInputRow(Guid.NewGuid(), "two", false, false, "bb");
        var mark = ClosestApproachSql.Fingerprint([a, b], 32635);

        ClosestApproachSql.Fingerprint([a, b], 32634).ShouldNotBe(mark);
        ClosestApproachSql.Fingerprint([b, a], 32635).ShouldNotBe(mark);
        ClosestApproachSql.Fingerprint([a with { ShapeHash = "ab" }, b], 32635).ShouldNotBe(mark);
        ClosestApproachSql.Fingerprint([a, b with { AltitudesRelative = true }], 32635).ShouldNotBe(mark);
        ClosestApproachSql.Fingerprint([a with { LineWorkName = "renamed" }, b], 32635).ShouldBe(mark);
    }

    /// <summary>
    /// The rest of the matrix: a cave the caller may not read at all, on either side and on both.
    /// </summary>
    [Fact]
    public async Task A_cave_the_caller_may_not_read_is_no_cave_on_either_side_of_the_pair()
    {
        var open = await CreateCaveAsync();
        await UploadCenterlineAsync(open, Passage(SouthStartLatitude, SouthEndLatitude, SouthAltitude));

        var hiddenA = await CreateCaveAsync(visibility: "private");
        await UploadCenterlineAsync(hiddenA, Passage(NorthStartLatitude, NorthEndLatitude, NorthAltitude));
        var hiddenB = await CreateCaveAsync(visibility: "private");
        await UploadCenterlineAsync(hiddenB, Passage(46.006, 46.007, 10d));

        // One side unreadable, from either end; then neither side readable.
        foreach (var (a, b) in new[]
        {
            (open, hiddenA),
            (hiddenA, open),
            (hiddenA, hiddenB),
        })
        {
            var refused = await viewer.GetAsync($"/api/v1/caves/{a}/closest-approach/{b}");
            refused.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await refused.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("code").GetString().ShouldBe("cave.not_found");
        }

        // The owner reads all three, so the caves and their line work exist and the refusals above
        // are about who is asking.
        var measured = await owner.GetAsync($"/api/v1/caves/{hiddenA}/closest-approach/{hiddenB}");
        measured.StatusCode.ShouldBe(HttpStatusCode.OK, await measured.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Two absences that are not the same absence, and neither of which is a number.
    /// </summary>
    [Fact]
    public async Task A_cave_with_no_line_work_and_one_drawn_in_plan_each_say_why_there_is_no_distance()
    {
        var (south, north) = await CreatePairAsync();

        var bare = await CreateCaveAsync();
        var noLineWork = await Read(owner.GetAsync($"/api/v1/caves/{south}/closest-approach/{bare}"));
        noLineWork.GetProperty("absence").GetString().ShouldBe("noLineWork");
        noLineWork.GetProperty("distanceM").ValueKind.ShouldBe(JsonValueKind.Null);
        noLineWork.GetProperty("from").ValueKind.ShouldBe(JsonValueKind.Null);

        // A survey drawn in plan is stored with a third ordinate of zero so that it can be held
        // and drawn at all, so the database calls it three-dimensional. Measuring between it and a
        // real survey would report a cave a hundred metres up as being level with one below it.
        var drawn = await CreateCaveAsync();
        await UploadCenterlineAsync(drawn, Passage(46.006, 46.007, altitude: null));

        var plan = await Read(owner.GetAsync($"/api/v1/caves/{north}/closest-approach/{drawn}"));
        plan.GetProperty("absence").GetString().ShouldBe("noAltitudes");
        plan.GetProperty("distanceM").ValueKind.ShouldBe(JsonValueKind.Null);
        plan.GetProperty("verticalDistanceM").ValueKind.ShouldBe(JsonValueKind.Null);

        // Both caves are named on both answers: an absence still says which pair it is about.
        plan.GetProperty("caveAName").ValueKind.ShouldNotBe(JsonValueKind.Null);
        plan.GetProperty("caveBName").ValueKind.ShouldNotBe(JsonValueKind.Null);
    }

    /// <summary>
    /// The table over an area: nearest first, and built only over pairs the caller may place, so
    /// it cannot be used to ask the per-pair question about a cave the per-pair route refuses.
    /// </summary>
    /// <remarks>
    /// Every test in this class shares one database, and the table route takes a box and no ids,
    /// so a wide window lists caves other tests made. The assertions are therefore made over the
    /// pairs among this test's own four caves and nothing else: counts, order and the nearest
    /// pair are all properties of that subset, and stay true whatever else the window holds.
    /// </remarks>
    [Fact]
    public async Task The_table_lists_the_nearest_pairs_and_only_ones_the_caller_may_place()
    {
        const double band = 46.02;
        const string box = $"{Window}&maxDistanceM=2000";

        var south = await CreateCaveAsync();
        await UploadCenterlineAsync(south, Passage(band, band + 0.001, SouthAltitude));
        var north = await CreateCaveAsync();
        await UploadCenterlineAsync(north, Passage(band + 0.003, band + 0.004, NorthAltitude));

        // Closer to the northern cave than the southern one is, so the ordering has something to
        // get wrong.
        var near = await CreateCaveAsync();
        await UploadCenterlineAsync(near, Passage(band + 0.0045, band + 0.0055, NorthAltitude));

        var guarded = await CreateCaveAsync(locationProtected: true);
        await UploadCenterlineAsync(guarded, Passage(band + 0.0042, band + 0.0043, NorthAltitude));

        Guid[] ours = [south, north, near, guarded];

        var forOwner = await Read(owner.GetAsync($"/api/v1/caves/closest-approaches?{box}"));
        var ownerPairs = Own(forOwner.GetProperty("pairs"), ours);

        // Four caves make six pairs, and the owner may place all of them.
        ownerPairs.Count.ShouldBe(6);
        CavesIn(ownerPairs).ShouldContain(guarded);
        // The window also holds caves other tests in this class made, so the count is a floor here.
        var ownerConsidered = forOwner.GetProperty("cavesConsidered").GetInt32();
        ownerConsidered.ShouldBeGreaterThanOrEqualTo(4);
        forOwner.GetProperty("partial").GetBoolean().ShouldBeFalse();

        var forViewer = await Read(viewer.GetAsync($"/api/v1/caves/closest-approaches?{box}"));
        var viewerPairs = Own(forViewer.GetProperty("pairs"), ours);

        // The guarded cave is in no pair at all for the viewer, on either side of one — and the
        // three pairs among the open caves are all there, so this is a protection rule rather than
        // a table that quietly stopped being built.
        CavesIn(viewerPairs).ShouldNotContain(guarded);
        viewerPairs.Count.ShouldBe(3);
        CavesIn(viewerPairs).ShouldContain(north);

        // The count of what was paired is a count of what this caller may place, so the guarded
        // cave is missing from it. Tests in one class run one at a time, so nothing was added
        // between the two reads and the viewer's count is below the owner's.
        var viewerConsidered = forViewer.GetProperty("cavesConsidered").GetInt32();
        viewerConsidered.ShouldBeGreaterThanOrEqualTo(3);
        viewerConsidered.ShouldBeLessThan(ownerConsidered);
        forViewer.GetProperty("partial").GetBoolean().ShouldBeFalse();

        // Nearest first.
        var distances = viewerPairs
            .Select(p => p.GetProperty("distanceM").GetDouble())
            .ToList();
        distances.ShouldBe(distances.OrderBy(d => d).ToList());

        // The nearest pair is the northern cave and the one just beyond it — fifty-odd metres
        // apart and level with each other — not the southern one two hundred metres away.
        var nearest = viewerPairs[0];
        new[] { nearest.GetProperty("caveAId").GetGuid(), nearest.GetProperty("caveBId").GetGuid() }
            .ShouldBe([north, near], ignoreOrder: true);
        nearest.GetProperty("distanceM").GetDouble().ShouldBe(55.6d, 1d);
        nearest.GetProperty("verticalDistanceM").GetDouble().ShouldBe(0d, 0.01d);
        _ = south;

        // A threshold below every gap in the fixture empties the table rather than shortening it,
        // which is what says the threshold is applied to the distance and not to the row count.
        var tight = await Read(viewer.GetAsync($"/api/v1/caves/closest-approaches?{Window}&maxDistanceM=10"));
        Own(tight.GetProperty("pairs"), ours).ShouldBeEmpty();
        tight.GetProperty("maxDistanceM").GetDouble().ShouldBe(10d);
    }

    /// <summary>
    /// The threshold is stated in the metres the table reports — the three-dimensional ones. A
    /// pair close in plan but far apart vertically has two distances, and only one of them is
    /// printed on the answer; a threshold between the two is the only input that can tell which
    /// one the cut was made on. Cut on the plan distance, the pair stays listed at a figure
    /// larger than the maximum the caller asked for, and the parameter silently means something
    /// weaker than every number beside it.
    /// </summary>
    [Fact]
    public async Task The_threshold_cuts_on_the_reported_distance_and_not_on_the_plan_one()
    {
        // The window is shared with every other test in the class; what this one asserts is read
        // from the pairs between its own two caves.
        const double band = 46.05;

        var south = await CreateCaveAsync();
        await UploadCenterlineAsync(south, Passage(band, band + 0.001, SouthAltitude));
        var north = await CreateCaveAsync();
        await UploadCenterlineAsync(north, Passage(band + 0.003, band + 0.004, NorthAltitude));

        // Between the plan distance (222 m) and the reported one (268 m): the two-dimensional
        // pre-filter admits the pair, so only a cut on the reported figure can remove it.
        Guid[] ours = [south, north];
        var between = await Read(viewer.GetAsync($"/api/v1/caves/closest-approaches?{Window}&maxDistanceM=250"));
        Own(between.GetProperty("pairs"), ours).ShouldBeEmpty();

        // Just above the reported distance the pair is back, at the figure the cut is made on —
        // which is what says the empty table above was the threshold and not a broken fixture.
        var above = await Read(viewer.GetAsync($"/api/v1/caves/closest-approaches?{Window}&maxDistanceM=300"));
        var pairs = Own(above.GetProperty("pairs"), ours);
        pairs.Count.ShouldBe(1);
        pairs[0].GetProperty("distanceM").GetDouble().ShouldBe(ExpectedDistanceM, 2d);
        new[] { pairs[0].GetProperty("caveAId").GetGuid(), pairs[0].GetProperty("caveBId").GetGuid() }
            .ShouldBe([south, north], ignoreOrder: true);
    }

    /// <summary>
    /// What the pairing costs per pair, asserted against the plan rather than against a clock.
    ///
    /// <para>
    /// The area query compares every admitted cave with every other one, so whatever its join
    /// evaluates runs a number of times that grows with the square of how many caves the box
    /// holds. A cast of a survey to the geography type on that path is therefore the one shape
    /// that cannot be allowed: a survey is a multi-line string of tens of thousands of components,
    /// the cast detoasts and traverses the whole of it, and no index can help a comparison between
    /// two rows of a materialised intermediate. It would pass every test in this class — the
    /// fixtures hold three or four caves — and fall over on a real karst region.
    /// </para>
    /// <para>
    /// So the plan itself is read, and every condition and filter in it is required to be free of
    /// the geography type. The measurement is still metre-accurate: it is made in the working
    /// system, which is what every other figure on this answer is measured in.
    /// </para>
    /// </summary>
    [Fact]
    public async Task No_condition_on_the_pairing_path_casts_a_survey_to_the_geography_type()
    {
        await CreatePairAsync();

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var (sql, parameters) = ClosestApproachSql.BuildForArea(
            Admin(),
            23.9,
            45.9,
            24.1,
            46.1,
            ClosestApproachLimits.DefaultDistanceM,
            ClosestApproachLimits.DefaultRows,
            ClosestApproachLimits.MaxCavesPaired,
            workingSrid);

        var planLines = await db.Database.GetDbConnection().QueryAsync<string>(
            new CommandDefinition($"EXPLAIN (ANALYZE, BUFFERS)\n{sql}", parameters));
        var plan = string.Join("\n", planLines);

        var predicates = plan.Split('\n')
            .Where(line => line.Contains("Cond:", StringComparison.Ordinal)
                || line.Contains("Filter:", StringComparison.Ordinal))
            .ToList();

        // A plan with no conditions in it at all would pass the assertion below for the wrong
        // reason, so the plan is first required to have narrowed anything.
        predicates.ShouldNotBeEmpty("the plan states no conditions at all, so it cannot be read");

        predicates
            .Where(line => line.Contains("geography", StringComparison.OrdinalIgnoreCase))
            .ShouldBeEmpty(
                "no condition on the closest-approach path may cast to the geography type: the "
                + "pairing evaluates its condition once per pair of caves, over whole surveys, "
                + "with no index able to answer it");

        // And the two halves that replaced it are both there: the bounding-box pre-filter, which
        // is answered from the geometry header, and the metric test on what survived it.
        predicates.ShouldContain(
            line => line.Contains("st_expand", StringComparison.OrdinalIgnoreCase),
            "the pairing must pre-filter on expanded bounding boxes");
        predicates.ShouldContain(
            line => line.Contains("st_dwithin", StringComparison.OrdinalIgnoreCase),
            "the pairing must still make a metre-accurate test on what the boxes admitted");

        // The ceiling on how many caves may be paired is in the plan, not merely in a constant:
        // it is the only thing that bounds a request whose box is the whole world.
        plan.ShouldContain("Limit", Case.Sensitive,
            "the candidate ceiling must appear as a limit in the plan");
    }

    /// <summary>
    /// Above the ceiling on how many caves one table pairs, the table is built from the first
    /// caves by id and says it is partial, rather than silently answering for part of the box.
    /// The ceiling is the production constant on the route; here the same two queries are built
    /// with a ceiling of two, so three caves are enough to cross it.
    /// </summary>
    [Fact]
    public async Task Over_the_ceiling_the_table_pairs_the_first_caves_by_id_and_the_count_says_there_were_more()
    {
        // A band of its own, as the class shares one database.
        const double band = 46.08;
        var caves = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var cave = await CreateCaveAsync();
            await UploadCenterlineAsync(
                cave, Passage(band + (i * 0.002), band + (i * 0.002) + 0.0005, NorthAltitude));
            caves.Add(cave);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var connection = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().Database.GetDbConnection();
        const double west = 23.9;
        const double south = 46.075;
        const double east = 24.1;
        const double north = 46.095;

        async Task<(IReadOnlyList<ClosestApproachRow> Rows, int Admitted)> AskAsync(int ceiling)
        {
            var (sql, parameters) = ClosestApproachSql.BuildForArea(
                Admin(), west, south, east, north, 2000, ClosestApproachLimits.MaxRows, ceiling, workingSrid);
            var rows = (await connection.QueryAsync<ClosestApproachRow>(new CommandDefinition(sql, parameters))).ToList();
            var (countSql, countParameters) = ClosestApproachSql.BuildAreaCoverage(
                Admin(), west, south, east, north, ceiling);
            var admitted = await connection.ExecuteScalarAsync<int>(new CommandDefinition(countSql, countParameters));
            return (rows, admitted);
        }

        // Under the ceiling: all three caves, three pairs, and the count stops at the whole pool.
        var whole = await AskAsync(3);
        whole.Rows.Count.ShouldBe(3);
        whole.Admitted.ShouldBe(3);

        // At a ceiling of two: one pair, between the two lowest ids — the same cut on every run —
        // and a count one past the ceiling, which is what the route turns into "partial".
        var cut = await AskAsync(2);
        // The database orders identifiers by their bytes, which is the order of their hex text;
        // .NET's own Guid ordering is not that one.
        var firstTwo = caves.OrderBy(c => c.ToString("N"), StringComparer.Ordinal).Take(2).ToList();
        cut.Rows.Count.ShouldBe(1);
        new[] { cut.Rows[0].CaveAId, cut.Rows[0].CaveBId }.ShouldBe(firstTwo, ignoreOrder: true);
        cut.Admitted.ShouldBe(3);
    }

    [Fact]
    public async Task The_routes_are_closed_to_a_caller_with_no_account_and_to_a_nonsensical_pair()
    {
        var (south, north) = await CreatePairAsync();

        (await anonymous.GetAsync($"/api/v1/caves/{south}/closest-approach/{north}"))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync("/api/v1/caves/closest-approaches?west=23.9&south=45.9&east=24.1&north=46.1"))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // A cave against itself is nought metres from itself, which is true and is not a question.
        (await owner.GetAsync($"/api/v1/caves/{south}/closest-approach/{south}"))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // A box that is not a box, and a threshold past the ceiling.
        (await owner.GetAsync("/api/v1/caves/closest-approaches?west=24.1&south=45.9&east=23.9&north=46.1"))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await owner.GetAsync(
            "/api/v1/caves/closest-approaches?west=23.9&south=45.9&east=24.1&north=46.1&maxDistanceM=999999"))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    /// <summary>
    /// The pairs of an answer that join two caves out of <paramref name="ids"/> — the test's own —
    /// in the answer's order. A pair with one cave of the test's and one of somebody else's is not
    /// the test's to assert on.
    /// </summary>
    private static List<JsonElement> Own(JsonElement pairs, Guid[] ids) =>
    [
        .. pairs.EnumerateArray().Where(p =>
            ids.Contains(p.GetProperty("caveAId").GetGuid())
            && ids.Contains(p.GetProperty("caveBId").GetGuid())),
    ];

    private static IReadOnlyList<Guid> CavesIn(IEnumerable<JsonElement> pairs) =>
    [
        .. pairs.SelectMany(p => new[]
        {
            p.GetProperty("caveAId").GetGuid(),
            p.GetProperty("caveBId").GetGuid(),
        }),
    ];

    private static async Task<JsonElement> Read(Task<HttpResponseMessage> call)
    {
        var response = await call;
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>What is kept for a pair, whichever way round it was written.</summary>
    private async Task<AnalysisResult?> KeptAsync(Guid a, Guid b)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.AnalysisResults.AsNoTracking().SingleOrDefaultAsync(r =>
            (r.SubjectId == a && r.OtherSubjectId == b) || (r.SubjectId == b && r.OtherSubjectId == a));
    }

    /// <summary>Puts a figure into the kept row that no measurement would give.</summary>
    private async Task MarkKeptAsync(Guid a, Guid b, double distanceM)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        (await db.Database.GetDbConnection().ExecuteAsync(
            """
            UPDATE analysis_results SET result = jsonb_set(result, '{distanceM}', to_jsonb(@distanceM))
            WHERE (subject_id = @a AND other_subject_id = @b) OR (subject_id = @b AND other_subject_id = @a)
            """,
            new { a, b, distanceM })).ShouldBe(1);
    }

    /// <summary>The body of a refusal without what differs between any two requests.</summary>
    private static async Task<string> RefusalAsync(HttpClient client, Guid a, Guid b)
    {
        var response = await client.GetAsync($"/api/v1/caves/{a}/closest-approach/{b}");
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("code").GetString().ShouldBe("cave.not_found");
        return string.Join('\n', body.EnumerateObject()
            .Where(p => p.Name is not ("traceId" or "instance"))
            .Select(p => $"{p.Name}={p.Value}"));
    }

    private AccessContext Admin() => new(ownerId, isFullAdmin: true, [], []);

    private async Task<(Guid South, Guid North)> CreatePairAsync()
    {
        var south = await CreateCaveAsync();
        await UploadCenterlineAsync(south, Passage(SouthStartLatitude, SouthEndLatitude, SouthAltitude));
        var north = await CreateCaveAsync();
        await UploadCenterlineAsync(north, Passage(NorthStartLatitude, NorthEndLatitude, NorthAltitude));
        return (south, north);
    }

    private async Task<ClosestApproachRow?> MeasureAsync(
        AccessContext ctx, Guid a, Guid b, int? srid = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var (sql, parameters) = ClosestApproachSql.BuildForPair(ctx, a, b, srid ?? workingSrid);
        return await db.Database.GetDbConnection()
            .QuerySingleOrDefaultAsync<ClosestApproachRow>(new CommandDefinition(sql, parameters));
    }

    /// <summary>
    /// A straight piece of passage running north along one meridian, as the drawn line work an
    /// upload accepts. A null altitude writes two-dimensional coordinates — a plan drawing, which
    /// is what the storage format then gives a third ordinate of zero.
    /// </summary>
    private static byte[] Passage(double fromLatitude, double toLatitude, double? altitude)
    {
        string Point(double latitude) => altitude is { } z
            ? FormattableString.Invariant($"[{Longitude:R},{latitude:R},{z:R}]")
            : FormattableString.Invariant($"[{Longitude:R},{latitude:R}]");

        return Encoding.UTF8.GetBytes(
            "{\"type\":\"FeatureCollection\",\"features\":[{\"type\":\"Feature\",\"properties\":{},"
            + "\"geometry\":{\"type\":\"LineString\",\"coordinates\":["
            + Point(fromLatitude) + "," + Point(toLatitude) + "]}}]}");
    }

    private async Task<Guid> CreateCaveAsync(
        bool locationProtected = false, string visibility = "authenticated")
    {
        var response = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Approach {Guid.NewGuid():N}"[..28],
            caveTypeId,
            visibility,
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task UploadCenterlineAsync(Guid caveId, byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new("application/octet-stream");
        using var form = new MultipartFormDataContent { { content, "file", "passage.geojson" } };
        var response = await owner.PostAsync($"/api/v1/caves/{caveId}/centerlines", form);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
    }

    public ValueTask DisposeAsync()
    {
        owner.Dispose();
        viewer.Dispose();
        anonymous.Dispose();
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        factory.Dispose();
        if (Directory.Exists(filesRoot))
        {
            Directory.Delete(filesRoot, recursive: true);
        }
    }
}
