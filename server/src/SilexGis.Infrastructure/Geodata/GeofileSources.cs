// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Import;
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
/// <param name="BuildCaves">Every cave the file may draw, when a repository's build made it; see <see cref="Geofile.BuildCaves"/>.</param>
/// <param name="CavingGroupId">The club it is bound to, if any; whether the owner may bind to it is settled before.</param>
/// <param name="Visibility">Who may read it.</param>
public sealed record NewGeofile(
    StoredContent Content,
    string Name,
    GeofileFormat Format,
    Guid OwnerUserId,
    Guid? CaveFeatureId = null,
    IReadOnlyCollection<Guid>? BuildCaves = null,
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

    /// <summary>The new table lacks a column the geofile is read by.</summary>
    public const string ColumnsMissingCode = "geofile.columns_missing";

    /// <summary>The new table's header cannot be read.</summary>
    public const string UnreadableCode = "geofile.unreadable";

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
            BuildCaves = source.BuildCaves is null ? null : [.. source.BuildCaves],
            CavingGroupId = source.CavingGroupId,
            Visibility = source.Visibility,
        };

        db.Geofiles.Add(geofile);
        QueueImport(geofile, source.OwnerUserId);
        await db.SaveChangesAsync(ct);
        return geofile;
    }

    /// <summary>
    /// Reads the same geofile from another file: queues an import that reads the new file first and, only
    /// when it could be read, puts it in the old one's place together with its rows. Until then, and for
    /// good when it cannot be read, the geofile keeps its file, its rows and its status, and says beside
    /// them that a new file is being read or why it was not taken. Locks the row first; saves.
    /// </summary>
    /// <remarks>
    /// Once this has saved, the content is the import's: it makes it a revision of the geofile's
    /// document, or removes it from the file store when it was not taken.
    /// </remarks>
    /// <exception cref="GeofileSourceRefused">
    /// <see cref="ImportInProgressCode"/> while an import of the geofile is queued or running;
    /// <see cref="FormatChangedCode"/> for a file of another format than the geofile's;
    /// <see cref="ColumnsMissingCode"/> for a table without a column the geofile's own reading names.
    /// Nothing is changed then.
    /// </exception>
    public async Task ReplaceAsync(Geofile geofile, StoredContent content, Guid? by, CancellationToken ct)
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

            RequireNamedColumns(geofile, content);

            var refusedBefore = geofile.ReplacementError is null ? null : geofile.ReplacementSha256;
            geofile.ReplacementSha256 = content.Sha256;
            geofile.ReplacementError = null;
            QueueImport(geofile, by, content, refusedBefore);
            await db.SaveChangesAsync(ct);
            if (owned is not null)
            {
                await owned.CommitAsync(ct);
            }
        }
        finally
        {
            if (owned is not null)
            {
                await owned.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// Refuses a table without a column somebody chose for this geofile: the choice stays with the geofile,
    /// and is made by name.
    /// </summary>
    private void RequireNamedColumns(Geofile geofile, StoredContent content)
    {
        if (geofile.Format != GeofileFormat.Csv || OptionsOf(geofile)?.Delimited is not { } options)
        {
            return;
        }

        IReadOnlyList<string> missing;
        try
        {
            missing = DelimitedVectorReader.MissingColumns(
                DelimitedVectorReader.ReadHeader(fileStore.GetAbsolutePath(content.StoragePath), options.Delimiter, options.Encoding), options);
        }
        catch (VectorIOException e)
        {
            throw new GeofileSourceRefused(UnreadableCode, e.Message);
        }

        if (missing.Count > 0)
        {
            throw new GeofileSourceRefused(
                ColumnsMissingCode, $"The layer is read by columns this file does not have: {string.Join(", ", missing)}.");
        }
    }

    /// <summary>
    /// The stored parse options, or none. Unreadable options are treated as absent rather than
    /// as a failure: the reader's own detection is a working answer, and refusing to read a
    /// file because a settings blob got mangled would be a worse outcome than reading it the
    /// way the file describes itself.
    /// </summary>
    internal static GeofileSourceOptions? OptionsOf(Geofile geofile)
    {
        if (string.IsNullOrWhiteSpace(geofile.SourceOptions))
        {
            return null;
        }

        try
        {
            return ImportJson.Deserialize<GeofileSourceOptions>(geofile.SourceOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Makes a replacement that has been read the geofile's file: a new revision of its document, stacked
    /// on the current one whoever added that. Called by the import, inside the transaction that replaces
    /// the rows and with the geofile's row locked; the caller saves.
    /// </summary>
    internal async Task TakeAsync(Geofile geofile, StoredContent content, Guid? by, CancellationToken ct)
    {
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
        geofile.ReplacementSha256 = null;
        geofile.ReplacementError = null;
    }

    private void QueueImport(Geofile geofile, Guid? by, StoredContent? replacement = null, string? refusedBefore = null) =>
        db.ProcessingJobs.Add(new ProcessingJob
        {
            Kind = ProcessingJobKinds.GeofileImport,
            Payload = JsonSerializer.Serialize(new GeofileImportPayload(geofile.Id, replacement, refusedBefore), JsonSerializerOptions.Web),
            RequestedBy = by,
        });
}
