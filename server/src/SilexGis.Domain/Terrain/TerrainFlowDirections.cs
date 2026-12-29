// SPDX-License-Identifier: AGPL-3.0-or-later
using NetTopologySuite.Geometries;
using SilexGis.Domain.Potential;

namespace SilexGis.Domain.Terrain;

/// <summary>The ground that drains to one place.</summary>
/// <param name="Cells">Which cells of the grid belong to it.</param>
/// <param name="Count">How many.</param>
/// <param name="AreaM2">Their area on the ground, in square metres.</param>
/// <param name="ReachesEdge">
/// Whether any of them lies at the edge of the computed ground or beside a hole in it. What drains
/// in from beyond was not seen, so the area is then the least it can be.
/// </param>
public sealed record TerrainCatchment(bool[] Cells, int Count, double AreaM2, bool ReachesEdge);

/// <summary>
/// Where each cell of a run sends its water: to one of its eight neighbours, or nowhere.
/// </summary>
/// <remarks>
/// <para>
/// The steepest-descent directions the analysis program works out (the D8 method), one byte a cell:
/// a power of two naming the neighbour, clockwise from the north-east one, nought where water
/// stays, and <see cref="NoGround"/> where there is no elevation. Following them backwards from a
/// place gives the ground that drains to it.
/// </para>
/// <para>
/// The walk is done here and not by the analysis program on purpose: that program would have to be
/// handed the place asked about, and nothing but elevation is ever handed to it.
/// </para>
/// </remarks>
public sealed class TerrainFlowDirections
{
    /// <summary>What a cell with no elevation holds.</summary>
    public const byte NoGround = 255;

    // Clockwise from the north-east neighbour, the order the powers of two name them in.
    private static readonly int[] ColumnStep = [1, 1, 1, 0, -1, -1, -1, 0];
    private static readonly int[] RowStep = [-1, 0, 1, 1, 1, 0, -1, -1];

    private readonly EvidenceGrid grid;
    private readonly byte[] directions;

    public TerrainFlowDirections(EvidenceGrid grid, byte[] directions)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(directions);
        if (directions.Length != grid.CellCount)
        {
            throw new ArgumentException("One direction for every cell of the grid.", nameof(directions));
        }

        this.grid = grid;
        this.directions = directions;
    }

    /// <summary>Whether a byte is one this type can read.</summary>
    public static bool IsDirection(int value) =>
        value is 0 or NoGround || (value is > 0 and <= 128 && (value & (value - 1)) == 0);

    public bool HasGround(int cell) => directions[cell] != NoGround;

    /// <summary>
    /// Whether water runs into this cell and does not leave it. A cell at the edge of the computed
    /// ground has no lower neighbour that is known of, which is not the same thing.
    /// </summary>
    public bool IsSink(int cell) => directions[cell] == 0 && !AtEdge(cell);

    /// <summary>
    /// Whether water is lost sight of in this cell: it lies at the edge of the computed ground or
    /// beside a hole in it, and no neighbour that is known of is lower.
    /// </summary>
    public bool LeavesSight(int cell) => directions[cell] == 0 && AtEdge(cell);

    /// <summary>How many places among these cells keep their water, a level floor counting once.</summary>
    public int SinksIn(bool[] among)
    {
        ArgumentNullException.ThrowIfNull(among);
        var counted = new bool[directions.Length];
        var sinks = 0;
        for (var cell = 0; cell < counted.Length; cell++)
        {
            if (among[cell] && !counted[cell] && IsSink(cell))
            {
                sinks++;
                foreach (var at in Floor(cell))
                {
                    counted[at] = true;
                }
            }
        }

        return sinks;
    }

    /// <summary>
    /// The cells whose drained area may be short of the truth: those at the edge of the computed
    /// ground, and every cell further down their water's way.
    /// </summary>
    public bool[] EdgeFed()
    {
        var fed = new bool[directions.Length];
        for (var start = 0; start < fed.Length; start++)
        {
            if (!HasGround(start) || !AtEdge(start))
            {
                continue;
            }

            // Each step marks a cell, and a marked cell's way down has been marked already.
            for (var cell = start; cell >= 0 && !fed[cell]; cell = Downstream(cell))
            {
                fed[cell] = true;
            }
        }

        return fed;
    }

    /// <summary>
    /// A distance worked out from degrees is off by a little; without this a cell exactly at the
    /// limit, as the second one along a row is for two cells, would count or not by chance.
    /// </summary>
    private const double RoundingMeters = 0.001d;

    /// <summary>
    /// The cell a place is moved to: of those with ground whose centre lies within a distance, the
    /// one the most ground drains through, and of equals the nearest. Null when there is none.
    /// </summary>
    /// <remarks>
    /// A point put on a map by hand, or measured with a receiver, falls beside the valley line of
    /// the elevation as often as on it, and one cell beside it drains a strip of hillside. The cell
    /// holding the point itself is always looked at, however short the distance.
    /// </remarks>
    public (int Cell, double MovedMeters)? Snap(
        IReadOnlyList<float> cellsUpslope, double longitude, double latitude, double withinMeters)
    {
        ArgumentNullException.ThrowIfNull(cellsUpslope);
        if (grid.CellAt(longitude, latitude) is not { } home)
        {
            return null;
        }

        var reach = (int)Math.Ceiling(withinMeters / grid.CellMeters) + 1;
        var (homeColumn, homeRow) = (home % grid.Columns, home / grid.Columns);
        (int Cell, double Moved)? best = null;
        for (var row = Math.Max(0, homeRow - reach); row <= Math.Min(grid.Rows - 1, homeRow + reach); row++)
        {
            for (var column = Math.Max(0, homeColumn - reach); column <= Math.Min(grid.Columns - 1, homeColumn + reach); column++)
            {
                var cell = grid.IndexOf(column, row);
                var moved = MetersBetween(cell, longitude, latitude);
                if (!HasGround(cell) || (cell != home && moved > withinMeters + RoundingMeters))
                {
                    continue;
                }

                if (best is not { } held || cellsUpslope[cell] > cellsUpslope[held.Cell]
                    || (cellsUpslope[cell] == cellsUpslope[held.Cell] && moved < held.Moved))
                {
                    best = (cell, moved);
                }
            }
        }

        return best is { } found ? (found.Cell, found.Moved) : null;
    }

    /// <summary>Of these cells, the one the most ground drains through; null when none has ground.</summary>
    public int? Lowest(IReadOnlyList<float> cellsUpslope, bool[] among)
    {
        ArgumentNullException.ThrowIfNull(cellsUpslope);
        ArgumentNullException.ThrowIfNull(among);
        int? best = null;
        for (var cell = 0; cell < among.Length; cell++)
        {
            if (among[cell] && HasGround(cell) && (best is null || cellsUpslope[cell] > cellsUpslope[best.Value]))
            {
                best = cell;
            }
        }

        return best;
    }

    /// <summary>Metres from a cell's centre to a place.</summary>
    public double MetersBetween(int cell, double longitude, double latitude)
    {
        var east = (grid.LongitudeOf(cell % grid.Columns) - longitude) * grid.MetersPerDegreeLongitude;
        var north = (grid.LatitudeOf(cell / grid.Columns) - latitude) * EvidenceGrid.MetersPerDegree;
        return Math.Sqrt((east * east) + (north * north));
    }

    /// <summary>
    /// The ground that drains to a cell. For a cell water does not leave, to the whole level floor
    /// it is part of: every cell of a flat floor is as low as the others, and which one of them the
    /// water of a given slope reaches first is chance.
    /// </summary>
    public TerrainCatchment CatchmentOf(int cell)
    {
        var inside = new bool[directions.Length];
        var queue = new Queue<int>();
        inside[cell] = true;
        queue.Enqueue(cell);
        if (IsSink(cell))
        {
            foreach (var at in Floor(cell))
            {
                if (!inside[at])
                {
                    inside[at] = true;
                    queue.Enqueue(at);
                }
            }
        }

        var count = 0;
        var area = 0d;
        var reachesEdge = false;
        while (queue.TryDequeue(out var at))
        {
            count++;
            area += CellAreaM2(at / grid.Columns);
            reachesEdge |= AtEdge(at);
            foreach (var (next, step) in Neighbours(at))
            {
                // The neighbour drains here when its own direction is the opposite of the step to it.
                if (!inside[next] && directions[next] == 1 << ((step + 4) % 8))
                {
                    inside[next] = true;
                    queue.Enqueue(next);
                }
            }
        }

        return new TerrainCatchment(inside, count, area, reachesEdge);
    }

    /// <summary>The centre of a cell, in degrees.</summary>
    public Coordinate CentreOf(int cell) =>
        new(grid.LongitudeOf(cell % grid.Columns), grid.LatitudeOf(cell / grid.Columns));

    /// <summary>
    /// The level floor a cell that keeps its water is part of, the cell itself first. Two
    /// neighbours that both keep their water are level with one another: had either been lower, the
    /// other would have drained into it.
    /// </summary>
    private List<int> Floor(int cell)
    {
        var floor = new List<int> { cell };
        var seen = new HashSet<int> { cell };
        for (var i = 0; i < floor.Count; i++)
        {
            foreach (var (next, _) in Neighbours(floor[i]))
            {
                if (IsSink(next) && seen.Add(next))
                {
                    floor.Add(next);
                }
            }
        }

        return floor;
    }

    private double CellAreaM2(int row) =>
        grid.CellHeightDegrees * EvidenceGrid.MetersPerDegree
        * grid.CellWidthDegrees * EvidenceGrid.MetersPerDegree * Math.Cos(grid.LatitudeOf(row) * Math.PI / 180d);

    private int Downstream(int cell)
    {
        var direction = directions[cell];
        if (direction is 0 or NoGround)
        {
            return -1;
        }

        var step = System.Numerics.BitOperations.TrailingZeroCount(direction);
        var column = (cell % grid.Columns) + ColumnStep[step];
        var row = (cell / grid.Columns) + RowStep[step];
        return column >= 0 && column < grid.Columns && row >= 0 && row < grid.Rows ? grid.IndexOf(column, row) : -1;
    }

    /// <summary>Whether a cell has a neighbour the run knows nothing of.</summary>
    private bool AtEdge(int cell)
    {
        var neighbours = 0;
        foreach (var (next, _) in Neighbours(cell))
        {
            if (!HasGround(next))
            {
                return true;
            }

            neighbours++;
        }

        return neighbours < 8;
    }

    private IEnumerable<(int Cell, int Step)> Neighbours(int cell)
    {
        var column = cell % grid.Columns;
        var row = cell / grid.Columns;
        for (var step = 0; step < 8; step++)
        {
            var c = column + ColumnStep[step];
            var r = row + RowStep[step];
            if (c >= 0 && c < grid.Columns && r >= 0 && r < grid.Rows)
            {
                yield return (grid.IndexOf(c, r), step);
            }
        }
    }
}
