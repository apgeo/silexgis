// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MaxRev.Gdal.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite.Geometries;
using OSGeo.GDAL;
using OSGeo.OSR;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Terrain;
using SilexGis.Domain.TestData;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.TestData;

namespace SilexGis.Api.Tests;

/// <summary>
/// Two things a run takes from outside its profile: the installation's terrain, which puts the
/// generated entrances on the real ground, and the language, which decides every word it writes.
/// </summary>
/// <remarks>
/// The terrain here is a tilted plane written by the test, so every expected height is arithmetic:
/// the elevation reader and the grid between its nodes both interpolate bilinearly, and a plane
/// survives both exactly.
/// </remarks>
public sealed class TestDataLanguageAndTerrainTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Base = "/api/v1/admin/test-data";

    private const double West = 22.15;
    private const double North = 47.12;
    private const double Pixel = 0.002;
    private const int Columns = 250;
    private const int Rows = 170;

    private readonly SilexGisApiFactory factory;
    private readonly string buildRoot;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private HttpClient admin = null!;

    public TestDataLanguageAndTerrainTests(PostgresFixture postgres)
    {
        buildRoot = Path.Combine(TestScratch.Root, $"silexgis-tdterrain-{Guid.NewGuid():N}");
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?> { ["Terrain:BuildRoot"] = buildRoot },
            JobWorkers.RemoveFrom);
    }

    public async ValueTask InitializeAsync()
    {
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"tdl-admin-{suffix}@t.local");
        admin = await AuthHelper.BearerClientAsync(factory, $"tdl-admin-{suffix}@t.local");
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        factory.Dispose();
        try
        {
            if (Directory.Exists(buildRoot))
            {
                Directory.Delete(buildRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // Scratch space; a file still held open is cleaned with the rest of the scratch root.
        }
    }

    /// <summary>The plane's height at a point: rising eastwards and southwards.</summary>
    private static double PlaneAt(double lon, double lat) => 350 + (1500 * (lon - West)) + (800 * (North - lat));

    [Fact]
    public async Task With_a_terrain_build_the_caves_stand_on_its_ground_and_the_run_says_so()
    {
        var buildId = await SeedActiveBuildAsync();

        // The grid the planner is given matches the terrain at its nodes.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var region = TestDataRegions.Find("padurea-craiului")!;
            var ground = await TestDataTerrainReader.ReadAsync(
                scope.ServiceProvider.GetRequiredService<SilexGis.Infrastructure.Terrain.TerrainRasterIndex>(),
                scope.ServiceProvider.GetRequiredService<IDemSampleService>(),
                1,
                [region, TestDataRegions.Find("bucegi")!],
                CancellationToken.None);
            ground.MeasuredRegions.ShouldBe(["padurea-craiului"], "a region the terrain does not cover keeps the invented surface");
            ground.HeightAt(region, 22.40, 46.95).ShouldBe(PlaneAt(22.40, 46.95), 0.05);
        }

        var profile = new
        {
            seed = 4242,
            regions = new[] { "padurea-craiului" },
            caves = new { count = 12 },
            people = new { clubs = 1, organisations = 0, cavers = 4, accounts = 1 },
            timeline = new { trips = 6, expeditionYears = 0 },
            documents = new { photosPerCaveMax = 0, documentsPerCaveMax = 0, tripReportPercent = 0 },
            geodata = new { geofiles = 1, georeferencedMaps = 1, cavePlans = 0, stagedImports = 0, surveyUploads = 0, pointClouds = 0, recordings = 0, syncSets = 0, terrainBuild = false },
        };
        var runId = await StartAndRunAsync(profile);
        var run = await admin.GetFromJsonAsync<JsonElement>($"{Base}/runs/{runId}");
        var notes = run.GetProperty("notes").EnumerateArray().Select(n => n.GetString()).ToList();
        notes.ShouldContain(TestDataNotes.WithCount(TestDataNotes.TerrainElevations, 1));
        notes.ShouldNotContain(TestDataNotes.InventedElevations);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var features = await RunRowsAsync(db, runId, "features");
            var entrances = await db.CaveEntrances.AsNoTracking()
                .Where(e => features.Contains(e.Id))
                .Join(db.Features, e => e.Id, f => f.Id, (e, f) => new { e.Altitude, f.Geom })
                .ToListAsync();
            entrances.Count.ShouldBeGreaterThanOrEqualTo(12);
            foreach (var entrance in entrances)
            {
                var point = (Point)entrance.Geom!;
                ((double)entrance.Altitude!.Value).ShouldBe(PlaneAt(point.X, point.Y), 0.1, $"{point.X},{point.Y}");
            }
        }

        await RemoveAsync(runId);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.TerrainBuilds.CountAsync(b => b.Id == buildId)).ShouldBe(1, "the installation's own terrain build is not the run's to remove");
        }
    }

    [Fact]
    public async Task An_english_run_writes_english_and_removal_takes_it_all_back()
    {
        var profile = new
        {
            seed = 5151,
            locale = "en",
            caves = new { count = 18 },
            people = new { clubs = 2, organisations = 1, cavers = 16, accounts = 6 },
            timeline = new { trips = 30, expeditionYears = 1 },
            documents = new { photosPerCaveMax = 1, documentsPerCaveMax = 1, tripReportPercent = 20, photoWidth = 240 },
            geodata = new { geofiles = 2, georeferencedMaps = 2, cavePlans = 1, stagedImports = 0, surveyUploads = 1, pointClouds = 0, recordings = 1, syncSets = 1, terrainBuild = false },
            realism = new { backdateTimestamps = true, edgeCases = false },
        };
        var runId = await StartAndRunAsync(profile);
        var run = await admin.GetFromJsonAsync<JsonElement>($"{Base}/runs/{runId}");
        run.GetProperty("notes").EnumerateArray().Select(n => n.GetString()).ShouldContain(TestDataNotes.InventedElevations);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var features = await RunRowsAsync(db, runId, "features");
            var named = await db.Features.IgnoreQueryFilters().AsNoTracking()
                .Where(f => features.Contains(f.Id))
                .Select(f => new { f.Name, f.Description })
                .ToListAsync();
            named.Count.ShouldBeGreaterThan(18);
            var englishRegions = TestDataPackEn.Instance.Regions.Select(r => r.Code).ToHashSet();

            var texts = named.SelectMany(f => new[] { f.Name, f.Description })
                .Concat(await TitlesAsync(db, runId))
                .OfType<string>()
                .ToList();
            texts.ShouldNotBeEmpty();
            texts.Where(HasRomanianLetters).ShouldBeEmpty("an English run writes no Romanian");
            texts.ShouldContain(t => t.Contains(TestDataPackEn.Instance.Footer("testgenerated"), StringComparison.Ordinal));

            var plan = TestDataPlanner.Plan(TestDataProfile.FromJson(JsonSerializer.Serialize(profile, JsonSerializerOptions.Web)));
            plan.Caves.ShouldAllBe(c => englishRegions.Contains(c.RegionCode));
        }

        await RemoveAsync(runId);
    }

    private static bool HasRomanianLetters(string text) => text.IndexOfAny(['ș', 'ț', 'ă', 'Ș', 'Ț', 'Ă', 'ş', 'ţ']) >= 0;

    private static async Task<List<string?>> TitlesAsync(SilexGisDbContext db, Guid runId)
    {
        var trips = await RunRowsAsync(db, runId, "trip_logs");
        var clubs = await RunRowsAsync(db, runId, "caving_groups");
        var documents = await RunRowsAsync(db, runId, "documents");
        var titles = new List<string?>();
        titles.AddRange(await db.TripLogs.IgnoreQueryFilters().Where(t => trips.Contains(t.Id)).Select(t => t.Title).ToListAsync());
        titles.AddRange(await db.CavingGroups.Where(g => clubs.Contains(g.Id)).Select(g => g.Name).ToListAsync());
        titles.AddRange(await db.Documents.IgnoreQueryFilters().Where(d => documents.Contains(d.Id)).Select(d => d.Title).ToListAsync());
        return titles;
    }

    private static async Task<List<Guid>> RunRowsAsync(SilexGisDbContext db, Guid runId, string table) =>
        [.. (await db.TestDataRows.Where(r => r.RunId == runId && r.TableName == table).Select(r => r.RowId).ToListAsync()).Select(Guid.Parse)];

    private async Task<Guid> StartAndRunAsync(object profile)
    {
        var start = await admin.PostAsJsonAsync($"{Base}/runs", new { profile, confirmAlongsideExistingData = true, accountPassword = "Generat-Parola-2026!" });
        start.StatusCode.ShouldBe(HttpStatusCode.Accepted, await start.Content.ReadAsStringAsync());
        var runId = (await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await RunJobAsync(ProcessingJobKinds.TestDataGenerate, runId);
        var run = await admin.GetFromJsonAsync<JsonElement>($"{Base}/runs/{runId}");
        run.GetProperty("status").GetString().ShouldBe("succeeded", run.ToString());
        return runId;
    }

    private async Task RemoveAsync(Guid runId)
    {
        (await admin.PostAsJsonAsync($"{Base}/runs/{runId}/remove", new { confirm = true })).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await RunJobAsync(ProcessingJobKinds.TestDataRemove, runId);
        (await admin.GetFromJsonAsync<JsonElement>($"{Base}/runs/{runId}")).GetProperty("status").GetString().ShouldBe("removed");
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        (await TestDataCoverageSql.MeasureAsync(db, runId, CancellationToken.None)).Where(t => t.Rows > 0).Select(t => t.Table).ShouldBeEmpty();
    }

    private async Task RunJobAsync(string kind, Guid runId)
    {
        var job = (await QueuedJob.OfKindAsync(factory.Services, kind))
            .First(j => j.Payload.Contains(runId.ToString(), StringComparison.Ordinal));
        await QueuedJob.RunAsync(factory.Services, job.Id);

        // On a busy machine a job can outlast the sign-in it was asked for with, which is not what
        // this test is about.
        admin.Dispose();
        admin = await AuthHelper.BearerClientAsync(factory, $"tdl-admin-{suffix}@t.local");
    }

    /// <summary>An active terrain build whose one prepared raster is the plane, over Pădurea Craiului and its margin.</summary>
    private async Task<Guid> SeedActiveBuildAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await db.TerrainBuilds.Where(b => b.IsActive).ExecuteUpdateAsync(s => s.SetProperty(b => b.IsActive, false));
        var east = West + (Columns * Pixel);
        var south = North - (Rows * Pixel);
        var build = new TerrainBuild
        {
            Extent = new GeometryFactory(new PrecisionModel(), 4326).CreatePolygon(
            [
                new Coordinate(West, south), new Coordinate(east, south), new Coordinate(east, North), new Coordinate(West, North), new Coordinate(West, south),
            ]),
            RequestedMaxDepth = 13,
            Status = TerrainBuildStatus.Queued,
            Phase = TerrainBuildPhase.Pending,
            HeightDatum = TerrainHeightDatum.Orthometric,
            GeoidHeightM = 0,
            IsActive = true,
        };
        db.TerrainBuilds.Add(build);
        await db.SaveChangesAsync();

        GdalBase.ConfigureAll();
        var directory = Path.Combine(buildRoot, build.Id.ToString("N"), "prepared");
        Directory.CreateDirectory(directory);
        using var dataset = Gdal.GetDriverByName("GTiff").Create(Path.Combine(directory, "ground.tif"), Columns, Rows, 1, DataType.GDT_Float32, null);
        dataset.SetGeoTransform([West, Pixel, 0, North, 0, -Pixel]);
        using (var reference = new SpatialReference(""))
        {
            reference.ImportFromEPSG(4326);
            reference.ExportToWkt(out var wkt, null);
            dataset.SetProjection(wkt);
        }

        var band = dataset.GetRasterBand(1);
        band.SetNoDataValue(TerrainRasterPreparation.VoidValue);
        var pixels = new float[Columns * Rows];
        for (var y = 0; y < Rows; y++)
        {
            for (var x = 0; x < Columns; x++)
            {
                pixels[(y * Columns) + x] = (float)PlaneAt(West + ((x + 0.5) * Pixel), North - ((y + 0.5) * Pixel));
            }
        }

        band.WriteRaster(0, 0, Columns, Rows, pixels, Columns, Rows, 0, 0);
        dataset.FlushCache();
        return build.Id;
    }
}
