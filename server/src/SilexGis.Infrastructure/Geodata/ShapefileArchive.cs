// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Options;
using OSGeo.OSR;
using SilexGis.Domain.Documents;
using SilexGis.Domain.Geo;

namespace SilexGis.Infrastructure.Geodata;

/// <summary>
/// Whether a zipped shapefile can be put on the map as it is: asked before a repository's shapefile
/// becomes a layer, and before a layer's file is replaced by one, so what is wrong is said in plain
/// words at once rather than found by an import — or, with no coordinate system, not found at all.
/// </summary>
/// <remarks>
/// Only the archive's directory and its coordinate systems' files are read, each bounded; the
/// shapes are the import's to read. A shapefile lies at the top of its archive, where the import
/// looks for it.
/// </remarks>
public sealed class ShapefileArchive(IOptions<UploadedGeodataOptions> options)
{
    private const int MaxEntries = 1000;

    static ShapefileArchive() => GdalRuntime.Configure();

    /// <summary>What is wrong with the archive at <paramref name="absolutePath"/>, or null when it can become a layer.</summary>
    public ShapefileProblem? Check(string absolutePath)
    {
        try
        {
            using var stream = File.OpenRead(absolutePath);
            if (ZipEntryCount.Exceeds(stream, MaxEntries))
            {
                return ShapefileProblem.NotAccepted;
            }

            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            long unpacked = 0;
            foreach (var entry in archive.Entries)
            {
                unpacked += entry.Length;
                if (unpacked > options.Value.MaxZippedShapefileBytes)
                {
                    return ShapefileProblem.NotAccepted;
                }

                if (!entry.FullName.Contains('/') && !entry.FullName.Contains('\\') && !files.TryAdd(entry.FullName, entry))
                {
                    // Two files of one name: which of them is read is the reader's choice.
                    return ShapefileProblem.NotAccepted;
                }
            }

            return ShapefileSet.Check(files.Keys, name => NamesCoordinateSystem(files[name]));
        }
        catch (Exception e) when (e is InvalidDataException or IOException or NotSupportedException)
        {
            return ShapefileProblem.NotAccepted;
        }
    }

    /// <summary>Whether a <c>.prj</c> names a coordinate system on the Earth: geographic or projected, not a local one.</summary>
    private static bool NamesCoordinateSystem(ZipArchiveEntry entry)
    {
        if (entry.Length is 0 or > ShapefileSet.MaxPrjBytes)
        {
            return false;
        }

        // Counted as it comes out: the stated length is written by whoever made the archive.
        var buffer = new byte[ShapefileSet.MaxPrjBytes + 1];
        int length;
        using (var content = entry.Open())
        {
            length = content.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }

        if (length > ShapefileSet.MaxPrjBytes)
        {
            return false;
        }

        var text = Encoding.UTF8.GetString(buffer, 0, length).Trim('\uFEFF', '\0', ' ', '\r', '\n', '\t');
        if (text.Length == 0)
        {
            return false;
        }

        using var system = new SpatialReference(null);
        try
        {
            // As the shapefile reader itself reads the file: a text it does not understand gives the import
            // no coordinate system, whatever else would understand it.
            return system.ImportFromESRI(text.Split('\n')) == 0 && (system.IsGeographic() != 0 || system.IsProjected() != 0);
        }
        catch (ApplicationException)
        {
            // How the bindings report text that is no coordinate system when they are set to throw.
            return false;
        }
    }
}
