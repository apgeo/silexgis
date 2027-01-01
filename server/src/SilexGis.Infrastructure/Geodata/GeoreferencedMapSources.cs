// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Geodata;

/// <summary>A new map from stored content, and what it is made with.</summary>
/// <param name="Content">The file, already in the file store.</param>
/// <param name="Name">The map's name, also its document's title.</param>
/// <param name="OwnerUserId">Who owns the map and its document, and asked for it.</param>
/// <param name="Kind">The kind of map.</param>
/// <param name="CaveFeatureId">The cave it is a map of, if any.</param>
/// <param name="CavingGroupId">The club it is bound to, if any; whether the owner may bind to it is settled before.</param>
/// <param name="Visibility">Who may read it.</param>
/// <param name="Supplied">A placement given by whatever made the sheet; ignored for a raster that is not a sheet.</param>
/// <param name="BuildCaves">Every cave the file may draw, when a repository's build made it; see <see cref="GeoreferencedMap.BuildCaves"/>.</param>
public sealed record NewMapSource(
    StoredContent Content,
    string Name,
    Guid OwnerUserId,
    MapKind Kind,
    Guid? CaveFeatureId = null,
    Guid? CavingGroupId = null,
    Visibility Visibility = Visibility.Private,
    MapPlacement? Supplied = null,
    IReadOnlyCollection<Guid>? BuildCaves = null);

/// <summary>A sheet drawn from another file: the row, and the file it is drawn from now.</summary>
public sealed record MapSourceReplaced(GeoreferencedMap Map, StoredFile File);

/// <summary>
/// A replace of a sheet's file the sheet cannot take as it stands, with the stable code a route
/// answers and a repository's publication withholds the file for.
/// </summary>
public sealed class MapSourceRefused(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Where a georeferenced map's file comes from: a new map made from stored content, and a sheet
/// drawn again from another file in place, keeping its id, its name, its tie to a cave, its audience
/// and — on the same page — its hand placement. The upload route, the replace route and a
/// repository's publications all go through here.
/// </summary>
public sealed class GeoreferencedMapSources(SilexGisDbContext db, DocumentWriteService documents)
{
    public const string BusyCode = "georeferenced_map.busy";
    public const string NotASheetCode = "georeferenced_map.not_a_sheet";
    public const string SourceKindChangedCode = "georeferenced_map.source_kind_changed";

    private const string PdfMimeType = "application/pdf";

    /// <summary>
    /// Whether a file of <paramref name="mimeType"/> becomes a sheet — drawn, then placed — rather than
    /// a raster turned straight into a cloud-optimised GeoTIFF. A GeoTIFF is the one that is not.
    /// </summary>
    public static bool IsSheetContent(string mimeType) => mimeType != "image/tiff";

    /// <summary>
    /// A new map: its document (private to its owner, as every map's is — the map is how everybody
    /// else sees it), the row, and its first job: drawing a sheet, or converting a raster. Saves.
    /// </summary>
    public async Task<GeoreferencedMap> CreateAsync(NewMapSource source, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        var sheet = IsSheetContent(source.Content.MimeType);
        var stored = documents.Create(source.Content, source.Name, source.OwnerUserId, source.OwnerUserId).File;

        var map = new GeoreferencedMap
        {
            Name = source.Name,
            FileId = stored.Id,
            OwnerUserId = source.OwnerUserId,
            MapKind = source.Kind,
            SourceFileId = sheet ? stored.Id : null,
            SourcePage = sheet ? 1 : null,
            CaveFeatureId = source.CaveFeatureId,
            BuildCaves = source.BuildCaves is null ? null : [.. source.BuildCaves],
            CavingGroupId = source.CavingGroupId,
            Visibility = source.Visibility,
        };
        if (sheet && source.Supplied is { } supplied)
        {
            map.Placement = supplied.ToJson();
            map.PlacementSource = PlacementSource.Supplied;
        }

        db.GeoreferencedMaps.Add(map);
        db.ProcessingJobs.Add(sheet
            ? new ProcessingJob
            {
                Kind = ProcessingJobKinds.MapSheetRender,
                Payload = JsonSerializer.Serialize(new MapSheetPayload(map.Id), JsonSerializerOptions.Web),
                RequestedBy = source.OwnerUserId,
            }
            : new ProcessingJob
            {
                Kind = ProcessingJobKinds.RasterCog,
                Payload = JsonSerializer.Serialize(new RasterCogPayload(map.Id), JsonSerializerOptions.Web),
                RequestedBy = source.OwnerUserId,
            });
        await db.SaveChangesAsync(ct);
        return map;
    }

    /// <summary>
    /// What <see cref="ReplaceAsync"/> would refuse a file of <paramref name="mimeType"/> for, as the
    /// map stands; null when it would take it. Lets a route refuse before it stores the bytes.
    /// </summary>
    public async Task<MapSourceRefused?> RefusalAsync(GeoreferencedMap map, string mimeType, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (map.Status is RasterStatus.Uploaded or RasterStatus.Processing)
        {
            return new MapSourceRefused(BusyCode, "The sheet is being drawn or placed; wait until that is done.");
        }

        // A GeoTIFF that carried its own place was turned straight into the map; there is no
        // drawing to make again from another file.
        if (map.SourceFileId is not { } sourceFileId)
        {
            return new MapSourceRefused(NotASheetCode, "Only a map sheet's file can be replaced.");
        }

        // The page, the layers and a hand placement are a portable document's: a picture has one
        // page and no layers, so swapping one kind for the other would leave them meaning nothing.
        var current = await db.StoredFiles.AsNoTracking()
            .Where(f => f.Id == sourceFileId).Select(f => f.MimeType).FirstOrDefaultAsync(ct);
        return current is null || (current == PdfMimeType) != (mimeType == PdfMimeType)
            ? new MapSourceRefused(SourceKindChangedCode, "Replace a PDF with a PDF, and a picture with a picture.")
            : null;
    }

    /// <summary>
    /// Draws the same sheet from another file: a new revision of the sheet's own document, the row
    /// pointed at it and drawn again. Kept: the id, the name, the tie to a cave, the audience, the
    /// page and the chosen layers (the drawing job falls back to the first page, and to all layers,
    /// when the new file lacks them), and a hand placement while the page is the same. A placement
    /// <paramref name="supplied"/> by whatever made the file is stored unless a hand placement
    /// outranks it. The old revision keeps its drawing and its published raster; the row stops
    /// naming them. Locks the row first; saves.
    /// </summary>
    /// <exception cref="MapSourceRefused">
    /// <see cref="BusyCode"/> while the sheet is drawn or placed, <see cref="NotASheetCode"/> for a
    /// raster that is not a sheet, <see cref="SourceKindChangedCode"/> for a PDF replaced by a picture
    /// or the other way round. Nothing is changed then.
    /// </exception>
    public async Task<MapSourceReplaced> ReplaceAsync(
        GeoreferencedMap map, StoredContent content, Guid? by, MapPlacement? supplied, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(content);

        var owned = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        try
        {
            await GeoreferencedMapSql.LockAsync(db, map.Id, ct);
            await db.Entry(map).ReloadAsync(ct);
            if (await RefusalAsync(map, content.MimeType, ct) is { } refusal)
            {
                throw refusal;
            }

            // Stacked on the document's current revision, which is the sheet's own unless somebody
            // added one to the document by hand; either way the new file is what the sheet shows.
            var documentId = await (
                    from file in db.StoredFiles.AsNoTracking()
                    join version in db.DocumentVersions.AsNoTracking() on file.DocumentVersionId equals version.Id
                    where file.Id == map.SourceFileId
                    select version.DocumentId)
                .FirstAsync(ct);
            var head = await db.DocumentVersions.AsNoTracking()
                .Where(v => v.DocumentId == documentId && v.IsCurrent)
                .Select(v => v.Id)
                .FirstAsync(ct);
            var made = await documents.AddVersionAsync(head, content, by, ct);

            map.SourceFileId = made.File.Id;
            map.FileId = made.File.Id;
            map.MasterFileId = null;
            map.PreviewFileId = null;
            if (supplied is not null && map.PlacementSource != PlacementSource.Manual)
            {
                map.Placement = supplied.ToJson();
                map.PlacementSource = PlacementSource.Supplied;
            }

            map.Status = RasterStatus.Processing;
            map.ProcessingError = null;
            db.ProcessingJobs.Add(new ProcessingJob
            {
                Kind = ProcessingJobKinds.MapSheetRender,
                Payload = JsonSerializer.Serialize(
                    new MapSheetPayload(map.Id, (double?)map.RenderDpi), JsonSerializerOptions.Web),
                RequestedBy = by,
            });
            await db.SaveChangesAsync(ct);
            if (owned is not null)
            {
                await owned.CommitAsync(ct);
            }

            return new MapSourceReplaced(map, made.File);
        }
        finally
        {
            if (owned is not null)
            {
                await owned.DisposeAsync();
            }
        }
    }
}
