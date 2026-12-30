// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GroundSearch;
using SilexGis.Domain.Potential;

namespace SilexGis.Domain.Tests;

/// <summary>
/// Closed depressions found on made-up ground where the depth, size, place and nesting of every
/// one is known beforehand.
/// </summary>
public sealed class DepressionDelineationTests
{
    private static readonly DepressionLimits Limits = new(1d, 20d);

    [Fact]
    public void A_cone_is_found_with_its_depth_area_volume_and_place()
    {
        var grid = InventedGround.Grid(80, 60);
        var ground = InventedGround.Surface(grid, (c, r) => 500d + InventedGround.Cone(c, r, 40, 25, 15, 5));

        var found = Find(grid, ground).ShouldHaveSingleItem();

        found.DepthM.ShouldBe(5d, 1e-3);
        found.SpillElevationM.ShouldBe(500d, 1e-3);
        found.FloorElevationM.ShouldBe(495d, 1e-3);
        found.DeepestCell.ShouldBe(grid.IndexOf(40, 25));
        found.Parent.ShouldBeNull();
        found.TouchesEdge.ShouldBeFalse();
        // A cone 15 m in radius and 5 m deep covers 707 m² and holds 1,178 m³.
        found.Cells.Count.ShouldBeInRange(690, 720);
        found.VolumeM3.ShouldBeInRange(1_165d, 1_190d);
    }

    [Fact]
    public void The_outline_is_the_true_rim_where_the_ground_goes_on_rising_past_it()
    {
        var grid = InventedGround.Grid(80, 60);
        // The same slope inside and outside a circle fifteen metres in radius, and one level way out
        // at the height of that circle, which is what holds the water there.
        var ground = InventedGround.Surface(grid, (c, r) =>
        {
            var height = 500d + (5d * ((Math.Sqrt(Math.Pow(c - 40, 2) + Math.Pow(r - 25, 2)) / 15d) - 1d));
            return r == 25 && c >= 40 ? Math.Min(500d, height) : height;
        });

        var (area, perimeter, radii) = Measured(grid, Find(grid, ground).ShouldHaveSingleItem().Outline, 40.5, 25.5);

        area.ShouldBe(Math.PI * 225d, 3d);
        (4d * Math.PI * area / (perimeter * perimeter)).ShouldBeGreaterThan(0.99d);
        radii.ShouldAllBe(r => Math.Abs(r - 15d) < 0.1d);
    }

    [Fact]
    public void In_level_ground_the_outline_lies_outside_the_true_rim_by_less_than_a_cell()
    {
        var grid = InventedGround.Grid(80, 60);
        var ground = InventedGround.Surface(grid, (c, r) => 500d + InventedGround.Cone(c, r, 40, 25, 15, 5));

        var outline = Find(grid, ground)[0].Outline;

        outline.IsValid.ShouldBeTrue();
        outline.SRID.ShouldBe(4326);
        // Where the slope breaks between two cells cannot be known from their heights, so the line
        // runs to the first cell that is level: always outwards, and never a whole cell too far.
        var (area, perimeter, radii) = Measured(grid, outline, 40.5, 25.5);
        radii.ShouldAllBe(r => r > 14.9d && r < 16d);
        area.ShouldBeInRange(Math.PI * 225d, Math.PI * 256d);
        (4d * Math.PI * area / (perimeter * perimeter)).ShouldBeGreaterThan(0.9d);
    }

    /// <summary>Area, perimeter and the distances of the corners from a place, in cells of a metre.</summary>
    private static (double Area, double Perimeter, double[] Radii) Measured(
        EvidenceGrid grid, Polygon outline, double atColumn, double atRow)
    {
        // Back into metres, since a degree is not as wide as it is tall.
        var ring = outline.ExteriorRing.Coordinates
            .Select(c => (X: (c.X - grid.West) / grid.CellWidthDegrees, Y: (grid.North - c.Y) / grid.CellHeightDegrees))
            .ToArray();
        var area = 0d;
        var perimeter = 0d;
        for (var i = 1; i < ring.Length; i++)
        {
            area += ((ring[i - 1].X * ring[i].Y) - (ring[i].X * ring[i - 1].Y)) / 2d;
            perimeter += Math.Sqrt(Math.Pow(ring[i].X - ring[i - 1].X, 2) + Math.Pow(ring[i].Y - ring[i - 1].Y, 2));
        }

        return (
            Math.Abs(area),
            perimeter,
            [.. ring.Select(p => Math.Sqrt(Math.Pow(p.X - atColumn, 2) + Math.Pow(p.Y - atRow, 2)))]);
    }

    [Fact]
    public void A_flat_bottomed_hollow_keeps_its_whole_floor()
    {
        var grid = InventedGround.Grid(50, 50);
        // Twenty cells by ten, three metres down, with upright sides.
        var ground = InventedGround.Surface(grid, (c, r) => c is >= 15 and < 35 && r is >= 20 and < 30 ? 97d : 100d);

        var found = Find(grid, ground).ShouldHaveSingleItem();

        found.DepthM.ShouldBe(3d, 1e-3);
        found.Cells.Count.ShouldBe(200);
        found.VolumeM3.ShouldBe(600d, 0.5);
        found.TouchesEdge.ShouldBeFalse();
    }

    [Fact]
    public void Two_hollows_inside_a_wider_one_are_its_children()
    {
        var grid = InventedGround.Grid(120, 80);
        // A bowl two metres deep, flat below, with a five-metre and a three-metre pit in its floor.
        var ground = InventedGround.Surface(grid, (c, r) =>
            100d
            + Math.Max(-2d, InventedGround.Cone(c, r, 60, 40, 35, 10))
            + InventedGround.Cone(c, r, 48, 40, 8, 5)
            + InventedGround.Cone(c, r, 72, 40, 8, 3));

        var found = Find(grid, ground);

        found.Count.ShouldBe(3);
        var wide = found[0];
        wide.Parent.ShouldBeNull();
        wide.DepthM.ShouldBe(7d, 1e-3);
        found.Skip(1).ShouldAllBe(d => d.Parent == wide.Index);
        found.Skip(1).Select(d => Math.Round(d.DepthM, 2)).Order().ShouldBe([3d, 5d]);
        found.Skip(1).Select(d => d.DeepestCell)
            .ShouldBe([grid.IndexOf(48, 40), grid.IndexOf(72, 40)], ignoreOrder: true);
        found.Skip(1).ShouldAllBe(d => d.Cells.All(wide.Cells.Contains));
        // The children do not share ground.
        found[1].Cells.Intersect(found[2].Cells).ShouldBeEmpty();
    }

    [Fact]
    public void Roughness_on_the_floor_of_a_hollow_does_not_make_it_two()
    {
        var grid = InventedGround.Grid(80, 80);
        var ground = InventedGround.Surface(grid, (c, r) =>
            100d + InventedGround.Cone(c, r, 40, 40, 25, 6)
            + InventedGround.Cone(c, r, 34, 40, 2, 1.2) + InventedGround.Cone(c, r, 47, 44, 2, 0.8));

        Find(grid, ground).ShouldHaveSingleItem().Parent.ShouldBeNull();
    }

    [Fact]
    public void Two_hollows_with_a_saddle_just_below_the_rim_are_two_and_not_two_in_a_third()
    {
        var grid = InventedGround.Grid(100, 60);
        // Cones that overlap a little: the ground between them dips ten centimetres below the rim.
        var ground = InventedGround.Surface(grid, (c, r) => 100d + Math.Min(
            InventedGround.Cone(c, r, 35, 30, 15.3, 4.6), InventedGround.Cone(c, r, 65, 30, 15.3, 4.6)));

        var found = Find(grid, ground);

        found.Count.ShouldBe(2);
        found.ShouldAllBe(d => d.Parent == null);
    }

    [Fact]
    public void A_hollow_cut_by_the_edge_is_kept_with_what_can_be_seen_of_it_and_says_so()
    {
        var grid = InventedGround.Grid(60, 60);
        // Its middle is four cells inside the edge and it reaches ten further.
        var ground = InventedGround.Surface(grid, (c, r) => 100d + InventedGround.Cone(c, r, 4, 30, 14, 7));

        var found = Find(grid, ground).ShouldHaveSingleItem();

        found.TouchesEdge.ShouldBeTrue();
        found.DepthM.ShouldBeGreaterThan(1d);
        found.DepthM.ShouldBeLessThan(7d);
    }

    [Fact]
    public void A_hollow_beside_unknown_ground_says_so()
    {
        var grid = InventedGround.Grid(60, 60);
        var ground = InventedGround.Surface(grid, (c, r) => c is >= 40 and < 45 && r is >= 28 and < 33
            ? double.NaN
            : 100d + InventedGround.Cone(c, r, 30, 30, 12, 4));

        Find(grid, ground).ShouldContain(d => d.DeepestCell == grid.IndexOf(30, 30) && d.TouchesEdge);
    }

    [Theory]
    [InlineData(0d, 0d)]
    [InlineData(0.3d, 0.1d)]
    [InlineData(-0.7d, 0.4d)]
    public void Level_and_sloping_ground_hold_nothing(double alongColumns, double alongRows)
    {
        var grid = InventedGround.Grid(50, 40);
        var ground = InventedGround.Surface(grid, (c, r) => 100d + (c * alongColumns) + (r * alongRows));

        DepressionDelineation.Find(grid, ground, InventedGround.Filled(grid, ground), new DepressionLimits(0.01, 0)).ShouldBeEmpty();
    }

    [Fact]
    public void A_hollow_shallower_or_smaller_than_asked_is_left_out()
    {
        var grid = InventedGround.Grid(100, 50);
        var ground = InventedGround.Surface(grid, (c, r) =>
            100d + InventedGround.Cone(c, r, 20, 25, 15, 0.8) + InventedGround.Cone(c, r, 50, 25, 2, 4)
            + InventedGround.Cone(c, r, 80, 25, 10, 2));

        Find(grid, ground).ShouldHaveSingleItem().DeepestCell.ShouldBe(grid.IndexOf(80, 25));
    }

    [Fact]
    public void On_rough_ground_every_hollow_is_whole_and_children_lie_in_their_parents()
    {
        var grid = InventedGround.Grid(150, 150);
        var random = new Random(7);
        var bumps = Enumerable.Range(0, 120)
            .Select(_ => (C: random.Next(150), R: random.Next(150), S: 3 + (random.NextDouble() * 12), H: random.NextDouble() * 6))
            .ToArray();
        var ground = InventedGround.Surface(grid, (c, r) =>
            100d + bumps.Sum(b => InventedGround.Cone(c, r, b.C, b.R, b.S, b.H)) + (random.NextDouble() * 0.2));

        var found = Find(grid, ground);

        found.Count.ShouldBeGreaterThan(10);
        found.ShouldContain(d => d.Parent != null);
        foreach (var depression in found)
        {
            depression.DepthM.ShouldBeGreaterThanOrEqualTo(Limits.MinDepthM - 0.01);
            depression.Outline.IsValid.ShouldBeTrue();
            depression.Cells.ShouldAllBe(c => ground[c] < depression.SpillElevationM);
            ((double)ground[depression.DeepestCell]).ShouldBe(depression.Cells.Min(c => (double)ground[c]));
            if (depression.Parent is { } parent)
            {
                parent.ShouldBeLessThan(depression.Index);
                var holds = found[parent].Cells.ToHashSet();
                depression.Cells.ShouldAllBe(c => holds.Contains(c));
                found[parent].SpillElevationM.ShouldBeGreaterThan(depression.SpillElevationM);
            }
        }

        // Every cell deep enough under the filled surface to count lies in an outermost depression or in a small one left out.
        var filled = InventedGround.Filled(grid, ground);
        var held = found.Where(d => d.Parent is null).SelectMany(d => d.Cells).ToHashSet();
        held.ShouldAllBe(c => filled[c] > ground[c]);
    }

    // The figures were taken before the nesting step grew with the depth. Whatever keeps a search
    // at the least thresholds within bounds must not move a search at the ones it starts from.
    [Theory]
    [InlineData(TerrainSearchKind.Depressions, 1d, 12d, 40, 37, "4A09901FEAB1E14F")]
    [InlineData(TerrainSearchKind.Depressions, 30d, 60d, 73, 58, "E196B517DDB1DE7E")]
    [InlineData(TerrainSearchKind.Entrances, 1d, 12d, 52, 44, "B578CE1A25D38224")]
    public void At_the_thresholds_a_search_starts_from_the_hollows_are_these(
        TerrainSearchKind kind, double cellMeters, double relief, int hollows, int nested, string digest)
    {
        var start = TerrainSearchRules.Defaults(kind, cellMeters, verticalAccuracyM: null);
        var grid = InventedGround.Grid(300, 300, cellMeters);
        var ground = RoughBasin(grid, relief, roughness: relief / 20d);

        var found = DepressionDelineation.Find(
            grid, ground, InventedGround.Filled(grid, ground), new DepressionLimits(start.MinDepthM, start.MinAreaM2));

        var all = string.Join('\n', found.Select(d => string.Create(
            CultureInfo.InvariantCulture,
            $"{d.Parent} {d.DeepestCell} {d.Cells.Count} {d.SpillElevationM:F4} {d.FloorElevationM:F4}")));
        (found.Count, found.Count(d => d.Parent is not null), Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(all)))[..16])
            .ShouldBe((hollows, nested, digest));
    }

    [Fact]
    public void Growth_asks_for_nothing_a_least_depth_of_a_metre_does_not()
    {
        DepressionLimits.GrowthStepM(0.1d).ShouldBe(0.01d, 1e-12);
        DepressionLimits.GrowthStepM(2d).ShouldBe(0.2d, 1e-12);
        DepressionLimits.GrowthStepM(1_000d).ShouldBe(0.25d, 1e-12);
        new DepressionLimits(1d, 0d).NestingStepM.ShouldBeGreaterThanOrEqualTo(DepressionLimits.MostGrowthM);
        TerrainSearchRules.Defaults(TerrainSearchKind.Depressions, 0.25d, null).MinDepthM.ShouldBeGreaterThanOrEqualTo(1d);
        TerrainSearchRules.Defaults(TerrainSearchKind.Entrances, 0.25d, null).MinDepthM.ShouldBeGreaterThanOrEqualTo(1d);
    }

    [Fact]
    public void A_large_rough_basin_is_searched_at_the_least_thresholds_within_the_bound_and_can_be_called_off()
    {
        var grid = InventedGround.Grid(800, 800);
        var ground = RoughBasin(grid, relief: 20d, roughness: 0.3d);
        var filled = InventedGround.Filled(grid, ground);
        Enumerable.Range(0, ground.Length).Count(c => filled[c] - ground[c] > 0.001f).ShouldBeGreaterThan(450_000);

        var took = Stopwatch.StartNew();
        var found = DepressionDelineation.Find(grid, ground, filled, new DepressionLimits(0.1d, 0d));

        found.Count.ShouldBeGreaterThan(1_000);
        // The basin itself is among them, and not only the pits in its slopes.
        found.Max(d => d.Cells.Count).ShouldBeGreaterThan(300_000);
        found.Sum(d => (long)d.Cells.Count).ShouldBeLessThanOrEqualTo(DepressionDelineation.MaxCopiedCells);
        took.Elapsed.ShouldBeLessThan(TimeSpan.FromMinutes(2));

        // Called off half way, which is among the hollows already found: it stops there and does
        // not first draw every one of them.
        using var calledOff = new CancellationTokenSource(took.Elapsed / 2);
        Should.Throw<OperationCanceledException>(
            () => DepressionDelineation.Find(grid, ground, filled, new DepressionLimits(0.1d, 0d), calledOff.Token));
    }

    [Fact]
    public void Ground_that_nests_past_the_bound_fails_by_name_before_the_cells_are_copied()
    {
        // Hollows at every height of a basin two kilometres deep: thousands of them, each inside
        // the next and each nearly the size of the basin.
        var grid = InventedGround.Grid(320, 320);
        var ground = RoughBasin(grid, relief: 2_000d, roughness: 60d);
        var filled = InventedGround.Filled(grid, ground);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var failure = Should.Throw<TerrainSearchException>(
            () => DepressionDelineation.Find(grid, ground, filled, new DepressionLimits(0.1d, 0d)));

        failure.Code.ShouldBe(TerrainSearchFailures.TooManyHollows);
        (GC.GetAllocatedBytesForCurrentThread() - before).ShouldBeLessThan(2L * sizeof(int) * DepressionDelineation.MaxCopiedCells);
    }

    /// <summary>A round basin the width of the grid, with wide bumps in it and every cell a little off.</summary>
    private static float[] RoughBasin(EvidenceGrid grid, double relief, double roughness)
    {
        var random = new Random(11);
        var middle = (grid.Columns - 1) / 2d;
        var bumps = Enumerable.Range(0, Math.Min(150, grid.Columns / 2))
            .Select(_ => (C: random.Next(grid.Columns), R: random.Next(grid.Rows), S: 3 + (random.NextDouble() * 15), H: random.NextDouble() * relief / 3d))
            .ToArray();
        return InventedGround.Surface(grid, (c, r) =>
            500d + (relief * (Math.Pow(c - middle, 2) + Math.Pow(r - middle, 2)) / (middle * middle))
            + bumps.Sum(b => InventedGround.Cone(c, r, b.C, b.R, b.S, b.H)) + (random.NextDouble() * roughness));
    }

    private static IReadOnlyList<DelineatedDepression> Find(EvidenceGrid grid, float[] ground) =>
        DepressionDelineation.Find(grid, ground, InventedGround.Filled(grid, ground), Limits);
}
