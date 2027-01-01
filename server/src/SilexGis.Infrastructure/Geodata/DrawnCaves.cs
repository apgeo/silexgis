// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;

namespace SilexGis.Infrastructure.Geodata;

/// <summary>
/// What a thing that draws caves — a vector layer, a map sheet, a published document — says on its own row
/// of the caves it draws; neither for one of no cave.
/// </summary>
/// <param name="Id">The thing.</param>
/// <param name="Tie">The cave it is tied to.</param>
/// <param name="BuildCaves">The caves a repository's builds may have drawn into it.</param>
internal sealed record Drawing(Guid Id, Guid? Tie, Guid[]? BuildCaves)
{
    public bool OfNone => Tie is null && BuildCaves is null;

    public static Drawing Of(Geofile layer) => new(layer.Id, layer.CaveFeatureId, layer.BuildCaves);

    public static Drawing Of(GeoreferencedMap map) => new(map.Id, map.CaveFeatureId, map.BuildCaves);
}

/// <summary>A document that keeps a drawing's file.</summary>
/// <param name="Drawing">What it keeps the file of, or the document itself where it is the drawing.</param>
/// <param name="DocumentId">The document.</param>
/// <param name="OwnerUserId">Its owner.</param>
/// <param name="Published">Whether a linked repository writes it, rather than a person who uploaded it.</param>
internal sealed record DrawingDocument(Drawing Drawing, Guid DocumentId, Guid OwnerUserId, bool Published);

/// <summary>
/// The rule every drawing of caves is shown by, whatever its kind: only to a caller who may read, and place
/// exactly, each cave it may draw.
/// </summary>
/// <remarks>
/// A file a linked repository's build makes does not say which caves it draws. So its caves are the one it is
/// tied to, those kept on its own row — every cave of every publication that wrote it — and those its
/// repository is linked to now. It is asked at each read: nothing has to be narrowed when a cave is
/// protected, and nothing widened when the protection ends.
/// </remarks>
internal static class DrawnCaves
{
    /// <summary>
    /// For drawings already read: which of them the caller may be shown, as far as their caves decide, and
    /// which of all their caves the caller may place. A drawing of no cave is open.
    /// </summary>
    public static async Task<(HashSet<Guid> Placeable, HashSet<Guid> Open)> JudgeAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext? caller, IReadOnlyCollection<Drawing> drawings,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(protection);
        if (caller is { IsFullAdmin: true })
        {
            return ([.. drawings.SelectMany(OnTheRow)], [.. drawings.Select(d => d.Id)]);
        }

        var caves = await OfAsync(db, drawings, ct);
        var placeable = await CaveTies.PlaceableAsync(protection, caller, [.. caves.Values.SelectMany(c => c).Distinct()], ct);
        return (placeable, [.. drawings.Where(d => caves[d.Id].All(placeable.Contains)).Select(d => d.Id)]);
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

        foreach (var (thing, linked) in await PipelineCaves.OfThingsAsync(db, [.. drawings.Where(d => !d.OfNone).Select(d => d.Id)], ct))
        {
            caves[thing].UnionWith(linked);
        }

        return caves;
    }

    private static IEnumerable<Guid> OnTheRow(Drawing drawing) =>
        drawing.Tie is { } tie ? (drawing.BuildCaves ?? []).Append(tie) : drawing.BuildCaves ?? [];
}
