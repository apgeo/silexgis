// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers.Binary;
using System.Text;

namespace SilexGis.Domain.TestData;

/// <summary>A point of a generated cloud: its position, how bright the return was and when it was taken.</summary>
public readonly record struct TestDataLasPoint(double X, double Y, double Z, ushort Intensity, double GpsTime);

/// <summary>
/// Writes invented point clouds as LAS 1.2 files, and makes one from a generated cave's survey:
/// points on the walls of its passages, the way a scan of the cave would show them.
/// </summary>
/// <remarks>
/// <para>
/// LAS 1.2 with point record format 1 — position, intensity, return, classification and GPS time,
/// 28 bytes a point — because it is the oldest form every reader takes and it carries the time a
/// scanner's points are ordered by. Coordinates are stored to the millimetre (scale 0.001) from
/// an offset at the cloud's whole-metre corner, so a cave's few hundred metres fit an integer with
/// room to spare.
/// </para>
/// <para>
/// A cloud with no coordinate system is written without one: no GeoTIFF keys, no WKT record. The
/// application takes such a file — a coordinate system is a fact it records about a cloud, not a
/// condition of accepting it — and a cave scan in the survey's own metres about its entrance is
/// exactly what a handheld scanner hands over before it is placed on the map. When a system is
/// given, it is written as the OGC WKT record under the projection writer's identifier.
/// </para>
/// </remarks>
public static class TestDataLas
{
    /// <summary>The public header of a 1.2 file.</summary>
    public const int HeaderBytes = 227;

    /// <summary>A point record of format 1.</summary>
    public const int PointRecordBytes = 28;

    /// <summary>Millimetres: the precision every coordinate is stored to.</summary>
    public const double Scale = 0.001;

    /// <summary>The fixed header of a variable-length record.</summary>
    private const int VlrHeaderBytes = 54;

    /// <summary>The least half-size a passage is drawn with, so a squeeze surveyed as zero still has walls.</summary>
    private const double MinHalf = 0.2;

    private const string ProjectionUserId = "LASF_Projection";
    private const ushort OgcWktRecordId = 2112;

    /// <summary>
    /// The points as a LAS 1.2 file of point format 1, with <paramref name="wktCrs"/> as the OGC WKT
    /// record when one is given and no coordinate system at all otherwise. The header's extent is
    /// that of the stored, millimetre-rounded coordinates.
    /// </summary>
    public static byte[] Write(IReadOnlyList<TestDataLasPoint> points, string? wktCrs = null)
    {
        ArgumentNullException.ThrowIfNull(points);

        byte[] vlr = wktCrs is null ? [] : WktRecord(wktCrs);
        var offsetToPoints = HeaderBytes + vlr.Length;
        var file = new byte[offsetToPoints + ((long)points.Count * PointRecordBytes)];
        var span = file.AsSpan();

        (double X, double Y, double Z) offset = points.Count == 0
            ? (0, 0, 0)
            : (Math.Floor(points.Min(p => p.X)), Math.Floor(points.Min(p => p.Y)), Math.Floor(points.Min(p => p.Z)));

        int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue;
        int maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
        for (var i = 0; i < points.Count; i++)
        {
            var p = points[i];
            var x = Stored(p.X, offset.X);
            var y = Stored(p.Y, offset.Y);
            var z = Stored(p.Z, offset.Z);
            (minX, maxX) = (Math.Min(minX, x), Math.Max(maxX, x));
            (minY, maxY) = (Math.Min(minY, y), Math.Max(maxY, y));
            (minZ, maxZ) = (Math.Min(minZ, z), Math.Max(maxZ, z));

            var record = span.Slice(offsetToPoints + (i * PointRecordBytes), PointRecordBytes);
            BinaryPrimitives.WriteInt32LittleEndian(record, x);
            BinaryPrimitives.WriteInt32LittleEndian(record[4..], y);
            BinaryPrimitives.WriteInt32LittleEndian(record[8..], z);
            BinaryPrimitives.WriteUInt16LittleEndian(record[12..], p.Intensity);
            // Return 1 of 1: a wall answers once.
            record[14] = 1 | (1 << 3);
            // Class 1, "unclassified": looked at and not sorted, which is what a raw scan is.
            record[15] = 1;
            BinaryPrimitives.WriteDoubleLittleEndian(record[20..], p.GpsTime);
        }

        "LASF"u8.CopyTo(span);
        span[24] = 1;
        span[25] = 2;
        Ascii(span.Slice(26, 32), "SilexGIS test data");
        Ascii(span.Slice(58, 32), TestDataGeoFiles.Creator);
        BinaryPrimitives.WriteUInt16LittleEndian(span[94..], HeaderBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(span[96..], (uint)offsetToPoints);
        BinaryPrimitives.WriteUInt32LittleEndian(span[100..], wktCrs is null ? 0u : 1u);
        span[104] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(span[105..], PointRecordBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(span[107..], (uint)points.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(span[111..], (uint)points.Count);
        Doubles(span[131..], Scale, Scale, Scale);
        Doubles(span[155..], offset.X, offset.Y, offset.Z);
        if (points.Count > 0)
        {
            // The specification's order: max x, min x, max y, min y, max z, min z.
            Doubles(span[179..], Real(maxX, offset.X), Real(minX, offset.X), Real(maxY, offset.Y));
            Doubles(span[203..], Real(minY, offset.Y), Real(maxZ, offset.Z), Real(minZ, offset.Z));
        }

        vlr.CopyTo(span[HeaderBytes..]);
        return file;
    }

    /// <summary>
    /// Up to <paramref name="maxPoints"/> points on the walls of the network's passages, in its own
    /// metres about the main entrance: each survey leg but the splays drawn as an elliptic tube
    /// whose half-widths are the stations' left and right and whose half-heights are their up and
    /// down, blended along the leg. Legs share the points by their wall area, at no more than a
    /// hundred points a square metre, and the points are timed one after another as a scanner
    /// would take them.
    /// </summary>
    public static IReadOnlyList<TestDataLasPoint> PassageCloud(TestDataRng rng, CaveNetwork network, int maxPoints)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(network);
        ArgumentOutOfRangeException.ThrowIfNegative(maxPoints);

        var legs = network.Legs.Where(l => !l.Splay && network.Length(l) > 0).ToList();
        if (legs.Count == 0 || maxPoints == 0)
        {
            return [];
        }

        // Each leg's wall area, as the perimeter of its mean ellipse (Ramanujan) times its length.
        var cumulative = new double[legs.Count];
        var total = 0.0;
        for (var i = 0; i < legs.Count; i++)
        {
            var a = network.Stations[legs[i].From];
            var b = network.Stations[legs[i].To];
            var halfWidth = Math.Max(MinHalf, (a.Left + a.Right + b.Left + b.Right) / 4);
            var halfHeight = Math.Max(MinHalf, (a.Up + a.Down + b.Up + b.Down) / 4);
            var perimeter = Math.PI * ((3 * (halfWidth + halfHeight)) - Math.Sqrt(((3 * halfWidth) + halfHeight) * (halfWidth + (3 * halfHeight))));
            total += perimeter * network.Length(legs[i]);
            cumulative[i] = total;
        }

        var count = (int)Math.Min(maxPoints, Math.Ceiling(total * 100));
        var points = new List<TestDataLasPoint>(count);
        for (var n = 0; n < count; n++)
        {
            var at = Array.BinarySearch(cumulative, rng.NextDouble() * total);
            var leg = legs[Math.Min(at < 0 ? ~at : at, legs.Count - 1)];
            var a = network.Stations[leg.From];
            var b = network.Stations[leg.To];
            var t = rng.NextDouble();

            var (dx, dy, dz) = (b.X - a.X, b.Y - a.Y, b.Z - a.Z);
            var length = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
            (dx, dy, dz) = (dx / length, dy / length, dz / length);

            // Across the passage: level and square to the leg; for a vertical leg, east.
            var (rx, ry) = (dy, -dx);
            var across = Math.Sqrt((rx * rx) + (ry * ry));
            (rx, ry) = across > 1e-6 ? (rx / across, ry / across) : (1.0, 0.0);

            // Up the passage's section: square to both, pointing skywards.
            var (ux, uy, uz) = (ry * dz, -(rx * dz), (rx * dy) - (ry * dx));
            if (uz < 0)
            {
                (ux, uy, uz) = (-ux, -uy, -uz);
            }

            var angle = rng.NextDouble() * 2 * Math.PI;
            var (cos, sin) = (Math.Cos(angle), Math.Sin(angle));
            var side = Math.Max(MinHalf, cos >= 0 ? Blend(a.Right, b.Right, t) : Blend(a.Left, b.Left, t));
            var vertical = Math.Max(MinHalf, sin >= 0 ? Blend(a.Up, b.Up, t) : Blend(a.Down, b.Down, t));
            // The wall's roughness: a couple of centimetres either way.
            var radial = 1 + (rng.Normal() * 0.01);
            var h = cos * side * radial;
            var v = sin * vertical * radial;

            var x = a.X + (t * (b.X - a.X)) + (h * rx) + (v * ux);
            var y = a.Y + (t * (b.Y - a.Y)) + (h * ry) + (v * uy);
            var z = a.Z + (t * (b.Z - a.Z)) + (v * uz);

            // A floor answers brighter than a wet roof; the rest is the rock's own scatter.
            var intensity = (ushort)Math.Clamp(1800 - (700 * sin) + (rng.Normal() * 250), 0, ushort.MaxValue);
            points.Add(new TestDataLasPoint(Math.Round(x, 3), Math.Round(y, 3), Math.Round(z, 3), intensity, Math.Round(n * 1e-4, 6)));
        }

        return points;
    }

    private static double Blend(double a, double b, double t) => a + ((b - a) * t);

    private static int Stored(double value, double offset) =>
        checked((int)Math.Round((value - offset) / Scale, MidpointRounding.AwayFromZero));

    private static double Real(int stored, double offset) => offset + (stored * Scale);

    private static byte[] WktRecord(string wkt)
    {
        var text = Encoding.UTF8.GetBytes(wkt);
        if (text.Length + 1 > ushort.MaxValue)
        {
            throw new ArgumentException("The coordinate system's text is longer than a LAS record holds.", nameof(wkt));
        }

        var record = new byte[VlrHeaderBytes + text.Length + 1];
        Ascii(record.AsSpan(2, 16), ProjectionUserId);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(18), OgcWktRecordId);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(20), (ushort)(text.Length + 1));
        Ascii(record.AsSpan(22, 32), "OGC coordinate system WKT");
        text.CopyTo(record, VlrHeaderBytes);
        return record;
    }

    private static void Ascii(Span<byte> field, string text) =>
        Encoding.ASCII.GetBytes(text.Length > field.Length ? text[..field.Length] : text).CopyTo(field);

    private static void Doubles(Span<byte> at, double a, double b, double c)
    {
        BinaryPrimitives.WriteDoubleLittleEndian(at, a);
        BinaryPrimitives.WriteDoubleLittleEndian(at[8..], b);
        BinaryPrimitives.WriteDoubleLittleEndian(at[16..], c);
    }
}
