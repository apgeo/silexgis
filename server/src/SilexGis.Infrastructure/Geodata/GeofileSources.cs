// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Geodata;

/// <summary>A new geofile from stored content, and what it is made with.</summary>
/// <param name="Content">The file, already in the file store.</param>
/// <param name="Name">The geofile's name, also its document's title.</param>
/// <param name="Format">The file's format, as <see cref="GeofileSources.FormatOf"/> reads it.</param>
/// <param name="OwnerUserId">Who owns the geofile and its document, and asked for it.</param>
/// <param name="CaveFeatureId">The cave the layer is drawn of, if any. Set by a repository's publication and by nothing else.</param>
/// <param name="CavingGroupId">The club it is bound to, if any; whether the owner may bind to it is settled before.</param>
/// <param name="Visibility">Who may read it.</param>
public sealed record NewGeofile(
    StoredContent Content,
    string Name,
    GeofileFormat Format,
    Guid OwnerUserId,
    Guid? CaveFeatureId = null,
    Guid? CavingGroupId = null,
    Visibility Visibility = Visibility.Private);

/// <summary>
/// A replace of a geofile's file the geofile cannot take as it stands, with the stable code a route
/// answers and a repository's publication withholds the file for.
/// </summary>
public sealed class GeofileSourceRefused(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Where a geofile's file comes from: a new geofile made from stored content, and the same geofile read
/// again from another file in place. The upload route and a repository's publications go through here.
/// </summary>
/// <remarks>
/// A replace keeps everything but the file — the id, the name, the description, the style somebody gave
/// the layer, the source options, the owner, the club, the audience and the tie to a cave — so saved map
/// views, which hold a layer by its id, and the layer's place in them stay as they were.
/// </remarks>
public sealed class GeofileSources(SilexGisDbContext db, DocumentWriteService documents, IFileStore fileStore)
{
    public const string ImportInProgressCode = "geofile.import_in_progress";
    public const string FormatChangedCode = "geofile.format_changed";

    /// <summary>An upload's format, by its extension.</summary>
    private static readonly Dictionary<string, GeofileFormat> FormatByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".gpx"] = GeofileFormat.Gpx,
        [".kml"] = GeofileFormat.Kml,
        [".kmz"] = GeofileFormat.Kmz,
        [".geojson"] = GeofileFormat.GeoJson,
        [".json"] = GeofileFormat.GeoJson,
        [".zip"] = GeofileFormat.Shapefile,
        [".csv"] = GeofileFormat.Csv,
        [".txt"] = GeofileFormat.Csv,
        [".tsv"] = GeofileFormat.Csv,
        [".wkt"] = GeofileFormat.Wkt,
        [".wkb"] = GeofileFormat.Wkb,
    };

    /// <summary>Extensions whose real format is decided by looking inside the archive.</summary>
    private static readonly string[] ArchiveExtensions = [".zip", ".kmz"];

    /// <summary>The extensions a geofile may be made from.</summary>
    public static IReadOnlyCollection<string> Extensions => FormatByExtension.Keys;

    /// <summary>The format an extension names, or null for one no geofile is made from.</summary>
    public static GeofileFormat? FormatOfExtension(string extension) =>
        FormatByExtension.TryGetValue(extension, out var format) ? format : null;

    /// <summary>
    /// A stored file's format: what its extension names, and for the two zipped formats what is inside
    /// the archive — either can arrive under either extension, so a name is a hint and the content the
    /// fact. Null for an extension no geofile is made from.
    /// </summary>
    public GeofileFormat? FormatOf(StoredContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var extension = Path.GetExtension(content.OriginalName);
        if (FormatOfExtension(extension) is not { } format)
        {
            return null;
        }

        return ArchiveExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)
            ? ArchiveFormatSniffer.Detect(fileStore.GetAbsolutePath(content.StoragePath)) ?? format
            : format;
    }

    /// <summary>
    /// A new geofile: its document (private to its owner), the row, and its first import queued. Saves.
    /// </summary>
    public async Task<Geofile> CreateAsync(NewGeofile source, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        var stored = documents.Create(source.Content, source.Name, source.OwnerUserId, source.OwnerUserId).File;
        var geofile = new Geofile
        {
            Name = source.Name,
            FileId = stored.Id,
            Format = source.Format,
            OwnerUserId = source.OwnerUserId,
            CaveFeatureId = source.CaveFeatureId,
            CavingGroupId = source.CavingGroupId,
            Visibility = source.Visibility,
        };

        db.Geofiles.Add(geofile);
        QueueImport(geofile, source.OwnerUserId);
        await db.SaveChangesAsync(ct);
        return geofile;
    }

    /// <summary>
    /// Reads the same geofile from another file: a new revision of its document, the row pointed at it,
    /// and an import queued, which replaces the rows the old file gave in one transaction when it runs.
    /// Until then the old rows stay. Locks the row first; saves.
    /// </summary>
    /// <exception cref="GeofileSourceRefused">
    /// <see cref="ImportInProgressCode"/> while an import of the geofile is queued or running;
    /// <see cref="FormatChangedCode"/> for a file of another format than the geofile's. Nothing is
    /// changed then.
    /// </exception>
    public async Task<StoredFile> ReplaceAsync(Geofile geofile, StoredContent content, Guid? by, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(geofile);
        ArgumentNullException.ThrowIfNull(content);

        var owned = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        try
        {
            await GeodataSql.LockGeofileAsync(db, geofile.Id, ct);
            await db.Entry(geofile).ReloadAsync(ct);
            if (await GeodataSql.HasLiveImportAsync(db, geofile.Id, ProcessingJobKinds.GeofileImport, ct))
            {
                throw new GeofileSourceRefused(
                    ImportInProgressCode, "The file is still being read; replace it once this import has finished.");
            }

            // The style, the options and every saved view were made for the rows of one kind of file.
            if (FormatOf(content) != geofile.Format)
            {
                throw new GeofileSourceRefused(FormatChangedCode, "Replace a file with one of the same format.");
            }

            // Stacked on the document's current revision, whoever added it: the new file is what the
            // geofile reads from now.
            var documentId = await (
                    from file in db.StoredFiles.AsNoTracking()
                    join version in db.DocumentVersions.AsNoTracking() on file.DocumentVersionId equals version.Id
                    where file.Id == geofile.FileId
                    select version.DocumentId)
                .FirstAsync(ct);
            var head = await db.DocumentVersions.AsNoTracking()
                .Where(v => v.DocumentId == documentId && v.IsCurrent)
                .Select(v => v.Id)
                .FirstAsync(ct);
            var made = await documents.AddVersionAsync(head, content, by, ct);

            geofile.FileId = made.File.Id;
            geofile.ImportStatus = GeofileImportStatus.Uploaded;
            geofile.ImportError = null;
            QueueImport(geofile, by);
            await db.SaveChangesAsync(ct);
            if (owned is not null)
            {
                await owned.CommitAsync(ct);
            }

            return made.File;
        }
        finally
        {
            if (owned is not null)
            {
                await owned.DisposeAsync();
            }
        }
    }

    private void QueueImport(Geofile geofile, Guid? by) =>
        db.ProcessingJobs.Add(new ProcessingJob
        {
            Kind = ProcessingJobKinds.GeofileImport,
            Payload = JsonSerializer.Serialize(new GeofileImportPayload(geofile.Id), JsonSerializerOptions.Web),
            RequestedBy = by,
        });
}
