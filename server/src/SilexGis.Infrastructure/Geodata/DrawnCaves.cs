// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Publishing;

namespace SilexGis.Infrastructure.Geodata;

/// <summary>What kind of thing draws the caves, which decides what the caves beside its own ask of a reader.</summary>
internal enum DrawingKind
{
    /// <summary>A vector layer, or a document judged as one: the file a layer or a sheet was made from.</summary>
    Layer,

    /// <summary>A georeferenced map sheet.</summary>
    Sheet,

    /// <summary>A document a linked repository writes.</summary>
    Document,
}

/// <summary>
/// What a thing that draws caves — a vector layer, a map sheet, a published document — says on its own row
/// of the caves it draws; neither for one of no cave.
/// </summary>
/// <param name="Id">The thing.</param>
/// <param name="Tie">The cave it is tied to.</param>
/// <param name="BuildCaves">The caves a repository's builds may have drawn into it.</param>
/// <param name="Kind">What it is.</param>
internal sealed record Drawing(Guid Id, Guid? Tie, Guid[]? BuildCaves, DrawingKind Kind)
{
    public bool OfNone => Tie is null && BuildCaves is null;

    public static Drawing Of(Geofile layer) => new(layer.Id, layer.CaveFeatureId, layer.BuildCaves, DrawingKind.Layer);

    public static Drawing Of(GeoreferencedMap map) => new(map.Id, map.CaveFeatureId, map.BuildCaves, DrawingKind.Sheet);
}

/// <summary>A document that keeps a drawing's file.</summary>
/// <param name="DocumentId">The document.</param>
/// <param name="OwnerUserId">Its owner.</param>
/// <param name="Published">Whether a linked repository writes it, rather than a person who uploaded it.</param>
internal sealed record DrawingDocument(Guid DocumentId, Guid OwnerUserId, bool Published);

/// <summary>What the caves of some drawings decide for one caller.</summary>
/// <param name="Placeable">The caves the caller may read and place exactly.</param>
/// <param name="Excused">The others that ask nothing of a reader of a drawing they are only beside.</param>
/// <param name="Open">The drawings the caller may be shown, as far as their caves decide.</param>
internal sealed record DrawingVerdict(HashSet<Guid> Placeable, HashSet<Guid> Excused, HashSet<Guid> Open)
{
    /// <summary>The caves a map sheet or a document may have beside its own.</summary>
    public IEnumerable<Guid> Passed => Placeable.Union(Excused);
}

/// <summary>
/// The rule every drawing of caves is shown by, whatever its kind: only to a caller who may read, and place
/// exactly, each cave it may draw — for a map sheet and a document, each of them whose location is protected.
/// </summary>
/// <remarks>
/// <para>
/// A file a linked repository's build makes does not say which caves it draws. So its caves are the one it is
/// tied to, those kept on its own row — every cave of every publication that wrote it — and those its
/// repository is linked to now. It is asked at each read: nothing has to be narrowed when a cave is
/// protected, and nothing widened when the protection ends.
/// </para>
/// <para>
/// The cave a sheet or a layer is tied to is always asked both things, protected or not: the thing is that
/// cave's own. What the caves beside it ask is <see cref="AsksUnprotected"/>'s to say.
/// </para>
/// </remarks>
internal static class DrawnCaves
{
    /// <summary>
    /// Whether a cave that is not protected, but that the caller may not read, closes a drawing it is only
    /// beside. It does close a layer, which is data of every cave in it. A plan or a sheet is a picture of
    /// its own cave, and is closed only over a cave whose location is protected.
    /// </summary>
    private static bool AsksUnprotected(DrawingKind kind) => kind == DrawingKind.Layer;

    /// <summary>
    /// Of all features, the caves a drawing of this kind is judged by besides its own, for a query that
    /// cannot wait for <see cref="JudgeAsync"/>.
    /// </summary>
    public static IQueryable<Feature> AskedBeside(SilexGisDbContext db, DrawingKind kind)
    {
        var features = db.Features.IgnoreQueryFilters();
        return AsksUnprotected(kind) ? features : features.Where(f => f.IsProtectedEffective || f.LocationProtected);
    }

    /// <summary>
    /// For drawings already read: which of them the caller may be shown, as far as their caves decide, and
    /// what the caller may do with each of those caves. A drawing of no cave is open. One id given more than
    /// once is open when each of its drawings is.
    /// </summary>
    public static async Task<DrawingVerdict> JudgeAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext? caller, IReadOnlyCollection<Drawing> drawings,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(protection);
        if (caller is { IsFullAdmin: true })
        {
            return new([.. drawings.SelectMany(OnTheRow)], [], [.. drawings.Select(d => d.Id)]);
        }

        var linked = await LinkedAsync(db, drawings, ct);
        Guid[] all = [.. drawings.SelectMany(OnTheRow).Concat(linked.Values.SelectMany(c => c)).Distinct()];
        var placeable = await CaveTies.PlaceableAsync(protection, caller, all, ct);
        HashSet<Guid> excused = [];
        if (drawings.Any(d => !AsksUnprotected(d.Kind)))
        {
            Guid[] refused = [.. all.Where(c => !placeable.Contains(c))];
            excused = [.. refused.Except(await SlotCaves.ProtectedAsync(db, protection, refused, ct))];
        }

        var closed = drawings
            .Where(d => (d.Tie is { } tie && !placeable.Contains(tie))
                || !OnTheRow(d).Concat(linked.GetValueOrDefault(d.Id) ?? [])
                    .All(c => placeable.Contains(c) || (!AsksUnprotected(d.Kind) && excused.Contains(c))))
            .Select(d => d.Id)
            .ToHashSet();
        return new(placeable, excused, [.. drawings.Select(d => d.Id).Where(id => !closed.Contains(id))]);
    }

    /// <summary>Per drawing, every cave it may draw.</summary>
    public static async Task<Dictionary<Guid, HashSet<Guid>>> OfAsync(
        SilexGisDbContext db, IReadOnlyCollection<Drawing> drawings, CancellationToken ct)
    {
        var caves = new Dictionary<Guid, HashSet<Guid>>();
        foreach (var drawing in drawings)
        {
            if (!caves.TryGetValue(drawing.Id, out var of))
            {
                caves[drawing.Id] = of = [];
            }

            of.UnionWith(OnTheRow(drawing));
        }

        foreach (var (thing, linked) in await LinkedAsync(db, drawings, ct))
        {
            caves[thing].UnionWith(linked);
        }

        return caves;
    }

    private static Task<IReadOnlyDictionary<Guid, HashSet<Guid>>> LinkedAsync(
        SilexGisDbContext db, IReadOnlyCollection<Drawing> drawings, CancellationToken ct) =>
        PipelineCaves.OfThingsAsync(db, [.. drawings.Where(d => !d.OfNone).Select(d => d.Id)], ct);

    private static IEnumerable<Guid> OnTheRow(Drawing drawing) =>
        drawing.Tie is { } tie ? (drawing.BuildCaves ?? []).Append(tie) : drawing.BuildCaves ?? [];
}
