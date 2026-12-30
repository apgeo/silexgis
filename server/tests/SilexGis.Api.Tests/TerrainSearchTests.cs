// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MaxRev.Gdal.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetTopologySuite.Geometries;
using OSGeo.GDAL;
using OSGeo.OSR;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Features;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Terrain;
using SilexGis.Domain.Tests;
using SilexGis.Infrastructure.Analysis;
using SilexGis.Infrastructure.Import;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// Searches of the elevation for sinkholes and possible entrances: asked for, carried out on
/// made-up ground, reviewed, accepted into ordinary features and taken back — and what a list may
/// say of a sinkhole its reader may not place.
/// </summary>
/// <remarks>
/// The ground is generated: level, with three cones and one upright shaft whose places and depths
/// are known. The analysis program is stood in for by an exact method of the tests' own.
/// </remarks>
[Collection(RasterScratchCollection.Name)]
public sealed class TerrainSearchTests : IAsyncLifetime, IDisposable
{
    private const string Url = "/api/v1/terrain-searches";
    // On the middle line of the projected system outlines are measured in, where it measures true:
    // far from it, areas come out larger than the ground.
    private const double West = 27d;
    private const double North = -47d;

    // About a metre and three quarters on the ground.
    private const double Pixel = 0.000019;
    private const int Size = 240;

    // Column, row and radius of each hollow, in pixels.
    private static readonly (int Column, int Row, double Radius, double Depth) Deep = (70, 70, 18, 8);
    private static readonly (int Column, int Row, double Radius, double Depth) Middle = (160, 70, 16, 5);
    private static readonly (int Column, int Row, double Radius, double Depth) Shallow = (70, 160, 14, 3);
    private static readonly (int Column, int Row) Shaft = (160, 160);

    private readonly SilexGisApiFactory factory;
    private readonly FillingWhiteboxTools tools = new();
    private readonly string buildRoot;

    private HttpClient owner = null!;
    private HttpClient reviewer = null!;
    private HttpClient reader = null!;
    private HttpClient withoutTerrain = null!;
    private Guid reviewerId;
    private Guid buildId;
    private long sinkholeTypeId;
    private long karstAreaTypeId;

    public TerrainSearchTests(PostgresFixture postgres)
    {
        buildRoot = Path.Combine(TestScratch.Root, $"silexgis-search-{Guid.NewGuid():N}");
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?> { ["Terrain:BuildRoot"] = buildRoot },
            services =>
            {
                JobWorkers.RemoveFrom(services);
                services.Replace(ServiceDescriptor.Singleton<IWhiteboxTools>(tools));
            });
    }

    public async ValueTask InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"ts-own-{suffix}@t.local");
        // Viewers hold no grant to place a protected position. The reviewer may also create features.
        reviewerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"ts-rev-{suffix}@t.local");
        var readerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"ts-read-{suffix}@t.local");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"ts-dry-{suffix}@t.local");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            foreach (var id in new[] { ownerId, reviewerId, readerId })
            {
                db.AccessEntries.Add(Allow(id, AccessDomain.Terrain, AccessAction.Read));
            }

            db.AccessEntries.Add(Allow(reviewerId, AccessDomain.Features, AccessAction.Create));
            sinkholeTypeId = await db.FeatureTypes.Where(t => t.Code == FeatureTypeSeeds.Sinkhole).Select(t => t.Id).SingleAsync();
            karstAreaTypeId = await db.FeatureTypes.Where(t => t.Code == FeatureTypeSeeds.KarstArea).Select(t => t.Id).SingleAsync();

            // Every test here looks at the same ground, and a sinkhole an earlier one recorded there
            // for everybody would stand beside this one's candidates.
            await db.Features.Where(f => f.FeatureTypeId == sinkholeTypeId)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.Visibility, Visibility.Private));

            await db.TerrainBuilds.Where(b => b.IsActive)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.IsActive, false));
            var build = new TerrainBuild
            {
                Extent = Box(0, 0, Size, Size),
                RequestedMaxDepth = 13,
                Status = TerrainBuildStatus.Queued,
                Phase = TerrainBuildPhase.Pending,
                HeightDatum = TerrainHeightDatum.Orthometric,
                GeoidHeightM = 0,
                IsActive = true,
                SourceResolutionM = 1.5,
            };
            db.TerrainBuilds.Add(build);
            await db.SaveChangesAsync();
            buildId = build.Id;
        }

        await SeedGroundAsync();
        owner = await AuthHelper.BearerClientAsync(factory, $"ts-own-{suffix}@t.local");
        reviewer = await AuthHelper.BearerClientAsync(factory, $"ts-rev-{suffix}@t.local");
        reader = await AuthHelper.BearerClientAsync(factory, $"ts-read-{suffix}@t.local");
        withoutTerrain = await AuthHelper.BearerClientAsync(factory, $"ts-dry-{suffix}@t.local");
    }

    // ---------- who may ask, and over what ----------

    [Fact]
    public async Task Nobody_without_an_account_or_the_terrain_right_gets_an_answer()
    {
        using var anonymous = factory.CreateClient();
        var id = Guid.NewGuid();
        var run = Depressions(id);
        var named = new { candidateIds = new[] { id }, state = "rejected" };

        foreach (var (client, status) in new[]
        {
            (anonymous, HttpStatusCode.Unauthorized), (withoutTerrain, HttpStatusCode.Forbidden),
        })
        {
            (await client.GetAsync(Url)).StatusCode.ShouldBe(status);
            (await client.GetAsync($"{Url}/options?areaFeatureId={id}")).StatusCode.ShouldBe(status);
            (await client.GetAsync($"{Url}/{id}")).StatusCode.ShouldBe(status);
            (await client.GetAsync($"{Url}/{id}/candidates")).StatusCode.ShouldBe(status);
            (await client.PostAsJsonAsync(Url, run)).StatusCode.ShouldBe(status);
            (await client.PostAsJsonAsync($"{Url}/{id}/review", named)).StatusCode.ShouldBe(status);
            (await client.PostAsJsonAsync($"{Url}/{id}/accept", Accept(id))).StatusCode.ShouldBe(status);
            (await client.PostAsJsonAsync($"{Url}/{id}/undo", new { })).StatusCode.ShouldBe(status);
        }

        (await anonymous.DeleteAsync($"{Url}/{id}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await withoutTerrain.DeleteAsync($"{Url}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.GetAsync(Url)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_area_the_caller_may_not_place_and_settings_out_of_bounds_are_refused()
    {
        var hidden = await AreaAsync(locationProtected: true);
        var open = await AreaAsync();

        await StudyAreaRefusal.ShouldBeTheSharedRefusalAsync(
            await reviewer.PostAsJsonAsync(Url, Depressions(hidden)), "an area the caller may not place");
        await StudyAreaRefusal.ShouldBeTheSharedRefusalAsync(
            await reviewer.GetAsync($"{Url}/options?areaFeatureId={hidden}"), "an area the caller may not place");
        await StudyAreaRefusal.ShouldBeTheSharedRefusalAsync(
            await reviewer.PostAsJsonAsync(Url, Depressions(Guid.NewGuid())), "an area that does not exist");

        (await reviewer.PostAsJsonAsync(Url, Depressions(open, cell: 0.01))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await reviewer.PostAsJsonAsync(Url, Depressions(open, depth: 0))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var coarse = await reviewer.PostAsJsonAsync(Url, Entrances(open, cell: 5));
        coarse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        Code(await coarse.Content.ReadAsStringAsync()).ShouldBe("terrain_search.cell_too_coarse");

        tools.IsAvailable = false;
        var without = await reviewer.PostAsJsonAsync(Url, Depressions(open));
        without.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        Code(await without.Content.ReadAsStringAsync()).ShouldBe("terrain_search.analysis_unavailable");
        (await reviewer.GetFromJsonAsync<JsonElement>($"{Url}/options?areaFeatureId={open}"))
            .GetProperty("available").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Coarse_elevation_is_searched_for_sinkholes_with_a_warning_and_not_for_entrances()
    {
        var area = await AreaAsync();
        var fine = await reviewer.GetFromJsonAsync<JsonElement>($"{Url}/options?areaFeatureId={area}");
        fine.GetProperty("coarse").GetBoolean().ShouldBeFalse();
        fine.GetProperty("resolutionM").GetDouble().ShouldBeInRange(1.5, 2);
        Refusals(fine).ShouldBe([null, null]);

        await StateResolutionAsync(30);
        var coarse = await reviewer.GetFromJsonAsync<JsonElement>($"{Url}/options?areaFeatureId={area}");
        coarse.GetProperty("coarse").GetBoolean().ShouldBeTrue();
        coarse.GetProperty("resolutionM").GetDouble().ShouldBe(30);
        Refusals(coarse).ShouldBe([null, "too_coarse"]);
        var refused = await reviewer.PostAsJsonAsync(Url, Entrances(area));
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        Code(await refused.Content.ReadAsStringAsync()).ShouldBe("terrain_search.too_coarse");
        var id = await SearchAsync(reviewer, Depressions(area));
        var search = await reviewer.GetFromJsonAsync<JsonElement>($"{Url}/{id}");
        search.GetProperty("coarse").GetBoolean().ShouldBeTrue();
        search.GetProperty("resolutionM").GetDouble().ShouldBe(30);

        // Finely stored, but nobody has said how finely it was measured.
        await StateResolutionAsync(null);
        Refusals(await reviewer.GetFromJsonAsync<JsonElement>($"{Url}/options?areaFeatureId={area}"))
            .ShouldBe([null, "resolution_unknown"]);
        (await reviewer.PostAsJsonAsync(Url, Entrances(area))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_search_whose_asker_has_lost_the_terrain_right_or_whose_elevation_has_turned_coarse_fails_and_says_so()
    {
        var area = await AreaAsync();
        var entrances = await AskAsync(reviewer, Entrances(area));
        await StateResolutionAsync(30);
        await RunAsync(entrances, succeeds: false);
        (await reviewer.GetFromJsonAsync<JsonElement>($"{Url}/{entrances}")).GetProperty("errorCode").GetString()
            .ShouldBe("terrain_search.too_coarse");

        var id = await AskAsync(reviewer, Depressions(area));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.AccessEntries.Where(e => e.SubjectId == reviewerId && e.Domain == AccessDomain.Terrain).ExecuteDeleteAsync();
        }

        await RunAsync(id, succeeds: false);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var row = await db.TerrainSearches.SingleAsync(s => s.Id == id);
            row.Status.ShouldBe(TerrainSearchStatus.Failed);
            row.ErrorCode.ShouldBe("terrain_search.access_changed");
            (await db.TerrainCandidates.AnyAsync(c => c.TerrainSearchId == id)).ShouldBeFalse();
        }
    }

    // ---------- what is found, and who reads it ----------

    [Fact]
    public async Task The_hollows_of_the_ground_are_listed_the_deepest_first_for_their_asker_alone()
    {
        var area = await AreaAsync();
        var id = await SearchAsync(reviewer, Depressions(area));

        var search = await reviewer.GetFromJsonAsync<JsonElement>($"{Url}/{id}");
        search.GetProperty("status").GetString().ShouldBe("ready");
        search.GetProperty("terrainBuildId").GetGuid().ShouldBe(buildId);
        search.GetProperty("toolVersion").GetString().ShouldBe(FillingWhiteboxTools.FakeVersion);
        search.GetProperty("foundCount").GetInt32().ShouldBe(3);
        search.GetProperty("counts").GetProperty("new").GetInt32().ShouldBe(3);

        var candidates = await CandidatesAsync(reviewer, id);
        candidates.Select(c => c.GetProperty("number").GetInt32()).ShouldBe([1, 2, 3]);
        foreach (var (candidate, hollow) in candidates.Zip([Deep, Middle, Shallow]))
        {
            candidate.GetProperty("kind").GetString().ShouldBe("depression");
            candidate.GetProperty("state").GetString().ShouldBe("new");
            candidate.GetProperty("depthM").GetDouble().ShouldBe(hollow.Depth, 0.4);
            candidate.GetProperty("longitude").GetDouble().ShouldBe(Longitude(hollow.Column), Pixel * 2);
            candidate.GetProperty("latitude").GetDouble().ShouldBe(Latitude(hollow.Row), Pixel * 2);
            candidate.GetProperty("outline").GetProperty("type").GetString().ShouldBe("Polygon");
            candidate.GetProperty("touchesEdge").GetBoolean().ShouldBeFalse();
            candidate.GetProperty("score").ValueKind.ShouldBe(JsonValueKind.Null);
            candidate.GetProperty("recorded").GetArrayLength().ShouldBe(0);

            // The cones are round in pixels, and a pixel is narrower than it is tall. In level
            // ground the outline runs to the first cell that is level, so it lies outside the true
            // rim by up to a cell, and by up to the pixel the heights were read between.
            const double PixelM = Pixel * 111_320;
            const double Outside = 2 + PixelM;
            var tall = hollow.Radius * PixelM;
            var wide = tall * Math.Cos(47 * Math.PI / 180);
            candidate.GetProperty("areaM2").GetDouble()
                .ShouldBeInRange(Math.PI * tall * wide * 0.97, Math.PI * (tall + Outside) * (wide + Outside));
            candidate.GetProperty("longAxisM").GetDouble().ShouldBeInRange(1.97 * tall, 2 * (tall + Outside));
            candidate.GetProperty("shortAxisM").GetDouble().ShouldBeInRange(1.97 * wide, 2 * (wide + Outside));
        }

        // Nobody else is told it exists, in the same words as for one that does not.
        foreach (var path in new[] { "", "/candidates" })
        {
            var refused = await owner.GetAsync($"{Url}/{id}{path}");
            var missing = await owner.GetAsync($"{Url}/{Guid.NewGuid()}{path}");
            refused.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            Shape(await refused.Content.ReadAsStringAsync()).ShouldBe(Shape(await missing.Content.ReadAsStringAsync()));
        }

        (await owner.GetFromJsonAsync<JsonElement>(Url)).EnumerateArray()
            .Select(s => s.GetProperty("id").GetGuid()).ShouldNotContain(id);
        (await owner.PostAsJsonAsync($"{Url}/{id}/accept", Accept(Id(candidates[0])))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await owner.DeleteAsync($"{Url}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Thresholds narrow it, and a candidate is nobody's feature until it is accepted.
        var deepOnly = await SearchAsync(reviewer, Depressions(area, depth: 4));
        (await CandidatesAsync(reviewer, deepOnly)).Count.ShouldBe(2);
        (await SinkholesOfAsync(reviewerId)).ShouldBeEmpty();

        // Nothing is left of the files exchanged with the program.
        var exchanged = Path.Combine(buildRoot, "terrain-search");
        (Directory.Exists(exchanged) && Directory.EnumerateFileSystemEntries(exchanged).Any()).ShouldBeFalse();

        (await reviewer.DeleteAsync($"{Url}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await reviewer.GetAsync($"{Url}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ---------- a sinkhole the reader may not place ----------

    [Fact]
    public async Task A_hidden_sinkhole_shows_in_no_mark_no_count_no_missing_candidate_and_no_word_on_accepting()
    {
        var area = await AreaAsync();
        var bare = await SearchAsync(reviewer, Depressions(area));
        var before = await CandidatesAsync(reviewer, bare);

        // In the deepest one a sinkhole whose position is protected and one that is private to its
        // owner; in the middle one a sinkhole anybody may place.
        var guarded = await SinkholeAsync(Deep.Column, Deep.Row, locationProtected: true, visibility: "authenticated");
        var closed = await SinkholeAsync(Deep.Column + 2, Deep.Row, locationProtected: false, visibility: "private");
        var open = await SinkholeAsync(Middle.Column, Middle.Row, locationProtected: false, visibility: "authenticated");

        const string Azimuth = "longAxisAzimuthDegrees";
        // The list read again, and a search made afresh, are what they were but for the open one.
        var after = await CandidatesAsync(reviewer, bare);
        var again = await SearchAsync(reviewer, Depressions(area));
        var fresh = await CandidatesAsync(reviewer, again);
        after.Count.ShouldBe(before.Count);
        fresh.Count.ShouldBe(before.Count);
        for (var i = 0; i < before.Count; i++)
        {
            Without(after[i], "recorded").ShouldBe(Without(before[i], "recorded"));
            // The direction of a round hollow's longest side is worked out anew and differs beyond
            // the eighth decimal, on either side of north.
            Without(fresh[i], "recorded", "id", Azimuth).ShouldBe(Without(before[i], "recorded", "id", Azimuth));
            var turned = Math.Abs(fresh[i].GetProperty(Azimuth).GetDouble() - before[i].GetProperty(Azimuth).GetDouble());
            Math.Min(turned, 180 - turned).ShouldBeLessThan(1e-6);
        }

        foreach (var list in new[] { after, fresh })
        {
            Recorded(list[0]).ShouldBeEmpty();
            Recorded(list[1]).ShouldBe([open]);
            Recorded(list[2]).ShouldBeEmpty();
        }

        (await reviewer.GetFromJsonAsync<JsonElement>($"{Url}/{again}/candidates"))
            .GetProperty("recordedChecked").GetBoolean().ShouldBeTrue();

        // Their owner, over the same ground, is shown both. An editor reads what others keep to
        // themselves too, so sinkholes other tests accepted here may stand beside them.
        var shown = Recorded((await CandidatesAsync(owner, await SearchAsync(owner, Depressions(area))))[0]);
        shown.ShouldContain(guarded);
        shown.ShouldContain(closed);

        // Accepting over the hidden ones is answered exactly as accepting over untouched ground.
        var over = await reviewer.PostAsJsonAsync($"{Url}/{bare}/accept", Accept(Id(after[0])));
        var elsewhere = await reviewer.PostAsJsonAsync($"{Url}/{bare}/accept", Accept(Id(after[2])));
        over.StatusCode.ShouldBe(HttpStatusCode.OK);
        elsewhere.StatusCode.ShouldBe(HttpStatusCode.OK);
        var overBody = await over.Content.ReadFromJsonAsync<JsonElement>();
        var elsewhereBody = await elsewhere.Content.ReadFromJsonAsync<JsonElement>();
        overBody.GetProperty("changed").GetInt32().ShouldBe(1);
        elsewhereBody.GetProperty("changed").GetInt32().ShouldBe(1);
        overBody.EnumerateObject().Select(p => p.Name).ShouldBe(elsewhereBody.EnumerateObject().Select(p => p.Name));
        overBody.GetProperty("candidates")[0].EnumerateObject().Select(p => p.Name)
            .ShouldBe(elsewhereBody.GetProperty("candidates")[0].EnumerateObject().Select(p => p.Name));

        // And the reviewer's own new sinkhole is not reported to them as already recorded there.
        Recorded((await CandidatesAsync(reviewer, bare))[0]).ShouldBeEmpty();
    }

    // ---------- deciding ----------

    [Fact]
    public async Task Candidates_are_set_aside_and_put_back_by_their_asker()
    {
        var id = await SearchAsync(reviewer, Depressions(await AreaAsync()));
        var candidates = await CandidatesAsync(reviewer, id);

        var rejected = await PostAsync(reviewer, $"{Url}/{id}/review", new { candidateIds = new[] { Id(candidates[0]) }, state = "rejected" });
        rejected.GetProperty("changed").GetInt32().ShouldBe(1);
        rejected.GetProperty("candidates")[0].GetProperty("state").GetString().ShouldBe("rejected");
        rejected.GetProperty("candidates")[0].GetProperty("decidedAt").ValueKind.ShouldBe(JsonValueKind.String);
        var unsure = await PostAsync(reviewer, $"{Url}/{id}/review", new { candidateIds = new[] { Id(candidates[1]) }, state = "unsure" });
        var counts = unsure.GetProperty("search").GetProperty("counts");
        (counts.GetProperty("new").GetInt32(), counts.GetProperty("rejected").GetInt32(), counts.GetProperty("unsure").GetInt32())
            .ShouldBe((1, 1, 1));
        var back = await PostAsync(reviewer, $"{Url}/{id}/review", new { candidateIds = new[] { Id(candidates[0]) }, state = "new" });
        back.GetProperty("candidates")[0].GetProperty("decidedAt").ValueKind.ShouldBe(JsonValueKind.Null);

        // Accepting makes features and is asked for as such.
        (await reviewer.PostAsJsonAsync(
            $"{Url}/{id}/review", new { candidateIds = new[] { Id(candidates[0]) }, state = "accepted" }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await reviewer.PostAsJsonAsync($"{Url}/{id}/review", new { candidateIds = Array.Empty<Guid>(), state = "rejected" }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_accepted_candidate_is_an_ordinary_sinkhole_that_is_taken_back_alone_or_with_the_rest()
    {
        var id = await SearchAsync(reviewer, Depressions(await AreaAsync()));
        var candidates = await CandidatesAsync(reviewer, id);
        var ids = candidates.Select(Id).ToArray();

        (await PostAsync(reviewer, $"{Url}/{id}/accept", Accept(ids[0], ids[1]))).GetProperty("changed").GetInt32().ShouldBe(2);
        // Pressed twice, it makes nothing twice.
        (await PostAsync(reviewer, $"{Url}/{id}/accept", Accept(ids[0], ids[1]))).GetProperty("changed").GetInt32().ShouldBe(0);

        var made = await SinkholesOfAsync(reviewerId);
        made.Count.ShouldBe(2);
        var accepted = await CandidatesAsync(reviewer, id);
        var featureId = accepted[0].GetProperty("featureId").GetGuid();
        var sinkhole = (await reviewer.GetFromJsonAsync<JsonElement>($"/api/v1/features/{featureId}")).GetProperty("feature");
        sinkhole.GetProperty("visibility").GetString().ShouldBe("private");
        sinkhole.GetProperty("geometry").GetProperty("type").GetString().ShouldBe("Polygon");
        sinkhole.GetProperty("properties").GetProperty("depth_m").GetDouble()
            .ShouldBe(accepted[0].GetProperty("depthM").GetDouble(), 0.006);
        // Its measured shape is the candidate's: one statement measures both.
        (await reviewer.GetFromJsonAsync<JsonElement>($"/api/v1/features/{featureId}/morphometry"))
            .GetProperty("areaM2").GetDouble().ShouldBe(accepted[0].GetProperty("areaM2").GetDouble(), 0.01);
        (await reader.GetAsync($"/api/v1/features/{featureId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Filed as one import, which says where they came from.
        var batches = await BatchesAsync();
        var batch = batches.ShouldHaveSingleItem();
        batch.CreatedCount.ShouldBe(2);
        batch.Source.ShouldBe(ImportSource.TerrainSearch);
        (await reviewer.GetFromJsonAsync<JsonElement>($"/api/v1/import-batches/{batch.Id}"))
            .GetProperty("batch").GetProperty("source").GetString().ShouldBe("terrainSearch");

        // An accepted candidate is not rejected while its sinkhole stands.
        (await PostAsync(reviewer, $"{Url}/{id}/review", new { candidateIds = new[] { ids[0] }, state = "rejected" }))
            .GetProperty("changed").GetInt32().ShouldBe(0);

        // One taken back.
        var undone = await PostAsync(reviewer, $"{Url}/{id}/undo", new { candidateIds = new[] { ids[0] } });
        undone.GetProperty("changed").GetInt32().ShouldBe(1);
        undone.GetProperty("candidates")[0].GetProperty("state").GetString().ShouldBe("new");
        undone.GetProperty("search").GetProperty("canUndo").GetBoolean().ShouldBeTrue();
        (await SinkholesOfAsync(reviewerId)).Count.ShouldBe(1);
        (await reviewer.GetAsync($"/api/v1/features/{featureId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Another accepted joins the same import; then the import is undone from the imports page,
        // and the list follows.
        (await PostAsync(reviewer, $"{Url}/{id}/accept", Accept(ids[2]))).GetProperty("changed").GetInt32().ShouldBe(1);
        (await BatchesAsync()).Count.ShouldBe(1);
        (await reviewer.PostAsJsonAsync($"/api/v1/import-batches/{batch.Id}/revert", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SinkholesOfAsync(reviewerId)).ShouldBeEmpty();
        (await CandidatesAsync(reviewer, id)).ShouldAllBe(c => c.GetProperty("state").GetString() == "new");
        (await reviewer.GetFromJsonAsync<JsonElement>($"{Url}/{id}")).GetProperty("canUndo").GetBoolean().ShouldBeFalse();
        var nothing = await reviewer.PostAsJsonAsync($"{Url}/{id}/undo", new { });
        nothing.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        Code(await nothing.Content.ReadAsStringAsync()).ShouldBe("terrain_search.nothing_to_undo");

        // Accepted once more it is a new import, undone whole from the list itself.
        await PostAsync(reviewer, $"{Url}/{id}/accept", Accept(ids));
        (await BatchesAsync()).Count.ShouldBe(2);
        (await PostAsync(reviewer, $"{Url}/{id}/undo", new { })).GetProperty("changed").GetInt32().ShouldBe(3);
        (await SinkholesOfAsync(reviewerId)).ShouldBeEmpty();
        (await BatchesAsync()).ShouldAllBe(b => b.RevertedAt != null);

        // Taking the last one back alone closes its import too.
        await PostAsync(reviewer, $"{Url}/{id}/accept", Accept(ids[1]));
        await PostAsync(reviewer, $"{Url}/{id}/undo", new { candidateIds = new[] { ids[1] } });
        (await BatchesAsync()).ShouldAllBe(b => b.RevertedAt != null);

        // Deleting the search leaves what was made from it.
        await PostAsync(reviewer, $"{Url}/{id}/accept", Accept(ids[1]));
        (await reviewer.DeleteAsync($"{Url}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await SinkholesOfAsync(reviewerId)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_protected_sinkhole_keeps_no_figure_that_a_search_of_the_same_ground_would_find_it_by()
    {
        var id = await SearchAsync(reviewer, Depressions(await AreaAsync()));
        var candidates = await CandidatesAsync(reviewer, id);
        await PostAsync(reviewer, $"{Url}/{id}/accept", AcceptAs("authenticated", true, Id(candidates[1])));
        var featureId = (await CandidatesAsync(reviewer, id))[1].GetProperty("featureId").GetGuid();
        var figures = new[] { "depthM", "areaM2", "roundness", "score", "depth_m", "diameter_m" };

        // Whoever may read it and not place it learns that it was imported, by whom and when, and
        // is told nothing of what the search measured or which of its candidates it was.
        var read = (await FlowGround.OkAsync(reader.GetAsync($"/api/v1/features/{featureId}"))).GetProperty("feature");
        read.GetProperty("geometry").ValueKind.ShouldBe(JsonValueKind.Null);
        var told = await FlowGround.OkAsync(reader.GetAsync($"/api/v1/features/{featureId}/import-provenance"));
        told.GetProperty("sourceProperties").ValueKind.ShouldBe(JsonValueKind.Null);
        told.GetProperty("batch").GetProperty("source").GetString().ShouldBe("terrainSearch");

        // Whoever may place it is told which search and candidate, and no figure either.
        var mine = await FlowGround.OkAsync(reviewer.GetAsync($"/api/v1/features/{featureId}/import-provenance"));
        mine.GetProperty("sourceProperties").GetProperty("terrainSearchId").GetGuid().ShouldBe(id);
        mine.GetProperty("sourceProperties").GetProperty("candidate").GetInt32().ShouldBe(2);
        foreach (var figure in figures)
        {
            read.GetRawText().ShouldNotContain($"\"{figure}\"");
            told.GetRawText().ShouldNotContain($"\"{figure}\"");
            mine.GetRawText().ShouldNotContain($"\"{figure}\"");
        }

        await PostAsync(reviewer, $"{Url}/{id}/undo", new { });
    }

    [Fact]
    public async Task Accepting_needs_the_right_to_create_the_feature_and_an_account_whose_uploads_land_at_once()
    {
        var area = await AreaAsync();
        var readers = await SearchAsync(reader, Depressions(area));
        var refused = await reader.PostAsJsonAsync(
            $"{Url}/{readers}/accept", Accept(Id((await CandidatesAsync(reader, readers))[0])));
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        Code(await refused.Content.ReadAsStringAsync()).ShouldBe(CreateRules.ForbiddenCode);

        var id = await SearchAsync(reviewer, Depressions(area));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.Users.Where(u => u.Id == reviewerId).ExecuteUpdateAsync(s => s.SetProperty(u => u.UploadsNeedReview, true));
        }

        var candidate = Id((await CandidatesAsync(reviewer, id))[0]);
        var held = await reviewer.PostAsJsonAsync($"{Url}/{id}/accept", Accept(candidate));
        held.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        Code(await held.Content.ReadAsStringAsync()).ShouldBe("terrain_search.uploads_need_review");
        (await SinkholesOfAsync(reviewerId)).ShouldBeEmpty();
        // Setting aside creates nothing and stays open to them.
        (await PostAsync(reviewer, $"{Url}/{id}/review", new { candidateIds = new[] { candidate }, state = "unsure" }))
            .GetProperty("changed").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task Undoing_a_whole_search_takes_back_a_candidate_accepted_while_the_undo_was_waiting()
    {
        var id = await SearchAsync(reviewer, Depressions(await AreaAsync()));
        var ids = (await CandidatesAsync(reviewer, id)).Select(Id).ToArray();
        await PostAsync(reviewer, $"{Url}/{id}/accept", Accept(ids[0]));
        var batch = (await BatchesAsync()).ShouldHaveSingleItem();
        var late = await SinkholeAsync(Middle.Column, Middle.Row, locationProtected: false, visibility: "private");

        Task<HttpResponseMessage> undo;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // What accepting does, stopped between taking the import's row and being done with it.
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            await ImportBatchLockSql.LockAsync(db, [batch.Id], default);
            undo = reviewer.PostAsJsonAsync($"{Url}/{id}/undo", new { });
            await LockWaits.WaitAsync(factory, undo);
            db.ImportBatchItems.Add(new ImportBatchItem
            {
                ImportBatchId = batch.Id,
                FeatureId = late,
                Action = SilexGis.Domain.Import.ImportDecisionAction.Create,
            });
            var candidate = await db.TerrainCandidates.SingleAsync(c => c.Id == ids[1]);
            candidate.State = TerrainCandidateState.Accepted;
            candidate.FeatureId = late;
            candidate.ImportBatchId = batch.Id;
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        (await FlowGround.OkAsync(undo)).GetProperty("changed").GetInt32().ShouldBe(2);
        (await owner.GetAsync($"/api/v1/features/{late}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CandidatesAsync(reviewer, id)).ShouldAllBe(c => c.GetProperty("state").GetString() == "new");
    }

    // ---------- how many, and what is left of one whose area is gone ----------

    [Fact]
    public async Task An_account_has_so_many_searches_waiting_and_kept_and_two_requests_at_once_count_each_other()
    {
        var search = Depressions(await AreaAsync());
        await AskAsync(reviewer, search);
        await AskAsync(reviewer, search);

        var both = await Task.WhenAll(reviewer.PostAsJsonAsync(Url, search), reviewer.PostAsJsonAsync(Url, search));
        both.Select(r => r.StatusCode).Order().ShouldBe([HttpStatusCode.Accepted, HttpStatusCode.Conflict]);
        Code(await both.Single(r => r.StatusCode == HttpStatusCode.Conflict).Content.ReadAsStringAsync())
            .ShouldBe("terrain_search.too_many_waiting");
        await AskAsync(reader, search);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var one = await db.TerrainSearches.AsNoTracking().FirstAsync(s => s.RequestedByUserId == reviewerId);
            await db.TerrainSearches.Where(s => s.RequestedByUserId == reviewerId).ExecuteDeleteAsync();
            db.TerrainSearches.AddRange(Enumerable.Range(0, TerrainRunLimits.MaxKept).Select(_ => new TerrainSearch
            {
                Kind = one.Kind,
                AreaFeatureId = one.AreaFeatureId,
                CellMeters = one.CellMeters,
                Parameters = one.Parameters,
                RequestedByUserId = reviewerId,
                Status = TerrainSearchStatus.Failed,
            }));
            await db.SaveChangesAsync();
        }

        var full = await reviewer.PostAsJsonAsync(Url, search);
        full.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        Code(await full.Content.ReadAsStringAsync()).ShouldBe("terrain_search.too_many_kept");
        var oldest = (await reviewer.GetFromJsonAsync<JsonElement>(Url)).EnumerateArray().Last().GetProperty("id").GetGuid();
        (await reviewer.DeleteAsync($"{Url}/{oldest}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await AskAsync(reviewer, search);
    }

    [Fact]
    public async Task A_search_over_a_deleted_area_is_shown_to_its_asker_and_administrators_only_to_be_deleted()
    {
        var area = await AreaAsync();
        var id = await SearchAsync(reviewer, Depressions(area));
        var candidate = Id((await CandidatesAsync(reviewer, id))[0]);
        var name = $"ts-adm-{Guid.NewGuid():N}@t.local";
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, name);
        using var admin = await AuthHelper.BearerClientAsync(factory, name);

        // Only closed to them, it is not there, and nothing says why.
        await SetVisibilityAsync(Visibility.Private);
        (await ListedAsync(reviewer)).ShouldBeNull();
        Shape(await (await reviewer.GetAsync($"{Url}/{id}")).Content.ReadAsStringAsync())
            .ShouldBe(Shape(await (await reviewer.GetAsync($"{Url}/{Guid.NewGuid()}")).Content.ReadAsStringAsync()));
        await SetVisibilityAsync(Visibility.Authenticated);
        (await ListedAsync(reviewer)).ShouldNotBeNull().GetProperty("areaDeleted").GetBoolean().ShouldBeFalse();

        (await owner.DeleteAsync($"/api/v1/features/{area}")).IsSuccessStatusCode.ShouldBeTrue();

        foreach (var client in new[] { reviewer, admin })
        {
            foreach (var seen in new[]
            {
                (await ListedAsync(client)).ShouldNotBeNull(), await client.GetFromJsonAsync<JsonElement>($"{Url}/{id}"),
            })
            {
                seen.GetProperty("areaDeleted").GetBoolean().ShouldBeTrue();
                seen.GetProperty("areaName").ValueKind.ShouldBe(JsonValueKind.Null);
            }

            (await client.GetAsync($"{Url}/{id}/candidates")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await client.PostAsJsonAsync($"{Url}/{id}/accept", Accept(candidate))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        (await ListedAsync(owner)).ShouldBeNull();
        (await owner.GetAsync($"{Url}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reviewer.DeleteAsync($"{Url}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        async Task<JsonElement?> ListedAsync(HttpClient client)
        {
            var found = (await client.GetFromJsonAsync<JsonElement>(Url)).EnumerateArray()
                .Where(s => s.GetProperty("id").GetGuid() == id).ToList();
            return found.Count == 0 ? null : found[0];
        }

        async Task SetVisibilityAsync(Visibility visibility)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.Features.Where(f => f.Id == area).ExecuteUpdateAsync(s => s.SetProperty(f => f.Visibility, visibility));
        }
    }

    // ---------- entrances ----------

    [Fact]
    public async Task A_shaft_is_a_possible_entrance_with_its_score_in_parts_and_is_accepted_as_a_place_to_check()
    {
        var id = await SearchAsync(reviewer, Entrances(await AreaAsync()));

        var candidates = await CandidatesAsync(reviewer, id);
        var shaft = candidates.ShouldHaveSingleItem();
        shaft.GetProperty("kind").GetString().ShouldBe("pit");
        shaft.GetProperty("depthM").GetDouble().ShouldBe(9, 0.1);
        shaft.GetProperty("longitude").GetDouble().ShouldBe(Longitude(Shaft.Column), Pixel * 4);
        shaft.GetProperty("latitude").GetDouble().ShouldBe(Latitude(Shaft.Row), Pixel * 4);
        shaft.GetProperty("drainedM2").GetDouble().ShouldBeGreaterThan(0);
        var parts = new[] { "depthScore", "steepnessScore", "drainageScore" }
            .Select(name => shaft.GetProperty(name).GetDouble()).ToArray();
        parts.ShouldAllBe(p => p >= 0 && p <= 1);
        shaft.GetProperty("score").GetDouble().ShouldBe(100 * parts.Average(), 1e-6);

        await PostAsync(reviewer, $"{Url}/{id}/accept", Accept(Id(shaft)));
        var featureId = (await CandidatesAsync(reviewer, id))[0].GetProperty("featureId").GetGuid();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var made = await db.Features.SingleAsync(f => f.Id == featureId);
        made.Kind.ShouldBe(FeatureKind.Generic);
        made.Geom.ShouldBeOfType<Point>();
        (await db.FeatureTypes.Where(t => t.Id == made.FeatureTypeId).Select(t => t.Code).SingleAsync())
            .ShouldBe(FeatureTypeSeeds.ExplorationPoint);
        (await SinkholesOfAsync(reviewerId)).ShouldBeEmpty();
    }

    public async ValueTask DisposeAsync()
    {
        await factory.DisposeAsync();
        Dispose();
    }

    public void Dispose()
    {
        owner?.Dispose();
        reviewer?.Dispose();
        reader?.Dispose();
        withoutTerrain?.Dispose();
        if (Directory.Exists(buildRoot))
        {
            Directory.Delete(buildRoot, recursive: true);
        }
    }

    // ---------- requests ----------

    private static object Depressions(Guid area, double cell = 2, double depth = 1) => new
    {
        kind = "depressions",
        areaFeatureId = area,
        cellMeters = cell,
        parameters = new
        {
            minDepthM = depth, minAreaM2 = 150, maxAreaM2 = (double?)null, minRoundness = 0.3, minSideSteepnessDegrees = 0,
            minDropSteepnessDegrees = 0,
        },
    };

    private static object Entrances(Guid area, double cell = 2) => new
    {
        kind = "entrances",
        areaFeatureId = area,
        cellMeters = cell,
        parameters = new
        {
            minDepthM = 1.5, minAreaM2 = 8, maxAreaM2 = 400, minRoundness = 0, minSideSteepnessDegrees = 30,
            minDropSteepnessDegrees = 60,
        },
    };

    private static object Accept(params Guid[] ids) =>
        new { candidateIds = ids, visibility = "private", cavingGroupId = (Guid?)null, locationProtected = false };

    private static object AcceptAs(string visibility, bool locationProtected, params Guid[] ids) =>
        new { candidateIds = ids, visibility, cavingGroupId = (Guid?)null, locationProtected };

    private async Task<Guid> SearchAsync(HttpClient client, object request)
    {
        var id = await AskAsync(client, request);
        await RunAsync(id);
        return id;
    }

    private static async Task<Guid> AskAsync(HttpClient client, object request)
    {
        var asked = await client.PostAsJsonAsync(Url, request);
        var payload = await asked.Content.ReadAsStringAsync();
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, payload);
        var queued = JsonDocument.Parse(payload).RootElement;
        queued.GetProperty("status").GetString().ShouldBe("queued");
        return queued.GetProperty("id").GetGuid();
    }

    /// <summary>Carries the search's own queued job through, the way the terrain worker would.</summary>
    private async Task RunAsync(Guid searchId, bool succeeds = true)
    {
        var jobs = await QueuedJob.OfKindAsync(factory.Services, ProcessingJobKinds.TerrainSearch);
        var job = jobs.Single(j =>
            JsonSerializer.Deserialize<TerrainSearchPayload>(j.Payload, JsonSerializerOptions.Web)!.TerrainSearchId == searchId);
        if (succeeds)
        {
            await QueuedJob.RunAsync(factory.Services, job.Id);
        }
        else
        {
            // The queue's own reading of it: the failure is thrown on, with the row already marked.
            await Should.ThrowAsync<Exception>(() => QueuedJob.RunAsync(factory.Services, job.Id));
        }
    }

    private static async Task<List<JsonElement>> CandidatesAsync(HttpClient client, Guid id) =>
        [.. (await client.GetFromJsonAsync<JsonElement>($"{Url}/{id}/candidates")).GetProperty("candidates").EnumerateArray()];

    private static async Task<JsonElement> PostAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        return JsonDocument.Parse(payload).RootElement.Clone();
    }

    private static Guid Id(JsonElement candidate) => candidate.GetProperty("id").GetGuid();

    private static List<Guid> Recorded(JsonElement candidate) =>
        [.. candidate.GetProperty("recorded").EnumerateArray().Select(r => r.GetProperty("id").GetGuid())];

    private static string Without(JsonElement candidate, params string[] names) => string.Join(
        "|", candidate.EnumerateObject().Where(p => !names.Contains(p.Name)).Select(p => $"{p.Name}={p.Value.GetRawText()}"));

    private static List<string?> Refusals(JsonElement options) =>
        [.. options.GetProperty("starts").EnumerateArray().Select(s => s.GetProperty("refusal").GetString())];

    private static string Code(string payload) =>
        JsonDocument.Parse(payload).RootElement.GetProperty("code").GetString()!;

    private static string Shape(string payload) => string.Join(
        "|",
        JsonDocument.Parse(payload).RootElement.EnumerateObject()
            .Where(p => p.Name is not ("traceId" or "instance"))
            .Select(p => $"{p.Name}={p.Value}"));

    // ---------- the register and the ground ----------

    private static AccessEntry Allow(Guid userId, AccessDomain domain, AccessAction actions) => new()
    {
        SubjectKind = AccessSubjectKind.User,
        SubjectId = userId,
        Domain = domain,
        Actions = actions,
        Effect = AccessEffect.Allow,
        ScopeKind = AccessScopeKind.All,
    };

    private async Task<List<Guid>> SinkholesOfAsync(Guid userId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.Features.Where(f => f.OwnerUserId == userId && f.FeatureTypeId == sinkholeTypeId)
            .Select(f => f.Id).ToListAsync();
    }

    private async Task<List<ImportBatch>> BatchesAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.ImportBatches.AsNoTracking().Where(b => b.ConfirmedByUserId == reviewerId).ToListAsync();
    }

    private async Task StateResolutionAsync(double? metres)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await db.TerrainBuilds.Where(b => b.Id == buildId)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.SourceResolutionM, metres));
    }

    private Task<Guid> SinkholeAsync(int column, int row, bool locationProtected, string visibility) => FeatureAsync(
        sinkholeTypeId,
        new { type = "Point", coordinates = new[] { Longitude(column), Latitude(row) } },
        locationProtected,
        visibility);

    /// <summary>An area well inside the ground, holding every hollow.</summary>
    private Task<Guid> AreaAsync(bool locationProtected = false) => FeatureAsync(
        karstAreaTypeId,
        new
        {
            type = "Polygon",
            coordinates = new[] { Box(30, 30, 200, 200).Coordinates.Select(c => new[] { c.X, c.Y }).ToArray() },
        },
        locationProtected,
        "authenticated");

    private async Task<Guid> FeatureAsync(long featureTypeId, object geometry, bool locationProtected, string visibility)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/features", new
        {
            kind = "generic",
            name = $"Search {Guid.NewGuid():N}"[..24],
            featureTypeId,
            geometry,
            locationProtected,
            visibility,
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    private static double Longitude(int column) => West + ((column + 0.5) * Pixel);

    private static double Latitude(int row) => North - ((row + 0.5) * Pixel);

    private static Polygon Box(int left, int top, int right, int bottom) =>
        new GeometryFactory(new PrecisionModel(), 4326).CreatePolygon(
        [
            new Coordinate(West + (left * Pixel), North - (bottom * Pixel)),
            new Coordinate(West + (right * Pixel), North - (bottom * Pixel)),
            new Coordinate(West + (right * Pixel), North - (top * Pixel)),
            new Coordinate(West + (left * Pixel), North - (top * Pixel)),
            new Coordinate(West + (left * Pixel), North - (bottom * Pixel)),
        ]);

    private static float HeightAt(int column, int row)
    {
        var height = 400d;
        foreach (var hollow in new[] { Deep, Middle, Shallow })
        {
            height += InventedGround.Cone(column, row, hollow.Column, hollow.Row, hollow.Radius, hollow.Depth);
        }

        // Five pixels across and nine metres straight down: too small for the search for sinkholes.
        return (float)(Math.Abs(column - Shaft.Column) <= 2 && Math.Abs(row - Shaft.Row) <= 2 ? height - 9 : height);
    }

    private async Task SeedGroundAsync()
    {
        var directory = Path.Combine(buildRoot, buildId.ToString("N"), "prepared");
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "ground.tif");
        GdalBase.ConfigureAll();
        using (var dataset = Gdal.GetDriverByName("GTiff").Create(file, Size, Size, 1, DataType.GDT_Float32, null))
        {
            dataset.SetGeoTransform([West, Pixel, 0, North, 0, -Pixel]);
            using (var reference = new SpatialReference(""))
            {
                reference.ImportFromEPSG(4326);
                reference.ExportToWkt(out var wkt, null);
                dataset.SetProjection(wkt);
            }

            var pixels = new float[Size * Size];
            for (var row = 0; row < Size; row++)
            {
                for (var column = 0; column < Size; column++)
                {
                    pixels[(row * Size) + column] = HeightAt(column, row);
                }
            }

            using var band = dataset.GetRasterBand(1);
            band.SetNoDataValue(-9999);
            band.WriteRaster(0, 0, Size, Size, pixels, Size, Size, 0, 0);
            dataset.FlushCache();
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.TerrainBuildRasters.Add(new TerrainBuildRaster
        {
            TerrainBuildId = buildId,
            Path = file,
            Width = Size,
            Height = Size,
            PixelSizeDegrees = Pixel,
            Footprint = Box(0, 0, Size, Size),
            VoidValue = -9999,
            SizeBytes = new FileInfo(file).Length,
            DescribedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
    }
}
