// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Text.Json;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using OSGeo.GDAL;
using OSGeo.OGR;
using Microsoft.Extensions.Options;
using OSGeo.OSR;
using SilexGis.Domain;
using SilexGis.Domain.Documents;
using SilexGis.Domain.Import;
using SilexGis.Infrastructure.Files;
using Geometry = NetTopologySuite.Geometries.Geometry;

namespace SilexGis.Infrastructure.Geodata;

/// <summary>
/// GDAL/OGR-backed vector IO (in-process bindings). WKT/WKB are handled with
/// NetTopologySuite directly — they are line-oriented text/hex dumps, not OGR datasets.
/// All geometries are normalized to EPSG:4326 on read.
/// </summary>
public sealed class GdalVectorIO(
    IOptions<UploadedGeodataOptions>? options = null,
    IOptions<FilesOptions>? files = null) : IVectorIO
{
    private readonly UploadedGeodataOptions limits = options?.Value ?? new UploadedGeodataOptions();

    /// <summary>
    /// Where a KMZ's document is copied out to be read: the file store's own scratch folder,
    /// not the system's temporary directory. The copy may be as large as the KMZ document
    /// ceiling, a few hundred megabytes, and a server's temporary directory is often memory —
    /// several uploads read at once would take that memory from every other process. Without
    /// file settings (a caller outside the application) the system's temporary directory is used.
    /// </summary>
    internal string ScratchDirectory { get; } = files is null
        ? Path.GetTempPath()
        : Path.Combine(Path.GetFullPath(files.Value.Root, AppContext.BaseDirectory), "scratch");

    /// <summary>The same entry ceiling the upload request's format sniffing applies.</summary>
    private const int MaxArchiveEntries = ArchiveFormatSniffer.MaxArchiveEntries;

    static GdalVectorIO()
    {
        GdalRuntime.Configure();
        // GPX elevations become geometry Z only with this option; otherwise the driver
        // exposes them as an attribute on the *_points layers we skip. Centerlines (and
        // any imported track) would silently lose altitude without it.
        Gdal.SetConfigOption("GPX_ELE_AS_25D", "YES");
    }

    // GPX datasets expose point/segment layers that duplicate their aggregate layers.
    private static readonly string[] GpxLayers = ["waypoints", "routes", "tracks"];

    /// <summary>
    /// The per-point layers the aggregate read above skips. They are exactly where the times
    /// are, which is why placing a photograph by its clock has to look at them.
    /// </summary>
    private static readonly string[] GpxPointLayers = ["track_points", "route_points"];

    /// <summary>
    /// A ceiling on how much of a track log is read for time matching. A unit logging every
    /// second fills this in about eleven hours, which is a long caving day; beyond it the
    /// matching is no better and the memory is real.
    /// </summary>
    private const int MaxTrackFixes = 40_000;

    public VectorDataset Read(string absolutePath, GeofileFormat format, GeofileSourceOptions? sourceOptions = null)
    {
        var dataset = ReadAnyFormat(absolutePath, format, sourceOptions, limits);
        RequireLongitudeLatitude(dataset);
        return dataset;
    }

    /// <summary>
    /// Refuses a dataset any of whose coordinates cannot be a longitude and latitude.
    /// </summary>
    /// <remarks>
    /// Everything read is stored as longitude/latitude, but three ways in take that on trust: a
    /// WKT or WKB file states no coordinate system at all, neither does a delimited file's
    /// geometry column, and GeoJSON without a stated system is assumed to be in degrees. A file in
    /// projected metres read through any of them lands as numbers in the hundreds of thousands
    /// stamped as degrees — stored off the globe, drawn nowhere, and an error in every later query
    /// that measures on the sphere. Refusing the whole file, with the likely cause named, is
    /// kinder than importing the part that happens to fit: such a file is wrong throughout.
    /// </remarks>
    private static void RequireLongitudeLatitude(VectorDataset dataset)
    {
        foreach (var feature in dataset.Features)
        {
            var envelope = feature.Geom.EnvelopeInternal;
            if (!(envelope.MinX >= -180 && envelope.MaxX <= 180 && envelope.MinY >= -90 && envelope.MaxY <= 90))
            {
                throw new VectorIOException(
                    "Some coordinates are not a longitude and latitude (longitude -180 to 180, latitude -90 to 90). "
                    + "The file is probably in a projected coordinate system it does not state; "
                    + "export it in WGS 84 longitude/latitude, or as a format that carries its coordinate system.");
            }
        }
    }

    private VectorDataset ReadAnyFormat(
        string absolutePath, GeofileFormat format, GeofileSourceOptions? sourceOptions, UploadedGeodataOptions limits)
    {
        if (format is GeofileFormat.Wkt or GeofileFormat.Wkb)
        {
            return ReadWktLines(absolutePath, format);
        }

        if (format == GeofileFormat.Csv)
        {
            return DelimitedVectorReader.Read(absolutePath, sourceOptions?.Delimited);
        }

        // Zipped shapefiles are read in place through GDAL's zip virtual filesystem, once their
        // entries are found to state no more than the ceiling. Shapefile records are read one at
        // a time and the feature ceiling below bounds what is kept, so an entry that expands past
        // what it states costs read time, not memory.
        //
        // A KMZ's document is copied out first, under a ceiling counted as the bytes come out,
        // and the copy is what the driver reads. The KML reader builds the whole document in
        // memory before a single feature exists, so here the feature ceiling would come too late
        // and the stated length alone could be a lie. Naming that document explicitly rather than
        // handing the archive to the driver also keeps the answer independent of which KML
        // driver (KML or LIBKML) a GDAL build carries.
        if (format == GeofileFormat.Kmz)
        {
            var document = ExtractKmzDocument(absolutePath, limits.MaxKmzDocumentBytes, ScratchDirectory);
            try
            {
                return ReadDataSource(document, format, limits);
            }
            finally
            {
                TryDelete(document);
            }
        }

        var openPath = format == GeofileFormat.Shapefile
            ? ZippedShapefilePath(absolutePath, limits.MaxZippedShapefileBytes)
            : absolutePath;

        return ReadDataSource(openPath, format, limits);
    }

    private static VectorDataset ReadDataSource(string openPath, GeofileFormat format, UploadedGeodataOptions limits)
    {
        using var dataSource = OpenUpload(openPath, format);

        var features = new List<VectorFeature>();
        int? sourceSrid = null;
        var wkbReader = new WKBReader { HandleSRID = false };

        for (var i = 0; i < dataSource.GetLayerCount(); i++)
        {
            var layer = dataSource.GetLayer(i);
            if (format == GeofileFormat.Gpx && !GpxLayers.Contains(layer.GetName(), StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            if (format == GeofileFormat.Shapefile)
            {
                // A .dbf of the archive that no .shp goes with is listed too: a table, with nothing to place.
                if (layer.GetGeomType() == wkbGeometryType.wkbNone)
                {
                    continue;
                }

                RequireCoordinateSystem(layer);
            }

            sourceSrid ??= DetectSrid(layer);
            ReadLayer(layer, wkbReader, features, limits.MaxFeatures);
        }

        if (features.Count == 0)
        {
            throw new VectorIOException("The dataset contains no readable features.");
        }

        return new VectorDataset(features, sourceSrid);
    }

    /// <summary>
    /// Refuses a shapefile the library found no coordinate system for. Its coordinates are only numbers
    /// then, and those that could be degrees would be drawn as degrees, wherever that is.
    /// </summary>
    private static void RequireCoordinateSystem(Layer layer)
    {
        if (layer.GetSpatialRef() is { } system && (system.IsGeographic() != 0 || system.IsProjected() != 0))
        {
            return;
        }

        throw new VectorIOException(
            "The shapefile does not say which coordinate system it is in. Every .shp file needs a .prj file beside it, "
            + "with exactly the same name, that names one.");
    }

    /// <summary>
    /// The per-point layers a track log carries, with their times. GPX is the only accepted
    /// format that records one — a KML track's times live in an extension the driver does not
    /// surface as fields, and a shapefile has no clock at all — so everything else answers with
    /// nothing rather than with a plausible-looking guess.
    /// </summary>
    public IReadOnlyList<TrackFix> ReadTrackFixes(string absolutePath, GeofileFormat format)
    {
        if (format != GeofileFormat.Gpx)
        {
            return [];
        }

        using var dataSource = OpenUpload(absolutePath, format);

        var fixes = new List<TrackFix>();
        for (var i = 0; i < dataSource.GetLayerCount(); i++)
        {
            var layer = dataSource.GetLayer(i);
            if (!GpxPointLayers.Contains(layer.GetName(), StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            ReadFixes(layer, fixes);
            if (fixes.Count >= MaxTrackFixes)
            {
                break;
            }
        }

        return fixes;
    }

    public byte[] Write(ExportFormat format, string layerName, IReadOnlyList<VectorFeature> features)
    {
        var workDir = Path.Combine(Path.GetTempPath(), $"silexgis-vio-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDir);
        try
        {
            return format switch
            {
                ExportFormat.GeoJson => WriteSingleFile(workDir, "GeoJSON", $"{layerName}.geojson", layerName, wkbGeometryType.wkbUnknown, features, [], []),
                ExportFormat.Kml => WriteSingleFile(workDir, "KML", $"{layerName}.kml", layerName, wkbGeometryType.wkbUnknown, features, [], []),
                ExportFormat.Csv => WriteSingleFile(workDir, "CSV", $"{layerName}.csv", layerName, wkbGeometryType.wkbUnknown, features, [], ["GEOMETRY=AS_WKT"]),
                ExportFormat.Gpx => WriteGpx(workDir, layerName, features),
                ExportFormat.ShapefileZip => WriteShapefileZip(workDir, layerName, features),
                _ => throw new VectorIOException($"Unsupported export format {format}."),
            };
        }
        finally
        {
            try
            {
                Directory.Delete(workDir, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup of a scratch copy; nothing reads it once the read has ended.
            }
        }
    }

    // ---- reading ----

    private static void ReadLayer(Layer layer, WKBReader wkbReader, List<VectorFeature> features, int maxFeatures)
    {
        using var transform = BuildTransformTo4326(layer.GetSpatialRef());
        var definition = layer.GetLayerDefn();
        var fieldCount = definition.GetFieldCount();

        layer.ResetReading();
        Feature? feature;
        while ((feature = layer.GetNextFeature()) is not null)
        {
            using (feature)
            {
                var ogrGeometry = feature.GetGeometryRef();
                if (ogrGeometry is null)
                {
                    continue;
                }

                // A feature that will not convert cannot be stored. Skipping it would import the
                // rest as though the file were whole, with nothing to tell the importer part of it
                // is gone, so the whole file is refused with the likely cause named, as one whose
                // coordinates cannot be degrees is.
                if (transform is not null && !Transformed(ogrGeometry, transform))
                {
                    throw new VectorIOException(
                        "Some coordinates could not be converted to longitude and latitude from the file's "
                        + "coordinate system; they probably lie outside the area that system describes "
                        + "(a mistyped or misplaced coordinate, or the wrong system stated for the file).");
                }

                var buffer = new byte[ogrGeometry.WkbSize()];
                ogrGeometry.ExportToWkb(buffer, wkbByteOrder.wkbNDR);

                Geometry geometry;
                try
                {
                    geometry = wkbReader.Read(buffer);
                }
                catch (ParseException)
                {
                    continue; // skip rows whose geometry cannot be represented
                }

                // Line work is cleaned rather than rejected. A survey export routinely holds a
                // few zero-length shots (a station written twice); NTS then reports the whole
                // multi-geometry invalid, and dropping the feature threw away an entire cave's
                // centerline over a handful of duplicate points.
                geometry = DropDegenerateLines(geometry);
                if (geometry.IsEmpty || !geometry.IsValid)
                {
                    continue;
                }

                geometry.SRID = 4326;

                // GeometryCollections don't fit the GeoJSON "coordinates" contract used
                // downstream — flatten them into one row per component geometry.
                var geometries = geometry is GeometryCollection collection and not (MultiPoint or MultiLineString or MultiPolygon)
                    ? Enumerable.Range(0, collection.NumGeometries).Select(collection.GetGeometryN).ToArray()
                    : [geometry];

                var properties = new Dictionary<string, object?>();
                for (var f = 0; f < fieldCount; f++)
                {
                    if (!feature.IsFieldSet(f))
                    {
                        continue;
                    }

                    var fieldDefinition = definition.GetFieldDefn(f);
                    var name = fieldDefinition.GetName();
                    properties[name] = fieldDefinition.GetFieldType() switch
                    {
                        FieldType.OFTInteger => feature.GetFieldAsInteger(f),
                        FieldType.OFTInteger64 => feature.GetFieldAsInteger64(f),
                        FieldType.OFTReal => feature.GetFieldAsDouble(f),
                        _ => feature.GetFieldAsString(f),
                    };
                }

                // Every feature read is held until the whole file is in, so a file of hundreds of
                // millions of identical records — a few megabytes once compressed — would otherwise
                // grow the server's memory until it gives out.
                if (features.Count + geometries.Length > maxFeatures)
                {
                    throw new VectorIOException(
                        $"The file holds more than {maxFeatures:N0} features, more than one import can take. "
                        + "Split it into smaller files.");
                }

                foreach (var component in geometries)
                {
                    component.SRID = 4326;
                    features.Add(new VectorFeature(component, properties));
                }
            }
        }
    }

    /// <summary>
    /// Reads one point layer's timestamped positions. Rows without a readable time are skipped
    /// rather than kept with a guessed one: a fix with no clock behind it cannot place anything,
    /// and keeping it would only make the index look denser than it is.
    /// </summary>
    private static void ReadFixes(Layer layer, List<TrackFix> fixes)
    {
        using var transform = BuildTransformTo4326(layer.GetSpatialRef());
        var timeField = layer.GetLayerDefn().GetFieldIndex("time");
        if (timeField < 0)
        {
            return;
        }

        layer.ResetReading();
        Feature? feature;
        while (fixes.Count < MaxTrackFixes && (feature = layer.GetNextFeature()) is not null)
        {
            using (feature)
            {
                if (!feature.IsFieldSet(timeField))
                {
                    continue;
                }

                var ogrGeometry = feature.GetGeometryRef();
                if (ogrGeometry is null || ogrGeometry.GetPointCount() < 1)
                {
                    continue;
                }

                // A fix that did not transform, or that is not a position on the globe, places
                // nothing; matching a photo against it would only place the photo wrongly.
                if (transform is not null && !Transformed(ogrGeometry, transform))
                {
                    continue;
                }

                var (x, y) = (ogrGeometry.GetX(0), ogrGeometry.GetY(0));
                if (!(x >= -180 && x <= 180 && y >= -90 && y <= 90))
                {
                    continue;
                }

                if (ReadFieldTime(feature, timeField) is not { } time)
                {
                    continue;
                }

                fixes.Add(new TrackFix(time, x, y));
            }
        }
    }

    /// <summary>
    /// One row's recorded moment. The driver states a GPX time as its own broken-down fields
    /// with a zone flag; a row it cannot break down is read as text instead, because a merged
    /// or hand-edited file writes times the field parser refuses and the text is still an
    /// ISO 8601 instant.
    /// </summary>
    private static DateTimeOffset? ReadFieldTime(Feature feature, int field)
    {
        feature.GetFieldAsDateTime(
            field, out var year, out var month, out var day,
            out var hour, out var minute, out var second, out var timeZone);
        if (year > 0 && month is >= 1 and <= 12 && day >= 1)
        {
            try
            {
                // The driver's zone flag: 0 unknown, 1 local, 100 UTC, and every other value an
                // offset in quarter-hours from UTC counted from 100. An unknown zone is read as
                // UTC — which is what a GPX writes anyway — and the camera-clock offset is what
                // corrects a file whose times turn out to be local.
                var offset = timeZone > 1 ? TimeSpan.FromMinutes((timeZone - 100) * 15) : TimeSpan.Zero;
                var wholeSeconds = (int)second;
                return new DateTimeOffset(
                    year, month, day, hour, minute, Math.Clamp(wholeSeconds, 0, 59), offset);
            }
            catch (ArgumentOutOfRangeException)
            {
                // A field set that does not name a real moment — 31 February, hour 25 — is a
                // damaged row rather than a reason to abandon the track.
                return null;
            }
        }

        var text = feature.GetFieldAsString(field);
        return DateTimeOffset.TryParse(
            text,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    /// <summary>
    /// Removes zero-length components from line geometries and returns everything else
    /// untouched. Polygons are left alone deliberately: for them invalidity usually means a
    /// self-intersection, which dropping rings would silently paper over.
    /// </summary>
    private static Geometry DropDegenerateLines(Geometry geometry)
    {
        if (geometry is not MultiLineString multi)
        {
            return geometry;
        }

        var kept = multi.Geometries.Cast<LineString>().Where(HasLength).ToArray();
        return kept.Length == multi.NumGeometries
            ? geometry
            : new MultiLineString(kept) { SRID = geometry.SRID };
    }

    private static bool HasLength(LineString line)
    {
        if (line.IsEmpty || line.Coordinates.Length < 2)
        {
            return false;
        }

        var first = line.Coordinates[0];
        return line.Coordinates.Any(c => c.X != first.X || c.Y != first.Y);
    }

    private static CoordinateTransformation? BuildTransformTo4326(SpatialReference? source)
    {
        // No spatial reference ⇒ trust the data to already be lon/lat (common for GPX/GeoJSON).
        if (source is null)
        {
            return null;
        }

        source.AutoIdentifyEPSG();
        if (source.GetAuthorityCode(null) == "4326")
        {
            return null;
        }

        // The transformation keeps its own copy of both references, so this one can go when it
        // has been built; the source belongs to the layer it was read from.
        using var target = new SpatialReference("");
        target.ImportFromEPSG(4326);
        // Force lon/lat axis order regardless of authority definitions.
        source.SetAxisMappingStrategy(AxisMappingStrategy.OAMS_TRADITIONAL_GIS_ORDER);
        target.SetAxisMappingStrategy(AxisMappingStrategy.OAMS_TRADITIONAL_GIS_ORDER);
        return new CoordinateTransformation(source, target);
    }

    private static int? DetectSrid(Layer layer)
    {
        var srs = layer.GetSpatialRef();
        if (srs is null)
        {
            return null;
        }

        srs.AutoIdentifyEPSG();
        return int.TryParse(srs.GetAuthorityCode(null), out var epsg) ? epsg : null;
    }

    /// <summary>
    /// Converts a geometry in place, and says whether it converted.
    /// </summary>
    /// <remarks>
    /// The bindings report a failed conversion either way, depending on whether the library's
    /// exceptions are switched on: as a return code, leaving the geometry in its source system,
    /// or as an exception naming the cause ("point outside of projection domain"). Both mean the
    /// geometry is not in longitude and latitude, and read on it would be stored as projected
    /// metres stamped as degrees.
    /// </remarks>
    private static bool Transformed(OSGeo.OGR.Geometry geometry, CoordinateTransformation transform)
    {
        try
        {
            return geometry.Transform(transform) == Ogr.OGRERR_NONE;
        }
        catch (ApplicationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Opens a file somebody uploaded with only the drivers of the format it was accepted as.
    /// </summary>
    /// <remarks>
    /// Left to itself the library chooses a driver from the content, whatever the file is called,
    /// and two of its drivers read documents that name other files: a few lines of "virtual"
    /// vector XML uploaded as a track log would be opened as that, and would read whatever file on
    /// the server, or address reachable from it, the document names — a zipped shapefile holding
    /// one such document is opened the same way. Naming the drivers here means a file that is not
    /// what it was accepted as is refused, and never reads past itself.
    /// </remarks>
    private static Dataset OpenUpload(string path, GeofileFormat format)
    {
        if (format == GeofileFormat.GeoJson)
        {
            RefuseCoordinateSystemByAddress(path);
        }

        var drivers = UploadDrivers(format);
        Dataset? dataset;
        try
        {
            dataset = Gdal.OpenEx(
                path,
                (uint)(GdalConst.OF_VECTOR | GdalConst.OF_READONLY),
                allowed_drivers: drivers,
                open_options: null,
                sibling_files: null);
        }
        catch (ApplicationException e)
        {
            throw new VectorIOException("The file could not be opened as a vector dataset.", e);
        }

        return dataset ?? throw new VectorIOException("The file could not be opened as a vector dataset.");
    }

    /// <summary>
    /// Refuses GeoJSON that names a coordinate system by an address.
    /// </summary>
    /// <remarks>
    /// The original GeoJSON format let a file give its coordinate system as a link to a
    /// definition elsewhere, and the library's reader still honours one by fetching it — through
    /// its own HTTP client, which switching off the network file systems does not reach. A file
    /// somebody uploaded would make the server send a request to whatever address it names, its
    /// own private network included. Nothing legitimate needs it: a system is stated by name
    /// ("urn:ogc:def:crs:EPSG::3844"), and current GeoJSON states none at all. So any address
    /// inside a <c>crs</c> member, at any depth, refuses the file before the library opens it.
    /// Read as a stream, token by token, so a large file is never held whole for this.
    /// </remarks>
    private static void RefuseCoordinateSystemByAddress(string path)
    {
        using var file = File.OpenRead(path);
        var buffer = new byte[64 * 1024];
        var state = new JsonReaderState(new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
        var carried = 0;
        var crsDepth = -1; // the depth a crs member's object or array opened at, while inside one
        var crsValueNext = false;
        var final = false;
        while (!final)
        {
            var read = file.Read(buffer, carried, buffer.Length - carried);
            final = read == 0;
            var reader = new Utf8JsonReader(buffer.AsSpan(0, carried + read), final, state);
            try
            {
                while (reader.Read())
                {
                    switch (reader.TokenType)
                    {
                        case JsonTokenType.PropertyName:
                            crsValueNext = crsDepth < 0 && reader.ValueTextEquals("crs");
                            break;
                        case JsonTokenType.StartObject or JsonTokenType.StartArray:
                            if (crsValueNext)
                            {
                                crsDepth = reader.CurrentDepth;
                                crsValueNext = false;
                            }

                            break;
                        case JsonTokenType.EndObject or JsonTokenType.EndArray:
                            if (reader.CurrentDepth == crsDepth)
                            {
                                crsDepth = -1;
                            }

                            break;
                        case JsonTokenType.String:
                            if ((crsDepth >= 0 || crsValueNext)
                                && reader.GetString()!.Contains("://", StringComparison.Ordinal))
                            {
                                throw new VectorIOException(
                                    "The file names its coordinate system by an address to fetch it from, "
                                    + "which is not followed. State the system by name (for example "
                                    + "urn:ogc:def:crs:EPSG::4326), or leave it out for longitude/latitude.");
                            }

                            crsValueNext = false;
                            break;
                        default:
                            crsValueNext = false;
                            break;
                    }
                }
            }
            catch (JsonException)
            {
                // Not JSON at all: the library refuses it as the format it was accepted as.
                return;
            }

            state = reader.CurrentState;
            var consumed = (int)reader.BytesConsumed;
            carried = carried + read - consumed;
            Buffer.BlockCopy(buffer, consumed, buffer, 0, carried);
            if (carried == buffer.Length)
            {
                // One token longer than the buffer: grow it so the token can be read whole.
                Array.Resize(ref buffer, buffer.Length * 2);
            }
        }
    }

    /// <summary>The drivers that may open an upload of each format GDAL reads here.</summary>
    /// <remarks>
    /// Both KML drivers are named because which of them a build carries, and which one opens a
    /// given document, varies; a KMZ is opened through the document inside it, so it needs the
    /// same pair. Neither follows a document to another file the way the virtual drivers do.
    /// </remarks>
    private static string[] UploadDrivers(GeofileFormat format) => format switch
    {
        GeofileFormat.Gpx => ["GPX"],
        GeofileFormat.Kml or GeofileFormat.Kmz => ["KML", "LIBKML"],
        GeofileFormat.GeoJson => ["GeoJSON"],
        GeofileFormat.Shapefile => ["ESRI Shapefile"],
        _ => throw new VectorIOException($"The format {format} is not read through GDAL."),
    };

    /// <summary>
    /// The KML document inside a KMZ, as a path GDAL's zip filesystem can open.
    /// <c>doc.kml</c> is the conventional name and what Google Earth writes, but an archive
    /// exported by something else may hold one under any name, so the convention is preferred
    /// and the first KML found is the fallback.
    /// </summary>
    private static string ExtractKmzDocument(string absolutePath, long maxDocumentBytes, string scratchDirectory)
    {
        using var archive = OpenArchive(absolutePath, "The file is not a readable KMZ archive.");
        var entry = archive.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName, "doc.kml", StringComparison.OrdinalIgnoreCase))
            ?? archive.Entries.FirstOrDefault(e => e.FullName.EndsWith(".kml", StringComparison.OrdinalIgnoreCase))
            ?? throw new VectorIOException("The archive holds no KML document.");

        if (entry.Length > maxDocumentBytes)
        {
            throw TooLargeOnceExpanded("The KML document inside this KMZ", maxDocumentBytes);
        }

        Directory.CreateDirectory(scratchDirectory);
        var target = Path.Combine(scratchDirectory, $"silexgis-kmz-{Guid.NewGuid():N}.kml");
        try
        {
            using (var source = entry.Open())
            using (var copy = File.Create(target))
            {
                // Counted as it comes out rather than trusted from the directory: the stated
                // length is written by whoever made the archive.
                var buffer = new byte[81920];
                long written = 0;
                int read;
                while ((read = source.Read(buffer)) > 0)
                {
                    written += read;
                    if (written > maxDocumentBytes)
                    {
                        throw TooLargeOnceExpanded("The KML document inside this KMZ", maxDocumentBytes);
                    }

                    copy.Write(buffer, 0, read);
                }
            }

            return target;
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            TryDelete(target);
            throw new VectorIOException("The file is not a readable KMZ archive.", e);
        }
        catch
        {
            TryDelete(target);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Best-effort cleanup of a scratch copy; nothing reads it once the read has ended.
        }
    }

    /// <summary>
    /// A zipped shapefile as a path GDAL's zip filesystem can open, once its entries have been
    /// found to state no more than the ceiling between them. All entries count, not only the
    /// shapefile's own parts: the library opens the archive as a folder and may read any of them.
    /// </summary>
    private static string ZippedShapefilePath(string absolutePath, long maxExpandedBytes)
    {
        using (var archive = OpenArchive(absolutePath, "The file is not a readable zip archive."))
        {
            long stated = 0;
            foreach (var entry in archive.Entries)
            {
                stated += entry.Length;
                if (stated > maxExpandedBytes)
                {
                    throw TooLargeOnceExpanded("This zipped shapefile", maxExpandedBytes);
                }
            }
        }

        return "/vsizip/" + absolutePath.Replace('\\', '/');
    }

    private static VectorIOException TooLargeOnceExpanded(string what, long maxBytes) =>
        new($"{what} expands to more than this server reads ({maxBytes / (1024 * 1024):N0} MB at most).");

    /// <summary>
    /// Opens an uploaded archive for its directory, refusing one that states more entries than
    /// a geodata archive holds before the runtime builds an object for each of them.
    /// </summary>
    private static ZipArchive OpenArchive(string absolutePath, string unreadable)
    {
        FileStream? stream = null;
        try
        {
            stream = File.OpenRead(absolutePath);
            if (ZipEntryCount.Exceeds(stream, MaxArchiveEntries))
            {
                throw new VectorIOException(
                    $"The archive holds more than {MaxArchiveEntries:N0} files, more than a geodata archive can.");
            }

            return new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            stream?.Dispose();
            throw new VectorIOException(unreadable, e);
        }
        catch
        {
            stream?.Dispose();
            throw;
        }
    }

    private static VectorDataset ReadWktLines(string absolutePath, GeofileFormat format)
    {
        var wktReader = new WKTReader();
        var wkbReader = new WKBReader();
        var features = new List<VectorFeature>();

        foreach (var raw in File.ReadLines(absolutePath))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            try
            {
                var geometry = format == GeofileFormat.Wkt
                    ? wktReader.Read(line)
                    : wkbReader.Read(Convert.FromHexString(line));
                if (!geometry.IsEmpty && geometry.IsValid)
                {
                    geometry.SRID = 4326;
                    features.Add(new VectorFeature(geometry, new Dictionary<string, object?>()));
                }
            }
            catch (Exception e) when (e is ParseException or FormatException or ArgumentException)
            {
                throw new VectorIOException($"Line is not valid {format.ToString().ToUpperInvariant()}: {Truncate(line)}", e);
            }
        }

        if (features.Count == 0)
        {
            throw new VectorIOException("The dataset contains no readable features.");
        }

        return new VectorDataset(features, 4326);
    }

    private static string Truncate(string value) => value.Length <= 60 ? value : value[..60] + "…";

    // ---- writing ----

    private static byte[] WriteSingleFile(
        string workDir,
        string driverName,
        string fileName,
        string layerName,
        wkbGeometryType layerType,
        IReadOnlyList<VectorFeature> features,
        string[] datasetOptions,
        string[] layerOptions)
    {
        var path = Path.Combine(workDir, fileName);
        var driver = Ogr.GetDriverByName(driverName)
            ?? throw new VectorIOException($"OGR driver {driverName} is unavailable.");

        using (var dataSource = driver.CreateDataSource(path, datasetOptions))
        {
            using var srs = Epsg4326();
            var layer = dataSource.CreateLayer(layerName, srs, layerType, layerOptions);
            WriteFeatures(layer, features);
            dataSource.FlushCache();
        }

        return File.ReadAllBytes(path);
    }

    private static byte[] WriteGpx(string workDir, string layerName, IReadOnlyList<VectorFeature> features)
    {
        // GPX is schema-bound: points become waypoints, everything linear becomes tracks
        // (polygons are exported as their boundary). Extra attributes go to <extensions>.
        var path = Path.Combine(workDir, $"{layerName}.gpx");
        var driver = Ogr.GetDriverByName("GPX") ?? throw new VectorIOException("OGR driver GPX is unavailable.");

        var waypoints = new List<VectorFeature>();
        var tracks = new List<VectorFeature>();
        foreach (var feature in features)
        {
            switch (feature.Geom)
            {
                case Point or MultiPoint:
                    waypoints.Add(WithElevationField(feature));
                    break;
                case Polygon or MultiPolygon:
                    tracks.Add(feature with { Geom = feature.Geom.Boundary });
                    break;
                default:
                    tracks.Add(feature);
                    break;
            }
        }

        using (var dataSource = driver.CreateDataSource(path, ["GPX_USE_EXTENSIONS=YES"]))
        {
            using var srs = Epsg4326();
            if (waypoints.Count > 0)
            {
                WriteFeatures(dataSource.CreateLayer("waypoints", srs, wkbGeometryType.wkbPoint, []), waypoints);
            }

            if (tracks.Count > 0)
            {
                WriteFeatures(dataSource.CreateLayer("tracks", srs, wkbGeometryType.wkbMultiLineString, []), tracks);
            }

            dataSource.FlushCache();
        }

        return File.ReadAllBytes(path);
    }

    /// <summary>
    /// The waypoint with its height among its fields as well. The driver writes the heights of a
    /// track from its shape, but a waypoint's only from the field named after the element, so a
    /// height the shape alone holds would be left out of the file.
    /// </summary>
    private static VectorFeature WithElevationField(VectorFeature waypoint)
    {
        const string elevation = "ele";
        if (waypoint.Geom is not Point point || !HasHeights(point))
        {
            return waypoint;
        }

        var properties = waypoint.Properties
            .Where(p => !p.Key.Equals(elevation, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(p => p.Key, p => p.Value);
        properties[elevation] = point.Coordinate.Z;
        return waypoint with { Properties = properties };
    }

    private static byte[] WriteShapefileZip(string workDir, string layerName, IReadOnlyList<VectorFeature> features)
    {
        // A shapefile holds exactly one geometry class; mixed exports produce one
        // layer per class inside the zip (the convention desktop GIS tools expect).
        var shpDir = Path.Combine(workDir, "shp");
        Directory.CreateDirectory(shpDir);
        var driver = Ogr.GetDriverByName("ESRI Shapefile")
            ?? throw new VectorIOException("OGR driver ESRI Shapefile is unavailable.");

        var groups = features
            .GroupBy(f => f.Geom switch
            {
                Point or MultiPoint => ("points", wkbGeometryType.wkbPoint, wkbGeometryType.wkbPoint25D),
                LineString or MultiLineString => ("lines", wkbGeometryType.wkbLineString, wkbGeometryType.wkbLineString25D),
                _ => ("polygons", wkbGeometryType.wkbPolygon, wkbGeometryType.wkbPolygon25D),
            });

        using (var dataSource = driver.CreateDataSource(shpDir, []))
        {
            using var srs = Epsg4326();
            foreach (var group in groups)
            {
                // A shapefile's shapes all have heights or none do, and one without would be given
                // a height of zero. So the file carries heights only when every shape in it does.
                var (suffix, flat, withHeights) = group.Key;
                var geometryType = group.All(f => HasHeights(f.Geom)) ? withHeights : flat;
                var layer = dataSource.CreateLayer($"{layerName}_{suffix}", srs, geometryType, []);
                WriteFeatures(layer, [.. group]);
            }

            dataSource.FlushCache();
        }

        var zipPath = Path.Combine(workDir, $"{layerName}.zip");
        ZipFile.CreateFromDirectory(shpDir, zipPath);
        return File.ReadAllBytes(zipPath);
    }

    /// <summary>
    /// Whether every position of the shape records a height. A shape where only some do is written
    /// flat: these formats give all of a shape's positions a height or none, and a height nobody
    /// recorded would read as one somebody measured.
    /// </summary>
    private static bool HasHeights(Geometry geometry) =>
        !geometry.IsEmpty && geometry.Coordinates.All(c => !double.IsNaN(c.Z));

    /// <summary>The shape in the library's exchange form, with its heights where it has them.</summary>
    private static byte[] Wkb(Geometry geometry) =>
        new WKBWriter(ByteOrder.LittleEndian, handleSRID: false, emitZ: HasHeights(geometry)).Write(geometry);

    private static void WriteFeatures(Layer layer, IReadOnlyList<VectorFeature> features)
    {
        // Field set = union of property keys, in first-seen order, typed by first value.
        var fields = new List<(string Name, FieldType Type)>();
        var seen = new HashSet<string>();
        foreach (var feature in features)
        {
            foreach (var (key, value) in feature.Properties)
            {
                if (seen.Add(key))
                {
                    fields.Add((key, value switch
                    {
                        int or long => FieldType.OFTInteger64,
                        float or double or decimal => FieldType.OFTReal,
                        _ => FieldType.OFTString,
                    }));
                }
            }
        }

        foreach (var (name, type) in fields)
        {
            using var fieldDefinition = new FieldDefn(name, type);
            layer.CreateField(fieldDefinition, 1);
        }

        var definition = layer.GetLayerDefn();
        foreach (var feature in features)
        {
            using var ogrFeature = new Feature(definition);
            using var ogrGeometry = OSGeo.OGR.Geometry.CreateFromWkb(Wkb(feature.Geom));
            ogrFeature.SetGeometry(ogrGeometry);

            foreach (var (key, value) in feature.Properties)
            {
                if (value is null)
                {
                    continue;
                }

                var index = definition.GetFieldIndex(key);
                if (index < 0)
                {
                    continue; // shapefile driver may have truncated/renamed the field
                }

                switch (value)
                {
                    case int i:
                        ogrFeature.SetField(index, i);
                        break;
                    case long l:
                        ogrFeature.SetField(index, l);
                        break;
                    case float or double or decimal:
                        ogrFeature.SetField(index, Convert.ToDouble(value));
                        break;
                    case JsonElement json:
                        ogrFeature.SetField(index, json.ToString());
                        break;
                    default:
                        ogrFeature.SetField(index, value.ToString());
                        break;
                }
            }

            layer.CreateFeature(ogrFeature);
        }
    }

    private static SpatialReference Epsg4326()
    {
        var srs = new SpatialReference("");
        srs.ImportFromEPSG(4326);
        srs.SetAxisMappingStrategy(AxisMappingStrategy.OAMS_TRADITIONAL_GIS_ORDER);
        return srs;
    }
}
