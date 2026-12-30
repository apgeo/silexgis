// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using OSGeo.OGR;
using OSGeo.OSR;
using SilexGis.Infrastructure.Geodata;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// Zipped shapefiles of invented points, written by the geodata library: whole, or with parts left
/// out as an archive put together by hand has them.
/// </summary>
internal static class MadeUpShapefile
{
    /// <summary>
    /// One shapefile of points in <paramref name="epsg"/>, zipped with its parts at the top of the
    /// archive, or in <paramref name="folder"/> of it.
    /// </summary>
    /// <param name="leaveOut">Extensions of the parts not to put in, as <c>.prj</c>.</param>
    public static byte[] Zip((string Name, double X, double Y)[] points, int epsg = 4326, string[]? leaveOut = null, string folder = "", string stem = "points") =>
        Archive([.. Files(points, epsg, stem)
            .Where(f => !(leaveOut ?? []).Contains(f.Key))
            .Select(f => (folder + stem + f.Key, f.Value))]);

    /// <summary>The coordinate system as its .prj would say it in the notation that followed the one shapefiles are written in.</summary>
    public static string NewerNotationOf(int epsg)
    {
        GdalRuntime.Configure();
        using var reference = new SpatialReference("");
        reference.ImportFromEPSG(epsg);
        reference.ExportToWkt(out var text, ["FORMAT=WKT2_2019"]);
        return text;
    }

    /// <summary>The parts of one shapefile of points in <paramref name="epsg"/>, by extension.</summary>
    public static IReadOnlyDictionary<string, byte[]> Files((string Name, double X, double Y)[] points, int epsg = 4326, string stem = "points")
    {
        GdalRuntime.Configure();
        var root = Directory.CreateDirectory(Path.Combine(TestScratch.Root, $"silexgis-test-shapefile-{Guid.NewGuid():N}")).FullName;
        try
        {
            using (var source = Ogr.GetDriverByName("ESRI Shapefile").CreateDataSource(Path.Combine(root, stem + ".shp"), null))
            using (var reference = new SpatialReference(""))
            {
                reference.ImportFromEPSG(epsg);
                var layer = source.CreateLayer(stem, reference, wkbGeometryType.wkbPoint, null);
                layer.CreateField(new FieldDefn("name", FieldType.OFTString), 1);
                foreach (var (name, x, y) in points)
                {
                    using var feature = new Feature(layer.GetLayerDefn());
                    feature.SetField("name", name);
                    using var point = new Geometry(wkbGeometryType.wkbPoint);
                    point.AddPoint_2D(x, y);
                    feature.SetGeometry(point);
                    layer.CreateFeature(feature);
                }
            }

            return Directory.EnumerateFiles(root).ToDictionary(f => Path.GetExtension(f), File.ReadAllBytes);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    public static byte[] Archive(params (string Name, byte[] Content)[] entries)
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(content);
            }
        }

        return zip.ToArray();
    }
}
