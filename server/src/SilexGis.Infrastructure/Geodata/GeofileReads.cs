// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Geodata;

/// <summary>
/// Which geofiles — vector layers — a caller is shown, and the one way their rows are read for a
/// caller: every route, list, export, filter, import and reach through a layer asks here.
/// </summary>
/// <remarks>
/// <para>
/// A layer tied to a cave (<see cref="Geofile.CaveFeatureId"/>) is drawn of that cave: its features
/// are the cave's outline or its passages, which is the cave's position by another name. A caller who
/// may not see that cave's exact position, or may not see the cave at all, is not shown the layer at all — not listed, not counted, not
/// exported, not offered as a source of new features, not a way to reach what is attached to it — and
/// asking for it by id is answered as for a layer that is not there. Nothing is snapped or blurred: a
/// layer is shown whole or not at all, as a map sheet tied to a cave is.
/// </para>
/// <para>
/// A layer a linked repository wrote may draw more caves than the one it is tied to, and nothing in its
/// file says which cave a shape belongs to. So it is shown only to a caller who may read and place every
/// one of them: the cave it is tied to, the caves kept on the layer itself
/// (<see cref="Geofile.BuildCaves"/>), and the caves the repository is linked to now — a cave linked
/// after the layer was made counts from that moment and stops counting when it is unlinked. Whatever
/// ties the layer, and whether its caves are protected or only read by fewer people, it is this one rule
/// (<see cref="DrawnCaves"/>), asked at each read: nothing has to be narrowed when a cave is protected.
/// </para>
/// <para>
/// The exact-view rule cannot be written into a query, so it is asked once of every cave of the layers
/// the visibility walk admits, and what goes back into the query is the caves it admits — never
/// the ones it refused, so a layer tied between the two reads is left out rather than let through.
/// </para>
/// <para>
/// The tables are read anywhere else only by the places a structural test lists, each with its reason
/// — the import job, the document clean-up, the account export, seeding. A new reader that is not
/// listed fails that test.
/// </para>
/// </remarks>
public static class GeofileReads
{
    /// <summary>The code a withheld layer is answered with, the same as for a layer that is not there.</summary>
    public const string NotFoundCode = "geofile.not_found";

    /// <summary>
    /// The geofiles the caller is shown: visible to them by the walk, and not tied to a cave whose
    /// exact position they lack. A query for the caller to compose; the caller states tracking where
    /// it loads.
    /// </summary>
    public static async Task<IQueryable<Geofile>> ShownAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(protection);
        ArgumentNullException.ThrowIfNull(caller);
        var visible = db.Geofiles.VisibleTo(caller, AccessDomain.Geofiles);
        if (caller.IsFullAdmin)
        {
            return visible;
        }

        var verdict = await DrawnCaves.JudgeAsync(db, protection, caller, await LayersOf(visible).ToListAsync(ct), ct);
        Guid[] placed = [.. verdict.Placeable];
        Guid[] shown = [.. verdict.Open];

        // A layer without a cave, or one judged open a moment ago and still of caves the caller places.
        return visible.Where(g => (g.CaveFeatureId == null && g.BuildCaves == null)
            || (shown.Contains(g.Id)
                && (g.CaveFeatureId == null || placed.Contains(g.CaveFeatureId.Value))
                && (g.BuildCaves == null || g.BuildCaves.All(c => placed.Contains(c)))));
    }

    /// <summary>
    /// Of <paramref name="ids"/>, the geofiles the caller is shown (as <see cref="ShownAsync"/>). Reads the
    /// asked rows first and asks the exact-view rule of their caves alone, so a tie made after the read
    /// is not let through by a refused set taken before it.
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
        var rows = await db.Geofiles.AsNoTracking().VisibleTo(caller, AccessDomain.Geofiles)
            .Where(g => wanted.Contains(g.Id))
            .Select(g => new Drawing(g.Id, g.CaveFeatureId, g.BuildCaves, DrawingKind.Layer))
            .ToListAsync(ct);
        return (await DrawnCaves.JudgeAsync(db, protection, caller, rows, ct)).Open;
    }

    /// <summary>
    /// Of <paramref name="ids"/>, the geofiles that are tied to a cave whose exact position the caller
    /// lacks — whatever the walk says of the layer itself. For a caller that decides the rest itself.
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

        var wanted = ids.Distinct().ToList();
        var layers = await LayersOf(db.Geofiles.AsNoTracking().Where(g => wanted.Contains(g.Id))).ToListAsync(ct);
        var open = (await DrawnCaves.JudgeAsync(db, protection, caller, layers, ct)).Open;
        return [.. layers.Select(l => l.Id).Where(id => !open.Contains(id))];
    }

    /// <summary>
    /// Whether one geofile must be answered to the caller as not there: it is tied to a cave whose
    /// exact position the caller lacks. Asks nothing of the caller's rights on the layer itself.
    /// </summary>
    public static async Task<bool> WithheldAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext? caller, Geofile geofile, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(protection);
        ArgumentNullException.ThrowIfNull(geofile);
        return !(await DrawnCaves.JudgeAsync(db, protection, caller, [Drawing.Of(geofile)], ct)).Open.Contains(geofile.Id);
    }

    /// <summary>
    /// One geofile, for a route that then decides what the caller may do with it: null when it is not
    /// there or is withheld from the caller (<see cref="WithheldAsync"/>). Tracked when asked, for a
    /// route that changes it.
    /// </summary>
    public static async Task<Geofile?> FindAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext? caller, Guid id, bool tracked,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = tracked ? db.Geofiles : db.Geofiles.AsNoTracking();
        var geofile = await rows.FirstOrDefaultAsync(g => g.Id == id, ct);
        return geofile is null || await WithheldAsync(db, protection, caller, geofile, ct) ? null : geofile;
    }

    /// <summary>
    /// The caller's own layers that are withheld from them by the tie, for the one route that tells an owner
    /// that such a row is still there. What the rows hold — title, extent, tie — is the cave's, and is
    /// not to be answered.
    /// </summary>
    public static async Task<List<Geofile>> WithheldFromOwnerAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(caller);
        var tied = await db.Geofiles.AsNoTracking()
            .Where(r => r.OwnerUserId == caller.UserId && (r.CaveFeatureId != null || r.BuildCaves != null))
            .ToListAsync(ct);
        var open = (await DrawnCaves.JudgeAsync(db, protection, caller, [.. tied.Select(Drawing.Of)], ct)).Open;
        return [.. tied.Where(r => !open.Contains(r.Id))];
    }

    /// <summary>One of the rows <see cref="WithheldFromOwnerAsync"/> names, tracked, for its owner to delete; null for any other.</summary>
    public static async Task<Geofile?> FindWithheldFromOwnerAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext caller, Guid id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(caller);
        var row = await db.Geofiles.FirstOrDefaultAsync(r => r.Id == id && r.OwnerUserId == caller.UserId, ct);
        return row is not null && await WithheldAsync(db, protection, caller, row, ct) ? row : null;
    }

    /// <summary>
    /// The batch form of <see cref="FindAsync"/>: of <paramref name="ids"/>, the geofiles that are there
    /// and not withheld from the caller, untracked, for a caller that then decides its own right on each.
    /// The rows are read first and the exact-view rule asked of the caves they carry, so a layer tied
    /// between the two is judged by the tie it was read with, never let through by a refused set taken
    /// before the tie existed.
    /// </summary>
    public static async Task<List<Geofile>> FindManyAsync(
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
        var rows = await db.Geofiles.AsNoTracking().Where(g => wanted.Contains(g.Id)).ToListAsync(ct);
        var open = (await DrawnCaves.JudgeAsync(db, protection, caller, [.. rows.Select(Drawing.Of)], ct)).Open;
        return [.. rows.Where(g => open.Contains(g.Id))];
    }

    /// <summary>
    /// Every layer of a cave, as far as its caves go, for who decides which documents are withheld
    /// (<see cref="WithheldDrawings"/>); it says nothing of what the caller is shown.
    /// </summary>
    internal static async Task<List<Drawing>> DrawingsAsync(SilexGisDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await LayersOf(db.Geofiles.AsNoTracking()).ToListAsync(ct);
    }

    /// <summary>The documents the files of the layers <paramref name="ids"/> are kept in.</summary>
    internal static async Task<List<DrawingDocument>> DocumentsAsync(SilexGisDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ids);
        return ids.Count == 0
            ? []
            : await (
                    from geofile in db.Geofiles.AsNoTracking()
                    where ids.Contains(geofile.Id)
                    join file in db.StoredFiles.AsNoTracking().IgnoreQueryFilters() on geofile.FileId equals file.Id
                    join version in db.DocumentVersions.AsNoTracking().IgnoreQueryFilters() on file.DocumentVersionId equals version.Id
                    join document in db.Documents.AsNoTracking().IgnoreQueryFilters() on version.DocumentId equals document.Id
                    select new DrawingDocument(
                        document.Id,
                        document.OwnerUserId,
                        geofile.BuildCaves != null || db.PipelineSlots.Any(s => s.GeofileId == geofile.Id)))
                .ToListAsync(ct);
    }

    /// <summary>
    /// Every cave each of <paramref name="ids"/> may draw: the one it is tied to, those kept on it and those
    /// its repository is linked to now. A layer of no cave, or not there, is left out. For who decides
    /// something by those caves; it says nothing of what the caller is shown.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, HashSet<Guid>>> CavesOfAsync(
        SilexGisDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ids);
        return await DrawnCaves.OfAsync(db, await LayersOf(db.Geofiles.AsNoTracking().Where(g => ids.Contains(g.Id))).ToListAsync(ct), ct);
    }

    /// <summary>
    /// The imported rows of a geofile the caller has already been shown — a row that
    /// <see cref="ShownAsync"/> or <see cref="FindAsync"/> answered, and a read decision on it. It takes
    /// the row rather than its id, so that a bare id from a request cannot be handed to it on trust. A
    /// query for the caller to compose; the caller states tracking where it loads.
    /// </summary>
    public static IQueryable<GeofileFeature> FeaturesOf(SilexGisDbContext db, Geofile shown)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(shown);
        var id = shown.Id;
        return db.GeofileFeatures.Where(f => f.GeofileId == id);
    }

    /// <summary>The layers of <paramref name="layers"/> that are drawn of a cave.</summary>
    private static IQueryable<Drawing> LayersOf(IQueryable<Geofile> layers) => layers
        .Where(g => g.CaveFeatureId != null || g.BuildCaves != null)
        .Select(g => new Drawing(g.Id, g.CaveFeatureId, g.BuildCaves, DrawingKind.Layer));
}
