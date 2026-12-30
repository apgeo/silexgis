// SPDX-License-Identifier: AGPL-3.0-or-later
using NetTopologySuite.Geometries;
using NetTopologySuite.Operation.Union;
using Shouldly;
using SilexGis.Domain.Potential;
using SilexGis.Domain.Terrain;

namespace SilexGis.Domain.Tests;

/// <summary>The outline round a set of cells: valid, and holding exactly those cells.</summary>
public sealed class CellOutlineTests
{
    [Fact]
    public void One_cell_is_its_own_square()
    {
        var outline = Of(".#.").ShouldBeOfType<Polygon>();

        outline.SRID.ShouldBe(4326);
        outline.NumPoints.ShouldBe(5);
        outline.EnvelopeInternal.ShouldBe(new Envelope(101, 102, 49, 50));
    }

    [Fact]
    public void No_cell_has_no_outline() => Of("...").ShouldBeNull();

    [Fact]
    public void An_outline_has_a_corner_only_where_it_turns()
    {
        var outline = Of("#..", "#..", "###").ShouldBeOfType<Polygon>();

        outline.NumPoints.ShouldBe(7);
        outline.Area.ShouldBe(5d);
    }

    [Fact]
    public void Ground_left_out_in_the_middle_is_a_hole()
    {
        var outline = Of("###", "#.#", "###").ShouldBeOfType<Polygon>();

        outline.NumInteriorRings.ShouldBe(1);
        outline.Area.ShouldBe(8d);
    }

    [Fact]
    public void Cells_that_meet_only_at_a_corner_are_drawn_apart()
    {
        var outline = Of("#.", ".#").ShouldBeOfType<MultiPolygon>();

        outline.NumGeometries.ShouldBe(2);
        outline.IsValid.ShouldBeTrue();
    }

    [Fact]
    public void A_ring_that_closes_only_at_a_corner_is_a_shape_with_a_hole_touching_it_there()
    {
        // The gap in the middle meets the open ground outside at one corner and nowhere else.
        var outline = Of("####", "#.##", "##.#", "##.#").ShouldBeOfType<Polygon>();

        outline.IsValid.ShouldBeTrue();
        outline.Area.ShouldBe(13d);
        outline.NumInteriorRings.ShouldBe(1);
    }

    [Fact]
    public void Any_set_of_cells_comes_out_valid_and_is_exactly_those_cells()
    {
        var random = new Random(7);
        for (var round = 0; round < 300; round++)
        {
            var grid = GridOf(random.Next(1, 12), random.Next(1, 12));
            var share = 0.2 + (random.NextDouble() * 0.7);
            var cells = Enumerable.Range(0, grid.CellCount).Select(_ => random.NextDouble() < share).ToArray();
            var outline = CellOutline.Of(grid, cells);
            if (!cells.Any(c => c))
            {
                outline.ShouldBeNull();
                continue;
            }

            outline.ShouldNotBeNull();
            outline.IsValid.ShouldBeTrue($"round {round}");
            var squares = CascadedPolygonUnion.Union(
                [.. Enumerable.Range(0, cells.Length).Where(i => cells[i]).Select(i => (Geometry)Square(grid, i))]);
            outline.SymmetricDifference(squares).Area.ShouldBe(0d, 1e-9, $"round {round}");
        }
    }

    [Fact]
    public void An_outline_of_too_many_corners_is_smoothed_and_stays_valid()
    {
        // A comb: every other column one cell longer, four corners a tooth.
        const int Columns = 12_000;
        var grid = new EvidenceGrid(10d, 45d, 0.0001, 0.0001, Columns, 3, 10d);
        var cells = Enumerable.Range(0, grid.CellCount)
            .Select(i => i / Columns > 0 || i % 2 == 0).ToArray();

        var outline = CellOutline.Of(grid, cells);

        outline.ShouldNotBeNull();
        outline.NumPoints.ShouldBeLessThanOrEqualTo(CellOutline.MaxPositions);
        outline.IsValid.ShouldBeTrue();
    }

    /// <summary>Cells drawn as text, one degree each, the north-west corner at 100° east, 50° north.</summary>
    private static Geometry? Of(params string[] rows) =>
        CellOutline.Of(GridOf(rows[0].Length, rows.Length), [.. rows.SelectMany(r => r).Select(c => c == '#')]);

    private static EvidenceGrid GridOf(int columns, int rows) => new(100d, 50d, 1d, 1d, columns, rows, 111_320d);

    private static Polygon Square(EvidenceGrid grid, int cell)
    {
        var west = grid.West + (cell % grid.Columns);
        var north = grid.North - (cell / grid.Columns);
        return new GeometryFactory().CreatePolygon(
        [
            new Coordinate(west, north), new Coordinate(west + 1, north), new Coordinate(west + 1, north - 1),
            new Coordinate(west, north - 1), new Coordinate(west, north),
        ]);
    }
}
