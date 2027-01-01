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
/// A sheet a linked repository wrote may draw more caves than the one it is tied to: a plan of an open cave
/// may show a protected neighbour, and nothing in the file says so. So it is shown only to a caller who may
/// read and place the cave of the tie and each protected one of the others (<see cref="DrawnCaves"/>): the
/// caves kept on the sheet (<see cref="GeoreferencedMap.BuildCaves"/>) and those the repository is linked to now.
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

        if (caller.IsFullAdmin)
        {
            return visible;
        }

        var verdict = await DrawnCaves.JudgeAsync(db, protection, caller, await MapsOf(visible).ToListAsync(ct), ct);
        Guid[] placed = [.. verdict.Placeable];
        Guid[] passed = [.. verdict.Passed];
        Guid[] shown = [.. verdict.Open];

        // A map of no cave, or one judged open a moment ago and still of caves that let the caller see it.
        return visible.Where(m => (m.CaveFeatureId == null && m.BuildCaves == null)
            || (shown.Contains(m.Id)
                && (m.CaveFeatureId == null || placed.Contains(m.CaveFeatureId.Value))
                && (m.BuildCaves == null || m.BuildCaves.All(c => passed.Contains(c)))));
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
            .Select(m => new Drawing(m.Id, m.CaveFeatureId, m.BuildCaves, DrawingKind.Sheet))
            .ToListAsync(ct);
        return (await DrawnCaves.JudgeAsync(db, protection, caller, rows, ct)).Open;
    }

    /// <summary>
    /// Of <paramref name="ids"/>, the maps that draw a cave the caller may not place — whatever the walk
    /// says of the map itself. For a caller that decides the rest itself.
    /// </summary>
    public static async Task<HashSet<Guid>> WithheldIdsAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext? caller, IReadOnlyCollection<Guid> ids,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(protection);
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return [];
        }

        var maps = await MapsOf(db.GeoreferencedMaps.AsNoTracking().Where(m => ids.Contains(m.Id))).ToListAsync(ct);
        var open = (await DrawnCaves.JudgeAsync(db, protection, caller, maps, ct)).Open;
        return [.. maps.Select(m => m.Id).Where(id => !open.Contains(id))];
    }

    /// <summary>
    /// Whether one map must be answered to the caller as not there: it draws a cave whose exact position
    /// the caller lacks. Asks nothing of the caller's rights on the map itself.
    /// </summary>
    public static async Task<bool> WithheldAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext? caller, GeoreferencedMap map, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(protection);
        ArgumentNullException.ThrowIfNull(map);
        return !(await DrawnCaves.JudgeAsync(db, protection, caller, [Drawing.Of(map)], ct)).Open.Contains(map.Id);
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
        return map is null || await WithheldAsync(db, protection, caller, map, ct) ? null : map;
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
            .Where(r => r.OwnerUserId == caller.UserId && (r.CaveFeatureId != null || r.BuildCaves != null))
            .ToListAsync(ct);
        var open = (await DrawnCaves.JudgeAsync(db, protection, caller, [.. tied.Select(Drawing.Of)], ct)).Open;
        return [.. tied.Where(r => !open.Contains(r.Id))];
    }

    /// <summary>One of the rows <see cref="WithheldFromOwnerAsync"/> names, tracked, for its owner to delete; null for any other.</summary>
    public static async Task<GeoreferencedMap?> FindWithheldFromOwnerAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext caller, Guid id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(caller);
        var row = await db.GeoreferencedMaps.FirstOrDefaultAsync(r => r.Id == id && r.OwnerUserId == caller.UserId, ct);
        return row is not null && await WithheldAsync(db, protection, caller, row, ct) ? row : null;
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
        var open = (await DrawnCaves.JudgeAsync(db, protection, caller, [.. rows.Select(Drawing.Of)], ct)).Open;
        return [.. rows.Where(m => open.Contains(m.Id))];
    }

    /// <summary>
    /// Every cave each of <paramref name="ids"/> may draw: the one it is tied to, those kept on it and those
    /// its repository is linked to now. A map of no cave, or not there, is left out. For who decides
    /// something by those caves; it says nothing of what the caller is shown.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, HashSet<Guid>>> CavesOfAsync(
        SilexGisDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ids);
        return await DrawnCaves.OfAsync(
            db, await MapsOf(db.GeoreferencedMaps.AsNoTracking().Where(m => ids.Contains(m.Id))).ToListAsync(ct), ct);
    }

    /// <summary>
    /// Every map of a cave, as far as its caves go, for who decides which documents are withheld
    /// (<see cref="WithheldDrawings"/>); it says nothing of what the caller is shown.
    /// </summary>
    internal static async Task<List<Drawing>> DrawingsAsync(SilexGisDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await MapsOf(db.GeoreferencedMaps.AsNoTracking()).ToListAsync(ct);
    }

    /// <summary>
    /// The documents the files of the maps <paramref name="ids"/> are kept in — the upload, the drawn page, the
    /// raster and the small picture.
    /// </summary>
    internal static async Task<List<DrawingDocument>> DocumentsAsync(SilexGisDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ids);
        return ids.Count == 0
            ? []
            : await (
                    from held in KeptOf(db, db.GeoreferencedMaps.AsNoTracking().Where(m => ids.Contains(m.Id)))
                    join document in db.Documents.AsNoTracking().IgnoreQueryFilters() on held.DocumentId equals document.Id
                    select new DrawingDocument(
                        document.Id,
                        document.OwnerUserId,
                        held.BuildCaves != null || db.PipelineSlots.Any(s => s.GeoreferencedMapId == held.MapId)))
                .ToListAsync(ct);
    }

    /// <summary>Of the documents <paramref name="documentIds"/>, those that keep a file of a map of a cave, each with that map.</summary>
    internal static async Task<List<(Guid DocumentId, Drawing Drawing)>> DrawnInAsync(
        SilexGisDbContext db, IQueryable<Guid> documentIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(documentIds);
        var held = await KeptOf(db, db.GeoreferencedMaps.AsNoTracking().Where(m => m.CaveFeatureId != null || m.BuildCaves != null))
            .Where(h => documentIds.Contains(h.DocumentId))
            .ToListAsync(ct);
        return [.. held.Select(h => (h.DocumentId, new Drawing(h.MapId, h.CaveFeatureId, h.BuildCaves, DrawingKind.Sheet)))];
    }

    private sealed class Kept
    {
        public Guid MapId { get; init; }

        public Guid? CaveFeatureId { get; init; }

        public Guid[]? BuildCaves { get; init; }

        public Guid DocumentId { get; init; }
    }

    /// <summary>A row for each file a map has and keeps in a document; the same document may be there more than once.</summary>
    private static IQueryable<Kept> KeptOf(SilexGisDbContext db, IQueryable<GeoreferencedMap> maps) =>
        from held in maps.Select(m => new { m.Id, m.CaveFeatureId, m.BuildCaves, FileId = (Guid?)m.FileId })
            .Concat(maps.Select(m => new { m.Id, m.CaveFeatureId, m.BuildCaves, FileId = m.SourceFileId }))
            .Concat(maps.Select(m => new { m.Id, m.CaveFeatureId, m.BuildCaves, FileId = m.MasterFileId }))
            .Concat(maps.Select(m => new { m.Id, m.CaveFeatureId, m.BuildCaves, FileId = m.PreviewFileId }))
        join file in db.StoredFiles.IgnoreQueryFilters() on held.FileId equals (Guid?)file.Id
        join version in db.DocumentVersions.IgnoreQueryFilters() on file.DocumentVersionId equals version.Id
        select new Kept { MapId = held.Id, CaveFeatureId = held.CaveFeatureId, BuildCaves = held.BuildCaves, DocumentId = version.DocumentId };

    /// <summary>The maps of <paramref name="maps"/> that are drawn of a cave.</summary>
    private static IQueryable<Drawing> MapsOf(IQueryable<GeoreferencedMap> maps) => maps
        .Where(m => m.CaveFeatureId != null || m.BuildCaves != null)
        .Select(m => new Drawing(m.Id, m.CaveFeatureId, m.BuildCaves, DrawingKind.Sheet));
}
