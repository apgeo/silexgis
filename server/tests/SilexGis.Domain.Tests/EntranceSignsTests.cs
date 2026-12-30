// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.GroundSearch;
using SilexGis.Domain.Potential;

namespace SilexGis.Domain.Tests;

/// <summary>Steps in the ground, the ground draining to a place, and the order entrances are looked at in.</summary>
public sealed class EntranceSignsTests
{
    private static readonly HashSet<int> Nothing = [];

    [Fact]
    public void A_short_wall_is_a_step_with_its_height_and_its_foot()
    {
        var grid = InventedGround.Grid(60, 60);
        // A slope falling eastwards, with six metres of it dropping four metres at once.
        var ground = InventedGround.Surface(grid, (c, r) =>
            100d - (c * 0.1) - (c >= 30 && c < 36 && r is >= 27 and < 33 ? 4d : 0d));

        var drop = Drops(grid, ground).ShouldHaveSingleItem();

        drop.HeightM.ShouldBeInRange(4d, 5d);
        drop.SteepnessDegrees.ShouldBeGreaterThan(70d);
        drop.TouchesEdge.ShouldBeFalse();
        drop.Outline.IsValid.ShouldBeTrue();
        ground[drop.FootCell].ShouldBe(drop.Cells.Min(c => ground[c]));
        (drop.FootCell % grid.Columns).ShouldBeInRange(30, 35);
    }

    [Fact]
    public void A_long_cliff_is_not_a_short_step()
    {
        var grid = InventedGround.Grid(60, 60);
        var ground = InventedGround.Surface(grid, (c, _) => c < 30 ? 100d : 90d);

        EntranceSigns.Drops(grid, ground, 1.5, 60, 50, Nothing).ShouldBeEmpty();
        // The same cliff, when a step that large is asked for.
        EntranceSigns.Drops(grid, ground, 1.5, 60, 1_000, Nothing).ShouldHaveSingleItem();
    }

    [Fact]
    public void A_step_low_gentle_or_belonging_to_a_pit_already_found_is_left_out()
    {
        var grid = InventedGround.Grid(40, 40);
        var low = InventedGround.Surface(grid, (c, r) => c is >= 18 and < 22 && r is >= 18 and < 22 ? 99d : 100d);
        var gentle = InventedGround.Surface(grid, (c, r) => 100d + InventedGround.Cone(c, r, 20, 20, 10, 6));
        var pit = InventedGround.Surface(grid, (c, r) => c is >= 18 and < 22 && r is >= 18 and < 22 ? 95d : 100d);

        Drops(grid, low).ShouldBeEmpty();
        Drops(grid, gentle).ShouldBeEmpty();
        Drops(grid, pit).ShouldHaveSingleItem();
        // The pit as it is found: its whole floor. The step is only the cells along its wall.
        var floor = Enumerable.Range(0, grid.CellCount).Where(c => pit[c] < 100f).ToHashSet();
        EntranceSigns.Drops(grid, pit, 1.5, 60, 400, floor).ShouldBeEmpty();
    }

    [Fact]
    public void A_shaft_in_the_floor_of_a_wide_hollow_is_found_by_its_walls()
    {
        var grid = InventedGround.Grid(80, 80);
        // Forty metres across, three deep, with an upright shaft two metres wide in the middle: as
        // a depression it is only the wide one, far too large to be an entrance.
        var ground = InventedGround.Surface(grid, (c, r) =>
            100d + InventedGround.Cone(c, r, 40, 40, 20, 3) - (c is 40 or 41 && r is 40 or 41 && c >= 40 ? 6d : 0d));

        Drops(grid, ground).ShouldContain(d => d.Cells.Contains(grid.IndexOf(40, 40)) && d.HeightM > 5d);
    }

    [Fact]
    public void Everything_that_drains_into_a_hollow_is_counted_once_on_a_point_and_on_a_level_floor()
    {
        var grid = InventedGround.Grid(60, 60);
        var pointed = InventedGround.Surface(grid, (c, r) => 100d + InventedGround.Cone(c, r, 30, 30, 20, 5));
        // The same, cut off level two metres above its point.
        var level = InventedGround.Surface(grid, (c, r) => 100d + Math.Max(-3d, InventedGround.Cone(c, r, 30, 30, 20, 5)));

        foreach (var ground in new[] { pointed, level })
        {
            var hollow = DepressionDelineation.Find(
                grid, ground, InventedGround.Filled(grid, ground), new DepressionLimits(1, 10)).ShouldHaveSingleItem();
            // The flat ground around drains nowhere but for the cells with one of the hollow's beside
            // them, whose only lower neighbours are in it. Every cell is a square metre.
            var within = hollow.Cells.ToHashSet();
            var beside = Enumerable.Range(0, grid.CellCount).Count(cell => !within.Contains(cell)
                && within.Any(other => Math.Abs((cell % grid.Columns) - (other % grid.Columns)) <= 1
                    && Math.Abs((cell / grid.Columns) - (other / grid.Columns)) <= 1));
            EntranceSigns.DrainedInto(grid, ground, InventedGround.Drained(grid, ground), hollow.Cells)
                .ShouldBe(hollow.Cells.Count + beside);
        }
    }

    [Fact]
    public void What_drains_over_a_step_is_the_most_that_passes_one_of_its_cells() =>
        EntranceSigns.DrainedOver([1f, 40f, float.NaN, 900f], [0, 1, 2]).ShouldBe(40d);

    [Theory]
    [InlineData(5d, 78.54d, 45d)]
    [InlineData(0d, 100d, 0d)]
    [InlineData(5d, 0d, 0d)]
    public void The_sides_of_a_hollow_are_as_steep_as_those_of_a_cone_of_its_depth_and_area(
        double depth, double area, double degrees) =>
        EntranceSigns.SideSteepnessDegrees(depth, area).ShouldBe(degrees, 0.01);

    [Fact]
    public void The_score_is_the_mean_of_three_parts_each_between_nought_and_one()
    {
        var least = EntranceScore.Of(0, 20, 50);
        (least.Depth, least.Steepness, least.Drainage, least.Total).ShouldBe((0d, 0d, 0d, 0d));

        var most = EntranceScore.Of(40, 90, 1_000_000);
        (most.Depth, most.Steepness, most.Drainage).ShouldBe((1d, 1d, 1d));
        most.Total.ShouldBe(100d, 1e-9);

        var middle = EntranceScore.Of(5, 55, 1_000);
        middle.Depth.ShouldBe(0.5, 1e-9);
        middle.Steepness.ShouldBe(0.5, 1e-9);
        middle.Drainage.ShouldBe(0.5, 1e-9);
        middle.Total.ShouldBe(50d, 1e-9);
    }

    private static IReadOnlyList<SharpDrop> Drops(EvidenceGrid grid, float[] ground) =>
        EntranceSigns.Drops(grid, ground, 1.5, 60, 400, Nothing);
}
