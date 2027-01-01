// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Publishing;

namespace SilexGis.Infrastructure.Geodata;

/// <summary>
/// What deleting an uploaded layer or a map does, once the caller of this has decided that it may be
/// done: one home, because a row is deleted at its own address and, by an owner who is not shown it,
/// from the notice about it.
/// </summary>
public static class LayerRemoval
{
    /// <summary>Deletes a vector layer with its rows, what points at it, and the upload it was read from.</summary>
    /// <remarks>
    /// The rows that point at the layer by kind and id — files attached to it, tags on it, and its
    /// place in a relation — have no foreign key, so nothing removes them unless this does; a dead
    /// target must not linger in links as a permanent restricted-looking member. They go in one
    /// transaction with the layer, so a save that fails leaves it whole. Imported features cascade
    /// with the row; the upload goes explicitly: the layer owns it outright, so the whole document
    /// goes — an imported file has no life of its own once the layer it produced is gone.
    /// </remarks>
    public static async Task RemoveGeofileAsync(
        SilexGisDbContext db, IFileStore fileStore, Geofile geofile, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(fileStore);
        ArgumentNullException.ThrowIfNull(geofile);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PolymorphicRowCleanup.RemoveRowsPointingAtAsync(db, AttachedEntityType.Geofile, [geofile.Id], ct);
        db.Remove(geofile);
        var removed = await RemoveFileAsync(db, geofile, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        foreach (var storedFile in removed)
        {
            await fileStore.DeleteAsync(storedFile.StoragePath, CancellationToken.None);
        }
    }

    /// <summary>
    /// Removes the document a layer that is being removed was read from, and answers the stored files whose
    /// bytes go once the caller has saved and committed. A document kept because something else uses another
    /// revision of it goes on being withheld as the layer was: every revision draws the layer's caves, and
    /// with the layer gone nothing else would say so. Tracked, not saved; asked before the layer's slots go.
    /// </summary>
    internal static async Task<IReadOnlyList<StoredFile>> RemoveFileAsync(SilexGisDbContext db, Geofile geofile, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(geofile);
        var removed = await DocumentWriteService.DeleteDocumentOfFileAsync(db, geofile.FileId, ct);
        if (removed.Count > 0)
        {
            return removed;
        }

        var caves = (await GeofileReads.CavesOfAsync(db, [geofile.Id], ct)).GetValueOrDefault(geofile.Id) ?? [];
        var documentId = await db.StoredFiles.AsNoTracking()
            .Where(f => f.Id == geofile.FileId)
            .Join(db.DocumentVersions.AsNoTracking(), f => f.DocumentVersionId, v => v.Id, (f, v) => v.DocumentId)
            .FirstOrDefaultAsync(ct);
        await KeepWithheldAsync(
            db,
            documentId,
            caves,
            geofile.BuildCaves is not null || await db.PipelineSlots.AsNoTracking().AnyAsync(s => s.GeofileId == geofile.Id, ct),
            ct);
        return [];
    }

    /// <summary>
    /// Has the documents of maps being removed go on being withheld as the maps were: a map's files stay
    /// when it goes, every revision draws its caves, and with the map gone nothing else would say so.
    /// Tracked, not saved; asked before the maps' slots go.
    /// </summary>
    internal static async Task KeepWithheldAsync(SilexGisDbContext db, IReadOnlyCollection<GeoreferencedMap> maps, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(maps);
        if (maps.Count == 0)
        {
            return;
        }

        var caves = await GeoreferencedMapReads.CavesOfAsync(db, [.. maps.Select(m => m.Id)], ct);
        foreach (var map in maps.Where(m => caves.ContainsKey(m.Id)))
        {
            Guid[] files = [.. new[] { map.FileId, map.SourceFileId, map.MasterFileId, map.PreviewFileId }.OfType<Guid>()];
            var documentIds = await db.StoredFiles.AsNoTracking().IgnoreQueryFilters()
                .Where(f => files.Contains(f.Id))
                .Join(db.DocumentVersions.AsNoTracking().IgnoreQueryFilters(), f => f.DocumentVersionId, v => v.Id, (f, v) => v.DocumentId)
                .Distinct()
                .ToListAsync(ct);
            var published = map.BuildCaves is not null || await db.PipelineSlots.AsNoTracking().AnyAsync(s => s.GeoreferencedMapId == map.Id, ct);
            foreach (var documentId in documentIds)
            {
                await KeepWithheldAsync(db, documentId, map, caves[map.Id], published, ct);
            }
        }
    }

    /// <summary>Says on a document that outlives its layer which caves it is judged by, and whether a repository wrote it.</summary>
    private static async Task KeepWithheldAsync(
        SilexGisDbContext db, Guid documentId, IReadOnlyCollection<Guid> caves, bool published, CancellationToken ct)
    {
        if (caves.Count == 0
            || await db.Documents.IgnoreQueryFilters().FirstOrDefaultAsync(d => d.Id == documentId, ct) is not { } kept)
        {
            return;
        }

        kept.LayerCaves = [.. caves.Union(kept.LayerCaves ?? [])];
        if (published)
        {
            kept.BuildCaves = [.. caves.Union(kept.BuildCaves ?? [])];
        }
    }

    /// <summary>
    /// Says on a document that outlives its map what the map said: the cave of the tie, asked as the map's own,
    /// and, where a repository wrote the map, every cave it may draw, asked as of a document that one wrote.
    /// </summary>
    private static async Task KeepWithheldAsync(
        SilexGisDbContext db, Guid documentId, GeoreferencedMap map, IReadOnlyCollection<Guid> caves, bool published, CancellationToken ct)
    {
        if (await db.Documents.IgnoreQueryFilters().FirstOrDefaultAsync(d => d.Id == documentId, ct) is not { } kept)
        {
            return;
        }

        if (map.CaveFeatureId is { } tie)
        {
            kept.LayerCaves = [.. (kept.LayerCaves ?? []).Union([tie])];
        }

        if (published)
        {
            SlotCaves.Mark(kept, caves);
        }
    }

    /// <summary>Deletes a map with what points at it by kind and id, in one transaction.</summary>
    /// <remarks>
    /// Stored files (the upload and the raster made of it) are immutable and stay; only the catalogue entry
    /// goes. Their document goes on being withheld from whoever may not place a cave the map draws.
    /// </remarks>
    public static async Task RemoveMapAsync(SilexGisDbContext db, GeoreferencedMap map, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(map);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // A publication that is replacing the map's file queues here, or this does behind it; the caves the
        // map draws and the files it has are then read as that publication left them.
        await GeoreferencedMapSql.LockAsync(db, map.Id, ct);
        await db.Entry(map).ReloadAsync(ct);
        if (db.Entry(map).State == EntityState.Detached)
        {
            return; // Somebody else deleted it meanwhile, and said all this.
        }

        await KeepWithheldAsync(db, [map], ct);
        await PolymorphicRowCleanup.RemoveRowsPointingAtAsync(db, AttachedEntityType.GeoreferencedMap, [map.Id], ct);
        db.Remove(map);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
