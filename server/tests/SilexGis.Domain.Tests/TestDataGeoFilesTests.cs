// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using Shouldly;
using SilexGis.Domain.Import;
using SilexGis.Domain.Scans;
using SilexGis.Domain.TestData;

namespace SilexGis.Domain.Tests;

/// <summary>
/// The files the test-data generator writes: vector files that parse and say the same thing in
/// every format, a LAS cloud whose header reads back as written and whose points lie on the
/// cave's walls, and a Therion survey whose shots are the generated cave's own legs.
/// </summary>
public class TestDataGeoFilesTests
{
    private static readonly XNamespace Gpx = "http://www.topografix.com/GPX/1/1";
    private static readonly XNamespace Kml = "http://www.opengis.net/kml/2.2";

    private static readonly IReadOnlyList<TestDataWaypoint> Waypoints =
    [
        new("Peștera Inventată 1", 46.536250, 22.711833, 1023.4, "intrare principală"),
        new("Avenul \"de probă\", sus", 46.540001, 22.698765, 1102),
        new("Izvor 2", -12.345678, -77.123456, null),
    ];

    private static readonly IReadOnlyList<TestDataTrack> Tracks =
    [
        new("Apropiere", TestDataGeoFiles.ApproachTrack(
            TestDataRng.For(11, "approach"), 46.52, 22.70, 840, 46.536250, 22.711833, 1023.4, new DateTime(2024, 7, 14, 6, 30, 0, DateTimeKind.Utc))),
    ];

    private static readonly CaveNetwork Network = CaveNetworkGenerator.Grow(
        new CaveNetworkRequest(
            CaveArchetype.VadoseCanyon, 600, 60, [35, 125], [(90, -30, 4)], (x, _) => 15 + (0.05 * x),
            new DateOnly(1981, 5, 2), TestDataPlanner.LastDay),
        TestDataRng.For(5, "net"));

    [Fact]
    public void An_approach_track_walks_from_start_to_end_at_about_a_metre_a_second()
    {
        var points = Tracks[0].Points;
        points.Count.ShouldBeInRange(30, 120);
        points[0].Lat.ShouldBe(46.52, 1e-9);
        points[0].Lon.ShouldBe(22.70, 1e-9);
        points[^1].Lat.ShouldBe(46.536250);
        points[^1].Lon.ShouldBe(22.711833);
        points.Zip(points.Skip(1)).ShouldAllBe(p => p.Second.TimeUtc > p.First.TimeUtc);

        var walked = points.Zip(points.Skip(1)).Sum(p => Metres(p.First.Lat, p.First.Lon, p.Second.Lat, p.Second.Lon));
        var seconds = (points[^1].TimeUtc!.Value - points[0].TimeUtc!.Value).TotalSeconds;
        (walked / seconds).ShouldBeInRange(0.7, 1.3);

        TestDataGeoFiles.ApproachTrack(TestDataRng.For(11, "approach"), 46.52, 22.70, 840, 46.536250, 22.711833, 1023.4, new DateTime(2024, 7, 14, 6, 30, 0, DateTimeKind.Utc))
            .ShouldBe(points);
    }

    [Fact]
    public void Gpx_is_gpx_1_1_with_every_waypoint_and_track_point()
    {
        var doc = XDocument.Parse(TestDataGeoFiles.Gpx("Probe", Waypoints, Tracks));

        doc.Root!.Name.ShouldBe(Gpx + "gpx");
        doc.Root.Attribute("version")!.Value.ShouldBe("1.1");
        doc.Root.Attribute("creator")!.Value.ShouldBe(TestDataGeoFiles.Creator);
        var wpts = doc.Root.Elements(Gpx + "wpt").ToList();
        wpts.Count.ShouldBe(3);
        wpts[1].Element(Gpx + "name")!.Value.ShouldBe(Waypoints[1].Name);
        double.Parse(wpts[2].Attribute("lon")!.Value, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(-77.123456);
        wpts[2].Element(Gpx + "ele").ShouldBeNull();
        var trkpts = doc.Descendants(Gpx + "trkpt").ToList();
        trkpts.Count.ShouldBe(Tracks[0].Points.Count);
        trkpts.ShouldAllBe(t => t.Element(Gpx + "time")!.Value.EndsWith('Z'));
    }

    [Fact]
    public void Kml_and_kmz_hold_a_placemark_for_each_waypoint_and_track()
    {
        var kml = TestDataGeoFiles.Kml("Probe", Waypoints, Tracks);
        var doc = XDocument.Parse(kml);
        doc.Descendants(Kml + "Placemark").Count().ShouldBe(4);
        doc.Descendants(Kml + "Point").Count().ShouldBe(3);
        var line = doc.Descendants(Kml + "LineString").Single();
        line.Element(Kml + "coordinates")!.Value.Split(' ').Length.ShouldBe(Tracks[0].Points.Count);
        doc.Descendants(Kml + "Point").First().Element(Kml + "coordinates")!.Value.ShouldBe("22.711833,46.53625,1023.4");

        var kmz = TestDataGeoFiles.Kmz("Probe", Waypoints, Tracks);
        using var archive = new ZipArchive(new MemoryStream(kmz), ZipArchiveMode.Read);
        var entry = archive.Entries.Single();
        entry.FullName.ShouldBe("doc.kml");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        reader.ReadToEnd().ShouldBe(kml);
        TestDataGeoFiles.Kmz("Probe", Waypoints, Tracks).ShouldBe(kmz, "the same input zips to the same bytes");
    }

    [Fact]
    public void GeoJson_is_a_feature_collection_with_longitude_first()
    {
        using var doc = JsonDocument.Parse(TestDataGeoFiles.GeoJson("Probe", Waypoints, Tracks));
        doc.RootElement.GetProperty("type").GetString().ShouldBe("FeatureCollection");
        var features = doc.RootElement.GetProperty("features").EnumerateArray().ToList();
        features.Count.ShouldBe(4);

        var first = features[0];
        first.GetProperty("properties").GetProperty("name").GetString().ShouldBe(Waypoints[0].Name);
        first.GetProperty("properties").GetProperty("description").GetString().ShouldBe(Waypoints[0].Description);
        first.GetProperty("properties").GetProperty("ele").GetDouble().ShouldBe(1023.4);
        var position = first.GetProperty("geometry").GetProperty("coordinates").EnumerateArray().Select(c => c.GetDouble()).ToList();
        position.ShouldBe([22.711833, 46.53625, 1023.4]);

        features[2].GetProperty("geometry").GetProperty("coordinates").GetArrayLength().ShouldBe(2, "no height is written as none");
        var track = features[3].GetProperty("geometry");
        track.GetProperty("type").GetString().ShouldBe("LineString");
        var start = track.GetProperty("coordinates")[0];
        start[0].GetDouble().ShouldBe(Tracks[0].Points[0].Lon, 1e-7);
        start[1].GetDouble().ShouldBe(Tracks[0].Points[0].Lat, 1e-7);
    }

    [Fact]
    public void Csv_writes_degrees_minutes_seconds_that_read_back_within_half_a_metre()
    {
        var csv = TestDataGeoFiles.CsvDms(Waypoints);
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        lines[0].ShouldBe("name,latitude,longitude,altitude");
        lines.Length.ShouldBe(4);
        lines[1].ShouldStartWith("Peștera Inventată 1,46°32'10.50\"N,22°42'42.60\"E,1023.4");
        lines[2].ShouldStartWith("\"Avenul \"\"de probă\"\", sus\",");
        lines[3].ShouldEndWith("S,77°07'24.44\"W,");

        foreach (var (line, point) in lines.Skip(1).Zip(Waypoints))
        {
            // The coordinates are the last three fields, none of which holds a comma.
            var fields = line.Split(',');
            var lat = CoordinateText.Parse(fields[^3])!.Value;
            var lon = CoordinateText.Parse(fields[^2])!.Value;
            Metres(lat, lon, point.Lat, point.Lon).ShouldBeLessThan(0.5);
        }

        TestDataGeoFiles.Dms(45.99999999, 'N', 'S').ShouldBe("46°00'00.00\"N", "a rounding carries rather than writing sixty seconds");
    }

    [Fact]
    public void Wkt_is_one_geometry_a_line_longitude_first()
    {
        var lines = TestDataGeoFiles.Wkt(Waypoints, Tracks).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        lines.Length.ShouldBe(4);
        var reader = new WKTReader();
        var point = (Point)reader.Read(lines[0]);
        point.X.ShouldBe(22.711833);
        point.Y.ShouldBe(46.53625);
        point.Coordinate.Z.ShouldBe(1023.4);
        ((Point)reader.Read(lines[2])).Coordinate.Z.ShouldBe(double.NaN);
        var track = (LineString)reader.Read(lines[3]);
        track.NumPoints.ShouldBe(Tracks[0].Points.Count);
        track.IsValid.ShouldBeTrue();
    }

    [Fact]
    public void A_las_header_reads_back_as_written()
    {
        var points = TestDataLas.PassageCloud(TestDataRng.For(3, "cloud"), Network, 5000);
        points.Count.ShouldBe(5000);
        var file = TestDataLas.Write(points);
        var span = file.AsSpan();

        Encoding.ASCII.GetString(file, 0, 4).ShouldBe("LASF");
        span[24].ShouldBe((byte)1);
        span[25].ShouldBe((byte)2);
        span[104].ShouldBe((byte)1);
        BinaryPrimitives.ReadUInt16LittleEndian(span[105..]).ShouldBe((ushort)28);
        BinaryPrimitives.ReadUInt32LittleEndian(span[107..]).ShouldBe((uint)points.Count);
        BinaryPrimitives.ReadDoubleLittleEndian(span[131..]).ShouldBe(0.001);
        BinaryPrimitives.ReadDoubleLittleEndian(span[139..]).ShouldBe(0.001);
        BinaryPrimitives.ReadDoubleLittleEndian(span[147..]).ShouldBe(0.001);
        file.Length.ShouldBe(227 + (points.Count * 28));

        double At(int offset) => BinaryPrimitives.ReadDoubleLittleEndian(file.AsSpan(offset));
        At(179).ShouldBe(points.Max(p => p.X), 1e-6);
        At(187).ShouldBe(points.Min(p => p.X), 1e-6);
        At(195).ShouldBe(points.Max(p => p.Y), 1e-6);
        At(203).ShouldBe(points.Min(p => p.Y), 1e-6);
        At(211).ShouldBe(points.Max(p => p.Z), 1e-6);
        At(219).ShouldBe(points.Min(p => p.Z), 1e-6);

        // The application's own reader takes it, and finds no coordinate system in a local cloud.
        var header = LasHeaderReader.Read(file, out var refusal);
        refusal.ShouldBeNull();
        header!.PointCount.ShouldBe(points.Count);
        header.CoordinateSystem.ShouldBeNull();

        var placed = LasHeaderReader.Read(TestDataLas.Write(points, "LOCAL_CS[\"cave\"]"), out refusal);
        refusal.ShouldBeNull();
        placed!.CoordinateSystem!.Wkt.ShouldBe("LOCAL_CS[\"cave\"]");

        // The first point, decoded by hand from its record.
        var offsetX = At(155);
        var x = BinaryPrimitives.ReadInt32LittleEndian(span[227..]);
        (offsetX + (x * 0.001)).ShouldBe(points[0].X, 1e-6);
    }

    [Fact]
    public void A_passage_cloud_is_deterministic_and_lies_on_the_passage_walls()
    {
        var points = TestDataLas.PassageCloud(TestDataRng.For(3, "cloud"), Network, 3000);
        TestDataLas.PassageCloud(TestDataRng.For(3, "cloud"), Network, 3000).ShouldBe(points);
        TestDataLas.PassageCloud(TestDataRng.For(4, "cloud"), Network, 3000).ShouldNotBe(points);

        var legs = Network.Legs.Where(l => !l.Splay).ToList();
        foreach (var p in points)
        {
            legs.ShouldContain(
                l => DistanceToLeg(p, l) <= Reach(l) + 1,
                $"({p.X}, {p.Y}, {p.Z}) is off every passage");
        }

        TestDataLas.PassageCloud(TestDataRng.For(3, "cloud"), Network, 0).ShouldBeEmpty();
    }

    [Fact]
    public void A_therion_survey_holds_every_leg_once_at_its_length_and_flags_the_entrance()
    {
        var th = TestDataTherion.Th(Network, "pestera_inventata", "Peștera \"Inventată\"", ["Ion A.", "Maria B."]);
        var lines = th.Split('\n').Select(l => l.Trim()).ToList();

        lines[0].ShouldBe("encoding utf-8");
        lines.ShouldContain("survey pestera_inventata -title \"Peștera 'Inventată'\"");
        lines.Count(l => l == "centreline").ShouldBe(Network.Surveys.Count(s => Network.Legs.Any(l => l.Survey == Network.Surveys.ToList().IndexOf(s))));
        lines.ShouldContain("team \"Ion A.\"");
        lines.ShouldContain("date " + Network.Surveys[0].Date.ToString("yyyy.MM.dd", System.Globalization.CultureInfo.InvariantCulture));

        // Every shot row between a "data normal" line and the next "data"/"flags"/"endcentreline".
        var shots = new List<string[]>();
        var inShots = false;
        foreach (var line in lines)
        {
            if (line.StartsWith("data ", StringComparison.Ordinal))
            {
                inShots = line.StartsWith("data normal", StringComparison.Ordinal);
                continue;
            }

            if (line == "endcentreline")
            {
                inShots = false;
            }

            if (inShots && line.Length > 0 && !line.StartsWith("flags", StringComparison.Ordinal))
            {
                shots.Add(line.Split(' '));
            }
        }

        var names = Network.Stations.Select(s => s.Name).ToList();
        var legs = Network.Legs.Where(l => !l.Splay).ToList();
        var written = shots.Where(s => s[1] != "-").ToList();
        written.Count.ShouldBe(legs.Count);
        written.Select(s => (s[0], s[1])).Distinct().Count().ShouldBe(legs.Count);
        foreach (var leg in legs)
        {
            var row = written.Single(s => s[0] == names[leg.From] && s[1] == names[leg.To]);
            double.Parse(row[2], System.Globalization.CultureInfo.InvariantCulture).ShouldBe(Network.Length(leg), 0.01);
        }

        shots.Count(s => s[1] == "-").ShouldBe(Network.Legs.Count(l => l.Splay));
        lines.ShouldContain($"station {names[0]} \"entrance\" entrance");
        lines.Count(l => l.EndsWith("\"entrance\" entrance", StringComparison.Ordinal)).ShouldBe(Network.Stations.Count(s => s.Entrance));

        var config = TestDataTherion.Thconfig("pestera_inventata.th", "pestera_inventata");
        config.ShouldContain("source pestera_inventata.th\n");
        config.ShouldContain("export model -o cave.lox\n");
        config.ShouldContain("export map -o plan.pdf\n");
        TestDataTherion.Keyword("Peștera Mare, sus").ShouldBe("Pestera_Mare__sus");
    }

    private static double Metres(double lat1, double lon1, double lat2, double lon2)
    {
        var north = (lat2 - lat1) * 111_320;
        var east = (lon2 - lon1) * 111_320 * Math.Cos(lat1 * Math.PI / 180);
        return Math.Sqrt((north * north) + (east * east));
    }

    private static double Reach(CaveNetworkLeg leg)
    {
        var a = Network.Stations[leg.From];
        var b = Network.Stations[leg.To];
        return new[] { a.Left, a.Right, a.Up, a.Down, b.Left, b.Right, b.Up, b.Down, 0.2 }.Max();
    }

    private static double DistanceToLeg(TestDataLasPoint p, CaveNetworkLeg leg)
    {
        var a = Network.Stations[leg.From];
        var b = Network.Stations[leg.To];
        var (dx, dy, dz) = (b.X - a.X, b.Y - a.Y, b.Z - a.Z);
        var squared = (dx * dx) + (dy * dy) + (dz * dz);
        var t = squared == 0 ? 0 : Math.Clamp((((p.X - a.X) * dx) + ((p.Y - a.Y) * dy) + ((p.Z - a.Z) * dz)) / squared, 0, 1);
        var (cx, cy, cz) = (a.X + (t * dx) - p.X, a.Y + (t * dy) - p.Y, a.Z + (t * dz) - p.Z);
        return Math.Sqrt((cx * cx) + (cy * cy) + (cz * cz));
    }
}
