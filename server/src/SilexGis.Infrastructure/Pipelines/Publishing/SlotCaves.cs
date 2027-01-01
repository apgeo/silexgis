// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// The caves a repository may have drawn into what its publications write — documents, map sheets, vector
/// layers — and where they are kept: on the thing itself, which every reader of it is judged by.
/// </summary>
/// <remarks>
/// A repository that holds the fixed points of several caves may draw all of them into one target's file, a
/// configuration's own export of the whole system does, and nothing in the file says which. The caves are
/// written in the save that makes the thing, again at every publication, and in the save that links a cave,
/// removes the link or takes a cave out of a hosted repository's set. None is ever taken away: the earlier
/// revisions of the file still draw it.
/// </remarks>
public static class SlotCaves
{
    /// <summary>
    /// Every cave a file of a repository may draw: those given — the target's, the release's and the
    /// publication's — and each the repository is linked to now, in the bin or purged as well.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> DrawnAsync(
        SilexGisDbContext db, Guid projectId, IEnumerable<Guid> covered, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(covered);
        var project = await db.PipelineProjects.AsNoTracking().FirstAsync(p => p.Id == projectId, ct);
        return [.. covered.Concat(await PipelineCaves.UnfilteredAsync(db, project, ct)).Distinct()];
    }

    /// <summary>
    /// The caves of a file about to be written. Readers ask by the derived column of the caves'
    /// protection, so nothing is written in the moment that column lags behind a change of a cave's own
    /// flag or of what contains it.
    /// </summary>
    /// <exception cref="SlotRefused">The protection of one of the caves is being changed.</exception>
    internal static async Task<IReadOnlyList<Guid>> ToWriteAsync(
        SilexGisDbContext db, FeatureProtection protection, SlotWrite write, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(write);
        var drawn = await DrawnAsync(
            db, write.Publication.PipelineProjectId, [write.Cave.Id, .. write.Release.CoveredCaves, .. write.Publication.CoveredCaves], ct);
        var marked = await ProtectedAsync(db, protection, drawn, ct);
        return marked.Count > 0
            && await db.Features.AsNoTracking().IgnoreQueryFilters().AnyAsync(f => marked.Contains(f.Id) && !f.IsProtectedEffective, ct)
                ? throw new SlotRefused(PublishCodes.ChangedMeanwhile, "The protection of a cave the file draws is being changed.")
                : drawn;
    }

    /// <summary>
    /// Adds a cave just linked to the repository to those each thing it writes is judged by, tracked, not
    /// saved: linking it says that the repository holds that cave, and the files published before may draw it
    /// already, so they go on being judged by it if the link is taken back.
    /// </summary>
    public static async Task AddAsync(SilexGisDbContext db, Guid projectId, Guid caveId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var written = await WrittenAsync(db, [projectId], ct);
        foreach (var layer in written.Layers)
        {
            Mark(layer, [caveId]);
        }

        foreach (var sheet in written.Sheets)
        {
            Mark(sheet, [caveId]);
        }

        foreach (var document in written.Documents)
        {
            Mark(document, [caveId]);
        }
    }

    /// <summary>
    /// Keeps on what the links <paramref name="projectIds"/> write every cave it is judged by through its
    /// link now, tracked, not saved: for a change after which the link says it no more — the link goes, or a
    /// cave leaves the set of its repository on the installation's own git server, where another link may
    /// have brought it in after these things were last published.
    /// </summary>
    public static async Task KeepAsync(SilexGisDbContext db, IReadOnlyCollection<Guid> projectIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(projectIds);
        if (projectIds.Count == 0)
        {
            return;
        }

        // One deleted since it was read has no caves here; the save then finds its row gone, and says so.
        var written = await WrittenAsync(db, projectIds, ct);
        var caves = await PipelineCaves.OfThingsAsync(
            db, [.. written.Layers.Select(g => g.Id), .. written.Sheets.Select(m => m.Id), .. written.Documents.Select(d => d.Id)], ct);
        foreach (var layer in written.Layers)
        {
            Mark(layer, caves.GetValueOrDefault(layer.Id) ?? []);
        }

        foreach (var sheet in written.Sheets)
        {
            Mark(sheet, caves.GetValueOrDefault(sheet.Id) ?? []);
        }

        foreach (var document in written.Documents)
        {
            Mark(document, caves.GetValueOrDefault(document.Id) ?? []);
        }
    }

    /// <summary>Adds the caves to those the layer is judged by.</summary>
    internal static void Mark(Geofile layer, IReadOnlyCollection<Guid> drawn) => layer.BuildCaves = With(layer.BuildCaves, drawn);

    /// <summary>Adds the caves to those the map sheet is judged by.</summary>
    internal static void Mark(GeoreferencedMap sheet, IReadOnlyCollection<Guid> drawn) => sheet.BuildCaves = With(sheet.BuildCaves, drawn);

    /// <summary>Adds the caves to those the document is judged by, and says that a repository writes it.</summary>
    internal static void Mark(Document document, IReadOnlyCollection<Guid> drawn)
    {
        document.BuildCaves = With(document.BuildCaves, drawn);
        document.WrittenByRepository = true;
    }

    /// <summary>
    /// Of these caves, those that are protected — by its own flag, by an ancestor's, or by the derived
    /// column, whichever says so: the one reading of protection by which a publisher is told who will see
    /// what is published, and by which a saved document is made private. A cave that no longer exists, purged
    /// for good, counts as protected: nobody places it, and the position of a cave somebody removed is still
    /// its position.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> ProtectedAsync(
        SilexGisDbContext db, FeatureProtection protection, IReadOnlyCollection<Guid> caves, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(protection);
        ArgumentNullException.ThrowIfNull(caves);
        if (caves.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var ids = caves.Distinct().ToList();
        var rows = await db.Features.AsNoTracking().IgnoreQueryFilters()
            .Where(f => ids.Contains(f.Id))
            .Select(f => new { f.Id, f.IsProtectedEffective })
            .ToListAsync(ct);
        var open = await protection.UnprotectedByAncestryIdsAsync([.. rows.Select(r => r.Id)], ct);
        var unprotected = rows.Where(r => !r.IsProtectedEffective && open.Contains(r.Id)).Select(r => r.Id).ToHashSet();
        return ids.Where(id => !unprotected.Contains(id)).ToHashSet();
    }

    /// <summary>
    /// Of these caves, by their audiences alone, whether fewer people may read the first than the second. A
    /// cave that is gone is read by nobody, and is <see cref="ProtectedAsync"/>'s to answer for; it is false here.
    /// </summary>
    public static async Task<Func<Guid, Guid, bool>> ReadByFewerAsync(SilexGisDbContext db, IReadOnlyCollection<Guid> caves, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(caves);
        var audiences = await db.Features.AsNoTracking().IgnoreQueryFilters()
            .Where(f => caves.Contains(f.Id))
            .Select(f => new { f.Id, f.Visibility, f.CavingGroupId })
            .ToDictionaryAsync(f => f.Id, ct);
        return (covered, cave) => covered != cave
            && audiences.TryGetValue(covered, out var of) && audiences.TryGetValue(cave, out var than)
            && PipelineProjectRules.ReadByFewer(of.Visibility, of.CavingGroupId, than.Visibility, than.CavingGroupId);
    }

    /// <summary>
    /// Of the things slots name, those that draw a cave the caller may not read or place: for them the thing
    /// does not exist, on the lists of a repository as anywhere else. A model is answered by its cave alone
    /// and is never among them.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> WithheldIdsAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext caller,
        IReadOnlyCollection<(PipelineSlotRole Role, Guid? Id)> things, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(things);
        HashSet<Guid> withheld = [.. IdsOf(things, PipelineSlotRole.Document).Where(caller.DocumentsWithheldAsDrawings.Published.Contains)];
        withheld.UnionWith(await GeoreferencedMapReads.WithheldIdsAsync(db, protection, caller, IdsOf(things, PipelineSlotRole.MapSheet), ct));
        withheld.UnionWith(await GeofileReads.WithheldIdsAsync(db, protection, caller, IdsOf(things, PipelineSlotRole.VectorLayer), ct));
        return withheld;
    }

    /// <summary>
    /// Every cave each of the things slots name may draw, of an earlier publication too, whose cave the link
    /// covers no more. It says nothing of who is shown them.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, HashSet<Guid>>> OfAsync(
        SilexGisDbContext db, IReadOnlyCollection<(PipelineSlotRole Role, Guid? Id)> things, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(things);
        var documents = IdsOf(things, PipelineSlotRole.Document);
        var caves = await DrawnCaves.OfAsync(
            db,
            await db.Documents.AsNoTracking().IgnoreQueryFilters()
                .Where(d => documents.Contains(d.Id) && d.WrittenByRepository)
                .Select(d => new Drawing(d.Id, null, d.BuildCaves, DrawingKind.Document))
                .ToListAsync(ct),
            ct);
        foreach (var (id, of) in (await GeoreferencedMapReads.CavesOfAsync(db, IdsOf(things, PipelineSlotRole.MapSheet), ct))
            .Concat(await GeofileReads.CavesOfAsync(db, IdsOf(things, PipelineSlotRole.VectorLayer), ct)))
        {
            caves[id] = of;
        }

        return caves;
    }

    private static List<Guid> IdsOf(IReadOnlyCollection<(PipelineSlotRole Role, Guid? Id)> things, PipelineSlotRole role) =>
        [.. things.Where(t => t.Role == role).Select(t => t.Id).OfType<Guid>().Distinct()];

    private sealed record Written(List<Geofile> Layers, List<GeoreferencedMap> Sheets, List<Document> Documents);

    /// <summary>What the slots of the links name, retired ones too, tracked; a document in the bin as well, which may be restored.</summary>
    private static async Task<Written> WrittenAsync(SilexGisDbContext db, IReadOnlyCollection<Guid> projectIds, CancellationToken ct)
    {
        var slots = db.PipelineSlots.Where(s => projectIds.Contains(s.PipelineProjectId));
        return new Written(
            await db.Geofiles.Where(g => slots.Any(s => s.GeofileId == g.Id)).ToListAsync(ct),
            await db.GeoreferencedMaps.Where(m => slots.Any(s => s.GeoreferencedMapId == m.Id)).ToListAsync(ct),
            await db.Documents.IgnoreQueryFilters().Where(d => slots.Any(s => s.DocumentId == d.Id)).ToListAsync(ct));
    }

    /// <summary>The same array when it holds them all, so that nothing is written; a new one with them otherwise.</summary>
    private static Guid[] With(Guid[]? held, IReadOnlyCollection<Guid> drawn) =>
        held is not null && !drawn.Except(held).Any() ? held : [.. (held ?? []).Union(drawn)];
}
