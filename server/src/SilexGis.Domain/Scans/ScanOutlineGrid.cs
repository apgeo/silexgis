// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Scans;

/// <summary>
/// An outline laid out so that the rock nearest a place can be asked for: its points gathered into
/// cubes a metre across. Places are given in metres from the outline's base.
/// </summary>
internal sealed class ScanOutlineGrid
{
    /// <summary>Cubes are numbered from the furthest corner an outline may reach, so no number is negative.</summary>
    private const int Half = ScanOutline.MaxOffsetM + 1;

    private const int Bits = 17;
    private const int Mask = (1 << Bits) - 1;

    /// <summary>
    /// The most heights looked at over one square metre. The deepest shafts known are some six hundred
    /// metres; an outline made to have rock at every height would be a hundred times that.
    /// </summary>
    private const int MostLevels = 1000;

    /// <summary>How many steps of a long walk are taken between two looks at whether to go on.</summary>
    private const int Stride = 1 << 16;

    private readonly int[] points;
    private readonly Dictionary<long, (int Start, int Count)> cubes;

    private ScanOutlineGrid(int[] points, Dictionary<long, (int Start, int Count)> cubes, double cellM)
    {
        this.points = points;
        this.cubes = cubes;
        CellM = cellM;
        var (min, max) = (new[] { int.MaxValue, int.MaxValue, int.MaxValue }, new[] { int.MinValue, int.MinValue, int.MinValue });
        for (var i = 0; i < points.Length; i++)
        {
            min[i % 3] = Math.Min(min[i % 3], points[i]);
            max[i % 3] = Math.Max(max[i % 3], points[i]);
        }

        Min = (min[0] / 1000.0, min[1] / 1000.0, min[2] / 1000.0);
        Max = (max[0] / 1000.0, max[1] / 1000.0, max[2] / 1000.0);
    }

    /// <summary>The size of the outline's own cells.</summary>
    public double CellM { get; }

    /// <summary>The corner of the box all the points lie in.</summary>
    public (double X, double Y, double Z) Min { get; }

    /// <summary>The opposite corner.</summary>
    public (double X, double Y, double Z) Max { get; }

    /// <summary>
    /// Lays an outline out, or answers null when more of its points lie in one cube than cells fit
    /// there. No outline has that, and one made to would turn every question asked of it into a walk
    /// through millions of points.
    /// </summary>
    public static ScanOutlineGrid? Of(ScanOutline outline, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(outline);
        var from = outline.Millimetres;
        var count = outline.Count;
        var keys = new long[count];
        var order = new int[count];
        for (var i = 0; i < count; i++)
        {
            StopAt(i, ct);
            keys[i] = Key(Cube(from[i * 3]), Cube(from[(i * 3) + 1]), Cube(from[(i * 3) + 2]));
            order[i] = i;
        }

        ct.ThrowIfCancellationRequested();
        Array.Sort(keys, order);
        ct.ThrowIfCancellationRequested();

        // A cube that does not begin where a cell does cuts through one more each way.
        var across = (int)Math.Ceiling(1 / outline.CellM) + 1;
        var most = across * across * across;
        var cubes = new Dictionary<long, (int Start, int Count)>();
        for (var start = 0; start < count;)
        {
            var end = start + 1;
            while (end < count && keys[end] == keys[start])
            {
                end++;
            }

            if (end - start > most)
            {
                return null;
            }

            cubes[keys[start]] = (start, end - start);
            start = end;
        }

        var points = new int[count * 3];
        for (var i = 0; i < count; i++)
        {
            StopAt(i, ct);
            from.Slice(order[i] * 3, 3).CopyTo(points.AsSpan(i * 3, 3));
        }

        return new ScanOutlineGrid(points, cubes, outline.CellM);
    }

    /// <summary>How far a place is from the box the points lie in on the map, whatever its height.</summary>
    public double ToBoxOnTheMap(in Place at) => ToBox(at with { Z = Min.Z });

    /// <summary>How far a place is from the box the points lie in; nothing when it is inside.</summary>
    public double ToBox(in Place at)
    {
        var x = Math.Max(0, Math.Max(Min.X - at.X, at.X - Max.X));
        var y = Math.Max(0, Math.Max(Min.Y - at.Y, at.Y - Max.Y));
        var z = Math.Max(0, Math.Max(Min.Z - at.Z, at.Z - Max.Z));
        return Math.Sqrt((x * x) + (y * y) + (z * z));
    }

    /// <summary>The point nearest a place and how far it is, or null when none is within <paramref name="within"/> metres.</summary>
    public (double DistanceM, Place Point)? Nearest(in Place at, double within)
    {
        // Also where a place that is no place leaves: nothing is within reach of it.
        if (!(ToBox(at) <= within))
        {
            return null;
        }

        var (cx, cy, cz) = ((int)Math.Floor(at.X), (int)Math.Floor(at.Y), (int)Math.Floor(at.Z));
        var (x, y, z) = (at.X * 1000, at.Y * 1000, at.Z * 1000);
        var best = within * within * 1e6;
        var found = -1;

        // Outward a layer of cubes at a time. A cube in layer n is at least n - 1 metres away.
        for (var layer = 0; layer == 0 || (layer - 1) * (layer - 1) * 1e6 <= best; layer++)
        {
            for (var dx = -layer; dx <= layer; dx++)
            {
                for (var dy = -layer; dy <= layer; dy++)
                {
                    var side = Math.Abs(dx) == layer || Math.Abs(dy) == layer;
                    for (var dz = -layer; dz <= layer; dz += side || layer == 0 ? 1 : 2 * layer)
                    {
                        // Most of the cubes around are further away than the rock found already.
                        if (ToCube(at, cx + dx, cy + dy, cz + dz) > best || !TryCube(cx + dx, cy + dy, cz + dz, out var cube))
                        {
                            continue;
                        }

                        for (var i = cube.Start * 3; i < (cube.Start + cube.Count) * 3; i += 3)
                        {
                            var (px, py, pz) = (points[i] - x, points[i + 1] - y, points[i + 2] - z);
                            var distance = (px * px) + (py * py) + (pz * pz);
                            if (distance <= best)
                            {
                                best = distance;
                                found = i / 3;
                            }
                        }
                    }
                }
            }
        }

        return found < 0 ? null : (Math.Sqrt(best) / 1000, PointAt(found));
    }

    /// <summary>
    /// The way the rock faces around a place on it, or null when what is there is too little or too
    /// uneven to have one: a corner, a boulder, the edge of what was scanned.
    /// </summary>
    /// <param name="at">A point of the outline.</param>
    /// <param name="radius">How far around it is looked, at most a metre.</param>
    public Facing? FacingAt(in Place at, double radius)
    {
        var (cx, cy, cz) = ((int)Math.Floor(at.X), (int)Math.Floor(at.Y), (int)Math.Floor(at.Z));
        var count = 0;
        double sx = 0, sy = 0, sz = 0, xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
        for (var dx = -1; dx <= 1; dx++)
        {
            for (var dy = -1; dy <= 1; dy++)
            {
                for (var dz = -1; dz <= 1; dz++)
                {
                    if (ToCube(at, cx + dx, cy + dy, cz + dz) > radius * radius * 1e6
                        || !TryCube(cx + dx, cy + dy, cz + dz, out var cube))
                    {
                        continue;
                    }

                    for (var i = cube.Start; i < cube.Start + cube.Count; i++)
                    {
                        // Counted from the place itself, so that the sums stay small.
                        var point = PointAt(i);
                        var (x, y, z) = (point.X - at.X, point.Y - at.Y, point.Z - at.Z);
                        if ((x * x) + (y * y) + (z * z) > radius * radius)
                        {
                            continue;
                        }

                        count++;
                        sx += x;
                        sy += y;
                        sz += z;
                        xx += x * x;
                        xy += x * y;
                        xz += x * z;
                        yy += y * y;
                        yz += y * z;
                        zz += z * z;
                    }
                }
            }
        }

        if (count < 6)
        {
            return null;
        }

        var middle = new Place(at.X + (sx / count), at.Y + (sy / count), at.Z + (sz / count));
        xx -= sx * sx / count;
        xy -= sx * sy / count;
        xz -= sx * sz / count;
        yy -= sy * sy / count;
        yz -= sy * sz / count;
        zz -= sz * sz / count;

        // The plane through the points, solved for the axis it is steepest against, which is the one
        // of the three that cannot divide by nothing unless the points lie along a line.
        var byX = (yy * zz) - (yz * yz);
        var byY = (xx * zz) - (xz * xz);
        var byZ = (xx * yy) - (xy * xy);
        var normal = byX >= byY && byX >= byZ
            ? new Place(byX, (xz * yz) - (xy * zz), (xy * yz) - (xz * yy))
            : byY >= byZ
                ? new Place((xz * yz) - (xy * zz), byY, (xy * xz) - (yz * xx))
                : new Place((xy * yz) - (xz * yy), (xy * xz) - (yz * xx), byZ);
        var length = normal.To(default);
        if (!(length > 1e-9))
        {
            return null;
        }

        normal = new Place(normal.X / length, normal.Y / length, normal.Z / length);

        // How far the points lie from that plane, by the root of the mean square.
        var (nx, ny, nz) = (normal.X, normal.Y, normal.Z);
        var apart = (nx * nx * xx) + (ny * ny * yy) + (nz * nz * zz) + (2 * ((nx * ny * xy) + (nx * nz * xz) + (ny * nz * yz)));
        return apart / count <= radius * radius / 9 ? new Facing(middle, normal) : null;
    }

    /// <summary>
    /// The one height that sets most of these places on rock when all are raised by it, and how many it
    /// does that for, to about a metre; null when there is no rock above or below any of them.
    /// </summary>
    /// <remarks>
    /// Every place is raised to every height there is rock at straight above and below it, and the
    /// height most of them share is taken. Raising each to its nearest rock would not do: that is the
    /// floor for one and the roof for the next, a passage's height apart.
    /// </remarks>
    public (int UpM, int Places)? CommonRise(IEnumerable<Place> places, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(places);
        var columns = Columns(ct);
        var votes = new Dictionary<int, int>();
        var own = new HashSet<int>();
        foreach (var at in places)
        {
            ct.ThrowIfCancellationRequested();
            if (!(Math.Abs(at.X) < Half && Math.Abs(at.Y) < Half && Math.Abs(at.Z) < Half)
                || !columns.TryGetValue(((int)Math.Floor(at.X), (int)Math.Floor(at.Y)), out var levels))
            {
                continue;
            }

            own.Clear();
            foreach (var level in levels)
            {
                // Any rise that brings the place within a metre of the middle of that cube.
                var up = level + 0.5 - at.Z;
                for (var rise = (int)Math.Ceiling(up - 1); rise <= up + 1; rise++)
                {
                    own.Add(rise);
                }
            }

            foreach (var rise in own)
            {
                votes[rise] = votes.GetValueOrDefault(rise) + 1;
            }
        }

        if (votes.Count == 0)
        {
            return null;
        }

        // Neighbouring rises share their places; of those that do equally well the middle one is meant.
        var most = votes.Values.Max();
        var best = votes.Where(v => v.Value == most).Select(v => v.Key).Order().ToList();
        return (best[best.Count / 2], most);
    }

    /// <summary>The heights, in whole metres, there is rock at over every square metre.</summary>
    private Dictionary<(int X, int Y), List<int>> Columns(CancellationToken ct)
    {
        var columns = new Dictionary<(int X, int Y), List<int>>();
        var walked = 0;
        foreach (var key in cubes.Keys)
        {
            StopAt(walked++, ct);
            var at = ((int)(key >> (2 * Bits)) - Half, (int)((key >> Bits) & Mask) - Half);
            if (!columns.TryGetValue(at, out var levels))
            {
                columns[at] = levels = [];
            }

            if (levels.Count < MostLevels)
            {
                levels.Add((int)(key & Mask) - Half);
            }
        }

        return columns;
    }

    private static void StopAt(int step, CancellationToken ct)
    {
        if (step % Stride == 0)
        {
            ct.ThrowIfCancellationRequested();
        }
    }

    private Place PointAt(int i) => new(points[i * 3] / 1000.0, points[(i * 3) + 1] / 1000.0, points[(i * 3) + 2] / 1000.0);

    /// <summary>The square of how far a place is from a cube, in millimetres; nothing when it is inside.</summary>
    private static double ToCube(in Place at, int cx, int cy, int cz)
    {
        var x = Math.Max(0, Math.Max(cx - at.X, at.X - cx - 1));
        var y = Math.Max(0, Math.Max(cy - at.Y, at.Y - cy - 1));
        var z = Math.Max(0, Math.Max(cz - at.Z, at.Z - cz - 1));
        return ((x * x) + (y * y) + (z * z)) * 1e6;
    }

    private bool TryCube(int x, int y, int z, out (int Start, int Count) cube)
    {
        cube = default;
        return x is > -Half and < Half && y is > -Half and < Half && z is > -Half and < Half
            && cubes.TryGetValue(Key(x, y, z), out cube);
    }

    private static int Cube(int millimetres) => (int)Math.Floor(millimetres / 1000.0);

    private static long Key(int x, int y, int z) =>
        ((long)(x + Half) << (2 * Bits)) | ((long)(y + Half) << Bits) | (uint)(z + Half);

    /// <summary>A place, or a direction, in metres from the outline's base.</summary>
    internal readonly record struct Place(double X, double Y, double Z)
    {
        public double To(in Place other)
        {
            var (x, y, z) = (X - other.X, Y - other.Y, Z - other.Z);
            return Math.Sqrt((x * x) + (y * y) + (z * z));
        }

        public Place Along(in Place other, double share) =>
            new(X + ((other.X - X) * share), Y + ((other.Y - Y) * share), Z + ((other.Z - Z) * share));
    }

    /// <summary>A flat piece of rock: a point of it, and the direction it faces.</summary>
    internal readonly record struct Facing(Place At, Place Normal)
    {
        /// <summary>How far a place is on one side of it, less than nothing on the other.</summary>
        public double Side(in Place place) =>
            ((place.X - At.X) * Normal.X) + ((place.Y - At.Y) * Normal.Y) + ((place.Z - At.Z) * Normal.Z);
    }
}
