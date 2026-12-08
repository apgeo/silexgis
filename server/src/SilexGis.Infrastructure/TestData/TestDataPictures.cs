// SPDX-License-Identifier: AGPL-3.0-or-later
using ImageMagick;
using ImageMagick.Drawing;
using SilexGis.Domain.TestData;

namespace SilexGis.Infrastructure.TestData;

/// <summary>What kind of scene a generated picture shows.</summary>
public enum TestDataPictureScene
{
    /// <summary>An entrance seen from outside: daylight, rock, a dark opening.</summary>
    Entrance,

    /// <summary>A passage lit by a lamp: dark walls, a bright patch, formations.</summary>
    Interior,

    /// <summary>The landscape above the cave.</summary>
    Surface,
}

/// <summary>Where and when a picture says it was taken, and with what.</summary>
public sealed record TestDataPictureFacts(
    double? Lat,
    double? Lon,
    double? AltitudeM,
    DateTime TakenAt,
    string Camera,
    double? DirectionDeg);

/// <summary>
/// Draws invented photographs: scenes made of shapes and gradients (never a real picture, so
/// nothing in them is anybody's), saved as JPEG with the record a camera writes — position,
/// height, direction, the moment and the camera — so the application reads them as it reads a
/// phone's photographs, and places them where they claim to have been taken. Every picture
/// differs, or an upload would set it aside as a copy of another.
/// </summary>
public static class TestDataPictures
{
    private static readonly string[] Cameras =
    [
        "Invented Optics|Field 5", "Invented Optics|Field 7 Pro", "Imaginary Imaging|Cave Mk II", "Nimic Foto|Subteran 3",
    ];

    public static string Camera(TestDataRng rng)
    {
        ArgumentNullException.ThrowIfNull(rng);
        return rng.Pick(Cameras);
    }

    /// <summary>A JPEG of <paramref name="scene"/>, <paramref name="width"/> wide, with an EXIF record of <paramref name="facts"/>.</summary>
    public static byte[] Jpeg(TestDataRng rng, TestDataPictureScene scene, TestDataPictureFacts facts, int width = 1280)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(facts);
        var height = width * 2 / 3;
        using var image = new MagickImage(Background(rng, scene, width, height));
        var draw = new Drawables();
        var shapes = rng.Between(14, 40);
        for (var i = 0; i < shapes; i++)
        {
            var x = rng.Between(0, width);
            var y = rng.Between(0, height);
            var r = rng.Between(width / 60, width / 8);
            draw.FillColor(Shade(rng, scene)).StrokeColor(MagickColors.Transparent).Ellipse(x, y, r, r * rng.Between(0.4, 1.8), 0, 360);
        }

        // Formations hanging from the roof of an interior, a dark mouth in an entrance's rock face.
        if (scene == TestDataPictureScene.Interior)
        {
            for (var i = 0; i < rng.Between(5, 18); i++)
            {
                var x = rng.Between(0, width);
                var length = rng.Between(height / 10, height / 2);
                var half = rng.Between(width / 200, width / 60);
                draw.FillColor(new MagickColor((byte)(200 + rng.Next(31)), (byte)(178 + rng.Next(31)), (byte)(148 + rng.Next(31))))
                    .Polygon(new PointD(x - half, 0), new PointD(x + half, 0), new PointD(x, length));
            }
        }
        else if (scene == TestDataPictureScene.Entrance)
        {
            draw.FillColor(new MagickColor((byte)16, (byte)14, (byte)12)).Ellipse(width / 2.0, height * 0.6, width * rng.Between(0.08, 0.2), height * rng.Between(0.12, 0.3), 0, 360);
        }

        draw.Draw(image);
        image.Blur(0, rng.Between(0.5, 2.5));

        var exif = new ExifProfile();
        var (make, model) = (facts.Camera.Split('|')[0], facts.Camera.Split('|')[^1]);
        exif.SetValue(ExifTag.Make, make);
        exif.SetValue(ExifTag.Model, model);
        exif.SetValue(ExifTag.Software, "SilexGIS test-data generator");
        exif.SetValue(ExifTag.DateTimeOriginal, facts.TakenAt.ToString("yyyy:MM:dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
        exif.SetValue(ExifTag.OffsetTimeOriginal, "+03:00");
        exif.SetValue(ExifTag.Orientation, (ushort)1);
        if (facts is { Lat: { } lat, Lon: { } lon })
        {
            exif.SetValue(ExifTag.GPSLatitudeRef, lat >= 0 ? "N" : "S");
            exif.SetValue(ExifTag.GPSLatitude, Dms(Math.Abs(lat)));
            exif.SetValue(ExifTag.GPSLongitudeRef, lon >= 0 ? "E" : "W");
            exif.SetValue(ExifTag.GPSLongitude, Dms(Math.Abs(lon)));
            if (facts.AltitudeM is { } altitude)
            {
                exif.SetValue(ExifTag.GPSAltitudeRef, (byte)0);
                exif.SetValue(ExifTag.GPSAltitude, new Rational(altitude));
            }

            if (facts.DirectionDeg is { } direction)
            {
                exif.SetValue(ExifTag.GPSImgDirectionRef, "M");
                exif.SetValue(ExifTag.GPSImgDirection, new Rational(direction));
            }
        }

        image.SetProfile(exif);
        image.Quality = 82;
        return image.ToByteArray(MagickFormat.Jpeg);
    }

    /// <summary>A short WAV of water dripping in a cave: silence with sharp, decaying ticks.</summary>
    public static byte[] DripWav(TestDataRng rng, int seconds = 6)
    {
        ArgumentNullException.ThrowIfNull(rng);
        const int rate = 16_000;
        var samples = new short[rate * seconds];
        for (var drop = 0; drop < seconds * 3; drop++)
        {
            var at = rng.Next(samples.Length - 2000);
            var pitch = rng.Between(600.0, 1400.0);
            for (var i = 0; i < 2000; i++)
            {
                var decay = Math.Exp(-i / 250.0);
                var value = samples[at + i] + (9000 * decay * Math.Sin(2 * Math.PI * pitch * i / rate));
                samples[at + i] = (short)Math.Clamp(value, short.MinValue, short.MaxValue);
            }
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + (samples.Length * 2));
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples.Length * 2);
        foreach (var sample in samples)
        {
            writer.Write(sample);
        }

        writer.Flush();
        return stream.ToArray();
    }

    private static MagickImage Background(TestDataRng rng, TestDataPictureScene scene, int width, int height)
    {
        var (top, bottom) = scene switch
        {
            TestDataPictureScene.Surface => ($"rgb({rng.Between(120, 170)},{rng.Between(170, 210)},{rng.Between(220, 250)})", $"rgb({rng.Between(60, 110)},{rng.Between(100, 140)},{rng.Between(40, 70)})"),
            TestDataPictureScene.Entrance => ($"rgb({rng.Between(150, 200)},{rng.Between(150, 190)},{rng.Between(140, 170)})", $"rgb({rng.Between(70, 100)},{rng.Between(80, 110)},{rng.Between(50, 70)})"),
            _ => ($"rgb({rng.Between(10, 30)},{rng.Between(8, 24)},{rng.Between(6, 20)})", $"rgb({rng.Between(60, 110)},{rng.Between(50, 90)},{rng.Between(40, 70)})"),
        };
        var image = new MagickImage($"gradient:{top}-{bottom}", new MagickReadSettings { Width = (uint)width, Height = (uint)height });
        return image;
    }

    private static MagickColor Shade(TestDataRng rng, TestDataPictureScene scene)
    {
        var (low, high) = scene == TestDataPictureScene.Interior ? (16, 117) : (58, 214);
        return new MagickColor((byte)rng.Between(low, high), (byte)rng.Between(low, high), (byte)rng.Between(low, high), (byte)rng.Between(35, 156));
    }

    private static Rational[] Dms(double degrees)
    {
        var d = (uint)degrees;
        var minutes = (degrees - d) * 60d;
        var m = (uint)minutes;
        return [new Rational(d), new Rational(m), new Rational((minutes - m) * 60d)];
    }
}
