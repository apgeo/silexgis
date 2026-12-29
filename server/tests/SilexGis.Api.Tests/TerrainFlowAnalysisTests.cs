// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OSGeo.GDAL;
using OSGeo.OSR;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Potential;
using SilexGis.Domain.Terrain;
using SilexGis.Infrastructure.Analysis;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Surveys;
using SilexGis.Infrastructure.Terrain;

namespace SilexGis.Api.Tests;

/// <summary>
/// The ground of an area put together out of a build's rasters, and what the analysis program
/// makes of it: what it is handed, what is done when it stops, and — where the real program is
/// installed — its answers on invented surfaces whose answers are known.
/// </summary>
[Collection(RasterScratchCollection.Name)]
public sealed class TerrainFlowAnalysisTests : IDisposable
{
    private const double Cell = 10d;

    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-flow-{Guid.NewGuid():N}");
    private readonly string run;

    public TerrainFlowAnalysisTests()
    {
        GdalRuntime.Configure();
        run = Path.Combine(root, "run");
        Directory.CreateDirectory(run);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // ---------- the ground put together ----------

    [Fact]
    public void Rasters_side_by_side_are_read_as_one_surface_and_a_finer_one_lies_over_them()
    {
        // Two coarse halves that carry on one slope across the line between them, and a finer
        // patch in the middle whose ground is a hundred metres higher.
        const double Pixel = 0.001;
        var west = Raster("west.tif", 20d, 45.02, 10, 20, Pixel, (x, _) => 100f + x);
        var east = Raster("east.tif", 20.01, 45.02, 10, 20, Pixel, (x, _) => 110f + x);
        var fine = Raster("fine.tif", 20.008, 45.012, 8, 8, Pixel / 2, (_, _) => 200f);
        // Whole cells are laid from the north-west corner, so the last ones reach past the box: it
        // ends far enough inside the rasters that every cell's centre has ground under it.
        var grid = EvidenceGrid.Over(20.0005, 45.0015, 20.0185, 45.0195, 60d)!;
        grid.LongitudeOf(grid.Columns - 1).ShouldBeLessThan(20.0195);

        var ground = new TerrainAreaElevation().Read(Coverage(fine, west, east), grid, run);

        ground.SourceMeters.ShouldBe(TerrainLandforms.PixelMetres(Pixel / 2, 45.01), 0.01);
        ground.Heights.ShouldNotContain(float.NaN);
        ground.Heights[grid.CellAt(20.01, 45.01)!.Value].ShouldBe(200f, 0.01f);

        // Across the seam, away from the patch, the slope goes on: one metre a pixel.
        foreach (var longitude in new[] { 20.0085, 20.0095, 20.0100, 20.0105, 20.0115 })
        {
            var cell = grid.CellAt(longitude, 45.003)!.Value;
            var expected = 100d + ((grid.LongitudeOf(cell % grid.Columns) - 20d) / Pixel) - 0.5;
            ((double)ground.Heights[cell]).ShouldBe(expected, 0.05, $"at {longitude}");
        }
    }

    [Fact]
    public void Of_rasters_equally_fine_the_first_listed_answers()
    {
        var first = Raster("first.tif", 20d, 45.02, 20, 20, 0.001, (_, _) => 1f);
        var second = Raster("second.tif", 20d, 45.02, 20, 20, 0.001, (_, _) => 2f);
        var grid = EvidenceGrid.Over(20.005, 45.005, 20.015, 45.015, 100d)!;

        new TerrainAreaElevation().Read(Coverage(first, second), grid, run).Heights.ShouldAllBe(h => h == 1f);
    }

    [Fact]
    public void Ground_without_elevation_is_a_hole_and_an_area_of_nothing_else_is_refused()
    {
        var half = Raster("half.tif", 20d, 45.02, 10, 20, 0.001, (_, _) => 5f);
        var hollow = Raster("hollow.tif", 21d, 45.02, 10, 20, 0.001, (_, _) => -9999f);

        var ground = new TerrainAreaElevation().Read(Coverage(half), EvidenceGrid.Over(20d, 45d, 20.02, 45.02, 100d)!, run);
        ground.Heights.Count(float.IsNaN).ShouldBeInRange(ground.Heights.Length / 3, ground.Heights.Length * 2 / 3);

        foreach (var coverage in new[] { Coverage(hollow), TerrainCoverage.None })
        {
            Directory.CreateDirectory(Path.Combine(root, "again"));
            Should.Throw<TerrainFlowException>(() => new TerrainAreaElevation().Read(
                    coverage, EvidenceGrid.Over(21d, 45d, 21.01, 45.02, 100d)!, Path.Combine(root, "again")))
                .Code.ShouldBe(TerrainFlowFailures.NoElevation);
        }
    }

    // ---------- what the program is handed, and what is done when it stops ----------

    [Fact]
    public async Task The_program_is_handed_heights_and_never_where_they_are()
    {
        var tools = new StandInFlowTools();
        var here = GridOf(21, 21, 20d, 45d);
        var there = GridOf(21, 21, -70d, 10d);

        await ComputeAsync(tools, here, (column, row) => 100d - row, shallow: 2d);
        Directory.Delete(run, recursive: true);
        Directory.CreateDirectory(run);
        await ComputeAsync(tools, there, (column, row) => 100d - row);

        tools.Origins.ShouldBe([(500_000d, 5_000_000d, Cell)]);
        tools.Requests.Select(r => r.Tool).Take(6).ShouldBe(
            ["FillDepressions", "D8Pointer", "D8FlowAccumulation", "Slope", "PlanCurvature", "ProfileCurvature"]);
        StandInFlowTools.Number(tools.Requests[0], "max_depth").ShouldBe(2d);
        StandInFlowTools.Number(tools.Requests[6], "max_depth").ShouldBe(0d);
    }

    [Fact]
    public async Task Filling_every_hollow_sets_no_depth_and_lets_the_water_out()
    {
        var tools = new StandInFlowTools();
        var grid = GridOf(21, 21, 20d, 45d);

        var kept = await ComputeAsync(tools, grid, Bowl);
        Directory.Delete(run, recursive: true);
        Directory.CreateDirectory(run);
        var filled = await ComputeAsync(tools, grid, Bowl, TerrainFlowDepressions.Fill);

        StandInFlowTools.Number(tools.Requests[6], "max_depth").ShouldBeNull();
        new TerrainFlowDirections(grid, kept.Directions).SinksIn(Everywhere(grid)).ShouldBe(1);
        new TerrainFlowDirections(grid, filled.Directions).SinksIn(Everywhere(grid)).ShouldBe(0);
    }

    [Fact]
    public async Task A_run_the_programs_own_threads_stopped_is_tried_again_and_any_other_failure_is_not()
    {
        var grid = GridOf(5, 5, 20d, 45d);
        var stumbling = new StandInFlowTools();
        stumbling.First.Enqueue(new WhiteboxRunResult(false, 101, [], "thread 'main' panicked: Error unwrapping 'output'"));
        stumbling.First.Enqueue(new WhiteboxRunResult(false, 101, [], "thread 'main' panicked: Error unwrapping 'output'"));

        (await ComputeAsync(stumbling, grid, (_, row) => 100d - row)).Upslope[grid.IndexOf(2, 4)].ShouldBe(5f);
        stumbling.Requests.Count(r => r.Tool == "FillDepressions").ShouldBe(3);

        foreach (var failure in new[]
        {
            new WhiteboxRunResult(false, 101, [], "/srv/secret/heights.tif: something else"),
            new WhiteboxRunResult(false, 1, [], "Error unwrapping 'output'"),
        })
        {
            Directory.Delete(run, recursive: true);
            Directory.CreateDirectory(run);
            var broken = new StandInFlowTools();
            broken.First.Enqueue(failure);
            var thrown = await Should.ThrowAsync<TerrainFlowException>(() => ComputeAsync(broken, grid, (_, row) => 100d - row));
            thrown.Code.ShouldBe(TerrainFlowFailures.Failed);
            thrown.Message.ShouldNotContain("secret");
            broken.Requests.Count.ShouldBe(1);
        }
    }

    [Fact]
    public async Task A_program_that_never_gets_past_its_own_fault_is_given_up_on()
    {
        var tools = new StandInFlowTools();
        for (var i = 0; i < 50; i++)
        {
            tools.First.Enqueue(new WhiteboxRunResult(false, 101, [], "Error unwrapping 'output'"));
        }

        await Should.ThrowAsync<TerrainFlowException>(() => ComputeAsync(tools, GridOf(5, 5, 20d, 45d), (_, row) => 100d - row));

        tools.Requests.Count.ShouldBe(WhiteboxRetry.MaxAttempts);
    }

    [Fact]
    public async Task A_program_that_is_not_there_or_runs_out_of_time_is_named_as_such()
    {
        var grid = GridOf(5, 5, 20d, 45d);

        (await Should.ThrowAsync<TerrainFlowException>(() => ComputeAsync(new StandInFlowTools { Available = false }, grid, (_, _) => 1d)))
            .Code.ShouldBe(TerrainFlowFailures.AnalysisUnavailable);
        (await Should.ThrowAsync<TerrainFlowException>(() => ComputeAsync(
                new StandInFlowTools { Throws = new WhiteboxUnavailableException("gone") }, grid, (_, _) => 1d)))
            .Code.ShouldBe(TerrainFlowFailures.AnalysisUnavailable);
        Directory.Delete(run, recursive: true);
        Directory.CreateDirectory(run);
        (await Should.ThrowAsync<TerrainFlowException>(() => ComputeAsync(
                new StandInFlowTools { Throws = new TimeoutException() }, grid, (_, _) => 1d)))
            .Code.ShouldBe(TerrainFlowFailures.AnalysisTimedOut);
    }

    // ---------- the real program, on surfaces whose answers are known ----------

    [WhiteboxFact]
    public async Task On_a_plane_the_real_program_drains_straight_down_at_one_slope_and_without_a_bend()
    {
        var grid = GridOf(41, 41, 20d, 45d);

        // A metre down for each cell of ten: 5.7106 degrees.
        var plane = await ComputeAsync(RealTools(), grid, (_, row) => 1_000d - row);

        var middle = grid.IndexOf(20, 20);
        plane.Directions[middle].ShouldBe((byte)8);
        plane.Upslope[middle].ShouldBe(21f);
        plane.SlopeDegrees[middle].ShouldBe(5.7106f, 0.001f);
        plane.PlanCurvature[middle].ShouldBe(0f, 1e-5f);
        plane.ProfileCurvature[middle].ShouldBe(0f, 1e-5f);
        TerrainFlowSurfaces.LogArea(plane.Upslope, Cell)[middle].ShouldBe((float)Math.Log10(2_100d), 1e-4f);
        TerrainFlowSurfaces.Wetness(plane.Upslope, plane.SlopeDegrees, Cell)[middle]
            .ShouldBe((float)Math.Log(210d / 0.1), 0.001f);
        new TerrainFlowDirections(grid, plane.Directions).CatchmentOf(middle).Count.ShouldBe(21);
    }

    [WhiteboxFact]
    public async Task On_a_cone_contours_bow_outwards_by_one_over_the_radius_and_in_a_pit_inwards()
    {
        var grid = GridOf(61, 61, 20d, 45d);
        double Radius(int column, int row) => Math.Sqrt(((column - 30) * (column - 30)) + ((row - 30) * (row - 30)));

        var hill = await ComputeAsync(RealTools(), grid, (column, row) => 1_000d - (5d * Radius(column, row)));
        Directory.Delete(run, recursive: true);
        Directory.CreateDirectory(run);
        var pit = await ComputeAsync(RealTools(), grid, (column, row) => 1_000d + (5d * Radius(column, row)));

        // Ten cells of ten metres north of the top: a bend of one in a hundred metres.
        var at = grid.IndexOf(30, 20);
        hill.PlanCurvature[at].ShouldBe(0.01f, 0.0005f);
        pit.PlanCurvature[at].ShouldBe(-0.01f, 0.0005f);
        hill.ProfileCurvature[at].ShouldBe(0f, 0.0005f);
        hill.SlopeDegrees[at].ShouldBe(26.565f, 0.05f);

        var bottom = grid.IndexOf(30, 30);
        var directions = new TerrainFlowDirections(grid, pit.Directions);
        directions.IsSink(bottom).ShouldBeTrue();
        directions.CatchmentOf(bottom).Count.ShouldBe((int)pit.Upslope[bottom]);
        hill.Upslope[bottom].ShouldBe(1f);
    }

    [WhiteboxFact]
    public async Task A_dome_steepens_downwards_and_a_dish_eases()
    {
        var grid = GridOf(41, 41, 20d, 45d);
        double Square(int column, int row) => ((column - 20) * (column - 20)) + ((row - 20) * (row - 20));

        var dome = await ComputeAsync(RealTools(), grid, (column, row) => 1_000d - (0.5 * Square(column, row)));
        Directory.Delete(run, recursive: true);
        Directory.CreateDirectory(run);
        var dish = await ComputeAsync(RealTools(), grid, (column, row) => 1_000d + (0.5 * Square(column, row)));

        var at = grid.IndexOf(20, 12);
        dome.ProfileCurvature[at].ShouldBeGreaterThan(0.001f);
        dish.ProfileCurvature[at].ShouldBeLessThan(-0.001f);
        dome.PlanCurvature[at].ShouldBeGreaterThan(0.001f);
        dish.PlanCurvature[at].ShouldBeLessThan(-0.001f);
    }

    [WhiteboxFact]
    public async Task A_closed_bowl_is_kept_filled_or_filled_only_when_it_is_shallow_as_asked()
    {
        var grid = GridOf(21, 21, 20d, 45d);
        var bottom = grid.IndexOf(10, 10);
        async Task<TerrainFlowDirections> With(TerrainFlowDepressions depressions, double shallow)
        {
            Directory.Delete(run, recursive: true);
            Directory.CreateDirectory(run);
            return new(grid, (await ComputeAsync(RealTools(), grid, Bowl, depressions, shallow)).Directions);
        }

        // Eight metres from its bottom to its rim.
        (await With(TerrainFlowDepressions.Keep, 0d)).IsSink(bottom).ShouldBeTrue();
        (await With(TerrainFlowDepressions.Keep, 3d)).IsSink(bottom).ShouldBeTrue();
        (await With(TerrainFlowDepressions.Keep, 20d)).SinksIn(Everywhere(grid)).ShouldBe(0);
        (await With(TerrainFlowDepressions.Fill, 0d)).SinksIn(Everywhere(grid)).ShouldBe(0);

        var catchment = (await With(TerrainFlowDepressions.Keep, 0d)).CatchmentOf(bottom);
        catchment.ReachesEdge.ShouldBeFalse();
        catchment.Count.ShouldBeInRange((int)(Math.PI * 7 * 7), (int)(Math.PI * 9.5 * 9.5));
    }

    [WhiteboxFact]
    public async Task In_a_valley_the_drained_count_and_the_walk_upwards_agree_everywhere()
    {
        var grid = GridOf(51, 51, 20d, 45d);
        var valley = await ComputeAsync(
            RealTools(), grid, (column, row) => 1_000d + (2d * Math.Abs(column - 25)) - (0.7 * row));
        var directions = new TerrainFlowDirections(grid, valley.Directions);

        for (var row = 0; row < grid.Rows; row += 5)
        {
            for (var column = 0; column < grid.Columns; column += 5)
            {
                var cell = grid.IndexOf(column, row);
                directions.CatchmentOf(cell).Count.ShouldBe((int)valley.Upslope[cell], $"column {column}, row {row}");
            }
        }

        valley.PlanCurvature[grid.IndexOf(25, 25)].ShouldBeLessThan(-0.001f);
        valley.Upslope[grid.IndexOf(25, 45)].ShouldBeGreaterThan(valley.Upslope[grid.IndexOf(20, 45)] * 10);
    }

    // ---------- helpers ----------

    /// <summary>Falls to the middle of a grid of twenty-one out to eight cells, and away from it beyond.</summary>
    private static double Bowl(int column, int row)
    {
        var r = Math.Sqrt(((column - 10) * (column - 10)) + ((row - 10) * (row - 10)));
        return 100d + (r <= 8 ? r : 16 - r);
    }

    private static bool[] Everywhere(EvidenceGrid grid) => [.. Enumerable.Repeat(true, grid.CellCount)];

    private static EvidenceGrid GridOf(int columns, int rows, double west, double north)
    {
        const double Height = Cell / EvidenceGrid.MetersPerDegree;
        var width = Height / Math.Cos((north - (rows * Height / 2d)) * Math.PI / 180d);
        return new EvidenceGrid(west, north, width, Height, columns, rows, Cell);
    }

    private Task<TerrainFlowSurfaceSet> ComputeAsync(
        IWhiteboxTools tools,
        EvidenceGrid grid,
        Func<int, int, double> height,
        TerrainFlowDepressions depressions = TerrainFlowDepressions.Keep,
        double shallow = 0d) =>
        new TerrainFlowAnalysis(tools, Options.Create(new WhiteboxOptions())).ComputeAsync(
            grid,
            [.. Enumerable.Range(0, grid.CellCount).Select(i => (float)height(i % grid.Columns, i / grid.Columns))],
            depressions,
            shallow,
            run,
            CancellationToken.None);

    private static LocalWhiteboxTools RealTools()
    {
        var sandboxed = OperatingSystem.IsLinux() && ExecutableSearch.OnPath("bwrap") is not null;
        var tools = new LocalWhiteboxTools(
            Options.Create(new WhiteboxOptions
            {
                Mode = WhiteboxOptions.ModeLocal,
                WhiteboxPath = WhiteboxFactAttribute.Program ?? "",
                AllowUnsandboxed = !sandboxed,
            }),
            NullLogger<LocalWhiteboxTools>.Instance);
        tools.IsAvailable.ShouldBeTrue(tools.UnavailableReason);
        return tools;
    }

    private static TerrainCoverage Coverage(params PreparedTerrainRaster[] rasters) =>
        new(rasters, TerrainHeightDatum.Orthometric, 0d);

    private PreparedTerrainRaster Raster(
        string name, double west, double north, int columns, int rows, double pixel, Func<int, int, float> height)
    {
        var path = Path.Combine(root, name);
        using (var file = Gdal.GetDriverByName("GTiff").Create(path, columns, rows, 1, DataType.GDT_Float32, null))
        {
            file.SetGeoTransform([west, pixel, 0, north, 0, -pixel]);
            using (var reference = new SpatialReference(""))
            {
                reference.ImportFromEPSG(4326);
                reference.ExportToWkt(out var wkt, null);
                file.SetProjection(wkt);
            }

            using var band = file.GetRasterBand(1);
            band.SetNoDataValue(-9999);
            var cells = Enumerable.Range(0, columns * rows).Select(i => height(i % columns, i / columns)).ToArray();
            band.WriteRaster(0, 0, columns, rows, cells, columns, rows, 0, 0);
            file.FlushCache();
        }

        return new PreparedTerrainRaster(
            path, columns, rows, pixel, west, north - (rows * pixel), west + (columns * pixel), north, -9999, new FileInfo(path).Length);
    }
}
