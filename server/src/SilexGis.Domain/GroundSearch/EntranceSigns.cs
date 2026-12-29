// SPDX-License-Identifier: AGPL-3.0-or-later
using NetTopologySuite.Geometries;
using SilexGis.Domain.Potential;

namespace SilexGis.Domain.GroundSearch;

/// <summary>A short, sharp step in the ground: a few touching cells where it falls away steeply.</summary>
/// <param name="Cells">The cells the ground falls from and those it falls to.</param>
/// <param name="FootCell">The lowest of them, where an opening at the foot of the step would be.</param>
/// <param name="TopElevationM">The height of the highest cell.</param>
/// <param name="FootElevationM">The height of the lowest.</param>
/// <param name="SteepnessDegrees">The steepest fall between two touching cells of the step.</param>
public sealed record SharpDrop(
    IReadOnlyList<int> Cells,
    int FootCell,
    double TopElevationM,
    double FootElevationM,
    double SteepnessDegrees,
    bool TouchesEdge,
    Polygon Outline)
{
    public double HeightM => TopElevationM - FootElevationM;
}

/// <summary>The signs of a possible cave entrance that can be read off fine ground.</summary>
/// <remarks>
/// None of them is a cave. A shaft, a collapse and a doorway at the foot of a step all show as one
/// of these; so do a quarry corner, a cellar and a road cutting. Known entrances play no part in
/// any of it, neither in what is found nor in how it is ranked.
/// </remarks>
public static class EntranceSigns
{
    /// <summary>
    /// How steep the sides of a depression are on average: the slope of a cone as deep as it and
    /// of the same area.
    /// </summary>
    public static double SideSteepnessDegrees(double depthM, double areaM2) =>
        areaM2 > 0d ? Math.Atan2(depthM, Math.Sqrt(areaM2 / Math.PI)) * 180d / Math.PI : 0d;

    /// <summary>
    /// The short steps in the ground: connected steep cells, high enough together and covering no
    /// more than the area given. A longer one is a cliff line and is left out, and so is one that
    /// shares ground with a depression already found, whose own side it is.
    /// </summary>
    /// <param name="taken">Cells of the depressions already found.</param>
    public static IReadOnlyList<SharpDrop> Drops(
        EvidenceGrid grid,
        float[] elevation,
        double minHeightM,
        double minSteepnessDegrees,
        double maxAreaM2,
        IReadOnlySet<int> taken,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(elevation);
        ArgumentNullException.ThrowIfNull(taken);

        // The fall from each steep cell to its steepest neighbour below, and that neighbour with it.
        var least = Math.Tan(minSteepnessDegrees * Math.PI / 180d);
        var fall = new float[grid.CellCount];
        var part = new bool[grid.CellCount];
        Span<int> around = stackalloc int[8];
        for (var cell = 0; cell < fall.Length; cell++)
        {
            if (float.IsNaN(elevation[cell]))
            {
                continue;
            }

            var steepest = 0d;
            var below = -1;
            var count = GridCells.Around(grid, cell, around);
            for (var i = 0; i < count; i++)
            {
                var gradient = ((double)elevation[cell] - elevation[around[i]]) / GridCells.Distance(grid, cell, around[i]);
                if (gradient > steepest)
                {
                    (steepest, below) = (gradient, around[i]);
                }
            }

            if (below >= 0 && steepest >= least)
            {
                fall[cell] = (float)steepest;
                part[cell] = true;
                part[below] = true;
            }
        }

        var cellArea = grid.CellMeters * grid.CellMeters;
        var tracer = new CellOutline(grid);
        var found = new List<SharpDrop>();
        var queue = new Queue<int>();
        for (var start = 0; start < part.Length; start++)
        {
            if (!part[start])
            {
                continue;
            }

            ct.ThrowIfCancellationRequested();
            var cells = new List<int>();
            part[start] = false;
            queue.Enqueue(start);
            while (queue.TryDequeue(out var cell))
            {
                cells.Add(cell);
                var count = GridCells.Around(grid, cell, around);
                for (var i = 0; i < count; i++)
                {
                    if (part[around[i]])
                    {
                        part[around[i]] = false;
                        queue.Enqueue(around[i]);
                    }
                }
            }

            if (cells.Count * cellArea > maxAreaM2 || cells.Exists(taken.Contains))
            {
                continue;
            }

            var foot = cells.MinBy(c => elevation[c]);
            var top = cells.Max(c => (double)elevation[c]);
            if (top - elevation[foot] >= minHeightM)
            {
                found.Add(new SharpDrop(
                    cells,
                    foot,
                    top,
                    elevation[foot],
                    Math.Atan(cells.Max(c => (double)fall[c])) * 180d / Math.PI,
                    GridCells.ReachEdge(grid, elevation, cells),
                    tracer.Halfway(cells)));
            }
        }

        return found;
    }

    /// <summary>
    /// The ground, in square metres, whose surface water ends in a depression: what has gathered
    /// at each of its cells that water cannot leave.
    /// </summary>
    /// <param name="drainedM2">
    /// For each cell, the ground draining through it and its own, on the ground as it is, with no
    /// depression filled.
    /// </param>
    /// <remarks>
    /// Water moves from a cell to its steepest lower neighbour, so it stops exactly where no
    /// neighbour is lower. On a level floor that is every cell of the floor, each holding what
    /// reached it, and the sum over them counts every drained cell once.
    /// </remarks>
    public static double DrainedInto(
        EvidenceGrid grid, float[] elevation, float[] drainedM2, IReadOnlyList<int> cells)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(elevation);
        ArgumentNullException.ThrowIfNull(drainedM2);
        ArgumentNullException.ThrowIfNull(cells);

        var total = 0d;
        Span<int> around = stackalloc int[8];
        foreach (var cell in cells)
        {
            var leaves = false;
            var count = GridCells.Around(grid, cell, around);
            for (var i = 0; i < count && !leaves; i++)
            {
                leaves = elevation[around[i]] < elevation[cell];
            }

            if (!leaves && !float.IsNaN(drainedM2[cell]))
            {
                total += drainedM2[cell];
            }
        }

        return total;
    }

    /// <summary>The ground draining over a step: the most that passes any one of its cells.</summary>
    public static double DrainedOver(float[] drainedM2, IReadOnlyList<int> cells)
    {
        ArgumentNullException.ThrowIfNull(drainedM2);
        ArgumentNullException.ThrowIfNull(cells);
        return cells.Max(c => float.IsNaN(drainedM2[c]) ? 0d : drainedM2[c]);
    }
}

/// <summary>
/// Which candidate to look at first, from nought to a hundred, with the three parts it is made of,
/// each from nought to one.
/// </summary>
/// <remarks>
/// The plain mean of the parts. It is an order for a list and nothing more: the bounds below are
/// this application's own round figures, not a published or a fitted scale, so a score of eighty
/// is not a chance of eighty in a hundred, and scores from two searches over different ground are
/// not to be compared.
/// </remarks>
/// <param name="Depth">How deep or high it is; ten metres or more counts in full.</param>
/// <param name="Steepness">How steep its sides are; nothing at thirty degrees, in full at eighty.</param>
/// <param name="Drainage">
/// How much ground drains to it, by powers of ten: nothing at a hundred square metres, in full at
/// ten thousand.
/// </param>
public sealed record EntranceScore(double Depth, double Steepness, double Drainage)
{
    public const double FullDepthM = 10d;
    public const double LeastSteepnessDegrees = 30d;
    public const double FullSteepnessDegrees = 80d;
    public const double LeastDrainageM2 = 100d;
    public const double FullDrainageM2 = 10_000d;

    public double Total => 100d * (Depth + Steepness + Drainage) / 3d;

    public static EntranceScore Of(double depthM, double steepnessDegrees, double drainedM2) => new(
        Share(depthM, 0d, FullDepthM),
        Share(steepnessDegrees, LeastSteepnessDegrees, FullSteepnessDegrees),
        drainedM2 <= LeastDrainageM2
            ? 0d
            : Share(Math.Log10(drainedM2), Math.Log10(LeastDrainageM2), Math.Log10(FullDrainageM2)));

    private static double Share(double value, double nothing, double full) =>
        Math.Clamp((value - nothing) / (full - nothing), 0d, 1d);
}
