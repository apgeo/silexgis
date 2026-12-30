// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Potential;

namespace SilexGis.Domain.Tests;

/// <summary>Made-up ground whose hollows have a known depth, size and place, for the searches to find.</summary>
internal static class InventedGround
{
    /// <summary>A square of cells a metre wide, near enough square on the ground at this latitude.</summary>
    public static EvidenceGrid Grid(int columns, int rows, double cellMeters = 1d)
    {
        const double Latitude = 46d;
        var height = cellMeters / EvidenceGrid.MetersPerDegree;
        var width = height / Math.Cos(Latitude * Math.PI / 180d);
        return new EvidenceGrid(23d, Latitude + (rows * height / 2d), width, height, columns, rows, cellMeters);
    }

    /// <summary>The height at every cell, from its column and row.</summary>
    public static float[] Surface(EvidenceGrid grid, Func<int, int, double> height)
    {
        var cells = new float[grid.CellCount];
        for (var row = 0; row < grid.Rows; row++)
        {
            for (var column = 0; column < grid.Columns; column++)
            {
                cells[grid.IndexOf(column, row)] = (float)height(column, row);
            }
        }

        return cells;
    }

    /// <summary>How far below level ground a cone goes at a cell; nought outside it.</summary>
    public static double Cone(double column, double row, double atColumn, double atRow, double radius, double depth) =>
        -Math.Max(0d, depth * (1d - (Math.Sqrt(Math.Pow(column - atColumn, 2) + Math.Pow(row - atRow, 2)) / radius)));

    /// <summary>
    /// The ground with every closed hollow filled to where it spills: worked from the edge inwards,
    /// always from the lowest cell reached so far. Slow, short and exact, so that the tests do not
    /// rest on the program the application uses for it. Water leaves by the edge of the grid only.
    /// </summary>
    public static float[] Filled(EvidenceGrid grid, float[] elevation)
    {
        var filled = new float[elevation.Length];
        Array.Fill(filled, float.NaN);
        var waiting = new PriorityQueue<int, float>();
        for (var cell = 0; cell < elevation.Length; cell++)
        {
            var (row, column) = Math.DivRem(cell, grid.Columns);
            if (row == 0 || column == 0 || row == grid.Rows - 1 || column == grid.Columns - 1)
            {
                Reach(cell, elevation[cell]);
            }
        }

        while (waiting.TryDequeue(out var cell, out var level))
        {
            var (row, column) = Math.DivRem(cell, grid.Columns);
            for (var r = Math.Max(0, row - 1); r <= Math.Min(grid.Rows - 1, row + 1); r++)
            {
                for (var c = Math.Max(0, column - 1); c <= Math.Min(grid.Columns - 1, column + 1); c++)
                {
                    var next = grid.IndexOf(c, r);
                    Reach(next, Math.Max(level, elevation[next]));
                }
            }
        }

        return filled;

        void Reach(int cell, float level)
        {
            if (float.IsNaN(filled[cell]) && !float.IsNaN(elevation[cell]))
            {
                filled[cell] = level;
                waiting.Enqueue(cell, level);
            }
        }
    }

    /// <summary>
    /// The ground draining through each cell, in square metres, water moving to the steepest lower
    /// neighbour of the eight.
    /// </summary>
    public static float[] Drained(EvidenceGrid grid, float[] elevation)
    {
        var area = (float)(grid.CellMeters * grid.CellMeters);
        var drained = Array.ConvertAll(elevation, v => float.IsNaN(v) ? float.NaN : area);
        foreach (var cell in Enumerable.Range(0, elevation.Length)
            .Where(c => !float.IsNaN(elevation[c]))
            .OrderByDescending(c => elevation[c]))
        {
            var (row, column) = Math.DivRem(cell, grid.Columns);
            var steepest = 0d;
            var to = -1;
            for (var r = Math.Max(0, row - 1); r <= Math.Min(grid.Rows - 1, row + 1); r++)
            {
                for (var c = Math.Max(0, column - 1); c <= Math.Min(grid.Columns - 1, column + 1); c++)
                {
                    var next = grid.IndexOf(c, r);
                    var fall = (elevation[cell] - elevation[next]) / (r != row && c != column ? Math.Sqrt(2d) : 1d);
                    if (fall > steepest)
                    {
                        (steepest, to) = (fall, next);
                    }
                }
            }

            if (to >= 0)
            {
                drained[to] += drained[cell];
            }
        }

        return drained;
    }
}
