// SPDX-License-Identifier: AGPL-3.0-or-later
using NetTopologySuite.Geometries;
using SilexGis.Domain.Potential;

namespace SilexGis.Domain.GroundSearch;

/// <summary>What counts as a depression while the ground is taken apart.</summary>
/// <param name="MinDepthM">The least depth, in metres, from the rim to the lowest point.</param>
/// <param name="MinAreaM2">The least area, in square metres, counted in cells below the rim.</param>
public sealed record DepressionLimits(double MinDepthM, double MinAreaM2)
{
    /// <summary>
    /// How much deeper than the hollows inside it a wider hollow has to be to count as one of its
    /// own, as a share of <see cref="MinDepthM"/>.
    /// </summary>
    /// <remarks>
    /// Two sinkholes whose shared saddle lies a hand's breadth below the outer rim are two
    /// sinkholes, not two inside a third. The share is this application's own choice, not a
    /// published figure.
    /// </remarks>
    public const double NestingShare = 0.25d;

    public double NestingStepM => MinDepthM * NestingShare;
}

/// <summary>One closed depression: the ground below the lowest point of its rim.</summary>
/// <param name="Index">Its place in the list it came in; a depression always follows the one it lies in.</param>
/// <param name="Parent">The <see cref="Index"/> of the depression this one lies in, or null.</param>
/// <param name="Cells">The cells below the rim, as places in the grid's row-by-row order.</param>
/// <param name="DeepestCell">The lowest of them.</param>
/// <param name="SpillElevationM">The height water would have to reach before it ran out: the lowest point of the rim.</param>
/// <param name="FloorElevationM">The height of the deepest cell.</param>
/// <param name="VolumeM3">The space between the ground and a level surface at the spill height.</param>
/// <param name="TouchesEdge">
/// Whether it reaches the edge of the searched ground or a hole in the elevation. Its rim may then
/// lie where nothing was read, so its depth, area and volume are the least they can be.
/// </param>
/// <param name="Outline">The line at the spill height around it, in degrees; ground standing higher inside it is not cut out.</param>
public sealed record DelineatedDepression(
    int Index,
    int? Parent,
    IReadOnlyList<int> Cells,
    int DeepestCell,
    double SpillElevationM,
    double FloorElevationM,
    double VolumeM3,
    bool TouchesEdge,
    Polygon Outline)
{
    public double DepthM => SpillElevationM - FloorElevationM;
}

/// <summary>
/// Takes the ground apart into closed depressions and the depressions inside them.
/// </summary>
/// <remarks>
/// <para>
/// It is given the heights and the same ground with every depression filled to the level at which
/// water standing there would run out. Touching cells that were raised are one outermost
/// depression, and all of them were raised to one height: had two of them different levels, the
/// higher would have run out through the lower.
/// </para>
/// <para>
/// <b>Nested depressions.</b> Filling says nothing of what lies inside an outermost depression. That
/// is found by raising water through it: cells are taken from the lowest up, each new low point
/// starts a pool, and where two pools meet is the saddle between them — the spill height of both.
/// When at least two of the pools meeting are deep and wide enough to count, each is a depression
/// inside whatever holds the merged pool; when fewer are, the small ones are roughness on the
/// floor of the large one and leave no trace.
/// </para>
/// <para>
/// Cells touch along their sides and at their corners alike, as they do for the filling.
/// </para>
/// </remarks>
public static class DepressionDelineation
{
    /// <summary>Depths below this, in metres, are the rounding of single-precision heights and not ground.</summary>
    public const double DepthNoiseM = 0.001d;

    /// <summary>The depressions of a grid, each after the one it lies in.</summary>
    /// <param name="elevation">The heights in metres, one per cell, not-a-number where unknown.</param>
    /// <param name="filled">The same ground with every depression filled to its spill height.</param>
    public static IReadOnlyList<DelineatedDepression> Find(
        EvidenceGrid grid,
        float[] elevation,
        float[] filled,
        DepressionLimits limits,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(elevation);
        ArgumentNullException.ThrowIfNull(filled);
        ArgumentNullException.ThrowIfNull(limits);
        if (elevation.Length != grid.CellCount || filled.Length != grid.CellCount)
        {
            throw new ArgumentException("One height and one filled height for every cell of the grid.", nameof(elevation));
        }

        var work = new Work(grid, elevation, limits);
        var seen = new bool[grid.CellCount];
        var queue = new Queue<int>();
        Span<int> around = stackalloc int[8];
        for (var start = 0; start < seen.Length; start++)
        {
            if (seen[start] || !Raised(elevation, filled, start))
            {
                continue;
            }

            ct.ThrowIfCancellationRequested();
            var cells = new List<int>();
            var spill = double.NegativeInfinity;
            var floor = double.PositiveInfinity;
            seen[start] = true;
            queue.Enqueue(start);
            while (queue.TryDequeue(out var cell))
            {
                cells.Add(cell);
                spill = Math.Max(spill, filled[cell]);
                floor = Math.Min(floor, elevation[cell]);
                var count = GridCells.Around(grid, cell, around);
                for (var i = 0; i < count; i++)
                {
                    var next = around[i];
                    if (!seen[next] && Raised(elevation, filled, next))
                    {
                        seen[next] = true;
                        queue.Enqueue(next);
                    }
                }
            }

            if (work.Counts(spill - floor, cells.Count))
            {
                work.TakeApart(cells, spill);
            }
        }

        return work.Finish();
    }

    // Written so that a cell of unknown height, whose difference is not a number, is never raised.
    private static bool Raised(float[] elevation, float[] filled, int cell) =>
        (double)filled[cell] - elevation[cell] > DepthNoiseM;

    /// <summary>A pool of rising water: the cells it covers and the depressions already closed inside it.</summary>
    private sealed class Pool
    {
        public List<int> Cells = [];
        public int DeepestCell;
        public double FloorM;
        public List<Node> Inside = [];

        // The water rises, so no cell stands above its surface; what has to be told apart is only
        // the cells standing exactly at it.
        public double SurfaceM;
        public int AtSurface;

        public void Add(int cell, double level)
        {
            Cells.Add(cell);
            AtSurface = level > SurfaceM ? 1 : AtSurface + 1;
            SurfaceM = level;
        }

        /// <summary>How many cells lie below a level the water has reached.</summary>
        public int Below(double level) => level > SurfaceM ? Cells.Count : Cells.Count - AtSurface;
    }

    /// <summary>A depression found, before it has a number.</summary>
    private sealed record Node(int[] Cells, int DeepestCell, double SpillM, double FloorM, List<Node> Inside);

    private sealed class Work(EvidenceGrid grid, float[] elevation, DepressionLimits limits)
    {
        private readonly double cellArea = grid.CellMeters * grid.CellMeters;
        private readonly List<Node> outermost = [];

        // The pool each cell has been put in while one outermost depression is taken apart: a link
        // towards the cell that stands for its pool, -1 for dry ground.
        private readonly int[] links = NewLinks(grid.CellCount);

        public bool Counts(double depthM, int cells) =>
            depthM >= limits.MinDepthM - DepthNoiseM && cells * cellArea >= limits.MinAreaM2;

        public void TakeApart(List<int> cells, double spillM)
        {
            var order = cells.ToArray();
            var heights = Array.ConvertAll(order, c => elevation[c]);
            Array.Sort(heights, order);

            var pools = new Dictionary<int, Pool>();
            Span<int> around = stackalloc int[8];
            Span<int> meeting = stackalloc int[8];
            foreach (var cell in order)
            {
                double level = elevation[cell];
                var met = 0;
                var count = GridCells.Around(grid, cell, around);
                for (var i = 0; i < count; i++)
                {
                    if (links[around[i]] < 0)
                    {
                        continue;
                    }

                    var root = Root(around[i]);
                    if (!meeting[..met].Contains(root))
                    {
                        meeting[met++] = root;
                    }
                }

                if (met == 0)
                {
                    links[cell] = cell;
                    var started = new Pool { DeepestCell = cell, FloorM = level, SurfaceM = level };
                    started.Add(cell, level);
                    pools[cell] = started;
                    continue;
                }

                var into = met == 1 ? meeting[0] : Merge(pools, meeting[..met], level);
                links[cell] = into;
                pools[into].Add(cell, level);
            }

            // Every cell lies below the one spill height they share, so one pool holds them all.
            foreach (var pool in pools.Values)
            {
                outermost.AddRange(Close(pool, spillM));
            }

            foreach (var cell in order)
            {
                links[cell] = -1;
            }
        }

        /// <summary>Joins pools that meet at a level, closing each that counts as a depression when at least two do.</summary>
        private int Merge(Dictionary<int, Pool> pools, ReadOnlySpan<int> meeting, double level)
        {
            var largest = meeting[0];
            var counting = 0;
            var atSurface = 0;
            foreach (var root in meeting)
            {
                var pool = pools[root];
                largest = pool.Cells.Count > pools[largest].Cells.Count ? root : largest;
                counting += CountsAt(pool, level) ? 1 : 0;
                atSurface += pool.SurfaceM < level ? 0 : pool.AtSurface;
            }

            var kept = pools[largest];
            if (counting >= 2)
            {
                kept.Inside = CountsAt(kept, level) ? Close(kept, level) : [];
            }

            foreach (var root in meeting)
            {
                if (root == largest)
                {
                    continue;
                }

                var pool = pools[root];
                if (counting < 2)
                {
                    kept.Inside.AddRange(pool.Inside);
                }
                else if (CountsAt(pool, level))
                {
                    kept.Inside.AddRange(Close(pool, level));
                }

                if (pool.FloorM < kept.FloorM)
                {
                    (kept.FloorM, kept.DeepestCell) = (pool.FloorM, pool.DeepestCell);
                }

                kept.Cells.AddRange(pool.Cells);
                links[root] = largest;
                pools.Remove(root);
            }

            (kept.SurfaceM, kept.AtSurface) = (level, atSurface);
            return largest;
        }

        private bool CountsAt(Pool pool, double level) => Counts(level - pool.FloorM, pool.Below(level));

        /// <summary>
        /// A pool as a depression spilling at a level — or, when it is hardly deeper than the
        /// depressions already closed inside it, those depressions in its place.
        /// </summary>
        private List<Node> Close(Pool pool, double level)
        {
            if (pool.Inside.Count > 0 && level - pool.Inside.Max(n => n.SpillM) < limits.NestingStepM)
            {
                return pool.Inside;
            }

            return [new Node([.. pool.Cells.Where(c => elevation[c] < level)], pool.DeepestCell, level, pool.FloorM, pool.Inside)];
        }

        private int Root(int cell)
        {
            while (links[cell] != cell)
            {
                links[cell] = links[links[cell]];
                cell = links[cell];
            }

            return cell;
        }

        public IReadOnlyList<DelineatedDepression> Finish()
        {
            var found = new List<DelineatedDepression>();
            var tracer = new CellOutline(grid);
            var waiting = new Stack<(Node Node, int? Parent)>();
            foreach (var node in Enumerable.Reverse(outermost))
            {
                waiting.Push((node, null));
            }

            while (waiting.TryPop(out var next))
            {
                var (node, parent) = next;
                var index = found.Count;
                found.Add(new DelineatedDepression(
                    index,
                    parent,
                    node.Cells,
                    node.DeepestCell,
                    node.SpillM,
                    node.FloorM,
                    node.Cells.Sum(c => node.SpillM - elevation[c]) * cellArea,
                    GridCells.ReachEdge(grid, elevation, node.Cells),
                    tracer.AtLevel(node.Cells, elevation, node.SpillM)));
                foreach (var inside in Enumerable.Reverse(node.Inside))
                {
                    waiting.Push((inside, index));
                }
            }

            return found;
        }

        private static int[] NewLinks(int cells)
        {
            var links = new int[cells];
            Array.Fill(links, -1);
            return links;
        }
    }
}
