// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Potential;

namespace SilexGis.Domain.GroundSearch;

/// <summary>Neighbours of cells stored row by row.</summary>
internal static class GridCells
{
    /// <summary>The up to eight cells touching a cell by a side or a corner; answers how many were written.</summary>
    public static int Around(EvidenceGrid grid, int cell, Span<int> around)
    {
        var row = Math.DivRem(cell, grid.Columns, out var column);
        var count = 0;
        for (var r = Math.Max(0, row - 1); r <= Math.Min(grid.Rows - 1, row + 1); r++)
        {
            for (var c = Math.Max(0, column - 1); c <= Math.Min(grid.Columns - 1, column + 1); c++)
            {
                if (r != row || c != column)
                {
                    around[count++] = grid.IndexOf(c, r);
                }
            }
        }

        return count;
    }

    /// <summary>The distance in metres between the centres of two touching cells.</summary>
    public static double Distance(EvidenceGrid grid, int a, int b) =>
        a / grid.Columns != b / grid.Columns && a % grid.Columns != b % grid.Columns
            ? grid.CellMeters * Math.Sqrt(2d)
            : grid.CellMeters;

    /// <summary>
    /// Whether any of the cells lies on the outermost rows and columns of the grid or beside them,
    /// or beside a cell whose height is not known.
    /// </summary>
    /// <remarks>
    /// Beside counts because the outermost cells are where the filling lets water out: a depression
    /// cut off by the edge ends one cell short of it.
    /// </remarks>
    public static bool ReachEdge(EvidenceGrid grid, float[] elevation, IReadOnlyList<int> cells)
    {
        Span<int> around = stackalloc int[8];
        foreach (var cell in cells)
        {
            var row = Math.DivRem(cell, grid.Columns, out var column);
            if (row <= 1 || column <= 1 || row >= grid.Rows - 2 || column >= grid.Columns - 2)
            {
                return true;
            }

            var count = Around(grid, cell, around);
            for (var i = 0; i < count; i++)
            {
                if (float.IsNaN(elevation[around[i]]))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
