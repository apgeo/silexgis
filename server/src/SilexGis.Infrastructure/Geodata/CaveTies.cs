// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Geodata;

/// <summary>
/// The one question the two tie rules — a vector layer's and a map sheet's — ask of the caves their
/// rows are tied to: which of them the caller may place exactly.
/// </summary>
/// <remarks>
/// <para>
/// Placing a cave presupposes seeing it. A row tied to a cave is the cave's drawing, so a caller the
/// access rules keep from the cave — a deny written on it for them, or an audience that leaves them
/// out — is not shown the row either, whatever the row's own audience says and whether or not the
/// cave's position is protected. A cave in the bin is decided by the exact-view rule alone, as a
/// cave that is gone is.
/// </para>
/// <para>
/// The exact-view rule answers it, with one addition. A tie may name a cave that no longer exists:
/// the tie is a plain column, not a foreign key, so a cave purged for good leaves it where it was
/// rather than clearing it — a cleared tie would show the cave's drawing or outline whole to the row's
/// audience, and the position of a cave somebody removed is still its position. Such a cave is placed
/// by nobody (the exact-view rule reads the cave's row, and there is none), except a full
/// administrator, who places every cave and is the one left to tie the row elsewhere or delete it.
/// </para>
/// <para>
/// What a repository wrote for a cave is the cave's own drawing, and goes with it: the purge removes the
/// sheets and the layers a publication made for the caves it removes (<see cref="RemoveWrittenForAsync"/>).
/// </para>
/// </remarks>
internal static class CaveTies
{
    /// <summary>Of <paramref name="caves"/>, the ones the caller may place exactly.</summary>
    public static async Task<HashSet<Guid>> PlaceableAsync(
        FeatureProtection protection, AccessContext? caller, IReadOnlyCollection<Guid> caves, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(protection);
        ArgumentNullException.ThrowIfNull(caves);
        if (caves.Count == 0)
        {
            return [];
        }

        if (caller is { IsFullAdmin: true })
        {
            return [.. caves];
        }

        var placeable = await protection.ExactViewIdsAsync(caller, [.. caves.Distinct()], ct);
        if (caller is not null && placeable.Count > 0)
        {
            placeable.ExceptWith(await protection.UnreadableIdsAsync(caller, placeable, ct));
        }

        return placeable;
    }

    /// <summary>
    /// Removes, for caves about to be purged for good, the map sheets and the vector layers a repository's
    /// publication wrote for them — the rows a slot of one of those caves names, as long as the row is
    /// still tied to one of them or to nothing. A row somebody has since tied to another cave is that
    /// person's, and stays. Tracked, so the caller's save records each removal in the row's history.
    /// </summary>
    /// <remarks>
    /// Run before the caves go: their slots go with them, and with the slots the only record of which
    /// rows a repository wrote. The rows that point at a removed row by kind and id — attachments, tags,
    /// its place in a relation — go with it, as on the rows' own delete routes, and so does the document a
    /// layer was read from (<see cref="LayerRemoval.RemoveFileAsync"/>). A sheet's stored files stay, as they do
    /// there, and their document goes on being withheld as the sheet was.
    /// </remarks>
    /// <returns>The stored files whose bytes go once the caller has saved and committed.</returns>
    public static async Task<IReadOnlyList<StoredFile>> RemoveWrittenForAsync(
        SilexGisDbContext db, IReadOnlyCollection<Guid> caveIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(caveIds);
        if (caveIds.Count == 0)
        {
            return [];
        }

        var caves = caveIds.Distinct().ToList();
        var written = await db.PipelineSlots.AsNoTracking()
            .Where(s => caves.Contains(s.CaveFeatureId) && (s.GeoreferencedMapId != null || s.GeofileId != null))
            .Select(s => new { s.GeoreferencedMapId, s.GeofileId })
            .ToListAsync(ct);
        var mapIds = written.Where(s => s.GeoreferencedMapId != null).Select(s => s.GeoreferencedMapId!.Value).Distinct().ToList();
        var layerIds = written.Where(s => s.GeofileId != null).Select(s => s.GeofileId!.Value).Distinct().ToList();

        var maps = mapIds.Count == 0
            ? []
            : await db.GeoreferencedMaps
                .Where(m => mapIds.Contains(m.Id) && (m.CaveFeatureId == null || caves.Contains(m.CaveFeatureId.Value)))
                .ToListAsync(ct);
        var layers = layerIds.Count == 0
            ? []
            : await db.Geofiles
                .Where(g => layerIds.Contains(g.Id) && (g.CaveFeatureId == null || caves.Contains(g.CaveFeatureId.Value)))
                .ToListAsync(ct);

        await LayerRemoval.KeepWithheldAsync(db, maps, ct);
        await PolymorphicRowCleanup.RemoveRowsPointingAtAsync(db, AttachedEntityType.GeoreferencedMap, [.. maps.Select(m => m.Id)], ct);
        await PolymorphicRowCleanup.RemoveRowsPointingAtAsync(db, AttachedEntityType.Geofile, [.. layers.Select(g => g.Id)], ct);
        db.RemoveRange(maps);
        db.RemoveRange(layers);

        var gone = new List<StoredFile>();
        foreach (var layer in layers)
        {
            gone.AddRange(await LayerRemoval.RemoveFileAsync(db, layer, ct));
        }

        return gone;
    }
}
