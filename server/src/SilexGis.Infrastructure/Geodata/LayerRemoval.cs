// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;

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
        SilexGisDbContext db, DocumentWriteService documents, IFileStore fileStore, Geofile geofile, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(fileStore);
        ArgumentNullException.ThrowIfNull(geofile);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PolymorphicRowCleanup.RemoveRowsPointingAtAsync(db, AttachedEntityType.Geofile, [geofile.Id], ct);
        db.Remove(geofile);
        var removed = await documents.DeleteDocumentOfFileAsync(geofile.FileId, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        foreach (var storedFile in removed)
        {
            await fileStore.DeleteAsync(storedFile.StoragePath, CancellationToken.None);
        }
    }

    /// <summary>Deletes a map with what points at it by kind and id, in one transaction.</summary>
    /// <remarks>Stored files (the upload and the raster made of it) are immutable and stay; only the catalogue entry goes.</remarks>
    public static async Task RemoveMapAsync(SilexGisDbContext db, GeoreferencedMap map, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(map);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PolymorphicRowCleanup.RemoveRowsPointingAtAsync(db, AttachedEntityType.GeoreferencedMap, [map.Id], ct);
        db.Remove(map);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
