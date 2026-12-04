// SPDX-License-Identifier: AGPL-3.0-or-later
using ImageMagick;
using ImageMagick.Drawing;
using OSGeo.GDAL;
using OSGeo.OSR;
using SilexGis.Domain.TestData;
using SilexGis.Infrastructure.Geodata;

namespace SilexGis.Infrastructure.TestData;

/// <summary>
/// Draws the maps of a run: an invented geological map of a massif, as a GeoTIFF that says where
/// on the ground it lies; an old topographic sheet scanned without a georeference, left for
/// somebody to place; and the plan of a cave drawn from its own survey network, as a phone shows
/// it. None of them is a copy of a real map: the rock zones are noise shaped by the massif's own
/// fracture directions and rock mix, and the plan is the generated network seen from above.
/// </summary>
public static class TestDataMapPictures
{
    private static readonly Dictionary<string, (byte R, byte G, byte B)> RockColours = new(StringComparer.Ordinal)
    {
        ["limestone"] = (148, 196, 226),
        ["dolomite"] = (176, 214, 236),
        ["marble"] = (214, 226, 240),
        ["conglomerate"] = (232, 206, 140),
        ["sandstone"] = (238, 222, 158),
        ["gypsum"] = (226, 186, 222),
        ["salt"] = (240, 240, 210),
        ["basalt"] = (130, 120, 120),
        ["granite"] = (232, 170, 170),
    };

    /// <summary>
    /// A geological map of <paramref name="region"/> as a GeoTIFF in WGS 84, <paramref name="width"/>
    /// pixels wide: zones of the massif's rocks in the conventional colours, stretched along its
    /// fracture directions, with the ground outside the massif left in a pale non-karst tone.
    /// </summary>
    public static byte[] GeologicalGeoTiff(TestDataRng rng, TestDataRegion region, string scratchDirectory, int width = 640)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(region);
        var height = Math.Max(16, (int)Math.Round(width * (region.North - region.South) / ((region.East - region.West) * Math.Cos(region.South * Math.PI / 180))));
        var rocks = region.RockWeights.Where(r => r.Value > 0).Select(r => r.Key).ToList();
        var azimuth = region.FractureAzimuthsDeg.Count > 0 ? region.FractureAzimuthsDeg[0] * Math.PI / 180 : 0.6;
        var (ux, uy) = (Math.Sin(azimuth), Math.Cos(azimuth));
        var phases = Enumerable.Range(0, 6).Select(_ => rng.Between(0.0, Math.PI * 2)).ToArray();
        var red = new byte[width * height];
        var green = new byte[width * height];
        var blue = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            var lat = region.North - ((y + 0.5) * (region.North - region.South) / height);
            for (var x = 0; x < width; x++)
            {
                var lon = region.West + ((x + 0.5) * (region.East - region.West) / width);
                var i = (y * width) + x;
                (byte R, byte G, byte B) colour;
                if (!region.Contains(lon, lat) || rocks.Count == 0)
                {
                    colour = (236, 232, 214);
                }
                else
                {
                    // Bands across the fractures, broken up by slower waves along them.
                    var along = (x * ux) + (y * uy);
                    var across = (x * uy) - (y * ux);
                    var v = Math.Sin((across / 37.0) + phases[0]) + (0.6 * Math.Sin((along / 91.0) + phases[1]))
                        + (0.4 * Math.Sin(((x + y) / 23.0) + phases[2])) + (0.3 * Math.Sin((across / 11.0) + phases[3]));
                    var zone = (int)Math.Floor((v + 2.3) / 4.6 * rocks.Count);
                    colour = RockColours.GetValueOrDefault(rocks[Math.Clamp(zone, 0, rocks.Count - 1)], ((byte)200, (byte)200, (byte)200));
                }

                // A graticule line every few hundred metres, as a printed map has.
                if (x % 80 == 0 || y % 80 == 0)
                {
                    colour = ((byte)(colour.R * 0.7), (byte)(colour.G * 0.7), (byte)(colour.B * 0.7));
                }

                (red[i], green[i], blue[i]) = colour;
            }
        }

        GdalRuntime.Configure();
        Directory.CreateDirectory(scratchDirectory);
        var path = Path.Combine(scratchDirectory, $"geologie-{Guid.NewGuid():N}.tif");
        try
        {
            using (var dataset = Gdal.GetDriverByName("GTiff").Create(path, width, height, 3, DataType.GDT_Byte, ["COMPRESS=DEFLATE", "PHOTOMETRIC=RGB"]))
            {
                dataset.SetGeoTransform([region.West, (region.East - region.West) / width, 0, region.North, 0, -(region.North - region.South) / height]);
                using (var reference = new SpatialReference(string.Empty))
                {
                    reference.ImportFromEPSG(4326);
                    reference.ExportToWkt(out var wkt, null);
                    dataset.SetProjection(wkt);
                }

                dataset.GetRasterBand(1).WriteRaster(0, 0, width, height, red, width, height, 0, 0);
                dataset.GetRasterBand(2).WriteRaster(0, 0, width, height, green, width, height, 0, 0);
                dataset.GetRasterBand(3).WriteRaster(0, 0, width, height, blue, width, height, 0, 0);
                dataset.FlushCache();
            }

            return File.ReadAllBytes(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// A scanned topographic sheet with no georeference: contour-like rings around invented summits,
    /// a grid, paper toned with age. Somebody places it on the map by hand.
    /// </summary>
    public static byte[] ScannedSheetPng(TestDataRng rng, int width = 900)
    {
        ArgumentNullException.ThrowIfNull(rng);
        var height = width * 3 / 4;
        using var image = new MagickImage(new MagickColor((byte)236, (byte)228, (byte)204), (uint)width, (uint)height);
        var draw = new Drawables().FillColor(MagickColors.Transparent).StrokeWidth(1.2);
        for (var summit = 0; summit < rng.Between(3, 6); summit++)
        {
            var (cx, cy) = (rng.Between(0, width), rng.Between(0, height));
            var stretch = rng.Between(0.6, 1.6);
            for (var ring = 1; ring < rng.Between(6, 14); ring++)
            {
                var r = ring * rng.Between(14, 22);
                draw.StrokeColor(new MagickColor((byte)150, (byte)100, (byte)60)).Ellipse(cx, cy, r * stretch, r, 0, 360);
            }
        }

        for (var g = 0; g < width; g += width / 6)
        {
            draw.StrokeColor(new MagickColor((byte)90, (byte)90, (byte)90)).Line(g, 0, g, height);
        }

        for (var g = 0; g < height; g += height / 5)
        {
            draw.StrokeColor(new MagickColor((byte)90, (byte)90, (byte)90)).Line(0, g, width, g);
        }

        draw.Draw(image);
        image.AddNoise(NoiseType.Gaussian, 0.4);
        image.Format = MagickFormat.Png;
        return image.ToByteArray();
    }

    /// <summary>
    /// The plan of a cave from above, drawn from its survey network: each passage as wide as its
    /// walls are apart, the centreline over it, the entrance marked. North is up.
    /// </summary>
    public static byte[] CavePlanPng(CaveNetwork network, int size = 900)
    {
        ArgumentNullException.ThrowIfNull(network);
        var legs = network.Legs.Where(l => !l.Splay).ToList();
        var minX = network.Stations.Min(s => s.X - s.Left);
        var maxX = network.Stations.Max(s => s.X + s.Right);
        var minY = network.Stations.Min(s => s.Y - s.Left);
        var maxY = network.Stations.Max(s => s.Y + s.Right);
        var span = Math.Max(1, Math.Max(maxX - minX, maxY - minY));
        var margin = size * 0.06;
        var scale = (size - (2 * margin)) / span;
        (double X, double Y) P(CaveNetworkStation s) => (margin + ((s.X - minX) * scale), size - margin - ((s.Y - minY) * scale));

        using var image = new MagickImage(MagickColors.White, (uint)size, (uint)size);
        var walls = new Drawables().StrokeColor(new MagickColor((byte)200, (byte)180, (byte)150)).StrokeLineCap(LineCap.Round);
        foreach (var leg in legs)
        {
            var (a, b) = (network.Stations[leg.From], network.Stations[leg.To]);
            var width = Math.Max(1.5, (a.Left + a.Right + b.Left + b.Right) / 2 * scale);
            var (pa, pb) = (P(a), P(b));
            walls.StrokeWidth(width).Line(pa.X, pa.Y, pb.X, pb.Y);
        }

        walls.Draw(image);
        var line = new Drawables().StrokeColor(new MagickColor((byte)40, (byte)40, (byte)40)).StrokeWidth(1.2);
        foreach (var leg in legs)
        {
            var (pa, pb) = (P(network.Stations[leg.From]), P(network.Stations[leg.To]));
            line.Line(pa.X, pa.Y, pb.X, pb.Y);
        }

        foreach (var entrance in network.Stations.Where(s => s.Entrance))
        {
            var p = P(entrance);
            line.FillColor(new MagickColor((byte)200, (byte)30, (byte)30)).Circle(p.X, p.Y, p.X + 6, p.Y);
        }

        // A north arrow in the corner.
        line.FillColor(MagickColors.Black).Polygon(
            new PointD(size - 30, 20), new PointD(size - 38, 50), new PointD(size - 22, 50));
        line.Draw(image);
        image.Format = MagickFormat.Png;
        return image.ToByteArray();
    }
}
