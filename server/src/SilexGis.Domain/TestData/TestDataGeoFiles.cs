// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml;

namespace SilexGis.Domain.TestData;

/// <summary>A named point of a generated vector file, in WGS 84 degrees and metres above sea level.</summary>
public sealed record TestDataWaypoint(string Name, double Lat, double Lon, double? EleM, string? Description = null);

/// <summary>One fix of a generated track, in WGS 84 degrees, with its height and time when it has them.</summary>
public sealed record TestDataTrackPoint(double Lat, double Lon, double? EleM, DateTime? TimeUtc);

/// <summary>A generated track: a name and its fixes in the order they were taken.</summary>
public sealed record TestDataTrack(string Name, IReadOnlyList<TestDataTrackPoint> Points);

/// <summary>
/// Writes the same invented waypoints and tracks in each vector format the application imports:
/// GPX, KML, KMZ, GeoJSON, a delimited file of degrees-minutes-seconds and well-known text.
/// </summary>
/// <remarks>
/// <para>
/// Pure and deterministic: the same input gives the same bytes, whatever the machine's culture,
/// line ending or clock. Every number is written in the invariant culture, every line ends in a
/// line feed and a KMZ's entry carries a fixed date, so a generated file can be compared with the
/// one a run made a year earlier.
/// </para>
/// <para>
/// The shapes follow what the importer reads rather than everything each format allows. The
/// delimited file's columns are named so the importer finds them on its own — <c>latitude</c>,
/// <c>longitude</c> and <c>altitude</c> are among the names it looks for, where a unit suffix such
/// as <c>altitude_m</c> would leave the height unread — and the well-known text is one geometry a
/// line, longitude first, which is how that reader takes it.
/// </para>
/// </remarks>
public static class TestDataGeoFiles
{
    /// <summary>The name the files give as the program that wrote them.</summary>
    public const string Creator = "SilexGIS test-data generator";

    /// <summary>The header of <see cref="CsvDms"/>.</summary>
    public const string CsvHeader = "name,latitude,longitude,altitude";

    private const string GpxNamespace = "http://www.topografix.com/GPX/1/1";
    private const string KmlNamespace = "http://www.opengis.net/kml/2.2";

    /// <summary>Seven decimals of a degree: about a centimetre, finer than any receiver.</summary>
    private const string DegreeFormat = "0.0######";

    private const string MetreFormat = "0.0##";

    /// <summary>The date a KMZ's entry carries, fixed so the archive's bytes do not depend on the clock.</summary>
    private static readonly DateTimeOffset ArchiveEntryDate = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>A GPX 1.1 document: the waypoints as <c>wpt</c>, each track as one <c>trk</c> of one segment.</summary>
    public static string Gpx(string name, IReadOnlyList<TestDataWaypoint> waypoints, IReadOnlyList<TestDataTrack> tracks)
    {
        Check(name, waypoints, tracks);
        return Xml(w =>
        {
            w.WriteStartElement("gpx", GpxNamespace);
            w.WriteAttributeString("version", "1.1");
            w.WriteAttributeString("creator", Creator);
            w.WriteStartElement("metadata", GpxNamespace);
            w.WriteElementString("name", GpxNamespace, name);
            w.WriteEndElement();

            foreach (var p in waypoints)
            {
                w.WriteStartElement("wpt", GpxNamespace);
                w.WriteAttributeString("lat", Degrees(p.Lat));
                w.WriteAttributeString("lon", Degrees(p.Lon));
                // The schema's order: height, time, then the names.
                if (p.EleM is { } ele)
                {
                    w.WriteElementString("ele", GpxNamespace, Metres(ele));
                }

                w.WriteElementString("name", GpxNamespace, p.Name);
                if (p.Description is { } description)
                {
                    w.WriteElementString("desc", GpxNamespace, description);
                }

                w.WriteEndElement();
            }

            foreach (var track in tracks)
            {
                w.WriteStartElement("trk", GpxNamespace);
                w.WriteElementString("name", GpxNamespace, track.Name);
                w.WriteStartElement("trkseg", GpxNamespace);
                foreach (var p in track.Points)
                {
                    w.WriteStartElement("trkpt", GpxNamespace);
                    w.WriteAttributeString("lat", Degrees(p.Lat));
                    w.WriteAttributeString("lon", Degrees(p.Lon));
                    if (p.EleM is { } ele)
                    {
                        w.WriteElementString("ele", GpxNamespace, Metres(ele));
                    }

                    if (p.TimeUtc is { } time)
                    {
                        w.WriteElementString("time", GpxNamespace, Time(time));
                    }

                    w.WriteEndElement();
                }

                w.WriteEndElement();
                w.WriteEndElement();
            }

            w.WriteEndElement();
        });
    }

    /// <summary>
    /// A KML 2.2 document: a placemark with a point for each waypoint and with a line for each
    /// track, at absolute heights when every coordinate has one and on the ground otherwise.
    /// </summary>
    public static string Kml(string name, IReadOnlyList<TestDataWaypoint> waypoints, IReadOnlyList<TestDataTrack> tracks)
    {
        Check(name, waypoints, tracks);
        return Xml(w =>
        {
            w.WriteStartElement("kml", KmlNamespace);
            w.WriteStartElement("Document", KmlNamespace);
            w.WriteElementString("name", KmlNamespace, name);

            foreach (var p in waypoints)
            {
                w.WriteStartElement("Placemark", KmlNamespace);
                w.WriteElementString("name", KmlNamespace, p.Name);
                if (p.Description is { } description)
                {
                    w.WriteElementString("description", KmlNamespace, description);
                }

                w.WriteStartElement("Point", KmlNamespace);
                w.WriteElementString("altitudeMode", KmlNamespace, p.EleM is null ? "clampToGround" : "absolute");
                w.WriteElementString("coordinates", KmlNamespace, KmlTuple(p.Lon, p.Lat, p.EleM));
                w.WriteEndElement();
                w.WriteEndElement();
            }

            foreach (var track in tracks)
            {
                var heights = track.Points.All(p => p.EleM is not null);
                w.WriteStartElement("Placemark", KmlNamespace);
                w.WriteElementString("name", KmlNamespace, track.Name);
                w.WriteStartElement("LineString", KmlNamespace);
                w.WriteElementString("altitudeMode", KmlNamespace, heights ? "absolute" : "clampToGround");
                w.WriteElementString(
                    "coordinates",
                    KmlNamespace,
                    string.Join(' ', track.Points.Select(p => KmlTuple(p.Lon, p.Lat, heights ? p.EleM : null))));
                w.WriteEndElement();
                w.WriteEndElement();
            }

            w.WriteEndElement();
            w.WriteEndElement();
        });
    }

    /// <summary>The <see cref="Kml"/> document zipped as <c>doc.kml</c>, the way Google Earth saves one.</summary>
    public static byte[] Kmz(string name, IReadOnlyList<TestDataWaypoint> waypoints, IReadOnlyList<TestDataTrack> tracks)
    {
        var kml = Kml(name, waypoints, tracks);
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("doc.kml", CompressionLevel.Optimal);
            entry.LastWriteTime = ArchiveEntryDate;
            using var stream = entry.Open();
            stream.Write(new UTF8Encoding(false).GetBytes(kml));
        }

        return buffer.ToArray();
    }

    /// <summary>
    /// An RFC 7946 feature collection: a point for each waypoint and a line for each track, every
    /// position longitude first, with the name, the description and the height as properties.
    /// </summary>
    public static string GeoJson(string name, IReadOnlyList<TestDataWaypoint> waypoints, IReadOnlyList<TestDataTrack> tracks)
    {
        Check(name, waypoints, tracks);
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            w.WriteStartObject();
            w.WriteString("type", "FeatureCollection");
            w.WriteString("name", name);
            w.WriteStartArray("features");
            foreach (var p in waypoints)
            {
                w.WriteStartObject();
                w.WriteString("type", "Feature");
                w.WriteStartObject("properties");
                w.WriteString("name", p.Name);
                if (p.Description is { } description)
                {
                    w.WriteString("description", description);
                }

                if (p.EleM is { } ele)
                {
                    w.WriteNumber("ele", Math.Round(ele, 3));
                }

                w.WriteEndObject();
                w.WriteStartObject("geometry");
                w.WriteString("type", "Point");
                w.WritePropertyName("coordinates");
                JsonPosition(w, p.Lon, p.Lat, p.EleM);
                w.WriteEndObject();
                w.WriteEndObject();
            }

            foreach (var track in tracks)
            {
                var heights = track.Points.All(p => p.EleM is not null);
                w.WriteStartObject();
                w.WriteString("type", "Feature");
                w.WriteStartObject("properties");
                w.WriteString("name", track.Name);
                w.WriteEndObject();
                w.WriteStartObject("geometry");
                w.WriteString("type", "LineString");
                w.WriteStartArray("coordinates");
                foreach (var p in track.Points)
                {
                    JsonPosition(w, p.Lon, p.Lat, heights ? p.EleM : null);
                }

                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    /// <summary>
    /// The waypoints as a comma-separated file of degrees, minutes and seconds with a hemisphere
    /// letter — <c>46°32'10.50"N</c> — the way a club's spreadsheet of entrances holds them.
    /// </summary>
    /// <remarks>
    /// Seconds keep two decimals, a third of a metre at most, so a position read back lands within
    /// half a metre of the one written. A coordinate is written bare: its quote mark is not the
    /// field's first character, and the importer reads a quote anywhere else as an ordinary
    /// character. A name is quoted only when it holds a separator, a quote or a line break.
    /// </remarks>
    public static string CsvDms(IReadOnlyList<TestDataWaypoint> waypoints)
    {
        ArgumentNullException.ThrowIfNull(waypoints);
        var text = new StringBuilder(CsvHeader).Append('\n');
        foreach (var p in waypoints)
        {
            ArgumentNullException.ThrowIfNull(p);
            text.Append(CsvField(p.Name)).Append(',')
                .Append(Dms(p.Lat, 'N', 'S')).Append(',')
                .Append(Dms(p.Lon, 'E', 'W')).Append(',')
                .Append(p.EleM is { } ele ? Metres(ele) : string.Empty)
                .Append('\n');
        }

        return text.ToString();
    }

    /// <summary>
    /// One well-known-text geometry a line: <c>POINT Z</c> for each waypoint and <c>LINESTRING Z</c>
    /// for each track, longitude first, two-dimensional where a height is missing.
    /// </summary>
    public static string Wkt(IReadOnlyList<TestDataWaypoint> waypoints, IReadOnlyList<TestDataTrack> tracks)
    {
        Check("wkt", waypoints, tracks);
        var text = new StringBuilder();
        foreach (var p in waypoints)
        {
            text.Append(p.EleM is null ? "POINT (" : "POINT Z (").Append(WktPosition(p.Lon, p.Lat, p.EleM)).Append(")\n");
        }

        foreach (var track in tracks)
        {
            var heights = track.Points.All(p => p.EleM is not null);
            text.Append(heights ? "LINESTRING Z (" : "LINESTRING (")
                .AppendJoin(", ", track.Points.Select(p => WktPosition(p.Lon, p.Lat, heights ? p.EleM : null)))
                .Append(")\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// A walk from one place to another, as a handheld receiver logs it on the way to a cave: 30 to
    /// 120 fixes that wander off the straight line and come back to it, at about a metre a second,
    /// starting at <paramref name="startUtc"/> and ending exactly at the destination.
    /// </summary>
    public static IReadOnlyList<TestDataTrackPoint> ApproachTrack(
        TestDataRng rng,
        double fromLat,
        double fromLon,
        double fromEle,
        double toLat,
        double toLon,
        double toEle,
        DateTime startUtc)
    {
        ArgumentNullException.ThrowIfNull(rng);
        if (startUtc.Kind == DateTimeKind.Local)
        {
            throw new ArgumentException("The start has to be a UTC time, not a local one.", nameof(startUtc));
        }

        var start = DateTime.SpecifyKind(startUtc, DateTimeKind.Utc);

        // Metres about the start on a local plane: over the few kilometres of an approach the
        // earth's curvature is far below a receiver's own error.
        var metresPerDegreeLat = 111_320.0;
        var metresPerDegreeLon = metresPerDegreeLat * Math.Cos(fromLat * Math.PI / 180);
        var north = (toLat - fromLat) * metresPerDegreeLat;
        var east = (toLon - fromLon) * metresPerDegreeLon;
        var distance = Math.Sqrt((north * north) + (east * east));

        var count = Math.Clamp((int)Math.Round(distance / rng.Between(8.0, 20.0)), 30, 120);
        var (sideEast, sideNorth) = distance > 0 ? (north / distance, -east / distance) : (1.0, 0.0);
        var reach = (0.15 * distance) + 20;

        var positions = new (double East, double North, double Ele)[count];
        var drift = 0.0;
        for (var i = 0; i < count; i++)
        {
            var t = (double)i / (count - 1);
            // A random walk across the line, pinned to it at both ends by the sine.
            drift = Math.Clamp(drift + (rng.Normal() * reach * 0.12), -reach, reach);
            var off = drift * Math.Sin(Math.PI * t);
            var bump = rng.Normal() * 1.5 * Math.Sin(Math.PI * t);
            positions[i] = ((east * t) + (sideEast * off), (north * t) + (sideNorth * off), fromEle + ((toEle - fromEle) * t) + bump);
        }

        var points = new List<TestDataTrackPoint>(count);
        var elapsed = 0.0;
        var lastSecond = -1L;
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                var (e0, n0, z0) = positions[i - 1];
                var (e1, n1, z1) = positions[i];
                var step = Math.Sqrt(((e1 - e0) * (e1 - e0)) + ((n1 - n0) * (n1 - n0)) + ((z1 - z0) * (z1 - z0)));
                elapsed += step / rng.Between(0.8, 1.2);
            }

            // Whole seconds, as a receiver logs them, and never two fixes in the same one.
            var second = Math.Max(lastSecond + 1, (long)Math.Round(elapsed));
            lastSecond = second;

            var (pe, pn, pz) = positions[i];
            var last = i == count - 1;
            points.Add(new TestDataTrackPoint(
                last ? toLat : fromLat + (pn / metresPerDegreeLat),
                last ? toLon : fromLon + (metresPerDegreeLon > 0 ? pe / metresPerDegreeLon : 0),
                Math.Round(last ? toEle : pz, 1),
                start.AddSeconds(second)));
        }

        return points;
    }

    /// <summary>A coordinate as degrees, minutes and seconds to the hundredth, with its hemisphere letter.</summary>
    public static string Dms(double degrees, char positive, char negative)
    {
        // Counted in hundredths of a second, so the rounding carries into the minutes and degrees
        // instead of writing 60 seconds.
        var hundredths = (long)Math.Round(Math.Abs(degrees) * 360_000, MidpointRounding.AwayFromZero);
        var d = hundredths / 360_000;
        var m = hundredths % 360_000 / 6_000;
        var s = hundredths % 6_000 / 100.0;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{d}°{m:00}'{s:00.00}\"{(degrees < 0 ? negative : positive)}");
    }

    private static void Check(string name, IReadOnlyList<TestDataWaypoint> waypoints, IReadOnlyList<TestDataTrack> tracks)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(waypoints);
        ArgumentNullException.ThrowIfNull(tracks);
        foreach (var p in waypoints)
        {
            ArgumentNullException.ThrowIfNull(p);
        }

        foreach (var track in tracks)
        {
            ArgumentNullException.ThrowIfNull(track);
            if (track.Points is null || track.Points.Count < 2)
            {
                // A line of one point is not a line; every reader refuses it, each differently.
                throw new ArgumentException($"Track '{track.Name}' needs at least two points.", nameof(tracks));
            }
        }
    }

    private static string Xml(Action<XmlWriter> write)
    {
        using var buffer = new MemoryStream();
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.Replace,
        };
        using (var w = XmlWriter.Create(buffer, settings))
        {
            w.WriteStartDocument();
            write(w);
            w.WriteEndDocument();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    private static string KmlTuple(double lon, double lat, double? ele) =>
        ele is { } z ? $"{Degrees(lon)},{Degrees(lat)},{Metres(z)}" : $"{Degrees(lon)},{Degrees(lat)}";

    private static string WktPosition(double lon, double lat, double? ele) =>
        ele is { } z ? $"{Degrees(lon)} {Degrees(lat)} {Metres(z)}" : $"{Degrees(lon)} {Degrees(lat)}";

    private static void JsonPosition(Utf8JsonWriter w, double lon, double lat, double? ele)
    {
        w.WriteStartArray();
        w.WriteNumberValue(Math.Round(lon, 7));
        w.WriteNumberValue(Math.Round(lat, 7));
        if (ele is { } z)
        {
            w.WriteNumberValue(Math.Round(z, 3));
        }

        w.WriteEndArray();
    }

    private static string CsvField(string value) =>
        value.Length > 0 && (value.IndexOfAny([',', '"', '\n', '\r']) >= 0 || char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]))
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;

    private static string Degrees(double value) => value.ToString(DegreeFormat, CultureInfo.InvariantCulture);

    private static string Metres(double value) => value.ToString(MetreFormat, CultureInfo.InvariantCulture);

    private static string Time(DateTime value) =>
        (value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc)).ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'Z'", CultureInfo.InvariantCulture);
}
