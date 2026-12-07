// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.TestData;

namespace SilexGis.Domain.Tests;

/// <summary>
/// Where the planner puts the ground: between the heights read from an installation's terrain it
/// interpolates, outside them it falls back to the invented surface, and every planned entrance
/// sits on the ground it was given while every passage stays under it.
/// </summary>
public class TestDataGroundTests
{
    private static readonly TestDataRegion Region = TestDataRegions.Find("padurea-craiului")!;

    /// <summary>A tilted plane: bilinear interpolation reproduces it exactly anywhere between nodes.</summary>
    private static double Plane(double lon, double lat) => 300 + (1500 * (lon - 22.2)) + (900 * (47.1 - lat));

    private static TestDataHeightGrid PlaneGrid(Func<double, double, double> height, Func<int, int, bool>? hole = null)
    {
        var (west, south, east, north) = TestDataGround.GridBox(Region);
        const double step = 0.002;
        var columns = (int)Math.Ceiling((east - west) / step) + 1;
        var rows = (int)Math.Ceiling((north - south) / step) + 1;
        var heights = new float[columns * rows];
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < columns; c++)
            {
                heights[(r * columns) + c] = hole?.Invoke(c, r) == true ? float.NaN : (float)height(west + (c * step), south + (r * step));
            }
        }

        return new TestDataHeightGrid(west, south, step, step, columns, rows, heights);
    }

    [Fact]
    public void A_grid_interpolates_between_its_nodes_and_answers_nothing_outside_them()
    {
        var grid = PlaneGrid(Plane);

        foreach (var (lon, lat) in new[] { (22.3013, 46.9011), (22.4499, 47.0007), (grid.West, grid.South), (grid.East, grid.North) })
        {
            grid.At(lon, lat)!.Value.ShouldBe(Plane(lon, lat), 0.05);
        }

        grid.At(grid.West - 0.001, 46.9).ShouldBeNull();
        grid.At(22.4, grid.North + 0.001).ShouldBeNull();
    }

    [Fact]
    public void A_hole_is_bridged_by_the_nearest_node_that_has_a_height_and_a_cell_with_none_answers_nothing()
    {
        // One node missing: the three around it still answer.
        var grid = PlaneGrid(Plane, (c, r) => c == 50 && r == 50);
        var lon = grid.West + (50.1 * grid.StepLon);
        var lat = grid.South + (50.1 * grid.StepLat);
        grid.At(lon, lat).ShouldNotBeNull();

        // A whole block missing: nothing to answer with inside it, and the ground falls back.
        var holed = PlaneGrid(Plane, (c, r) => c is >= 40 and <= 60 && r is >= 40 and <= 60);
        var inside = (Lon: holed.West + (50.5 * holed.StepLon), Lat: holed.South + (50.5 * holed.StepLat));
        holed.At(inside.Lon, inside.Lat).ShouldBeNull();
        var ground = new TestDataGround(7, new Dictionary<string, TestDataHeightGrid> { [Region.Code] = holed });
        ground.HeightAt(Region, inside.Lon, inside.Lat).ShouldBe(TestDataPlanner.SurfaceHeight(Region, 7, inside.Lon, inside.Lat));
    }

    [Fact]
    public void Without_a_grid_the_ground_is_the_invented_surface()
    {
        var ground = new TestDataGround(11);
        ground.MeasuredRegions.ShouldBeEmpty();
        ground.HeightAt(Region, 22.4, 46.95).ShouldBe(TestDataPlanner.SurfaceHeight(Region, 11, 22.4, 46.95));
    }

    [Fact]
    public void Entrances_sit_on_the_measured_ground_and_every_passage_stays_under_it()
    {
        var grid = PlaneGrid(Plane);
        var profile = TestDataProfiles.Small with { Regions = [Region.Code] };
        var ground = new TestDataGround(profile.Seed, new Dictionary<string, TestDataHeightGrid> { [Region.Code] = grid });

        var plan = TestDataPlanner.Plan(profile, ground);

        ground.MeasuredRegions.ShouldBe([Region.Code]);
        plan.Caves.ShouldNotBeEmpty();
        foreach (var cave in plan.Caves)
        {
            foreach (var entrance in cave.Entrances)
            {
                entrance.AltitudeM.ShouldBe(Plane(entrance.Lon, entrance.Lat), 0.1, $"{cave.Name}: {entrance.Name}");
            }

            if (cave.Network is not { } network)
            {
                continue;
            }

            var main = cave.Entrances[0];
            var metresPerLon = 111_320 * Math.Cos(main.Lat * Math.PI / 180);
            foreach (var station in network.Stations.Where(s => s.Name.Length > 0 && !s.Entrance))
            {
                var lon = main.Lon + (station.X / metresPerLon);
                var lat = main.Lat + (station.Y / 110_570);
                var roof = main.AltitudeM + station.Z + station.Up;
                var limit = ground.HeightAt(Region, lon, lat) - CaveNetworkGenerator.CoverM + 0.2;
                roof.ShouldBeLessThanOrEqualTo(limit, $"{cave.Name}: {station.Name} roof {roof:0.0} under ground {limit:0.0}");
            }
        }

        // The ground is part of what a plan is a function of: the invented surface plans other heights.
        TestDataPlanner.Plan(profile).Caves[0].Entrances[0].AltitudeM.ShouldNotBe(plan.Caves[0].Entrances[0].AltitudeM);
    }
}
