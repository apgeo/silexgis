// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Common;
using SilexGis.Api.Features.Caves;
using SilexGis.Api.Features.Features;
using SilexGis.Api.Features.Map;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Features;
using SilexGis.Domain.Access;
using SilexGis.Domain.Filters;
using SilexGis.Domain.Map;
using SilexGis.Infrastructure.Filters;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Import;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;
using SortKey = SilexGis.Domain.Filters.SortKey;

namespace SilexGis.Api.Tests;

/// <summary>
/// Performance fixture: 100k synthetic entrance features must stay browsable.
/// Bounds are deliberately generous (CI variance); timings are logged for trend-watching.
/// The wall-clock budget catches regressions loosely — the EXPLAIN pins below state the
/// reason the map scales, and those are the durable contract.
/// </summary>
[Collection(SerialCollection.Name)]
public sealed class PerformanceTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const int CaveCount = 2000;
    private const int EntrancesPerCave = 50; // 100k entrance features
    private const long BudgetMs = 1000;

    /// <summary>The karst areas tiling the seeded box, and the sinkhole outlines under each.</summary>
    private const int AreaColumns = 10;
    private const int AreaRows = 5;
    private const int DepressionsPerArea = 100;

    /// <summary>
    /// The band of its own that the doline-morphometry and closest-approach pins measure, inside
    /// the seeded box but clear of the focused viewport above and of the latitudes the
    /// closest-approach integration tests build their own caves at. Invented outlines and line
    /// work only: sinkhole polygons scattered across the whole band, and a grid of caves in its
    /// south-western corner whose line work reaches the neighbours' within the default threshold.
    /// </summary>
    private const double BandWest = 21.0;
    private const double BandEast = 21.5;
    private const double BandSouth = 44.0;
    private const double BandNorth = 44.2;

    /// <summary>
    /// More outlines than the morphometry table will measure and more caves than the closest-
    /// approach table will pair, so both pins run against the ceiling that bounds each query
    /// rather than against a set small enough to be fast whatever the plan.
    /// </summary>
    private const int BandDolines = 6000;
    private const int BandCaveColumns = 28;
    private const int BandCaveRows = 25; // 700 caves, above the 500 the pairing admits
    private const double BandCaveSpacing = 0.002; // about 150 m — neighbours' line work overlaps

    /// <summary>
    /// The load per core under which this machine counts as quiet enough to measure on, how long
    /// the class waits for it, and how often it looks. Half a core's worth of work per core leaves
    /// a request the headroom the budgets above were measured with; the window is short enough
    /// that a busy machine costs the suite a minute and a half rather than an hour.
    /// </summary>
    private const double QuietLoadPerCore = 0.5;

    private static readonly TimeSpan SettleWindow = TimeSpan.FromSeconds(90);

    private static readonly TimeSpan SettlePoll = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The focused viewport every plan pin uses — roughly a thousandth of the seeded extent,
    /// so a sequential scan of the whole feature table is never the sane plan for it.
    /// </summary>
    private const double West = 24.9;
    private const double South = 45.4;
    private const double East = 25.15;
    private const double North = 45.6;

    /// <summary>
    /// The box the seeded entrances are scattered across, at full double precision and with no
    /// location protection on them.
    /// </summary>
    /// <remarks>
    /// Public because another class in this assembly depends on it and cannot see that it does.
    /// A test that asserts no protected coordinate reaches a caller has to search whole payloads
    /// for the digits of its own point, and a hundred thousand unprotected points scattered here
    /// will sooner or later put those same digits in a payload legitimately — which that search
    /// cannot tell from a disclosure. Its point therefore has to sit outside this box, and it
    /// asserts that against these constants so that widening the box fails there immediately,
    /// naming the real cause, rather than surfacing later as an apparent security regression.
    /// </remarks>
    public const double SeedWest = 20;
    public const double SeedEast = 29;
    public const double SeedSouth = 43.6;
    public const double SeedNorth = 48;

    private readonly SilexGisApiFactory factory;
    private readonly ITestOutputHelper output;

    /// <summary>Set once the bulk load has run, so the cleanup names only what this fixture wrote.</summary>
    private Guid? seededOwnerId;

    /// <summary>The ordinary reader's caving group, removed by the cleanup with its grant.</summary>
    private Guid? readerGroupId;
    private Guid? federationGroupId;

    public PerformanceTests(PostgresFixture postgres, ITestOutputHelper output)
    {
        this.output = output;
        factory = new SilexGisApiFactory(postgres.ConnectionString);
    }

    /// <summary>
    /// An ordinary member: a viewer who owns none of the seeded rows, on the roster of a caving
    /// group that is granted read of one seeded cave's subtree — so what they are shown comes
    /// through the visibility cascade and that grant, resolved the way every request resolves it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A subtree grant rather than one over every feature on purpose: a grant over everything is
    /// a constant the planner folds the whole walk away on, and the member would then be timed on
    /// a statement cheaper than the one an ordinary reader is sent.
    /// </para>
    /// <para>
    /// The one grant does not narrow what the member reads. The seeded entrances are private but
    /// sit under caves every signed-in reader may see, so the cascade admits all of them: the
    /// member is timed on whole, capped, readable answers that every row reached through the full
    /// walk, not on the guards turning rows away. The reader-plan check asserts that count.
    /// </para>
    /// </remarks>
    private async Task<(Guid UserId, string Email)> CreateGroupReaderAsync()
    {
        var email = $"perf-member-{Guid.NewGuid():N}@t.local";
        var userId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, email);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var grantedCave = await db.Features.AsNoTracking()
            .Where(f => f.Kind == FeatureKind.Cave && f.OwnerUserId == seededOwnerId
                && EF.Functions.Like(f.Name!, "Perf Cave %"))
            .OrderBy(f => f.Id)
            .Select(f => f.Id)
            .FirstAsync();
        var stamp = Guid.NewGuid().ToString("N")[..8];
        var group = new CavingGroup { Name = $"Perf club {stamp}", Slug = $"perf-club-{stamp}" };
        // An account is put on the roster when it is created; the member joins the club as that.
        var caverId = await db.Cavers.Where(c => c.UserId == userId).Select(c => c.Id).SingleAsync();
        db.CavingGroups.Add(group);
        db.CavingGroupMemberships.Add(new CavingGroupMembership { CaverId = caverId, CavingGroupId = group.Id });
        db.AccessEntries.Add(new AccessEntry
        {
            SubjectKind = AccessSubjectKind.CavingGroup,
            SubjectId = group.Id,
            Effect = AccessEffect.Allow,
            Domain = AccessDomain.Features,
            Actions = AccessAction.Read,
            ScopeKind = AccessScopeKind.Subtree,
            ScopeFeatureId = grantedCave,
        });
        await db.SaveChangesAsync();
        readerGroupId = group.Id;
        return (userId, email);
    }

    /// <summary>
    /// Country-wide clusters for a member whose caving group holds many subtree grants — the shape
    /// of a regional federation's roster — timed with the budget of the other map requests. The
    /// grants are read per request, so their number is a cost of its own.
    /// </summary>
    private async Task<IReadOnlyList<string>> TimeManyGrantClustersAsync()
    {
        const int Grants = 40;
        var email = $"perf-grants-{Guid.NewGuid():N}@t.local";
        var userId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, email);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var caves = await db.Features.AsNoTracking()
                .Where(f => f.Kind == FeatureKind.Cave && f.OwnerUserId == seededOwnerId
                    && EF.Functions.Like(f.Name!, "Perf Cave %"))
                .OrderBy(f => f.Id)
                .Select(f => f.Id)
                .Take(Grants)
                .ToListAsync();
            caves.Count.ShouldBe(Grants);
            var stamp = Guid.NewGuid().ToString("N")[..8];
            var group = new CavingGroup { Name = $"Perf federation {stamp}", Slug = $"perf-federation-{stamp}" };
            var caverId = await db.Cavers.Where(c => c.UserId == userId).Select(c => c.Id).SingleAsync();
            db.CavingGroups.Add(group);
            db.CavingGroupMemberships.Add(new CavingGroupMembership { CaverId = caverId, CavingGroupId = group.Id });
            foreach (var cave in caves)
            {
                db.AccessEntries.Add(new AccessEntry
                {
                    SubjectKind = AccessSubjectKind.CavingGroup,
                    SubjectId = group.Id,
                    Effect = AccessEffect.Allow,
                    Domain = AccessDomain.Features,
                    Actions = AccessAction.Read,
                    ScopeKind = AccessScopeKind.Subtree,
                    ScopeFeatureId = cave,
                });
            }

            await db.SaveChangesAsync();
            federationGroupId = group.Id;
        }

        using var http = await AuthHelper.BearerClientAsync(factory, email);
        const string url = "/api/v1/map/cave-entrances?bbox=19.9,43.5,29.1,48.1&zoom=7";
        (await http.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var stopwatch = Stopwatch.StartNew();
        var response = await http.GetAsync(url);
        stopwatch.Stop();
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var measuredAt = LoadReading();
        output.WriteLine($"clusters z7 (country), member with {Grants} subtree grants: {stopwatch.ElapsedMilliseconds} ms ({measuredAt})");
        return stopwatch.ElapsedMilliseconds >= BudgetMs
            ? [$"clusters z7 (country), member with {Grants} subtree grants: {stopwatch.ElapsedMilliseconds} ms ({measuredAt})"]
            : [];
    }

    [Fact]
    public async Task Endpoints_stay_responsive_with_100k_entrance_features()
    {
        var email = $"perf-{Guid.NewGuid():N}@t.local";
        var ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, email);
        // The plan pins run as somebody who owns none of the rows: that is the caller for
        // whom the guards actually do work (the owner arm of both fragments short-circuits).
        var strangerEmail = $"perf-view-{Guid.NewGuid():N}@t.local";
        var strangerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, strangerEmail);
        await SeedSyntheticAsync(ownerId);
        var (memberId, memberEmail) = await CreateGroupReaderAsync();
        using var client = await AuthHelper.BearerClientAsync(factory, email);
        using var member = await AuthHelper.BearerClientAsync(factory, memberEmail);
        var settled = await SettleAsync();

        // Wide-area clusters, focused points, the cross-kind layer, the centerline overlay, table
        // page, indexed search.
        var requests = new (string Name, string Url)[]
        {
            ("clusters z7 (country)", "/api/v1/map/cave-entrances?bbox=19.9,43.5,29.1,48.1&zoom=7"),
            ("points z14 (local)", $"/api/v1/map/cave-entrances?bbox={Viewport}&zoom=14"),
            ("features layer z14", $"/api/v1/map/features?bbox={Viewport}&kinds=caveEntrance"),
            // The only request here whose bbox matches far more rows than the layer will
            // return: the feature layer does not cluster, so a country-wide view is what
            // makes the point cap bite, and the cap orders before it truncates. Ordering a
            // large match set is exactly where the planner could abandon the geometry index
            // for the primary key, so the capped path needs a measurement of its own.
            ("features layer (country, capped)",
                "/api/v1/map/features?bbox=19.9,43.5,29.1,48.1&kinds=caveEntrance"),
            ("centerlines z7 (country)", "/api/v1/map/cave-centerlines?bbox=19.9,43.5,29.1,48.1&zoom=7"),
            ("centerlines z14 (local)", $"/api/v1/map/cave-centerlines?bbox={Viewport}&zoom=14"),
            ("karst index z7 (country)", "/api/v1/map/karst-index?bbox=19.9,43.5,29.1,48.1&zoom=7"),
            ("caves list p1", "/api/v1/caves?pageSize=50"),
            // The registry cut to the map's window decides a cave by its own point or any entrance
            // the reader may read: a correlated look at the entrances per candidate cave, country-wide
            // and local.
            ("caves list (country bbox)", "/api/v1/caves?pageSize=50&bbox=19.9,43.5,29.1,48.1"),
            ("caves list (local bbox)", $"/api/v1/caves?pageSize=50&bbox={Viewport}"),
            // The feature list counts every row the caller may read and pages them newest first:
            // unwindowed, and over a window wide enough to hold every seeded entrance.
            ("features list p1", "/api/v1/features?pageSize=50"),
            ("features list (country bbox)", "/api/v1/features?pageSize=50&bbox=19.9,43.5,29.1,48.1"),
            ("search 'perf'", "/api/v1/search?q=perf"),
            // The photograph routes cut to a window: the map's own layer and the gallery's extent.
            // The seeded rows carry no pictures, so this pins the cost of deciding the window and
            // the visibility walk, which is what grows with the installation.
            ("photo map layer (country)", "/api/v1/map/photos?bbox=19.9,43.5,29.1,48.1"),
            ("photo gallery extent (country)", "/api/v1/photos?pageSize=50&bbox=19.9,43.5,29.1,48.1"),
        };

        // Every request twice over: as the rows' owner, and as an ordinary member who owns none of
        // them and reads them through the visibility cascade and a grant to their caving group.
        // The owner arm of every access fragment short-circuits, so timing the owner alone hides
        // whatever the guards cost everybody else — once, a sequential scan of every feature on
        // each non-owner's request. Both callers are held to the same budget.
        var slow = new List<string>();
        foreach (var (caller, http) in new[] { ("owner", client), ("member", member) })
        {
            foreach (var (name, url) in requests)
            {
                // Warmup (connection pool, query plan), then measure.
                (await http.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.OK, $"{caller}: {url}");
                var stopwatch = Stopwatch.StartNew();
                var response = await http.GetAsync(url);
                stopwatch.Stop();
                var measuredAt = LoadReading();
                response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{caller}: {url}");
                output.WriteLine($"{name}, as the {caller}: {stopwatch.ElapsedMilliseconds} ms ({measuredAt})");
                if (stopwatch.ElapsedMilliseconds >= BudgetMs)
                {
                    slow.Add($"{name}, as the {caller}: {stopwatch.ElapsedMilliseconds} ms ({measuredAt})");
                }
            }
        }

        // The filter's feature world asked nothing at all, by readers who own none of the rows: an
        // ordinary member, and a viewer holding nothing who reads through visibility alone.
        using var stranger = await AuthHelper.BearerClientAsync(factory, strangerEmail);
        foreach (var (caller, http) in new[] { ("member", member), ("stranger", stranger) })
        {
            slow.AddRange(await TimeUnnarrowedFeatureWorldAsync(http, caller));
        }

        slow.AddRange(await TimeManyGrantClustersAsync());

        await AssertEntranceLayerPlansAsync(ownerId, strangerId);
        await AssertReaderPlansAsync(memberId);
        await AssertCountryLayersAsync(ownerId, memberId, strangerId);
        await AssertUnnarrowedFeatureReadPlansAsync(memberId);
        await AssertSurveySubstratePlansAsync(strangerId);
        await AssertProximityPlanAsync(strangerId);
        await AssertDolineAndClosestApproachPlansAsync(strangerId);
        await AssertSharedLinkAsync(client, ownerId, settled);
        await AssertSpatialFilterStaysResponsiveAsync(strangerEmail, strangerId);

        // Asserted last, so a slow request still leaves every plan above in the output to say why.
        slow.ShouldBeEmpty($"over the {BudgetMs} ms budget — {settled}");
    }

    /// <summary>
    /// The proximity pool every importer compares against decides readable and placeable inside
    /// its one ordered, capped statement; over the seeded rows that statement must reach the
    /// feature table by its geometry index and probe protection roots by key — never scan.
    /// </summary>
    private async Task AssertProximityPlanAsync(Guid strangerId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var connection = db.Database.GetDbConnection();

        var ctx = new AccessContext(strangerId, false, [], []);
        // Two candidates at opposite corners of the seeded window, each ranked from itself.
        var (sql, parameters) = ProximitySql.Build(
            ctx,
            [
                new NetTopologySuite.Geometries.Coordinate(West, South),
                new NetTopologySuite.Geometries.Coordinate(East, North),
            ],
            5_000,
            [FeatureKind.CaveEntrance, FeatureKind.Generic],
            VisibleProximitySearch.MaxNearbyFeatures / 2);
        var plan = await ExplainAsync(connection, parameters, "proximity pool (guarded)", sql);
        plan.ShouldContain("ix_features_geom", Case.Insensitive,
            "the proximity pool must reach the feature table through a geometry index");
        plan.ShouldNotContain("Seq Scan on features", Case.Insensitive,
            "the proximity pool must never scan the feature table");
        AssertAncestorProbeIsIndexed(plan, "proximity pool (guarded)");
    }

    /// <summary>
    /// The two spatial queries that measure shapes — the doline table and the closest-approach
    /// table — over the invented band, which holds more outlines and more caves than either will
    /// admit: both must find their candidates through an index and never by scanning the feature
    /// table — the doline table through the geometry index, the closest-approach table through it
    /// or through the centre lines' own index — and both must answer with real rows.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The second half is what makes the first one worth asserting. Over an empty window a
    /// planner is right to do nothing at all and every "no scan" check passes; so each pin runs
    /// the statement it explained and asserts it returns what the band is built to give it — a
    /// full page of dolines, nearby pairs whose line work carries altitudes.
    /// </para>
    /// <para>
    /// The caller is a viewer who owns nothing, so the dolines — private under an area every
    /// signed-in reader may see — reach them only through the visibility walk, and a plan that
    /// skipped that walk would return fewer rows than the page holds.
    /// </para>
    /// </remarks>
    private async Task AssertDolineAndClosestApproachPlansAsync(Guid strangerId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var connection = db.Database.GetDbConnection();
        var workingSrid = scope.ServiceProvider.GetRequiredService<IOptions<SpatialOptions>>().Value.WorkingSrid;
        var ctx = new AccessContext(strangerId, false, [], []);

        var sinkholeTypeId = await connection.QuerySingleAsync<long>(
            "SELECT id FROM feature_types WHERE code = @code", new { code = FeatureTypeSeeds.Sinkhole });

        // The doline table over the whole band: the cap on measured outlines is below what the band holds.
        var (dolineSql, dolineParameters) = PolygonMorphometrySql.BuildForArea(
            ctx, BandWest, BandSouth, BandEast, BandNorth, sinkholeTypeId,
            FeatureMorphometryLimits.DefaultRows, FeatureMorphometryLimits.MaxCandidates, workingSrid);
        var dolinePlan = await ExplainAsync(connection, dolineParameters, "doline morphometry table", dolineSql);
        AssertReachesFeaturesByGeometryIndex(dolinePlan, "doline morphometry table");
        AssertAncestorProbeIsIndexed(dolinePlan, "doline morphometry table");

        var dolines = (await connection.QueryAsync<PolygonMorphometryRow>(dolineSql, dolineParameters)).ToList();
        dolines.Count.ShouldBe(FeatureMorphometryLimits.DefaultRows,
            "doline morphometry table: the band holds more readable outlines than one page, so a short "
            + "answer means the visibility walk or the candidate cut dropped rows it should have kept");
        dolines.ShouldAllBe(d => d.GeometryValid && d.AreaM2 > 0 && d.Elongation >= 1,
            "doline morphometry table: every invented outline is a valid polygon with a measurable shape");

        // One doline by id is a primary-key lookup, whatever the size of the table.
        var (oneSql, oneParameters) = PolygonMorphometrySql.BuildForFeature(ctx, dolines[0].FeatureId, workingSrid);
        var onePlan = await ExplainAsync(connection, oneParameters, "doline morphometry, one outline", oneSql);
        AssertReachesFeaturesByIndex(onePlan, "doline morphometry, one outline");

        // The closest-approach table over the whole band, the caves in one corner of it.
        var (approachSql, approachParameters) = ClosestApproachSql.BuildForArea(
            ctx, BandWest, BandSouth, BandEast, BandNorth,
            ClosestApproachLimits.DefaultDistanceM, ClosestApproachLimits.DefaultRows,
            ClosestApproachLimits.MaxCavesPaired, workingSrid);
        var approachPlan = await ExplainAsync(connection, approachParameters, "closest approach table", approachSql);
        AssertReachesLineWorkByIndex(approachPlan, "closest approach table");

        var pairs = (await connection.QueryAsync<ClosestApproachRow>(approachSql, approachParameters)).ToList();
        pairs.Count.ShouldBe(ClosestApproachLimits.DefaultRows,
            "closest approach table: the band's caves overlap their neighbours' line work, so the "
            + "table must come back full");
        pairs.ShouldAllBe(
            p => p.HasAltitudes && p.DistanceM <= ClosestApproachLimits.DefaultDistanceM && p.CaveAId.CompareTo(p.CaveBId) < 0,
            "closest approach table: only measurable pairs within the threshold, one row per pair");

        // One named pair is two cave ids, not a window.
        var (pairSql, pairParameters) = ClosestApproachSql.BuildForPair(ctx, pairs[0].CaveAId, pairs[0].CaveBId, workingSrid);
        var pairPlan = await ExplainAsync(connection, pairParameters, "closest approach, one pair", pairSql);
        AssertReachesFeaturesByIndex(pairPlan, "closest approach, one pair");

        // Passages beneath one doline: the subject is a primary-key lookup, and the caves are found
        // from the doline's own window through the line-work indexes, never by reading either
        // table end to end whatever the number of caves in the installation.
        var (subjectSql, subjectParameters) = FeaturePassagesSql.BuildSubject(ctx, dolines[0].FeatureId);
        var subjectPlan = await ExplainAsync(connection, subjectParameters, "passages beneath, subject", subjectSql);
        AssertReachesFeaturesByIndex(subjectPlan, "passages beneath, subject");
        (await connection.QuerySingleOrDefaultAsync<FeaturePassagesSubjectRow>(subjectSql, subjectParameters))
            .ShouldNotBeNull("passages beneath: an outline the reader may see is a subject");

        var (passagesSql, passagesParameters) = FeaturePassagesSql.BuildPassages(
            ctx, dolines[0].FeatureId, FeaturePassagesLimits.DefaultDistanceM,
            FeaturePassagesLimits.MaxCaves + 1, FeaturePassagesLimits.MaxCandidates, workingSrid);
        var passagesPlan = await ExplainAsync(connection, passagesParameters, "passages beneath a doline", passagesSql);
        AssertReachesLineWorkByIndex(passagesPlan, "passages beneath a doline");

        var beneath = (await connection.QueryAsync<FeaturePassageRow>(passagesSql, passagesParameters)).ToList();
        beneath.Count.ShouldBeLessThanOrEqualTo(FeaturePassagesLimits.MaxCaves + 1,
            "passages beneath a doline: the query's own cap is one more than a page, so a cut is known to be a cut");
        beneath.Select(b => b.CaveId).Distinct().Count().ShouldBe(beneath.Count,
            "passages beneath a doline: one row per cave, never one per line");
    }

    /// <summary>
    /// A window query over line work or outlines must read the feature table through the plain
    /// geometry index — the whole-table GIST index, not the entrance-only partial one, which
    /// shares a prefix in its name and would satisfy a substring check while proving nothing
    /// about these kinds.
    /// </summary>
    private static void AssertReachesFeaturesByGeometryIndex(string plan, string label)
    {
        Regex.IsMatch(plan, @"Index Scan using ix_features_geom\b|Bitmap Index Scan on ix_features_geom\b").ShouldBeTrue(
            $"{label}: the window must be found through the geometry index on features");
        plan.ShouldNotContain("Seq Scan on features", Case.Insensitive,
            $"{label}: the window must never be answered by scanning the feature table");
    }

    /// <summary>
    /// The closest-approach window starts from the caves' default line work, and the planner has
    /// two sound ways in: the feature table's geometry index, or the centre-line table's own
    /// index followed by one id probe per line into the feature table. Which it takes depends on
    /// how much of all the line work the window holds — over this band, which holds most of it,
    /// walking the few thousand centre lines and stopping at the candidate cap is the cheaper
    /// plan, and statistics gathered from a randomly placed fixture can tip it either way. What
    /// must never happen is the window being answered by reading either table end to end, so
    /// that is what is pinned, together with proof that the feature table was reached through
    /// an index at all.
    /// </summary>
    private static void AssertReachesLineWorkByIndex(string plan, string label)
    {
        plan.ShouldNotContain("Seq Scan on features", Case.Insensitive,
            $"{label}: the window must never be answered by scanning the feature table");
        plan.ShouldNotContain("Seq Scan on centerlines", Case.Insensitive,
            $"{label}: the window must never be answered by scanning the centre-line table");
        Regex.IsMatch(plan, @"Index Scan using ix_features_geom\b|Bitmap Index Scan on ix_features_geom\b|Index Scan using pk_features\b")
            .ShouldBeTrue($"{label}: the line work must reach the feature table through its geometry index or its primary key");
    }

    /// <summary>
    /// A shared view's link, which anybody holding it can ask anything: the worst request it can
    /// be sent — the whole world, from the furthest zoom — timed against the same budget, that
    /// request's own statement pinned to compile nothing, and the two statements its entrance route
    /// sends — clusters and points — pinned like the workspace map's.
    /// </summary>
    /// <remarks>
    /// The world window is clipped to the view's own reach before anything is read, so its cost is
    /// the view's, however wide the window it was asked about. A quarter of the seeded caves are
    /// made public first, so the link's own narrowing — an entrance is drawn only when its cave is
    /// itself public — has rows to keep and rows to drop, and the probe it adds per row is real.
    /// The link asks no window-membership statement: that statement decides only which protected
    /// rows a window holds, and the link's audience holds none. The workspace map's use of it keeps
    /// its own pin.
    /// </remarks>
    private async Task AssertSharedLinkAsync(HttpClient owner, Guid ownerId, string settled)
    {
        const int publicCaves = CaveCount / 4;
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
        await db.Database.ExecuteSqlAsync($"""
            UPDATE features SET visibility = {(short)Visibility.Public}
            WHERE id IN (SELECT id FROM features
                         WHERE kind = {(short)FeatureKind.Cave} AND owner_user_id = {ownerId}
                           AND name LIKE 'Perf Cave %'
                         ORDER BY id LIMIT {publicCaves})
            """);
        await db.Database.ExecuteSqlRawAsync("ANALYZE features;");

        // A view over the whole seeded box, shared: its reach covers every seeded entrance.
        var created = await owner.PostAsJsonAsync("/api/v1/map-views/", new
        {
            name = $"Perf shared {Guid.NewGuid():N}"[..30],
            description = (string?)null,
            config = new
            {
                configVersion = 1,
                zoom = 6,
                center = new[] { (SeedWest + SeedEast) / 2, (SeedSouth + SeedNorth) / 2 },
                entrancesVisible = true,
                surfaceFeaturesVisible = false,
            },
            isHome = false,
            cavingGroupId = (Guid?)null,
            visibility = "private",
        });
        var createdPayload = await created.Content.ReadAsStringAsync();
        created.StatusCode.ShouldBe(HttpStatusCode.Created, createdPayload);
        var viewId = JsonNode.Parse(createdPayload)!["id"]!.GetValue<Guid>();
        var shared = await owner.PostAsync($"/api/v1/map-views/{viewId}/share", null);
        var sharedPayload = await shared.Content.ReadAsStringAsync();
        shared.StatusCode.ShouldBe(HttpStatusCode.OK, sharedPayload);
        var token = JsonNode.Parse(sharedPayload)!["shareToken"]!.GetValue<Guid>();

        using var anonymous = factory.CreateClient();
        var url = $"/api/v1/shared/views/{token}/cave-entrances?bbox=-180,-90,180,90&zoom=0";
        (await anonymous.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.OK, url);
        var stopwatch = Stopwatch.StartNew();
        var response = await anonymous.GetAsync(url);
        stopwatch.Stop();
        var measuredAt = LoadReading();
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        output.WriteLine(
            $"shared link, world window from zoom 0: {stopwatch.ElapsedMilliseconds} ms ({measuredAt})");
        stopwatch.ElapsedMilliseconds.ShouldBeLessThan(
            BudgetMs,
            $"the shared link's world window exceeded {BudgetMs}ms — {measuredAt}, {settled}");

        // Every entrance of a public cave, and nothing of the others.
        JsonNode.Parse(payload)!["features"]!.AsArray()
            .Sum(f => f!["properties"]!["count"]!.GetValue<int>())
            .ShouldBe(publicCaves * EntrancesPerCave);

        var connection = db.Database.GetDbConnection();
        var anyAccount = await AccessContextResolver.ResolveForAnyAccountAsync(db, CancellationToken.None);
        var viewport = new Bbox(West, South, East, North);

        // The request just timed, as the route builds it: the world clipped to the view's reach,
        // at the reach's lowest zoom.
        var reach = SharedViewReach.Around((SeedWest + SeedEast) / 2, (SeedSouth + SeedNorth) / 2, 6);
        var reached = reach.Clip(-180, -90, 180, 90).ShouldNotBeNull();
        var (worldSql, worldParameters, _) = MapSql.BuildClusters(
            FeatureAudienceSql.SharedLink(anyAccount, "f"),
            new Bbox(reached.West, reached.South, reached.East, reached.North),
            reach.LowestZoom,
            protectionGridMeters: 5000d,
            tag: null);
        // The link's audience walks no ancestors, so there is no bitmap probe for the setting to
        // replace and no control for it to be held to.
        await AssertPlannedAsSentAsync(
            connection, worldParameters, "shared link, world window", worldSql, MapSql.ClusterSettings,
            controlsBitmapProbes: false);

        var (clusterSql, clusterParameters, _) = MapSql.BuildClusters(
            FeatureAudienceSql.SharedLink(anyAccount, "f"), viewport, zoom: 9, protectionGridMeters: 5000d, tag: null);
        var clusters = await ExplainAsync(connection, clusterParameters, "shared link clusters", clusterSql, MapSql.ClusterSettings);
        AssertRidesEntranceIndex(clusters, "shared link clusters");
        AssertAncestorProbeIsIndexed(clusters, "shared link clusters");
        AssertCaveProbeIsIndexed(clusters, "shared link clusters");

        var points = await ExplainEfAsync(
            MapEndpoints.EntrancePointsQuery(
                db,
                FeatureAudienceSql.SharedLinkReadable(db, anyAccount).AsNoTracking(),
                viewport,
                [],
                tag: null,
                maxPoints: 10000),
            "shared link points");
        AssertRidesEntranceIndex(points, "shared link points");
        AssertCaveProbeIsIndexed(points, "shared link points");
    }

    /// <summary>
    /// A wide statement, explained as its route sends it — in one batch behind its planner
    /// settings — must carry no JIT compilation: compiling it cost more than running it, on every
    /// request. Under the bitmap setting its per-row probes must walk an index directly. The bare
    /// statement is explained too, as the control: it is what proves that the planner would do
    /// otherwise, so that each absence above is the setting's doing and not a plan that would have
    /// been chosen anyway.
    /// </summary>
    /// <remarks>
    /// Should a control ever fail, the planner no longer misjudges this statement that way (or the
    /// server cannot compile at all); the matching half then proves nothing, and whether the
    /// setting is still needed is worth asking.
    /// </remarks>
    private async Task AssertPlannedAsSentAsync(
        DbConnection connection, DynamicParameters parameters, string label, string sql,
        IReadOnlyList<string> settings, bool controlsBitmapProbes = true)
    {
        var sent = await ExplainAsync(connection, parameters, $"{label}, as sent", sql, settings);
        var bare = string.Join("\n", await connection.QueryAsync<string>($"EXPLAIN\n{sql}", parameters));

        if (settings.Contains(PlannerSql.WithoutJit))
        {
            sent.ShouldNotContain("JIT:", Case.Sensitive,
                $"{label}: the statement must be planned without JIT compilation as it is sent");
            bare.ShouldContain("JIT:", Case.Sensitive,
                $"{label}: the control — without the setting the planner must compile this statement, or "
                + "the check above passes for a reason that is not the setting");
        }

        if (settings.Contains(PlannerSql.WithoutBitmapScans))
        {
            sent.ShouldNotContain("Bitmap Heap Scan on features", Case.Insensitive,
                $"{label}: the per-row probes must walk the index directly as the statement is sent");
        }

        if (settings.Contains(PlannerSql.WithoutBitmapScans) && controlsBitmapProbes)
        {
            bare.ShouldContain("Bitmap Heap Scan on features", Case.Insensitive,
                $"{label}: the control — without the setting the planner must choose a bitmap probe, or "
                + "the check above passes for a reason that is not the setting");
        }
    }

    /// <summary>
    /// The link's public narrowing looks each entrance's cave up — through the entrance subtype
    /// row, then the cave's own row. Both must be key lookups; a scan of either table per entrance
    /// is the regression this guards.
    /// </summary>
    /// <remarks>
    /// Either id-keyed index on <c>cave_entrances</c> counts — its primary key, or the id+kind key
    /// the subtype's composite foreign key is served by — and the second half of the check is what
    /// keeps the first from passing on a plan that never reached the table at all.
    /// </remarks>
    private static void AssertCaveProbeIsIndexed(string plan, string label)
    {
        plan.ShouldNotContain("Seq Scan on cave_entrances", Case.Insensitive,
            $"{label}: an entrance's cave must be found by key, not by scanning every entrance");
        Regex.IsMatch(plan, @"Index (Only )?Scan using (pk_cave_entrances|ix_cave_entrances_id_kind) on cave_entrances")
            .ShouldBeTrue(
                $"{label}: the entrance's subtype row must be reached through an id-keyed index — and if "
                + "neither appears, the public narrowing never ran");
    }

    /// <summary>
    /// The filter's spatial condition and its nearest-first order, asked by somebody who owns none
    /// of the rows. The condition is one statement that prefilters on the geometry index over the
    /// question's reach — a sequential scan of a hundred thousand features to answer "within two
    /// kilometres of here" is the regression the plan pin catches. The order ranks the rows the
    /// filter kept, joined by id, so it has no index of its own to ride; its budget is the
    /// wall-clock one.
    /// </summary>
    private async Task AssertSpatialFilterStaysResponsiveAsync(string strangerEmail, Guid strangerId)
    {
        using var stranger = await AuthHelper.BearerClientAsync(factory, strangerEmail);
        var centreLon = (West + East) / 2;
        var centreLat = (South + North) / 2;
        var within = new ConditionNode(
            FeatureFilterFields.Position,
            FilterOp.Within,
            [new NumberValue(2000), new PointValue(centreLon, centreLat)]);
        var document = new FilterDocument { Scope = [new WorldScope("feature", within)] };
        var requests = new (string Name, FilterDocument Document, bool Count)[]
        {
            ("filter: within 2 km", document, true),
            ("filter: within 2 km, nearest first",
                document with { Sort = SortKey.Proximity, Anchor = new PointAnchor(centreLon, centreLat) }, true),
            ("filter: within 2 km, nearest first, uncounted",
                document with { Sort = SortKey.Proximity, Anchor = new PointAnchor(centreLon, centreLat) }, false),
        };

        foreach (var (name, asked, count) in requests)
        {
            var json = $$"""{"document":{{FilterDocument.Serialize(asked)}},"pageSize":25,"count":{{(count ? "true" : "false")}}}""";
            using var body = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            (await stranger.PostAsync("/api/v1/filters/query", body)).StatusCode.ShouldBe(HttpStatusCode.OK, name);
            using var again = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            var stopwatch = Stopwatch.StartNew();
            var response = await stranger.PostAsync("/api/v1/filters/query", again);
            stopwatch.Stop();
            response.StatusCode.ShouldBe(HttpStatusCode.OK, name);
            output.WriteLine($"{name}: {stopwatch.ElapsedMilliseconds} ms");
            stopwatch.ElapsedMilliseconds.ShouldBeLessThan(BudgetMs, $"{name} exceeded {BudgetMs}ms");
        }

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var ctx = new AccessContext(strangerId, false, [], []);
        var (sql, parameters) = SpatialConditionSql.Build(
            ctx,
            new WithinGeometry(new NetTopologySuite.Geometries.Point(centreLon, centreLat) { SRID = 4326 }, 2000),
            protectionGridMeters: 5000);
        var plan = await ExplainAsync(db.Database.GetDbConnection(), parameters, "spatial condition (guarded)", sql);
        plan.ShouldContain("ix_features_geom", Case.Insensitive,
            "the spatial condition must prefilter on a geometry index over the question's reach");
        plan.ShouldNotContain("Seq Scan on features", Case.Insensitive,
            "no path in the spatial condition may sequentially scan the feature table");
    }

    /// <summary>
    /// The two cave-scoped lookups a cave's survey statistics are computed over. Both splice the
    /// whole access walk over the feature table, and both are given a single cave id — so the
    /// feature row they need must be reached by its primary key, and the protection-root probe
    /// beside it by an index. A sequential scan of a hundred thousand features to answer a
    /// question about one cave is the regression this pins, and it is the shape that appears
    /// silently as an installation's feature table grows rather than at the moment it is written.
    /// </summary>
    /// <remarks>
    /// The seeded caves hold no survey models and no centerlines, so these plans are the ones the
    /// planner chooses for an empty result — which is why each pin also asserts that the feature
    /// lookup is <i>in</i> the plan. Without that half, a plan that never reached the feature
    /// table at all would satisfy "no sequential scan of features" while proving nothing.
    /// </remarks>
    private async Task AssertSurveySubstratePlansAsync(Guid strangerId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var connection = db.Database.GetDbConnection();

        var caveId = await connection.QuerySingleAsync<Guid>(
            $"SELECT id FROM features WHERE kind = {(short)FeatureKind.Cave} AND name LIKE 'Perf Cave %' LIMIT 1");

        // Not the owner and holding nothing: the caller for whom both arms of the access walk
        // actually run rather than short-circuiting on ownership.
        var ctx = new AccessContext(strangerId, false, [], []);

        // Both terms, because they are two statements: the one that leaves out the exact-location
        // arm is a different query for the planner, and a whole-network route asks it of every
        // cave page.
        foreach (var terms in new[] { LineWorkTerms.ExactPlacement, LineWorkTerms.ShapeOnly })
        {
            var (legSql, legParameters) = SurveySegmentSql.BuildForCave(ctx, caveId, terms);
            var legs = await ExplainAsync(connection, legParameters, $"survey leg substrate ({terms})", legSql);
            AssertReachesFeaturesByIndex(legs, $"survey leg substrate ({terms})");

            // The step that picks the one survey model answering for this cave is cave-scoped too,
            // and both of the tables it reads grow with the installation rather than with the cave.
            legs.ShouldNotContain("Seq Scan on survey_models", Case.Insensitive,
                "choosing which survey model answers must not scan every model in the installation");
            legs.ShouldNotContain("Seq Scan on centerlines", Case.Insensitive,
                "nor every centerline in it");

            var (sourceSql, sourceParameters) = CenterlineSegmentSql.BuildSourceQuery(ctx, caveId, terms);
            var source = await ExplainAsync(
                connection, sourceParameters, $"centerline substrate source ({terms})", sourceSql);
            AssertReachesFeaturesByIndex(source, $"centerline substrate source ({terms})");
        }
    }

    /// <summary>
    /// The two halves of a plan pin over a cave-scoped feature lookup: no sequential scan of the
    /// feature table, and evidence that the feature table was reached at all. The second half is
    /// what keeps the first from being satisfied by a plan that never got there.
    /// </summary>
    /// <remarks>
    /// Either of the two id-keyed indexes on <c>features</c> counts: the lookup that carries a
    /// kind rides the id+kind alternate key, one without a kind rides the primary key, and both
    /// are index probes on one row. Note that neither of them is the geometry index — a lookup by
    /// id has no geometry in it to index — so a plan pin phrased in terms of the GIST index would
    /// be pinning something these queries never touch.
    /// </remarks>
    private static void AssertReachesFeaturesByIndex(string plan, string label)
    {
        plan.ShouldNotContain("Seq Scan on features", Case.Insensitive,
            $"{label}: a question about one cave must never scan the whole feature table");

        (plan.Contains("ak_features_id_kind", StringComparison.OrdinalIgnoreCase)
                || plan.Contains("pk_features", StringComparison.OrdinalIgnoreCase))
            .ShouldBeTrue(
                $"{label}: the cave's own feature row must be reached through an id-keyed index — "
                + "and if neither appears, the plan never touched the feature table at all, which "
                + "would leave the assertion above satisfied while proving nothing");
    }

    /// <summary>The viewport as a bbox query argument (invariant — the API parses '.' decimals).</summary>
    private static string Viewport => FormattableString.Invariant($"{West},{South},{East},{North}");

    /// <summary>
    /// The access paths the entrance map layer depends on, pinned against the seeded 100k rows:
    /// <list type="number">
    /// <item>the bbox filter rides <c>ix_features_geom_entrances</c> — the partial GIST index
    /// whose <c>kind = 2</c> predicate keeps the hot layer off every other kind's rows — under
    /// both operators the two entrance paths use (<c>&amp;&amp;</c> for the clustered SQL,
    /// <c>ST_Intersects</c> for the point query);</item>
    /// <item>the security fragments stay filters on top of that index scan: adding them must
    /// not change the access path the unguarded bbox gets, and the exact-view rule's
    /// protection-root lookup must ride the primary key instead of re-scanning per row;</item>
    /// <item>a batched id lookup (how protection and DTO enrichment fetch rows after a layer
    /// query) rides the primary key, with the id set arriving as ONE native <c>uuid[]</c>
    /// parameter — expanded into per-element placeholders it was measured 50x slower.</item>
    /// </list>
    /// </summary>
    private async Task AssertEntranceLayerPlansAsync(Guid ownerId, Guid strangerId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var connection = db.Database.GetDbConnection();

        // Not the owner, in no caving group, holding no entries: visibility is carried
        // entirely by the read-time inheritance arm (the entrance rows are PRIVATE and
        // admit only through their cave), and the exact-view fragment's protection-root
        // lookup runs for real on every row the bbox returns — the work these pins are about.
        var ctx = new AccessContext(strangerId, false, [], []);

        // The caving group-id set must reach PostgreSQL as a single uuid[] placeholder. Dapper's
        // default handling of an array expands it into one placeholder per element, which
        // turns the ANY test into a per-row construct (measured 50x slower at this size).
        // Built as a pair, over one parameter set: this is the shape the entrance layer
        // itself uses, and the only one that can be spliced into a single statement.
        var (visibilitySql, _, _) = AccessSql.FeatureLayerFragments(ctx, "f");
        visibilitySql.ShouldContain("= ANY(@acc_caving_group_ids)", Case.Sensitive,
            "the visibility fragment must pass caving group ids as ONE uuid[] parameter");

        // Baseline: the bbox filter alone. Whatever plan this gets is the plan the guarded
        // query must keep — the security filter is allowed to cost rows, not access paths.
        var baselineParameters = new DynamicParameters();
        AddViewport(baselineParameters);
        var baseline = await ExplainAsync(connection, baselineParameters, "bbox only", """
            SELECT count(*)
            FROM features f
            WHERE f.kind = 2
              AND f.deleted_at IS NULL
              AND f.geom && ST_MakeEnvelope(@west, @south, @east, @north, 4326)
            """);
        AssertRidesEntranceIndex(baseline, "bbox only");

        // The clustered entrance layer, as the route sends it: the statement is built by the same
        // method the route calls, so a change to it is a change to what is explained here. The
        // candidate step carries the bbox (widened by one protection cell), the visibility
        // fragment, and the exact-view fragment deciding per row whether the coordinate is
        // counted as stored or snapped to the protection grid.
        var (clusterSql, clusterParameters, _) = MapSql.BuildClusters(
            ctx, new Bbox(West, South, East, North), zoom: 9, protectionGridMeters: 5000d, tag: null);
        var clusters = await ExplainAsync(connection, clusterParameters, "clusters (guarded)", clusterSql, MapSql.ClusterSettings);
        AssertRidesEntranceIndex(clusters, "clusters (guarded)");
        AssertAncestorProbeIsIndexed(clusters, "clusters (guarded)");

        // The owner's own country-wide clusters, the widest request the workspace map times: the
        // same statement, sent the same way, so it must compile nothing either.
        var ownerCtx = await AccessContextResolver.ResolveAsync(db, ownerId);
        var (countrySql, countryParameters, _) = MapSql.BuildClusters(
            ownerCtx, new Bbox(19.9, 43.5, 29.1, 48.1), zoom: 7, protectionGridMeters: 5000d, tag: null);
        await AssertPlannedAsSentAsync(connection, countryParameters, "clusters z7 (country)", countrySql, MapSql.ClusterSettings);

        // The point layer above the cluster zoom, as EF sends it: ST_Intersects for unprotected
        // rows, OR-ed with the ids of the protected rows whose shown position is in the window,
        // ordered and capped. Captured from the query the route builds (the same method), with
        // its own parameters, rather than written out again here.
        var pointsQuery = MapEndpoints.EntrancePointsQuery(
            db,
            db.Features.AsNoTracking().VisibleTo(ctx, db.Features, db.FeatureSetMembers),
            new Bbox(West, South, East, North),
            [Guid.NewGuid()],
            tag: null,
            maxPoints: 10000);
        output.WriteLine(pointsQuery.ToQueryString());
        var points = await ExplainEfAsync(pointsQuery, "points (guarded)");
        AssertRidesEntranceIndex(points, "points (guarded)");
        AssertAncestorProbeIsIndexed(points, "points (guarded)");

        // The protected members of a window, decided on the position each caller is shown: the
        // widened prefilter must still be answered by the entrance index.
        var (membersSql, membersParameters) = WindowMembershipSql.Build(
            ctx, West, South, East, North, 5000d, [FeatureKind.CaveEntrance]);
        var members = await ExplainAsync(connection, membersParameters, "window membership (guarded)", membersSql);
        AssertRidesEntranceIndex(members, "window membership (guarded)");
        AssertAncestorProbeIsIndexed(members, "window membership (guarded)");

        // Batched id lookup: the shape protection and DTO enrichment use after a layer query
        // has produced its rows. The id set is one uuid[] parameter, and 50 ids out of 100k
        // rows must be a primary-key lookup.
        var sampleIds = (await connection.QueryAsync<Guid>(
                "SELECT id FROM features WHERE kind = 2 AND owner_user_id = @owner LIMIT 50",
                new { owner = ownerId }))
            .ToArray();
        sampleIds.Length.ShouldBe(50);

        var idParameters = new DynamicParameters();
        idParameters.Add("ids", AccessSql.UuidArray(sampleIds));
        var batch = await ExplainAsync(connection, idParameters, "id batch", """
            SELECT f.id, f.ancestor_ids
            FROM features f
            WHERE f.id = ANY(@ids)
            """);
        batch.ShouldContain("pk_features", Case.Insensitive,
            "a batched id lookup must ride the primary key, not scan the feature table");
        batch.ShouldNotContain("Seq Scan on features", Case.Insensitive);

        // The clustered layer with a filter on: the filter arrives as the ids of the entrances it
        // selects and narrows the candidate step. Whether the planner then starts from the window
        // (the entrance index) or from the ids (the primary key), it must not scan the table, and
        // the exact-view walk must stay an index probe.
        var (filteredClusterSql, filteredClusterParameters, _) = MapSql.BuildClusters(
            ctx, new Bbox(West, South, East, North), zoom: 9, protectionGridMeters: 5000d, tag: null,
            onlyIds: sampleIds);
        var filteredClusters = await ExplainAsync(
            connection, filteredClusterParameters, "clusters (guarded, filtered)", filteredClusterSql);
        filteredClusters.ShouldNotContain("Seq Scan on features", Case.Insensitive,
            "clusters (guarded, filtered): a filter must narrow the window's entrances, not scan for them");
        AssertAncestorProbeIsIndexed(filteredClusters, "clusters (guarded, filtered)");

        // The point layer with a filter on, as EF sends it: a cave filter compiled by the feature
        // world (the registry's kind-and-region spelling), its cave arm reaching the entrances of
        // the caves it keeps — the shape every saved filter from the registry takes on the map.
        var surfaceFilters = scope.ServiceProvider.GetRequiredService<SurfaceFilters>();
        var caveFilter = new FilterDocument
        {
            Scope =
            [
                new WorldScope(FeatureFilterWorld.Key, new AllOfNode(
                [
                    new ConditionNode(FeatureFilterFields.Kind, FilterOp.Equals, [new IdValue("cave")]),
                    new ConditionNode(FeatureFilterFields.Region, FilterOp.Contains, [new TextValue("bihor")]),
                ])),
            ],
        };
        var narrowing = await surfaceFilters.ForAsync<Feature>(
            ctx, FeatureFilterWorld.Key, FilterToken.Encode(caveFilter), null, CancellationToken.None);
        narrowing.Refusal.ShouldBeNull();
        var filteredPointsQuery = MapEndpoints.EntrancePointsQuery(
            db,
            MapEndpoints.FilteredReadable(
                db.Features.AsNoTracking().VisibleTo(ctx, db.Features, db.FeatureSetMembers),
                narrowing.Narrowing!),
            new Bbox(West, South, East, North),
            [Guid.NewGuid()],
            tag: null,
            maxPoints: 10000);
        output.WriteLine(filteredPointsQuery.ToQueryString());
        var filteredPoints = await ExplainEfAsync(filteredPointsQuery, "points (guarded, filtered)");
        AssertRidesEntranceIndex(filteredPoints, "points (guarded, filtered)");
        AssertAncestorProbeIsIndexed(filteredPoints, "points (guarded, filtered)");

        // An entry-holding caller gets the full level-walk CASE instead of the lean
        // built-ins-only shape; its arms may cost rows, never access paths — the bbox
        // must keep riding the entrance index with the whole chain in place.
        var entryCtx = new AccessContext(strangerId, false, [Guid.NewGuid()],
        [
            new AccessEntrySnapshot(1, Guid.NewGuid(), null, null, AccessEffect.Deny,
                AccessDomain.Features, AccessAction.Read, AccessScopeKind.Object, Guid.NewGuid(), null, null, null),
            new AccessEntrySnapshot(2, Guid.NewGuid(), null, null, AccessEffect.Allow,
                AccessDomain.Features, AccessAction.Read, AccessScopeKind.Subtree, Guid.NewGuid(), null, null, null),
            new AccessEntrySnapshot(3, Guid.NewGuid(), null, null, AccessEffect.Allow,
                AccessDomain.Features, AccessAction.Read, AccessScopeKind.FeatureSet, null, Guid.NewGuid(), null, null),
            new AccessEntrySnapshot(4, Guid.NewGuid(), null, null, AccessEffect.Allow,
                AccessDomain.Features, AccessAction.Read, AccessScopeKind.All, null, null, null, null),
        ]);
        var (walkSql, walkParameters) = AccessSql.FeatureVisibleToFragment(entryCtx, "f");
        AddViewport(walkParameters);
        var walk = await ExplainAsync(connection, walkParameters, "points (guarded, entry-holding)", $"""
            SELECT count(*)
            FROM features f
            WHERE f.kind = 2
              AND f.deleted_at IS NULL
              AND ST_Intersects(f.geom, ST_MakeEnvelope(@west, @south, @east, @north, 4326))
              AND {walkSql}
            """);
        AssertRidesEntranceIndex(walk, "points (guarded, entry-holding)");
    }

    /// <summary>
    /// The main map statements as the ordinary member is sent them — the access context resolved
    /// the way every request resolves it, so the caving group, its grant and whatever the All Users
    /// group holds are all in it, and the full level walk runs rather than the lean shape a caller
    /// holding nothing gets. None of the rows are theirs, so no ownership arm short-circuits.
    /// </summary>
    private async Task AssertReaderPlansAsync(Guid memberId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var connection = db.Database.GetDbConnection();
        var ctx = await AccessContextResolver.ResolveAsync(db, memberId);
        ctx.CavingGroupIds.ShouldNotBeEmpty("the member must read through their caving group");
        ctx.Entries.ShouldContain(
            e => e.Effect == AccessEffect.Allow && e.ScopeKind == AccessScopeKind.Subtree,
            "the member must hold the caving group's grant, or the walk below is the lean shape");

        // Every seeded entrance must reach the member through the cascade, or the timings above
        // measured rows being turned away rather than a readable answer being built and capped.
        var readableEntrances = await db.Features.AsNoTracking()
            .VisibleTo(ctx, db.Features, db.FeatureSetMembers)
            .CountAsync(f => f.Kind == FeatureKind.CaveEntrance && f.OwnerUserId == seededOwnerId);
        output.WriteLine($"the member reads {readableEntrances} of {CaveCount * EntrancesPerCave} seeded entrances");
        readableEntrances.ShouldBe(CaveCount * EntrancesPerCave,
            "the member must read every seeded entrance without owning any");

        var viewport = new Bbox(West, South, East, North);
        var country = new Bbox(19.9, 43.5, 29.1, 48.1);

        var (countrySql, countryParameters, _) = MapSql.BuildClusters(
            ctx, country, zoom: 7, protectionGridMeters: 5000d, tag: null);
        await AssertPlannedAsSentAsync(connection, countryParameters, "member clusters z7 (country)", countrySql, MapSql.ClusterSettings);


        var (clusterSql, clusterParameters, _) = MapSql.BuildClusters(
            ctx, viewport, zoom: 9, protectionGridMeters: 5000d, tag: null);
        var clusters = await ExplainAsync(connection, clusterParameters, "member clusters", clusterSql, MapSql.ClusterSettings);
        AssertRidesEntranceIndex(clusters, "member clusters");
        AssertAncestorProbeIsIndexed(clusters, "member clusters");

        var (membersSql, membersParameters) = WindowMembershipSql.Build(
            ctx, West, South, East, North, 5000d, [FeatureKind.CaveEntrance]);
        var members = await ExplainAsync(connection, membersParameters, "member window membership", membersSql);
        AssertRidesEntranceIndex(members, "member window membership");

        var readable = db.Features.AsNoTracking().VisibleTo(ctx, db.Features, db.FeatureSetMembers);
        var points = await ExplainEfAsync(
            MapEndpoints.EntrancePointsQuery(db, readable, viewport, [Guid.NewGuid()], tag: null, maxPoints: 10000),
            "member points");
        AssertRidesEntranceIndex(points, "member points");
        AssertAncestorProbeIsIndexed(points, "member points");

        var layer = await ExplainEfAsync(
            MapEndpoints.FeatureLayerQuery(
                db, readable, viewport, [Guid.NewGuid()], [FeatureKind.CaveEntrance],
                featureTypeId: null, category: null, tag: null, maxPoints: 10000),
            "member features layer");
        AssertRidesEntranceIndex(layer, "member features layer");
        AssertAncestorProbeIsIndexed(layer, "member features layer");

        var (centerlineSql, centerlineParameters) = CenterlineMapSql.BuildIdsInView(ctx, viewport);
        var centerlines = await ExplainAsync(connection, centerlineParameters, "member centerlines in view", centerlineSql);
        centerlines.ShouldContain("ix_features_geom", Case.Insensitive,
            "member centerlines in view: the window must be found through the geometry index");
        centerlines.ShouldNotContain("Seq Scan on features", Case.Insensitive,
            "member centerlines in view: no path may sequentially scan the feature table");
        AssertAncestorProbeIsIndexed(centerlines, "member centerlines in view");

        // The overlay itself over the whole country, where every seeded survey is served and the cave
        // of each is asked about too.
        var (countryIdsSql, countryIdsParameters) = CenterlineMapSql.BuildIdsInView(ctx, country);
        var countryIds = (await connection.QueryAsync<Guid>(countryIdsSql, countryIdsParameters)).ToList();
        var (overlaySql, overlayParameters) = CenterlineMapSql.Build(
            ctx, country, detail: false, withZ: false, maxPaths: 100_000, gateActive: false, gatePaths: 0,
            simplifyToleranceDegrees: 0.001, countryIds);
        CenterlineMapSql.Settings.ShouldContain(PlannerSql.WithoutJit,
            "member centerlines z7 (country): the statement is sent without JIT compilation");
        await AssertPlannedAsSentAsync(
            connection, overlayParameters, "member centerlines z7 (country)", overlaySql, CenterlineMapSql.Settings);

        // The karst index's bulk totals over every seeded area at once: each area's contents are
        // found by the declared containment chain, which only the GIN index on the ancestor array
        // answers — never by scanning every feature once per area.
        var areaIds = (await connection.QueryAsync<Guid>(
                "SELECT id FROM features WHERE owner_user_id = @owner AND name LIKE 'Perf area %'",
                new { owner = seededOwnerId }))
            .ToArray();
        areaIds.Length.ShouldBe(AreaColumns * AreaRows);
        var sinkholeTypeId = await connection.QuerySingleAsync<long>(
            "SELECT id FROM feature_types WHERE code = @code", new { code = FeatureTypeSeeds.Sinkhole });
        var (totalsSql, totalsParameters) = KarstIndexWindowSql.BuildTotals(
            ctx, areaIds, sinkholeTypeId, toleranceDegrees: 360d / (256d * 128d));
        var totals = await ExplainAsync(
            connection, totalsParameters, "member karst index totals", totalsSql, KarstIndexWindowSql.TotalsSettings);
        totals.ShouldContain("ix_features_ancestor_ids", Case.Insensitive,
            "karst index totals: an area's contents must be found through the ancestor-array index");
        totals.ShouldNotContain("Seq Scan on features", Case.Insensitive,
            "karst index totals: no area may scan the whole feature table for its contents");
        await AssertPlannedAsSentAsync(
            connection, totalsParameters, "member karst index totals", totalsSql, KarstIndexWindowSql.TotalsSettings);
    }

    /// <summary>
    /// The statements behind the two country-wide layers that are neither clustered nor cut to a
    /// page — the cross-kind feature layer and the karst index — are sent without compilation, and
    /// answer every caller with the same rows as the bare statements do.
    /// </summary>
    /// <remarks>
    /// The rows are compared for the owner, a member who reads through a grant and a viewer who
    /// reads through visibility alone, because the access checks are the part of each statement the
    /// setting makes run differently. A share of the seeded rows is protected while they are
    /// compared: which protected row is in a window is decided by one of these statements.
    /// </remarks>
    private async Task AssertCountryLayersAsync(Guid ownerId, Guid memberId, Guid strangerId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var connection = db.Database.GetDbConnection();
        var country = new Bbox(19.9, 43.5, 29.1, 48.1);
        var areaTypeIds = (await connection.QueryAsync<long>(
            "SELECT id FROM feature_types WHERE code = ANY(@codes)",
            new { codes = new[] { FeatureTypeSeeds.KarstArea, FeatureTypeSeeds.Massif, FeatureTypeSeeds.Hill } })).ToArray();
        var sinkholeTypeId = await connection.QuerySingleAsync<long>(
            "SELECT id FROM feature_types WHERE code = @code", new { code = FeatureTypeSeeds.Sinkhole });

        // Written and undone rather than wrapped in a transaction: inside one the settings are left out,
        // and the two answers compared below would both be the bare statement's.
        const string protect = """
            UPDATE features SET location_protected = @on AND kind = 1, is_protected_effective = @on
            WHERE owner_user_id = @owner AND ancestor_ids && ARRAY(
                SELECT c.id FROM features c
                WHERE c.owner_user_id = @owner AND c.kind = 1 AND c.name LIKE 'Perf Cave %00')
            """;
        (await connection.ExecuteAsync(protect, new { on = true, owner = ownerId })).ShouldBeGreaterThan(EntrancesPerCave);
        try
        {
            foreach (var (caller, userId) in new[] { ("owner", ownerId), ("member", memberId), ("stranger", strangerId) })
            {
                var ctx = await AccessContextResolver.ResolveAsync(db, userId);
                IQueryable<FeatureLayerRow> Layer(IReadOnlyCollection<Guid> members) => MapEndpoints.FeatureLayerQuery(
                    db, db.Features.AsNoTracking().VisibleTo(ctx, db.Features, db.FeatureSetMembers),
                    country, members, [FeatureKind.CaveEntrance],
                    featureTypeId: null, category: null, tag: null, maxPoints: 10000);

                var (membersSql, membersParameters) = WindowMembershipSql.Build(
                    ctx, country.West, country.South, country.East, country.North, 5000d, [FeatureKind.CaveEntrance]);
                var bareMembers = (await connection.QueryAsync<Guid>(membersSql, membersParameters)).ToList();
                var areaIds = (await KarstIndexWindowSql.AreasAsync(
                    db, ctx, country.West, country.South, country.East, country.North, areaTypeIds, [], 1000,
                    CancellationToken.None)).Select(a => a.Id).ToArray();
                var (totalsSql, totalsParameters) = KarstIndexWindowSql.BuildTotals(ctx, areaIds, sinkholeTypeId, 0.01);
                var bareTotals = (await connection.QueryAsync<KarstIndexTotalsRow>(totalsSql, totalsParameters)).ToList();
                var bareLayer = (await Layer(bareMembers).ToListAsync()).Select(r => (r.Id, r.Name, r.IsProtectedEffective)).ToList();

                var sentMembers = await WindowMembershipSql.ProtectedMembersAsync(
                    db, ctx, country.West, country.South, country.East, country.North, 5000d,
                    [FeatureKind.CaveEntrance], CancellationToken.None);
                var sentTotals = await KarstIndexWindowSql.TotalsAsync(
                    db, ctx, areaIds, sinkholeTypeId, 0.01, CancellationToken.None);
                List<(Guid, string?, bool)> sentLayer;
                await using (await PlannerSql.WithoutJitAsync(db.Database, CancellationToken.None))
                {
                    sentLayer = [.. (await Layer(sentMembers).ToListAsync()).Select(r => (r.Id, r.Name, r.IsProtectedEffective))];
                }

                output.WriteLine(
                    $"country layers, as the {caller}: {sentMembers.Count} protected members, {sentLayer.Count} layer rows, "
                    + $"{areaIds.Length} areas holding {sentTotals.Sum(t => t.DepressionCount)} sinkholes");
                sentMembers.Order().ShouldBe(bareMembers.Order(), $"{caller}: the protected members of the country");
                sentLayer.ShouldBe(bareLayer, $"{caller}: the capped feature layer over the country");
                sentTotals.ShouldBe(bareTotals, $"{caller}: what the areas of the country add up to");
                sentTotals.Sum(t => t.DepressionCount).ShouldBePositive($"{caller}: the areas must hold something to add up");
                sentMembers.ShouldNotBeEmpty($"{caller}: some of the protected entrances must be in the window");
                sentLayer.Count.ShouldBe(10000, $"{caller}: the window must hold more rows than the layer returns");

                if (userId != memberId)
                {
                    continue;
                }

                await AssertPlannedAsSentAsync(
                    connection, membersParameters, "member country window entrances", membersSql, WindowMembershipSql.Settings);
                var bare = await ExplainEfAsync(Layer(bareMembers), "member features layer (country), bare");
                bare.ShouldContain("JIT:", Case.Sensitive,
                    "member features layer (country): the control — without the read scope the planner must compile "
                    + "this statement, or the check below passes for a reason that is not the setting");
                await using (await PlannerSql.WithoutJitAsync(db.Database, CancellationToken.None))
                {
                    var sent = await ExplainEfAsync(Layer(bareMembers), "member features layer (country), as sent");
                    sent.ShouldNotContain("JIT:", Case.Sensitive,
                        "member features layer (country): the statement must be planned without JIT compilation as it is sent");
                }
            }
        }
        finally
        {
            await connection.ExecuteAsync(protect, new { on = false, owner = ownerId });
        }
    }

    /// <summary>
    /// The filter's feature world with no condition at all — counted, and nearest a point first —
    /// timed for a caller who owns none of the rows; every figure over the budget is returned.
    /// </summary>
    /// <remarks>
    /// Every readable row answers an empty filter, so its count visits and probes all of them, and
    /// nearest first ranks a page out of all of them. Both once took longer than the client waits.
    /// </remarks>
    private async Task<IReadOnlyList<string>> TimeUnnarrowedFeatureWorldAsync(HttpClient http, string caller)
    {
        var everything = new FilterDocument { Scope = [new WorldScope(FeatureFilterWorld.Key)] };
        var nearest = everything with
        {
            Sort = SortKey.Proximity,
            Anchor = new PointAnchor((West + East) / 2, (South + North) / 2),
        };
        var slow = new List<string>();
        foreach (var (name, document) in new[] { ("filter: everything, counted", everything), ("filter: everything, nearest first, counted", nearest) })
        {
            var json = $$"""{"document":{{FilterDocument.Serialize(document)}},"pageSize":25,"count":true}""";
            using (var warmup = new StringContent(json, System.Text.Encoding.UTF8, "application/json"))
            {
                (await http.PostAsync("/api/v1/filters/query", warmup)).StatusCode.ShouldBe(HttpStatusCode.OK, $"{caller}: {name}");
            }

            using var body = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            var stopwatch = Stopwatch.StartNew();
            var response = await http.PostAsync("/api/v1/filters/query", body);
            stopwatch.Stop();
            var measuredAt = LoadReading();
            response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{caller}: {name}");
            var world = (await response.Content.ReadFromJsonAsync<JsonObject>())!["worlds"]![0]!;
            world["hits"]!.AsArray().Count.ShouldBe(25, $"{caller}: {name} must answer a whole page");
            world["total"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(
                CaveCount * EntrancesPerCave, $"{caller}: {name} must count every seeded entrance");
            output.WriteLine($"{name}, as the {caller}: {stopwatch.ElapsedMilliseconds} ms ({measuredAt})");
            if (stopwatch.ElapsedMilliseconds >= BudgetMs)
            {
                slow.Add($"{name}, as the {caller}: {stopwatch.ElapsedMilliseconds} ms ({measuredAt})");
            }
        }

        return slow;
    }

    /// <summary>
    /// The statements an unnarrowed feature read sends, as the ordinary member is sent them: the
    /// filter's feature world and the feature list share them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The readable set is visited whole by the count, and each row's ancestors probed. As sent —
    /// inside the read scope that switches JIT off — it must not be compiled; the bare statement is
    /// the control that the planner otherwise would, as for the cluster statement.
    /// </para>
    /// <para>
    /// The newest-first page must be read off the index over the order's own columns, so that it
    /// visits the rows of one page rather than every readable row and a sort.
    /// </para>
    /// <para>
    /// Nearest first takes the reach of the page's nearest readable, placeable rows along the
    /// geometry index's nearest-first walk, and then ranks only the rows inside that reach, found
    /// through the geometry index too: neither statement may scan the feature table.
    /// </para>
    /// <para>
    /// A wide window's protected members are looked up in the same scope, and that statement too
    /// is otherwise compiled.
    /// </para>
    /// </remarks>
    private async Task AssertUnnarrowedFeatureReadPlansAsync(Guid memberId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var ctx = await AccessContextResolver.ResolveAsync(db, memberId);
        var readable = db.Features.AsNoTracking().VisibleTo(ctx, db.Features, db.FeatureSetMembers);
        var connection = db.Database.GetDbConnection();
        var anchor = new NetTopologySuite.Geometries.Point((West + East) / 2, (South + North) / 2) { SRID = 4326 };
        var (windowSql, windowParameters) = WindowMembershipSql.Build(ctx, 19.9, 43.5, 29.1, 48.1, 5000d, null);

        var bareWalk = await ExplainEfAsync(readable.Select(f => f.Id), "member unnarrowed readable set, bare");
        bareWalk.ShouldContain("JIT:", Case.Sensitive,
            "member unnarrowed readable set: the control — without the read scope the planner must compile "
            + "this statement, or the check below passes for a reason that is not the setting");
        var bareWindow = await ExplainAsync(connection, windowParameters, "member country window members, bare", windowSql);
        bareWindow.ShouldContain("JIT:", Case.Sensitive,
            "member country window members: the control — without the read scope the planner must compile "
            + "this statement, or the check below passes for a reason that is not the setting");

        await using (await PlannerSql.WithoutJitAsync(db.Database, CancellationToken.None))
        {
            var walk = await ExplainEfAsync(readable.Select(f => f.Id), "member unnarrowed readable set, as sent");
            walk.ShouldNotContain("JIT:", Case.Sensitive,
                "member unnarrowed readable set: the count must be planned without JIT compilation as it is sent");
            AssertAncestorProbeIsIndexed(walk, "member unnarrowed readable set");

            var window = await ExplainAsync(connection, windowParameters, "member country window members, as sent", windowSql);
            window.ShouldNotContain("JIT:", Case.Sensitive,
                "member country window members: the statement must be planned without JIT compilation as it is sent");

            var page = await ExplainEfAsync(
                FeatureFilterWorld.NewestFirst(readable).Take(25), "member unnarrowed page, newest first");
            page.ShouldContain("ix_features_updated_at_id", Case.Insensitive,
                "member unnarrowed page: the newest-first page must be read off the index over its order");
            page.ShouldNotContain("Sort", Case.Sensitive,
                "member unnarrowed page: no sort of the readable set may stand in for the index");

            var (reachSql, reachParameters) = ProximityOrderSql.BuildReach(ctx, anchor, 25);
            var reachPlan = await ExplainAsync(connection, reachParameters, "member nearest-first reach", reachSql);
            reachPlan.ShouldContain("ix_features_geom", Case.Insensitive,
                "member nearest-first reach: the nearest rows must be walked along the geometry index");
            reachPlan.ShouldNotContain("Seq Scan on features", Case.Insensitive,
                "member nearest-first reach: no path may sequentially scan the feature table");

            var reach = await ProximityOrderSql.ReachOfNearestAsync(db, ctx, anchor, 25, CancellationToken.None);
            reach.ShouldNotBeNull("the member must read and place at least a page of rows near the seeded box");
            var (nearSql, nearParameters) = ProximityOrderSql.Build(ctx, anchor, reach);
            var near = await ExplainAsync(connection, nearParameters, "member nearest-first ranks in reach", nearSql);
            near.ShouldContain("ix_features_geom", Case.Insensitive,
                "member nearest-first ranks in reach: the rows in reach must be found through the geometry index");
            near.ShouldNotContain("Seq Scan on features", Case.Insensitive,
                "member nearest-first ranks in reach: no path may sequentially scan the feature table");
        }
    }

    /// <summary>
    /// The read-time visibility-inheritance arm (and the exact-view rule beside it) probe
    /// the ancestor rows once per candidate: <c>EXISTS(… WHERE anc.id = ANY(f.ancestor_ids))</c>.
    /// That probe must be an index probe — the plan prints its <c>Index Cond</c> — never a
    /// per-row scan of the feature table. With the probe index-served at 100k rows
    /// (~6 µs/row measured), `ancestor_ids` itself needs no GIN index: the array is only
    /// ever the argument of the probe, not the driving side of a lookup.
    /// </summary>
    private static void AssertAncestorProbeIsIndexed(string plan, string label)
    {
        // Two spellings of one probe: the SQL fragments look the ancestor array up as
        // `id = ANY (f.ancestor_ids)`, and EF walks the array with unnest and looks each element up
        // by key (`id = <alias>.value`). Either is a primary-key probe; what neither may be is the
        // containment form `ancestor_ids @> ARRAY[id]`, which no index answers.
        Regex.IsMatch(plan, @"Index Cond: \(id = (ANY \(f\.ancestor_ids\)|\w+\.value)\)").ShouldBeTrue(
            $"{label}: the visibility-inheritance EXISTS arm must probe ancestors through an "
            + "index, not scan for them");
    }

    private static void AssertRidesEntranceIndex(string plan, string label)
    {
        plan.ShouldContain("ix_features_geom_entrances", Case.Insensitive,
            $"{label}: the entrance bbox filter must use the partial GIST index on kind = 2, "
            + "not scan every feature");

        // Covers both the layer's own scan and the exact-view rule's protection-root lookup:
        // a sequential scan of `features` under either alias is the regression this guards.
        plan.ShouldNotContain("Seq Scan on features", Case.Insensitive,
            $"{label}: no path in the entrance layer may sequentially scan the feature table");
    }

    /// <summary>
    /// Waits, for a bounded while, for the machine to be quiet enough that the budgets above
    /// measure this code rather than whatever else the machine is doing — and returns what that
    /// wait came to, for the failure messages to carry.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The timed requests measure the machine as much as the code. The country-wide cluster read
    /// was measured at about 740 ms with nothing else running and at 1,050–1,100 ms beside another
    /// session's build: three whole integration runs went red on it in October 2026 and every one
    /// of them passed when the class was re-run on its own. So the class waits for the load to
    /// fall first, and every failure says what the load was when the figure was taken — a red at
    /// three per core is the machine's and a red at a tenth of that is the code's, and telling
    /// them apart no longer costs a re-run of the suite.
    /// </para>
    /// <para>
    /// A reading, never a retry: the measurement is still taken once and asserted once. Waiting
    /// for a quieter moment before starting makes the figure mean something; measuring again
    /// until one came in under the budget would hide the slow answer this exists to catch.
    /// </para>
    /// <para>
    /// The wait is bounded because the machine may simply stay busy, and a test that waits for
    /// quiet that never comes reports nothing at all. When the window runs out the figure is
    /// taken anyway and stands, with the load it was taken at beside it.
    /// </para>
    /// </remarks>
    private async Task<string> SettleAsync()
    {
        var waited = Stopwatch.StartNew();

        // A null reading — this platform publishes no load average — is not greater than the
        // threshold, so there is nothing to wait for and the loop ends at once.
        while (LoadPerCore() > QuietLoadPerCore && waited.Elapsed < SettleWindow)
        {
            await Task.Delay(SettlePoll);
        }

        // One interpolated string, because two of them added together are a string and no
        // longer carry the culture this has to be formatted in.
        var settled = Invariant(
            $"settled for {waited.Elapsed.TotalSeconds:0} s of at most {SettleWindow.TotalSeconds:0} s");
        output.WriteLine($"{settled}; measuring at {LoadReading()}");
        return settled;
    }

    /// <summary>The load the machine carried over the last minute, per core — where it says.</summary>
    /// <remarks>
    /// Linux publishes the three load averages as the first three words of <c>/proc/loadavg</c>.
    /// Windows, which this suite also runs on, publishes no equivalent, and nothing here is worth
    /// failing a test over: a reading that cannot be taken is reported as unknown and the budget
    /// is asserted without it.
    /// </remarks>
    private static double? LoadPerCore()
    {
        try
        {
            var averages = File.ReadAllText("/proc/loadavg")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return double.Parse(averages[0], CultureInfo.InvariantCulture) / Environment.ProcessorCount;
        }
        catch (Exception reading) when (
            reading is IOException or UnauthorizedAccessException or NotSupportedException
                or FormatException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>The load reading a failure message carries, in words.</summary>
    private static string LoadReading() =>
        LoadPerCore() is { } load
            ? Invariant($"load {load:0.00} per core across {Environment.ProcessorCount} of them")
            : "load unknown (this platform publishes no load average)";

    /// <summary>A measurement reads the same wherever it is taken; these figures are not text.</summary>
    private static string Invariant(FormattableString value) =>
        value.ToString(CultureInfo.InvariantCulture);

    private static void AddViewport(DynamicParameters parameters)
    {
        parameters.Add("west", West);
        parameters.Add("south", South);
        parameters.Add("east", East);
        parameters.Add("north", North);
    }

    /// <summary>
    /// Explains an EF query exactly as EF would send it: its own command, its own parameters,
    /// with only the EXPLAIN prefix added.
    /// </summary>
    private async Task<string> ExplainEfAsync<T>(IQueryable<T> query, string label)
    {
        await using var command = query.CreateDbCommand();
        command.CommandText = $"EXPLAIN (ANALYZE, BUFFERS)\n{command.CommandText}";
        if (command.Connection!.State != System.Data.ConnectionState.Open)
        {
            await command.Connection.OpenAsync();
        }

        var lines = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                lines.Add(reader.GetString(0));
            }
        }

        var plan = string.Join("\n", lines);
        output.WriteLine($"--- {label} ---");
        output.WriteLine(plan);
        return plan;
    }

    private async Task<string> ExplainAsync(
        DbConnection connection, DynamicParameters parameters, string label, string sql,
        IReadOnlyList<string>? settings = null)
    {
        var planLines = await PlannerSql.QueryAsync<string>(
            connection, $"EXPLAIN (ANALYZE, BUFFERS)\n{sql}", parameters, settings ?? [], CancellationToken.None);
        var plan = string.Join("\n", planLines);
        output.WriteLine($"--- {label} ---");
        output.WriteLine(plan);
        return plan;
    }

    /// <summary>
    /// Bulk-loads <see cref="CaveCount"/> caves with <see cref="EntrancesPerCave"/> entrances
    /// each, straight into the supertype tables. The feature write service is the only
    /// sanctioned mutator of the aggregate's derived state, but it is row-at-a-time by design;
    /// at 100k rows this test writes the same end state in one statement instead — so it must
    /// reproduce every invariant the service maintains, or the integrity verifier (which walks
    /// the whole of this class's database) would report this data as corrupt:
    /// primary containment edge per entrance, ancestor arrays and closure rows carrying self +
    /// the cave, effective protection, and the cave mirror (entrance count and the cave
    /// feature's representative point = its main entrance). Entrance rows are seeded
    /// PRIVATE under authenticated caves — the shape the read-time visibility cascade
    /// produces in real data, and the worst case for the inheritance arm these pins guard.
    /// </summary>
    private async Task SeedSyntheticAsync(Guid ownerId)
    {
        seededOwnerId = ownerId;
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

        var stopwatch = Stopwatch.StartNew();

        // The two id/geometry sets are MATERIALIZED so their volatile generators run exactly
        // once: every insert below must see the SAME uuids and the SAME points, and the cave
        // feature's geometry has to be byte-identical to its main entrance's.
        // Data-modifying CTEs all run once per statement and their foreign keys are checked
        // after it, so the six writes need no ordering between them.
        await db.Database.ExecuteSqlAsync($"""
            WITH cave_rows AS MATERIALIZED (
                SELECT gen_random_uuid() AS cave_id, g
                FROM generate_series(1, {CaveCount}) g
            ),
            entrance_rows AS MATERIALIZED (
                SELECT
                    gen_random_uuid() AS entrance_id,
                    c.cave_id,
                    e,
                    ST_SetSRID(
                        ST_MakePoint(
                            {SeedWest} + random() * {SeedEast - SeedWest},
                            {SeedSouth} + random() * {SeedNorth - SeedSouth}),
                        4326) AS geom
                FROM cave_rows c, generate_series(1, {EntrancesPerCave}) e
            ),
            cave_features AS (
                INSERT INTO features (
                    id, kind, category, name, geom, location_protected, is_protected_effective,
                    ancestor_ids, owner_user_id, visibility, created_at, updated_at)
                SELECT
                    c.cave_id,
                    {(short)FeatureKind.Cave},
                    {(short)FeatureCategory.Underground},
                    'Perf Cave ' || c.g,
                    main.geom,
                    false, false,
                    ARRAY[c.cave_id],
                    {ownerId},
                    {(short)Visibility.Authenticated},
                    now(), now()
                FROM cave_rows c
                JOIN entrance_rows main ON main.cave_id = c.cave_id AND main.e = 1
                RETURNING id
            ),
            cave_subtypes AS (
                INSERT INTO caves (
                    id, kind, cave_type_id, exploration_status, is_show_cave, entrance_count)
                SELECT
                    c.cave_id,
                    {(short)FeatureKind.Cave},
                    (SELECT id FROM cave_types WHERE code = 'cave'),
                    {(short)ExplorationStatus.Unknown},
                    false,
                    {EntrancesPerCave}
                FROM cave_rows c
                RETURNING id
            ),
            entrance_features AS (
                INSERT INTO features (
                    id, kind, category, geom, location_protected, is_protected_effective,
                    ancestor_ids, owner_user_id, visibility, created_at, updated_at)
                SELECT
                    r.entrance_id,
                    {(short)FeatureKind.CaveEntrance},
                    {(short)FeatureCategory.Surface},
                    r.geom,
                    false, false,
                    ARRAY[r.entrance_id, r.cave_id],
                    {ownerId},
                    {(short)Visibility.Private},
                    now(), now()
                FROM entrance_rows r
                RETURNING id
            ),
            entrance_subtypes AS (
                INSERT INTO cave_entrances (
                    id, kind, cave_feature_id, entrance_type_id, is_main, position_quality)
                SELECT
                    r.entrance_id,
                    {(short)FeatureKind.CaveEntrance},
                    r.cave_id,
                    (SELECT id FROM entrance_types WHERE code = 'natural'),
                    r.e = 1,
                    {(short)PositionQuality.Gps}
                FROM entrance_rows r
                RETURNING id
            ),
            primary_edges AS (
                INSERT INTO feature_hierarchy_edges (
                    parent_id, child_id, is_primary, created_at, updated_at)
                SELECT r.cave_id, r.entrance_id, true, now(), now()
                FROM entrance_rows r
                RETURNING id
            ),
            closure AS (
                INSERT INTO feature_ancestors (feature_id, ancestor_id)
                SELECT c.cave_id, c.cave_id FROM cave_rows c
                UNION ALL
                SELECT r.entrance_id, r.entrance_id FROM entrance_rows r
                UNION ALL
                SELECT r.entrance_id, r.cave_id FROM entrance_rows r
                RETURNING feature_id
            )
            SELECT count(*) FROM closure
            """);

        // One survey model per seeded cave, so the plan pins over the survey tables measure
        // something. They cannot otherwise: a pin forbidding a sequential scan of an EMPTY table
        // asserts nothing about scale — the planner is right to scan nothing sequentially, and
        // whether it says so depends on when autoanalyze last ran, which made the pin fail or
        // pass by luck. The point of those pins is that choosing one cave's survey must not walk
        // every survey in the installation, and only a populated table can show that.
        //
        // Every model points at the same stored file. The file is real enough to satisfy its
        // foreign keys (a document and one revision) and nothing here reads its bytes, because
        // what is being measured is which rows the planner visits, not what they contain.
        await db.Database.ExecuteSqlAsync(
            $$"""
            WITH doc AS (
                INSERT INTO documents (
                    id, title, metadata, owner_user_id, visibility, created_at, updated_at)
                VALUES (
                    gen_random_uuid(), 'Perf survey source', '{}', {{ownerId}},
                    {{(short)Visibility.Authenticated}}, now(), now())
                RETURNING id
            ),
            version AS (
                INSERT INTO document_versions (
                    id, document_id, version_number, is_current, created_at, updated_at)
                SELECT gen_random_uuid(), doc.id, 1, true, now(), now() FROM doc
                RETURNING id
            ),
            file AS (
                INSERT INTO files (
                    id, storage_path, original_name, mime_type, sha256, size_bytes,
                    document_version_id, kind, metadata, position_source, conversion,
                    text_extraction, direction_is_magnetic, orientation_quarter_turns,
                    created_at, updated_at)
                SELECT
                    gen_random_uuid(), 'perf/none', 'perf.3d', 'application/octet-stream',
                    repeat('0', 64), 0, version.id, {{(short)FileKind.Survey}}, '{}',
                    0, 0, 0, false, 0, now(), now()
                FROM version
                RETURNING id
            ),
            centerline_ids AS MATERIALIZED (
                SELECT gen_random_uuid() AS centerline_id, c.id AS cave_id, c.geom
                FROM features c
                WHERE c.kind = {{(short)FeatureKind.Cave}}
                  AND c.name LIKE 'Perf Cave %'
                  AND c.geom IS NOT NULL
            ),
            centerline_features AS (
                INSERT INTO features (
                    id, kind, category, name, geom, location_protected, is_protected_effective,
                    ancestor_ids, owner_user_id, visibility, created_at, updated_at)
                SELECT
                    ci.centerline_id, {{(short)FeatureKind.Centerline}},
                    {{(short)FeatureCategory.Underground}}, 'Perf centerline',
                    ST_Force3D(ST_Multi(ST_MakeLine(ci.geom, ST_Translate(ci.geom, 0.001, 0.001)))),
                    false, false,
                    ARRAY[ci.centerline_id, ci.cave_id],
                    {{ownerId}}, {{(short)Visibility.Authenticated}}, now(), now()
                FROM centerline_ids ci
                RETURNING id
            ),
            centerline_rows AS (
                INSERT INTO centerlines (
                    id, cave_feature_id, kind, is_default, skeleton, path_count, source, length_m)
                SELECT
                    ci.centerline_id, ci.cave_id, {{(short)FeatureKind.Centerline}}, true,
                    ST_Multi(ST_MakeLine(ci.geom, ST_Translate(ci.geom, 0.001, 0.001))), 1,
                    {{(short)CenterlineSource.Uploaded}}, 100
                FROM centerline_ids ci
                RETURNING id
            ),
            centerline_edges AS (
                INSERT INTO feature_hierarchy_edges (
                    parent_id, child_id, is_primary, created_at, updated_at)
                SELECT ci.cave_id, ci.centerline_id, true, now(), now()
                FROM centerline_ids ci
                RETURNING id
            ),
            centerline_closure AS (
                INSERT INTO feature_ancestors (feature_id, ancestor_id)
                SELECT ci.centerline_id, ci.centerline_id FROM centerline_ids ci
                UNION ALL
                SELECT ci.centerline_id, ci.cave_id FROM centerline_ids ci
                RETURNING feature_id
            )
            INSERT INTO survey_models (
                id, cave_feature_id, name, file_id, format, status,
                source_precision_lost, created_at, updated_at)
            SELECT
                gen_random_uuid(), f.id, 'Perf survey', file.id,
                {{(short)SurveyModelFormat.Survex3d}}, {{(short)SurveyModelStatus.Ready}},
                false, now(), now()
            FROM features f, file
            WHERE f.kind = {{(short)FeatureKind.Cave}}
              AND f.name LIKE 'Perf Cave %'
            """);

        // Karst areas tiling the seeded box, each holding sinkhole outlines declared under it, so
        // the karst index's bulk totals statement has areas to add up and contents to find by the
        // declared containment chain among every other feature. Depressions are seeded PRIVATE
        // under authenticated areas, the same worst case for the inheritance arm as the entrances.
        await db.Database.ExecuteSqlAsync($$"""
            WITH area_rows AS MATERIALIZED (
                SELECT gen_random_uuid() AS area_id, gx, gy,
                       {{SeedWest}} + gx * {{(SeedEast - SeedWest) / AreaColumns}} AS x0,
                       {{SeedSouth}} + gy * {{(SeedNorth - SeedSouth) / AreaRows}} AS y0
                FROM generate_series(0, {{AreaColumns - 1}}) gx, generate_series(0, {{AreaRows - 1}}) gy
            ),
            depression_rows AS MATERIALIZED (
                SELECT gen_random_uuid() AS depression_id, a.area_id,
                       ST_SetSRID(ST_Expand(ST_MakePoint(
                           a.x0 + random() * {{(SeedEast - SeedWest) / AreaColumns}},
                           a.y0 + random() * {{(SeedNorth - SeedSouth) / AreaRows}}), 0.0005), 4326) AS geom
                FROM area_rows a, generate_series(1, {{DepressionsPerArea}}) d
            ),
            area_features AS (
                INSERT INTO features (
                    id, kind, category, feature_type_id, name, geom, location_protected,
                    is_protected_effective, ancestor_ids, owner_user_id, visibility, created_at, updated_at)
                SELECT
                    a.area_id, {{(short)FeatureKind.Generic}}, {{(short)FeatureCategory.Surface}},
                    (SELECT id FROM feature_types WHERE code = {{FeatureTypeSeeds.KarstArea}}),
                    'Perf area ' || a.gx || '-' || a.gy,
                    ST_SetSRID(ST_MakeEnvelope(
                        a.x0, a.y0,
                        a.x0 + {{(SeedEast - SeedWest) / AreaColumns}},
                        a.y0 + {{(SeedNorth - SeedSouth) / AreaRows}}), 4326),
                    false, false, ARRAY[a.area_id], {{ownerId}}, {{(short)Visibility.Authenticated}}, now(), now()
                FROM area_rows a
                RETURNING id
            ),
            depression_features AS (
                INSERT INTO features (
                    id, kind, category, feature_type_id, geom, location_protected,
                    is_protected_effective, ancestor_ids, owner_user_id, visibility, created_at, updated_at)
                SELECT
                    d.depression_id, {{(short)FeatureKind.Generic}}, {{(short)FeatureCategory.Surface}},
                    (SELECT id FROM feature_types WHERE code = {{FeatureTypeSeeds.Sinkhole}}),
                    d.geom, false, false, ARRAY[d.depression_id, d.area_id], {{ownerId}},
                    {{(short)Visibility.Private}}, now(), now()
                FROM depression_rows d
                RETURNING id
            ),
            depression_edges AS (
                INSERT INTO feature_hierarchy_edges (parent_id, child_id, is_primary, created_at, updated_at)
                SELECT d.area_id, d.depression_id, true, now(), now() FROM depression_rows d
                RETURNING id
            )
            INSERT INTO feature_ancestors (feature_id, ancestor_id)
            SELECT a.area_id, a.area_id FROM area_rows a
            UNION ALL
            SELECT d.depression_id, d.depression_id FROM depression_rows d
            UNION ALL
            SELECT d.depression_id, d.area_id FROM depression_rows d
            """);

        // The band the doline-morphometry and closest-approach pins read. Everything is invented:
        // outlines are scaled, turned circles; each cave is one three-dimensional line of three
        // vertices with altitudes in the hundreds of metres, so the line work genuinely "has
        // altitudes" and neighbouring caves differ in height by tens of metres. Names start
        // "Perf band" so none of the statements above or the picks below that look for "Perf Cave"
        // or "Perf area" can land on these rows; they are owned by the same account, so the
        // cleanup removes them with everything else.
        await db.Database.ExecuteSqlAsync($$"""
            WITH band_area AS MATERIALIZED (
                SELECT gen_random_uuid() AS area_id
            ),
            doline_rows AS MATERIALIZED (
                SELECT gen_random_uuid() AS doline_id, a.area_id, q.d,
                       ST_SetSRID(ST_Translate(
                           ST_Rotate(
                               ST_Scale(ST_Buffer(ST_MakePoint(0, 0), q.radius, 4), 1, q.squash),
                               q.turn),
                           q.cx, q.cy), 4326) AS geom
                FROM band_area a,
                     (SELECT d,
                             0.0002 + random() * 0.0008 AS radius,
                             0.4 + random() * 0.6 AS squash,
                             random() * pi() AS turn,
                             {{BandWest}} + random() * {{BandEast - BandWest}} AS cx,
                             {{BandSouth}} + random() * {{BandNorth - BandSouth}} AS cy
                      FROM generate_series(1, {{BandDolines}}) d) q
            ),
            area_feature AS (
                INSERT INTO features (
                    id, kind, category, feature_type_id, name, geom, location_protected,
                    is_protected_effective, ancestor_ids, owner_user_id, visibility, created_at, updated_at)
                SELECT
                    a.area_id, {{(short)FeatureKind.Generic}}, {{(short)FeatureCategory.Surface}},
                    (SELECT id FROM feature_types WHERE code = {{FeatureTypeSeeds.KarstArea}}),
                    'Perf band area',
                    ST_SetSRID(ST_MakeEnvelope({{BandWest}}, {{BandSouth}}, {{BandEast}}, {{BandNorth}}), 4326),
                    false, false, ARRAY[a.area_id], {{ownerId}}, {{(short)Visibility.Authenticated}}, now(), now()
                FROM band_area a
                RETURNING id
            ),
            doline_features AS (
                INSERT INTO features (
                    id, kind, category, feature_type_id, name, geom, location_protected,
                    is_protected_effective, ancestor_ids, owner_user_id, visibility, created_at, updated_at)
                SELECT
                    d.doline_id, {{(short)FeatureKind.Generic}}, {{(short)FeatureCategory.Surface}},
                    (SELECT id FROM feature_types WHERE code = {{FeatureTypeSeeds.Sinkhole}}),
                    'Perf band doline ' || d.d, d.geom, false, false,
                    ARRAY[d.doline_id, d.area_id], {{ownerId}}, {{(short)Visibility.Private}}, now(), now()
                FROM doline_rows d
                RETURNING id
            ),
            doline_edges AS (
                INSERT INTO feature_hierarchy_edges (parent_id, child_id, is_primary, created_at, updated_at)
                SELECT d.area_id, d.doline_id, true, now(), now() FROM doline_rows d
                RETURNING id
            ),
            doline_closure AS (
                INSERT INTO feature_ancestors (feature_id, ancestor_id)
                SELECT a.area_id, a.area_id FROM band_area a
                UNION ALL
                SELECT d.doline_id, d.doline_id FROM doline_rows d
                UNION ALL
                SELECT d.doline_id, d.area_id FROM doline_rows d
                RETURNING feature_id
            ),
            cave_rows AS MATERIALIZED (
                SELECT gen_random_uuid() AS cave_id, gen_random_uuid() AS centerline_id, n,
                       ST_SetSRID(ST_MakeLine(ARRAY[
                           ST_MakePoint(x0, y0, z0),
                           ST_MakePoint(x0 + 0.0012, y0 + 0.0006, z0 + 10 + k1 * 20),
                           ST_MakePoint(x0 + 0.0018, y0 + 0.0014, z0 - k2 * 20)]), 4326) AS line
                FROM (SELECT (gx * {{BandCaveRows}} + gy + 1) AS n,
                             {{BandWest}} + gx * {{BandCaveSpacing}} AS x0,
                             {{BandSouth}} + gy * {{BandCaveSpacing}} AS y0,
                             300 + random() * 60 AS z0, random() AS k1, random() AS k2
                      FROM generate_series(0, {{BandCaveColumns - 1}}) gx,
                           generate_series(0, {{BandCaveRows - 1}}) gy) g
            ),
            cave_features AS (
                INSERT INTO features (
                    id, kind, category, name, geom, location_protected, is_protected_effective,
                    ancestor_ids, owner_user_id, visibility, created_at, updated_at)
                SELECT
                    c.cave_id, {{(short)FeatureKind.Cave}}, {{(short)FeatureCategory.Underground}},
                    'Perf band cave ' || c.n, ST_Force2D(ST_StartPoint(c.line)), false, false,
                    ARRAY[c.cave_id], {{ownerId}}, {{(short)Visibility.Authenticated}}, now(), now()
                FROM cave_rows c
                RETURNING id
            ),
            cave_subtypes AS (
                INSERT INTO caves (
                    id, kind, cave_type_id, exploration_status, is_show_cave, entrance_count)
                SELECT c.cave_id, {{(short)FeatureKind.Cave}},
                       (SELECT id FROM cave_types WHERE code = 'cave'),
                       {{(short)ExplorationStatus.Unknown}}, false, 0
                FROM cave_rows c
                RETURNING id
            ),
            line_features AS (
                INSERT INTO features (
                    id, kind, category, name, geom, location_protected, is_protected_effective,
                    ancestor_ids, owner_user_id, visibility, created_at, updated_at)
                SELECT
                    c.centerline_id, {{(short)FeatureKind.Centerline}}, {{(short)FeatureCategory.Underground}},
                    'Perf band centerline', ST_Multi(c.line), false, false,
                    ARRAY[c.centerline_id, c.cave_id], {{ownerId}}, {{(short)Visibility.Authenticated}},
                    now(), now()
                FROM cave_rows c
                RETURNING id
            ),
            line_rows AS (
                INSERT INTO centerlines (
                    id, cave_feature_id, kind, is_default, skeleton, path_count, source, length_m)
                SELECT c.centerline_id, c.cave_id, {{(short)FeatureKind.Centerline}}, true,
                       ST_Force2D(ST_Multi(c.line)), 1, {{(short)CenterlineSource.Uploaded}}, 100
                FROM cave_rows c
                RETURNING id
            ),
            line_edges AS (
                INSERT INTO feature_hierarchy_edges (parent_id, child_id, is_primary, created_at, updated_at)
                SELECT c.cave_id, c.centerline_id, true, now(), now() FROM cave_rows c
                RETURNING id
            )
            INSERT INTO feature_ancestors (feature_id, ancestor_id)
            SELECT c.cave_id, c.cave_id FROM cave_rows c
            UNION ALL
            SELECT c.centerline_id, c.centerline_id FROM cave_rows c
            UNION ALL
            SELECT c.centerline_id, c.cave_id FROM cave_rows c
            """);

        // Fresh bulk-loaded tables have no statistics yet (autoanalyze hasn't run) and the
        // planner picks pathological plans (measured 50x). Real databases are analyzed.
        await db.Database.ExecuteSqlRawAsync(
            "ANALYZE features; ANALYZE caves; ANALYZE cave_entrances; "
            + "ANALYZE feature_hierarchy_edges; ANALYZE feature_ancestors; "
            + "ANALYZE survey_models; ANALYZE centerlines; "
            + "ANALYZE access_entries; ANALYZE permission_group_members; ANALYZE feature_set_members;");

        output.WriteLine(
            $"seeded {CaveCount * EntrancesPerCave} entrance features under {CaveCount} caves "
            + $"in {stopwatch.ElapsedMilliseconds} ms");
    }

    /// <summary>
    /// What a caller pays, on every request, for rules written onto one row at a time.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Sharing a camp writes one rule onto each trip the camp gathered, so a club that has been
    /// lent three fortnight camps of forty trips holds a hundred and twenty such rules. Every
    /// one of them is read back on every request that camp's grantees make — the whole set the
    /// caller holds is loaded once, flattened into an id array per domain and action, and that
    /// array is spliced into every statement that lists trips: the list itself, the dashboard,
    /// the map, search, statistics, the leads board and the timeline.
    /// </para>
    /// <para>
    /// Two costs, measured separately because they are paid in different places: loading and
    /// materialising the rows (once per request) and carrying the array through the guard
    /// (once per statement). Both are logged; what is asserted is the durable property — the
    /// ids ride as ONE native uuid[] parameter, not as a hundred and twenty placeholders, and
    /// the guard's shape does not change with the size of the set.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task Rules_written_onto_single_trips_ride_one_array_into_every_trip_query()
    {
        const int TripCount = 2000;
        const int CampSize = 40;
        const int Camps = 3;

        var ownerId = await AuthHelper.CreateUserAsync(
            factory, GlobalRoles.Editor, $"cost-own-{Guid.NewGuid():N}@t.local");
        // Holds nothing anywhere except the rules the camps wrote: a Viewer, because the
        // seeded Editors ruleset reads trips at the all-scope and would carry no ids at all.
        var holderId = await AuthHelper.CreateUserAsync(
            factory, GlobalRoles.Viewer, $"cost-hold-{Guid.NewGuid():N}@t.local");
        var emptyHandedId = await AuthHelper.CreateUserAsync(
            factory, GlobalRoles.Viewer, $"cost-none-{Guid.NewGuid():N}@t.local");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var connection = db.Database.GetDbConnection();

        var tripIds = new List<Guid>(TripCount);
        for (var i = 0; i < TripCount; i++)
        {
            var trip = new TripLog
            {
                Title = $"Cost trip {i}",
                TripDate = new DateOnly(2026, 1, 1).AddDays(i % 365),
                OwnerUserId = ownerId,
                Visibility = Visibility.Private,
            };
            tripIds.Add(trip.Id);
            db.TripLogs.Add(trip);
        }

        for (var i = 0; i < Camps * CampSize; i++)
        {
            db.AccessEntries.Add(new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User,
                SubjectId = holderId,
                Effect = AccessEffect.Allow,
                Domain = AccessDomain.TripLogs,
                Actions = AccessAction.Read,
                ScopeKind = AccessScopeKind.Object,
                ScopeId = tripIds[i],
            });
        }

        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("ANALYZE trip_logs; ANALYZE access_entries;");

        var bare = await MeasureResolveAsync(db, emptyHandedId);
        var loaded = await MeasureResolveAsync(db, holderId);
        output.WriteLine(
            $"context resolve: holding nothing {bare} ms, holding {Camps * CampSize} "
            + $"object rules {loaded} ms");

        var bareCtx = await AccessContextResolver.ResolveAsync(db, emptyHandedId);
        var loadedCtx = await AccessContextResolver.ResolveAsync(db, holderId);
        loadedCtx.For(AccessDomain.TripLogs, AccessAction.Read).AllowObjectIds.Length
            .ShouldBe(Camps * CampSize, "every rule the camps wrote is carried into the filter");

        var (bareSql, bareParameters) = AccessSql.VisibleToFragment(bareCtx, AccessDomain.TripLogs, "t");
        var (loadedSql, loadedParameters) = AccessSql.VisibleToFragment(loadedCtx, AccessDomain.TripLogs, "t");

        loadedSql.ShouldContain("= ANY(@acc_r_allow_obj)", Case.Sensitive,
            "the ids must arrive as one native array parameter — expanded into a placeholder "
            + "each, the ANY test was measured 50x slower");

        // The set grows the array, never the statement. A caller holding one such rule and a
        // caller holding a hundred and twenty send PostgreSQL the same text, so the plan is
        // cached once and the ids are data. (The caller holding none sends a shorter one: the
        // guard drops to its lean shape when there is nothing to consult, which is the point
        // of that branch and not a regression.)
        var singleCtx = new AccessContext(holderId, false, [],
        [
            new AccessEntrySnapshot(1, null, AccessSubjectKind.User, holderId, AccessEffect.Allow,
                AccessDomain.TripLogs, AccessAction.Read, AccessScopeKind.Object, null, tripIds[0], null, null),
        ]);
        var (singleSql, _) = AccessSql.VisibleToFragment(singleCtx, AccessDomain.TripLogs, "t");
        loadedSql.Length.ShouldBe(singleSql.Length,
            "the statement's shape is the same whatever the set holds; only the array grows");

        var bareCount = $"SELECT count(*) FROM trip_logs t WHERE {bareSql}";
        var loadedCount = $"SELECT count(*) FROM trip_logs t WHERE {loadedSql}";
        await ExplainAsync(connection, bareParameters, "trips (guarded, no object rules)", bareCount);
        await ExplainAsync(
            connection, loadedParameters, $"trips (guarded, {Camps * CampSize} object rules)", loadedCount);

        var withoutMs = await MeasureQueryAsync(connection, bareParameters, bareCount);
        var withMs = await MeasureQueryAsync(connection, loadedParameters, loadedCount);
        output.WriteLine(
            $"trip count over {TripCount} rows: no object rules {withoutMs} ms, "
            + $"{Camps * CampSize} object rules {withMs} ms");
    }

    private static async Task<double> MeasureResolveAsync(SilexGisDbContext db, Guid userId)
    {
        await AccessContextResolver.ResolveAsync(db, userId);
        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < 10; i++)
        {
            await AccessContextResolver.ResolveAsync(db, userId);
        }

        return Math.Round(stopwatch.Elapsed.TotalMilliseconds / 10, 2);
    }

    private static async Task<double> MeasureQueryAsync(
        DbConnection connection, DynamicParameters parameters, string sql)
    {
        await connection.ExecuteScalarAsync<long>(sql, parameters);
        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < 10; i++)
        {
            await connection.ExecuteScalarAsync<long>(sql, parameters);
        }

        return Math.Round(stopwatch.Elapsed.TotalMilliseconds / 10, 2);
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    /// <summary>
    /// Removes the bulk-seeded rows again.
    ///
    /// <para>
    /// The tests of this class share one database, so whatever one leaves behind is queried by
    /// every test ordered after it. A hundred thousand extra entrances
    /// is enough to push ordinary reads past the command timeout: it was measured producing
    /// seventeen failures on surfaces nothing had touched, all of them timeouts wearing the
    /// costume of a server error, and each one passing on its own the moment it was re-run
    /// without this fixture present. Seeding at this volume is only affordable if it is undone.
    /// </para>
    /// <para>
    /// Deleted oldest-dependency-last and scoped to the owner this fixture created, so it can
    /// name nothing it did not insert. The count is checked afterwards rather than assumed,
    /// because a cleanup that silently removes less than it wrote reintroduces the same
    /// failure more slowly, and the next reader would have no reason to suspect it.
    /// </para>
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (seededOwnerId is not { } owner) return;

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

        foreach (var groupId in new[] { readerGroupId, federationGroupId }.OfType<Guid>())
        {
            await db.Database.ExecuteSqlAsync(
                $"DELETE FROM access_entries WHERE subject_kind = {(short)AccessSubjectKind.CavingGroup} AND subject_id = {groupId};");
            await db.Database.ExecuteSqlAsync($"DELETE FROM caving_group_memberships WHERE caving_group_id = {groupId};");
            await db.Database.ExecuteSqlAsync($"DELETE FROM caving_groups WHERE id = {groupId};");
        }

        // survey_models before files (it points at one), files before the versions and documents
        // that own them, and every feature-shaped table before features itself.
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM survey_models
            WHERE cave_feature_id IN (SELECT id FROM features WHERE owner_user_id = {owner});
            """);
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM files WHERE document_version_id IN (
                SELECT v.id FROM document_versions v
                JOIN documents d ON d.id = v.document_id
                WHERE d.owner_user_id = {owner});
            """);
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM document_versions
            WHERE document_id IN (SELECT id FROM documents WHERE owner_user_id = {owner});
            """);
        await db.Database.ExecuteSqlAsync($"DELETE FROM documents WHERE owner_user_id = {owner};");
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM centerlines
            WHERE id IN (SELECT id FROM features WHERE owner_user_id = {owner});
            """);
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM feature_ancestors
            WHERE feature_id IN (SELECT id FROM features WHERE owner_user_id = {owner})
               OR ancestor_id IN (SELECT id FROM features WHERE owner_user_id = {owner});
            """);
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM feature_hierarchy_edges
            WHERE parent_id IN (SELECT id FROM features WHERE owner_user_id = {owner})
               OR child_id IN (SELECT id FROM features WHERE owner_user_id = {owner});
            """);
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM cave_entrances
            WHERE id IN (SELECT id FROM features WHERE owner_user_id = {owner});
            """);
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM caves WHERE id IN (SELECT id FROM features WHERE owner_user_id = {owner});
            """);
        await db.Database.ExecuteSqlAsync($"DELETE FROM features WHERE owner_user_id = {owner};");

        // The planner is left holding statistics describing a table this fixture has just emptied
        // of its own rows; the classes that follow deserve figures that match what is there.
        await db.Database.ExecuteSqlRawAsync(
            "ANALYZE features; ANALYZE caves; ANALYZE cave_entrances; "
            + "ANALYZE feature_hierarchy_edges; ANALYZE feature_ancestors; "
            + "ANALYZE survey_models; ANALYZE centerlines;");

        var left = await db.Database
            .SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM features WHERE owner_user_id = {owner}")
            .SingleAsync();

        left.ShouldBe(0,
            $"{left} of this fixture's feature rows survived its own cleanup. Everything ordered "
            + "after it in this collection now queries a table carrying them, which is how a run "
            + "starts failing on surfaces nobody touched, with timeouts that read as server "
            + "errors and pass whenever the class is run on its own.");
        Dispose();
    }

    public void Dispose() => factory.Dispose();
}
