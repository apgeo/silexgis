// SPDX-License-Identifier: AGPL-3.0-or-later
using NetTopologySuite.Geometries;
using NetTopologySuite.Simplify;
using SilexGis.Domain.Potential;

namespace SilexGis.Domain.Terrain;

/// <summary>Draws the outline round a set of cells of a grid.</summary>
/// <remarks>
/// The outline follows the cells' own edges. Cells that meet only at a corner become separate
/// polygons, since one polygon pinched to a point there would not be a valid shape; the ground
/// inside is the same either way.
/// </remarks>
public static class CellOutline
{
    /// <summary>
    /// Positions beyond which an outline is smoothed. Its steps are the grid's, not the ground's,
    /// and a shape of a hundred thousand corners is slow to draw and slower to save.
    /// </summary>
    public const int MaxPositions = 20_000;

    /// <summary>The outline of the marked cells in degrees, or null when none is marked.</summary>
    public static Geometry? Of(EvidenceGrid grid, bool[] cells)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(cells);
        if (cells.Length != grid.CellCount)
        {
            throw new ArgumentException("One mark for every cell of the grid.", nameof(cells));
        }

        var part = Parts(grid, cells, out var parts);
        if (parts == 0)
        {
            return null;
        }

        var factory = new GeometryFactory(new PrecisionModel(), TerrainRasterPreparation.TargetEpsg);
        var shells = new LinearRing?[parts];
        var holes = new List<LinearRing>?[parts];
        var walked = new bool[4L * cells.Length];
        for (var cell = 0; cell < cells.Length; cell++)
        {
            for (var side = 0; side < 4; side++)
            {
                if (!cells[cell] || walked[(4L * cell) + side] || Marked(grid, cells, cell, side))
                {
                    continue;
                }

                foreach (var (ring, isShell) in Rings(grid, cells, walked, cell, side, factory))
                {
                    if (isShell)
                    {
                        shells[part[cell] - 1] = ring;
                    }
                    else
                    {
                        (holes[part[cell] - 1] ??= []).Add(ring);
                    }
                }
            }
        }

        var polygons = shells.Select((shell, i) => factory.CreatePolygon(shell!, holes[i]?.ToArray() ?? [])).ToArray();
        Geometry outline = polygons.Length == 1 ? polygons[0] : factory.CreateMultiPolygon(polygons);
        for (var tolerance = Math.Max(grid.CellWidthDegrees, grid.CellHeightDegrees);
             outline.NumPoints > MaxPositions && tolerance < 1d;
             tolerance *= 2d)
        {
            outline = TopologyPreservingSimplifier.Simplify(outline, tolerance);
        }

        outline.SRID = TerrainRasterPreparation.TargetEpsg;
        return outline;
    }

    // Sides of a cell, walked with the cell on the right hand: north going east, east going south,
    // south going west, west going north.
    private static readonly int[] AcrossColumn = [0, 1, 0, -1];
    private static readonly int[] AcrossRow = [-1, 0, 1, 0];

    private static bool Marked(EvidenceGrid grid, bool[] cells, int cell, int side) =>
        Neighbour(grid, cell, side) is { } next && cells[next];

    private static int? Neighbour(EvidenceGrid grid, int cell, int side)
    {
        var column = (cell % grid.Columns) + AcrossColumn[side];
        var row = (cell / grid.Columns) + AcrossRow[side];
        return column >= 0 && column < grid.Columns && row >= 0 && row < grid.Rows ? grid.IndexOf(column, row) : null;
    }

    /// <summary>Numbers each group of cells joined side to side, from one.</summary>
    private static int[] Parts(EvidenceGrid grid, bool[] cells, out int parts)
    {
        var part = new int[cells.Length];
        parts = 0;
        var queue = new Queue<int>();
        for (var start = 0; start < cells.Length; start++)
        {
            if (!cells[start] || part[start] != 0)
            {
                continue;
            }

            part[start] = ++parts;
            queue.Enqueue(start);
            while (queue.TryDequeue(out var cell))
            {
                for (var side = 0; side < 4; side++)
                {
                    if (Neighbour(grid, cell, side) is { } next && cells[next] && part[next] == 0)
                    {
                        part[next] = parts;
                        queue.Enqueue(next);
                    }
                }
            }
        }

        return part;
    }

    /// <summary>
    /// Walks one closed boundary, and cuts it into rings that touch nowhere but at a corner they
    /// share: a boundary that passes one corner twice is a shape and a hole meeting there.
    /// </summary>
    private static List<(LinearRing Ring, bool IsShell)> Rings(
        EvidenceGrid grid, bool[] cells, bool[] walked, int startCell, int startSide, GeometryFactory factory)
    {
        var rings = new List<(LinearRing, bool)>();
        var trail = new List<(int Column, int Row)>();
        var seenAt = new Dictionary<(int, int), int>();
        var (cell, side) = (startCell, startSide);
        do
        {
            walked[(4L * cell) + side] = true;
            var corner = StartOf(grid, cell, side);
            if (seenAt.TryGetValue(corner, out var from))
            {
                Close(from);
            }

            seenAt[corner] = trail.Count;
            trail.Add(corner);

            // At the end of a side: round the same cell if nothing is ahead of it, straight on
            // along the neighbour ahead if the ground stops level with this side, else turn left
            // along the cell beyond. Never across a corner to a cell joined only there.
            if (Neighbour(grid, cell, (side + 1) % 4) is not { } ahead || !cells[ahead])
            {
                side = (side + 1) % 4;
            }
            else if (Neighbour(grid, ahead, side) is not { } beyond || !cells[beyond])
            {
                cell = ahead;
            }
            else
            {
                cell = beyond;
                side = (side + 3) % 4;
            }
        }
        while ((cell, side) != (startCell, startSide));

        Close(0);
        return rings;

        void Close(int from)
        {
            var points = trail.GetRange(from, trail.Count - from);
            trail.RemoveRange(from, trail.Count - from);
            foreach (var point in points)
            {
                seenAt.Remove(point);
            }

            // Twice the signed area in cells; rows grow southwards, so a boundary walked with its
            // ground on the right comes out positive for a shape and negative for a hole.
            var doubled = 0L;
            var kept = new List<Coordinate>();
            for (var i = 0; i < points.Count; i++)
            {
                var before = points[(i + points.Count - 1) % points.Count];
                var here = points[i];
                var after = points[(i + 1) % points.Count];
                doubled += ((long)here.Column * after.Row) - ((long)after.Column * here.Row);
                if ((before.Column == here.Column) != (here.Column == after.Column))
                {
                    kept.Add(new Coordinate(
                        grid.West + (here.Column * grid.CellWidthDegrees),
                        grid.North - (here.Row * grid.CellHeightDegrees)));
                }
            }

            kept.Add(kept[0].Copy());
            rings.Add((factory.CreateLinearRing([.. kept]), doubled > 0));
        }
    }

    /// <summary>The corner a side starts at, counted in grid lines from the north-west.</summary>
    private static (int Column, int Row) StartOf(EvidenceGrid grid, int cell, int side)
    {
        var column = cell % grid.Columns;
        var row = cell / grid.Columns;
        return side switch
        {
            0 => (column, row),
            1 => (column + 1, row),
            2 => (column + 1, row + 1),
            _ => (column, row + 1),
        };
    }
}
