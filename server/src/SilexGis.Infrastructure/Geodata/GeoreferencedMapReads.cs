// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Geodata;

/// <summary>
/// Which georeferenced maps — rasters and map sheets — a caller is shown, and the one way a map is
/// read for a caller: the list, the filter, every route of one map, and every reach through a map —
/// what is attached to it, its tags, its history, its access rules and a notice about it.
/// </summary>
/// <remarks>
/// <para>
/// A map linked to a cave is drawn over the cave's ground, so its footprint and its placement are the
/// cave's location by another name. A reader who may not place that cave exactly is not shown the map
/// at all — not listed without its footprint, not counted, not a way to reach what is attached to it —
/// and asking for it by id is answered as for a map that is not there, before any right on the map is
/// decided, so a caller who holds Write on it is told the same as one who holds nothing. The cut is
/// made here, before anybody counts or pages, rather than over a page that has already been counted.
/// </para>
/// <para>
/// The exact-view rule cannot be written into a query, so it is asked of the caves the rows read
/// carry, and what goes back into the query is the caves it admits — never the ones it refused, so a
/// cave map committed or tied between the two reads is left out rather than let through because the
/// refused set was taken before it existed.
/// </para>
/// <para>
/// The table is read anywhere else only by the places a structural test lists, each with its reason —
/// the drawing jobs, the publication's writer, the document clean-up, seeding. A new reader that is
/// not listed fails that test.
/// </para>
/// </remarks>
public static class GeoreferencedMapReads
{
    /// <summary>The code a withheld map is answered with, the same as for a map that is not there.</summary>
    public const string NotFoundCode = "georeferenced_map.not_found";

    /// <summary>
    /// The maps the caller is shown: visible to them by the walk, and not linked to a cave whose exact
    /// position they lack. An untracked query for the caller to compose.
    /// </summary>
    public static async Task<IQueryable<GeoreferencedMap>> ShownAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(protection);
        ArgumentNullException.ThrowIfNull(caller);
        var visible = db.GeoreferencedMaps.AsNoTracking().VisibleTo(caller, AccessDomain.GeoreferencedMaps);

        var linked = await visible
            .Where(m => m.CaveFeatureId != null)
            .Select(m => m.CaveFeatureId!.Value)
            .Distinct()
            .ToListAsync(ct);
        Guid[] exactIds = [.. await CaveTies.PlaceableAsync(protection, caller, linked, ct)];

        return visible.Where(m => m.CaveFeatureId == null || exactIds.Contains(m.CaveFeatureId.Value));
    }

    /// <summary>
    /// Of <paramref name="ids"/>, the maps the caller is shown (as <see cref="ShownAsync"/>): the asked
    /// rows read first, then the exact-view rule asked of their caves alone.
    /// </summary>
    public static async Task<HashSet<Guid>> ShownIdsAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext caller, IReadOnlyCollection<Guid> ids,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return [];
        }

        var wanted = ids.Distinct().ToList();
        var rows = await db.GeoreferencedMaps.AsNoTracking().VisibleTo(caller, AccessDomain.GeoreferencedMaps)
            .Where(m => wanted.Contains(m.Id))
            .Select(m => new { m.Id, m.CaveFeatureId })
            .ToListAsync(ct);
        var placeable = await CaveTies.PlaceableAsync(
            protection, caller, [.. rows.Where(r => r.CaveFeatureId != null).Select(r => r.CaveFeatureId!.Value)], ct);
        return [.. rows.Where(r => r.CaveFeatureId is not { } cave || placeable.Contains(cave)).Select(r => r.Id)];
    }

    /// <summary>
    /// Whether one map must be answered to the caller as not there: it is linked to a cave whose exact
    /// position the caller lacks. Asks nothing of the caller's rights on the map itself.
    /// </summary>
    public static async Task<bool> WithheldAsync(
        FeatureProtection protection, AccessContext? caller, GeoreferencedMap map, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(protection);
        ArgumentNullException.ThrowIfNull(map);
        return map.CaveFeatureId is { } cave
            && !(await CaveTies.PlaceableAsync(protection, caller, [cave], ct)).Contains(cave);
    }

    /// <summary>
    /// One map, for a route that then decides what the caller may do with it: null when it is not there
    /// or is withheld from the caller (<see cref="WithheldAsync"/>). Tracked when asked, for a route that
    /// changes it.
    /// </summary>
    public static async Task<GeoreferencedMap?> FindAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext? caller, Guid id, bool tracked,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = tracked ? db.GeoreferencedMaps : db.GeoreferencedMaps.AsNoTracking();
        var map = await rows.FirstOrDefaultAsync(m => m.Id == id, ct);
        return map is null || await WithheldAsync(protection, caller, map, ct) ? null : map;
    }

    /// <summary>
    /// The caller's own maps that are withheld from them by the tie, for the one route that tells an owner
    /// that such a row is still there. What the rows hold — title, extent, tie — is the cave's, and is
    /// not to be answered.
    /// </summary>
    public static async Task<List<GeoreferencedMap>> WithheldFromOwnerAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(caller);
        var tied = await db.GeoreferencedMaps.AsNoTracking()
            .Where(r => r.OwnerUserId == caller.UserId && r.CaveFeatureId != null)
            .ToListAsync(ct);
        var placeable = await CaveTies.PlaceableAsync(protection, caller, [.. tied.Select(r => r.CaveFeatureId!.Value)], ct);
        return [.. tied.Where(r => !placeable.Contains(r.CaveFeatureId!.Value))];
    }

    /// <summary>One of the rows <see cref="WithheldFromOwnerAsync"/> names, tracked, for its owner to delete; null for any other.</summary>
    public static async Task<GeoreferencedMap?> FindWithheldFromOwnerAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext caller, Guid id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(caller);
        var row = await db.GeoreferencedMaps.FirstOrDefaultAsync(r => r.Id == id && r.OwnerUserId == caller.UserId, ct);
        return row is not null && await WithheldAsync(protection, caller, row, ct) ? row : null;
    }

    /// <summary>
    /// The batch form of <see cref="FindAsync"/>: of <paramref name="ids"/>, the maps that are there and
    /// not withheld from the caller, untracked, for a caller that then decides its own right on each. The
    /// rows are read first and the exact-view rule asked of the caves they carry.
    /// </summary>
    public static async Task<List<GeoreferencedMap>> FindManyAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext? caller, IReadOnlyCollection<Guid> ids,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return [];
        }

        var wanted = ids.Distinct().ToList();
        var rows = await db.GeoreferencedMaps.AsNoTracking().Where(m => wanted.Contains(m.Id)).ToListAsync(ct);
        var placeable = await CaveTies.PlaceableAsync(
            protection, caller, [.. rows.Where(m => m.CaveFeatureId != null).Select(m => m.CaveFeatureId!.Value)], ct);
        return [.. rows.Where(m => m.CaveFeatureId is not { } cave || placeable.Contains(cave))];
    }
}
