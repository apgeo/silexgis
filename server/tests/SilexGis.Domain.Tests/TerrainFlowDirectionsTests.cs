// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Potential;
using SilexGis.Domain.Terrain;

namespace SilexGis.Domain.Tests;

/// <summary>
/// The ground that drains to a place, on invented surfaces whose answer is known: a tilted plane, a
/// closed bowl, a cone, a valley, and rough ground checked against its own drained counts.
/// </summary>
public sealed class TerrainFlowDirectionsTests
{
    private const int Size = 21;
    private const double Cell = 10d;

    // On the equator, where a cell is as wide in degrees as it is high.
    private static readonly EvidenceGrid Grid = GridOf(Size, Size);

    private static EvidenceGrid GridOf(int columns, int rows)
    {
        const double Degrees = Cell / EvidenceGrid.MetersPerDegree;
        return new EvidenceGrid(10d, rows * Degrees / 2d, Degrees, Degrees, columns, rows, Cell);
    }

    [Fact]
    public void On_a_plane_a_place_drains_the_strip_straight_above_it()
    {
        var (directions, upslope) = Flow(Grid, (_, row) => 1_000d - row);

        var catchment = directions.CatchmentOf(Grid.IndexOf(10, 7));

        catchment.Count.ShouldBe(8);
        upslope[Grid.IndexOf(10, 7)].ShouldBe(8f);
        catchment.Cells[Grid.IndexOf(10, 0)].ShouldBeTrue();
        catchment.Cells[Grid.IndexOf(9, 3)].ShouldBeFalse();
        catchment.AreaM2.ShouldBe(8 * Cell * Cell, 0.01);
        catchment.ReachesEdge.ShouldBeTrue(); // the strip begins at the top of what was computed
    }

    [Fact]
    public void A_place_at_the_edge_does_not_take_in_the_rest_of_the_edge()
    {
        // The bottom row of a plane is level and none of its cells has a lower neighbour that is
        // known of, which would look like the floor of a hollow.
        var (directions, _) = Flow(Grid, (_, row) => 1_000d - row);
        var bottom = Grid.IndexOf(10, Size - 1);

        directions.IsSink(bottom).ShouldBeFalse();
        directions.LeavesSight(bottom).ShouldBeTrue();
        directions.LeavesSight(Grid.IndexOf(10, 3)).ShouldBeFalse();
        directions.CatchmentOf(bottom).Count.ShouldBe(Size);
        directions.SinksIn([.. Enumerable.Repeat(true, Grid.CellCount)]).ShouldBe(0);
    }

    [Fact]
    public void A_closed_bowl_drains_to_its_bottom_and_nothing_beyond_the_rim_does()
    {
        // Falls to the middle out to eight cells, and away from it beyond.
        var (directions, _) = Flow(Grid, (column, row) =>
        {
            var r = Radius(column, row);
            return r <= 8 ? r : 16 - r;
        });
        var bottom = Grid.IndexOf(10, 10);

        directions.IsSink(bottom).ShouldBeTrue();
        directions.LeavesSight(bottom).ShouldBeFalse();
        directions.SinksIn([.. Enumerable.Repeat(true, Grid.CellCount)]).ShouldBe(1);
        var catchment = directions.CatchmentOf(bottom);

        catchment.ReachesEdge.ShouldBeFalse();
        for (var cell = 0; cell < Grid.CellCount; cell++)
        {
            var r = Radius(cell % Size, cell / Size);
            if (r < 7.5)
            {
                catchment.Cells[cell].ShouldBeTrue($"cell {cell} at {r:0.0} cells");
            }
            else if (r > 9.5)
            {
                catchment.Cells[cell].ShouldBeFalse($"cell {cell} at {r:0.0} cells");
            }
        }
    }

    [Fact]
    public void The_whole_level_floor_of_a_hollow_is_one_sink_whichever_cell_is_asked_about()
    {
        var (directions, _) = Flow(Grid, (column, row) => Math.Max(3d, Radius(column, row) <= 8 ? Radius(column, row) : 16 - Radius(column, row)));

        directions.SinksIn([.. Enumerable.Repeat(true, Grid.CellCount)]).ShouldBe(1);
        var middle = directions.CatchmentOf(Grid.IndexOf(10, 10));
        var side = directions.CatchmentOf(Grid.IndexOf(12, 10));

        middle.Cells.ShouldBe(side.Cells);
        middle.Count.ShouldBeGreaterThan(150);
    }

    [Fact]
    public void Nothing_drains_to_the_top_of_a_cone_but_the_top()
    {
        var (directions, _) = Flow(Grid, (column, row) => 100d - Radius(column, row));

        var catchment = directions.CatchmentOf(Grid.IndexOf(10, 10));

        catchment.Count.ShouldBe(1);
        catchment.ReachesEdge.ShouldBeFalse();
    }

    [Fact]
    public void In_a_valley_the_line_drains_both_sides_and_a_place_beside_it_is_moved_onto_it()
    {
        // Sides falling to the middle column, which itself falls southwards.
        var (directions, upslope) = Flow(Grid, (column, row) => (2d * Math.Abs(column - 10)) + (Size - row));
        var line = Grid.IndexOf(10, 15);
        var (longitude, latitude) = (Grid.LongitudeOf(11), Grid.LatitudeOf(15));

        var stayed = directions.Snap(upslope, longitude, latitude, 0d);
        var moved = directions.Snap(upslope, longitude, latitude, Cell);

        stayed!.Value.Cell.ShouldBe(Grid.IndexOf(11, 15));
        moved!.Value.Cell.ShouldBe(line);
        moved.Value.MovedMeters.ShouldBe(Cell, 0.01);
        directions.CatchmentOf(line).Count.ShouldBeGreaterThan(directions.CatchmentOf(stayed.Value.Cell).Count * 5);
        directions.CatchmentOf(line).Count.ShouldBe((int)upslope[line]);
    }

    [Fact]
    public void A_place_off_the_grid_or_on_ground_without_elevation_is_answered_with_nothing()
    {
        var (directions, upslope) = Flow(Grid, (column, _) => column < 10 ? double.NaN : 100d + column);

        directions.Snap(upslope, Grid.West - 1d, 0d, 100d).ShouldBeNull();
        directions.Snap(upslope, Grid.LongitudeOf(2), Grid.LatitudeOf(5), Cell).ShouldBeNull();
        directions.Snap(upslope, Grid.LongitudeOf(9), Grid.LatitudeOf(5), Cell)!.Value.Cell.ShouldBe(Grid.IndexOf(10, 5));
    }

    [Fact]
    public void Everything_below_the_edge_or_a_hole_may_drain_more_than_was_seen()
    {
        // Falls south; a hole in the elevation halfway down one column. A bowl drains only itself.
        var (plane, _) = Flow(Grid, (column, row) => (column, row) == (5, 10) ? double.NaN : 1_000d - row);
        var (bowl, _) = Flow(Grid, (column, row) =>
        {
            var r = Radius(column, row);
            return r <= 8 ? r : 16 - r;
        });

        plane.EdgeFed().Where((fed, cell) => plane.HasGround(cell) && !fed).Count().ShouldBe(0);
        bowl.EdgeFed()[Grid.IndexOf(10, 10)].ShouldBeFalse();
        bowl.EdgeFed()[Grid.IndexOf(0, 0)].ShouldBeTrue();
        plane.CatchmentOf(Grid.IndexOf(5, 13)).Count.ShouldBe(3);
        plane.CatchmentOf(Grid.IndexOf(5, 13)).ReachesEdge.ShouldBeTrue();
    }

    [Fact]
    public void The_lowest_cell_of_an_outline_is_the_one_most_ground_drains_through()
    {
        var (directions, upslope) = Flow(Grid, (_, row) => 1_000d - row);
        var among = new bool[Grid.CellCount];
        among[Grid.IndexOf(4, 4)] = among[Grid.IndexOf(4, 5)] = among[Grid.IndexOf(4, 6)] = true;

        directions.Lowest(upslope, among).ShouldBe(Grid.IndexOf(4, 6));
        directions.Lowest(upslope, new bool[Grid.CellCount]).ShouldBeNull();
    }

    [Fact]
    public void On_rough_ground_every_catchment_holds_as_many_cells_as_drain_through_its_place()
    {
        var random = new Random(20);
        var grid = GridOf(31, 17);
        var heights = Enumerable.Range(0, grid.CellCount).Select(_ => random.NextDouble() * 100d).ToArray();
        var (directions, upslope) = Flow(grid, (column, row) => heights[grid.IndexOf(column, row)]);

        for (var cell = 0; cell < grid.CellCount; cell++)
        {
            directions.CatchmentOf(cell).Count.ShouldBe((int)upslope[cell], $"cell {cell}");
        }
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(128, true)]
    [InlineData(255, true)]
    [InlineData(3, false)]
    [InlineData(256, false)]
    [InlineData(-1, false)]
    public void Only_a_neighbour_none_or_no_ground_is_a_direction(int value, bool expected) =>
        TerrainFlowDirections.IsDirection(value).ShouldBe(expected);

    private static double Radius(int column, int row) => Math.Sqrt(((column - 10) * (column - 10)) + ((row - 10) * (row - 10)));

    /// <summary>
    /// Steepest descent worked out the plain way, and the cells draining through each found by
    /// following every cell down: a second reckoning for the walk upwards to be held against.
    /// </summary>
    private static (TerrainFlowDirections Directions, float[] Upslope) Flow(EvidenceGrid grid, Func<int, int, double> height)
    {
        int[] stepColumn = [1, 1, 1, 0, -1, -1, -1, 0];
        int[] stepRow = [-1, 0, 1, 1, 1, 0, -1, -1];
        var directions = new byte[grid.CellCount];
        var next = new int[grid.CellCount];
        for (var row = 0; row < grid.Rows; row++)
        {
            for (var column = 0; column < grid.Columns; column++)
            {
                var cell = grid.IndexOf(column, row);
                var here = height(column, row);
                next[cell] = -1;
                if (double.IsNaN(here))
                {
                    directions[cell] = TerrainFlowDirections.NoGround;
                    continue;
                }

                var steepest = 0d;
                for (var step = 0; step < 8; step++)
                {
                    var (c, r) = (column + stepColumn[step], row + stepRow[step]);
                    if (c < 0 || c >= grid.Columns || r < 0 || r >= grid.Rows)
                    {
                        continue;
                    }

                    // North-east, south-east, south-west and north-west are the even steps.
                    var fall = (here - height(c, r)) / (step % 2 == 0 ? Math.Sqrt(2d) : 1d);
                    if (fall > steepest)
                    {
                        steepest = fall;
                        directions[cell] = (byte)(1 << step);
                        next[cell] = grid.IndexOf(c, r);
                    }
                }
            }
        }

        var upslope = new float[grid.CellCount];
        for (var start = 0; start < upslope.Length; start++)
        {
            for (var cell = directions[start] == TerrainFlowDirections.NoGround ? -1 : start; cell >= 0; cell = next[cell])
            {
                upslope[cell]++;
            }
        }

        return (new TerrainFlowDirections(grid, directions), upslope);
    }
}
