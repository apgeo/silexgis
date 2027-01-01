// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Permissions;

/// <summary>
/// Resolves the documents that draw a cave a caller may not read or place: the files of the vector layers
/// and map sheets they are not shown, and the drawings a linked repository publishes.
/// </summary>
/// <remarks>
/// <para>
/// The document of a layer or a sheet is private to its owner, but whoever reads every document — an editor
/// does — would otherwise take from there what the layer or the sheet withholds, and so would everybody its
/// owner opened it to. A published document has the audience of its cave and is listed on it, and may draw
/// the caves beside it that those people may not place.
/// </para>
/// <para>
/// Of what somebody uploaded, the owner keeps their own file, as somebody who uploaded one does. Of what a
/// linked repository writes, nobody does: the document belongs to whoever published first, and everybody
/// who published since, over whichever caves, has added a file to it.
/// </para>
/// <para>
/// A document that outlived its layer or sheet (<see cref="Document.LayerCaves"/>) is judged as that was;
/// that a repository wrote it is read off <see cref="Document.BuildCaves"/>, which the removal fills. The
/// document a repository's sheet leaves is from then on a document that repository wrote. A
/// drawing a person saved out of a build is not here: that person decides who reads it.
/// </para>
/// </remarks>
public static class WithheldDrawings
{
    internal static async Task<DrawingDocuments> ResolveAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(caller);
        if (caller.IsFullAdmin)
        {
            return DrawingDocuments.None;
        }

        // What is judged first is read alone, and the documents only of what turns out withheld: on most
        // installations, and for most readers, nothing is.
        var layers = await GeofileReads.DrawingsAsync(db, ct);
        var maps = await GeoreferencedMapReads.DrawingsAsync(db, ct);
        var documents = (await db.Documents.AsNoTracking().IgnoreQueryFilters()
                .Where(d => d.WrittenByRepository || d.LayerCaves != null)
                .Select(d => new { d.Id, d.OwnerUserId, d.WrittenByRepository, d.BuildCaves, d.LayerCaves })
                .ToListAsync(ct))
            .ToDictionary(d => d.Id);
        var drawings = layers.Concat(maps)
            .Concat(documents.Values.SelectMany(d => OfDocument(d.Id, d.WrittenByRepository ? d.BuildCaves : null, d.LayerCaves)))
            .ToList();
        if (drawings.Count == 0)
        {
            return DrawingDocuments.None;
        }

        var open = (await DrawnCaves.JudgeAsync(db, protection, caller, drawings, ct)).Open;
        var withheld = (await GeofileReads.DocumentsAsync(db, Closed(layers), ct))
            .Concat(await GeoreferencedMapReads.DocumentsAsync(db, Closed(maps), ct))
            .Concat(documents.Values.Where(d => !open.Contains(d.Id)).Select(d => new DrawingDocument(d.Id, d.OwnerUserId, d.WrittenByRepository || d.BuildCaves != null)))
            .Where(d => d.Published || d.OwnerUserId != caller.UserId)
            .ToLookup(d => d.Published, d => d.DocumentId);
        return new DrawingDocuments(withheld[false].ToHashSet(), withheld[true].ToHashSet());

        List<Guid> Closed(List<Drawing> of) => [.. of.Select(d => d.Id).Where(id => !open.Contains(id))];
    }

    /// <summary>
    /// Of these documents, those that may draw a cave whose location is protected, which a page for readers
    /// without an account therefore leaves out: such a reader places no protected cave.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The one answer for every page that shows pictures by who published them rather than by the access
    /// rules: marking a picture for the public gallery, sharing an album or publishing a trip says that the
    /// picture may be seen, and nobody is told there what else it draws.
    /// </para>
    /// <para>
    /// The caves of a document are those it, or a map sheet it keeps a file of, is judged by anywhere else, the
    /// cave a picture map is of, and, for a drawing saved out of a build, every cave of that build. A layer's
    /// file is no picture and is not looked for. A document of no cave is never here, an ordinary photograph
    /// among them. Each of the caves has to be there and unprotected, which a cave in the bin or purged is not.
    /// </para>
    /// </remarks>
    /// <param name="db">The database.</param>
    /// <param name="protection">The protection rules.</param>
    /// <param name="documentIds">The documents the page would show, as a query.</param>
    /// <param name="ct">Cancels the reads.</param>
    public static async Task<Guid[]> HiddenFromPublicAsync(
        SilexGisDbContext db, FeatureProtection protection, IQueryable<Guid> documentIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(documentIds);
        var documents = await db.Documents.AsNoTracking().IgnoreQueryFilters()
            .Where(d => (d.BuildCaves != null || d.LayerCaves != null) && documentIds.Contains(d.Id))
            .Select(d => new { d.Id, d.BuildCaves, d.LayerCaves })
            .ToListAsync(ct);
        List<(Guid DocumentId, Drawing Drawing)> drawn =
        [
            .. documents.SelectMany(d => OfDocument(d.Id, d.BuildCaves, d.LayerCaves)).Select(d => (d.Id, d)),
            .. await GeoreferencedMapReads.DrawnInAsync(db, documentIds, ct),
            .. (await db.RasterMaps.AsNoTracking().IgnoreQueryFilters()
                    .Where(m => documentIds.Contains(m.DocumentId))
                    .Select(m => new { m.DocumentId, m.CaveFeatureId })
                    .ToListAsync(ct))
                .Select(m => (m.DocumentId, new Drawing(m.DocumentId, m.CaveFeatureId, null, DrawingKind.Document))),
        ];
        if (drawn.Count == 0)
        {
            return [];
        }

        var caves = await DrawnCaves.OfAsync(db, [.. drawn.Select(d => d.Drawing)], ct);
        var unguarded = await FeaturePublication.UnguardedFeatureIdsAsync(db, protection, [.. caves.Values.SelectMany(c => c)], ct);
        return [.. drawn.Where(d => !caves[d.Drawing.Id].All(unguarded.Contains)).Select(d => d.DocumentId).Distinct()];
    }

    /// <summary>
    /// What a document itself says it draws: as a repository's document, and as what is left of a layer or a
    /// map sheet that is gone, which it is then judged as.
    /// </summary>
    private static IEnumerable<Drawing> OfDocument(Guid id, Guid[]? buildCaves, Guid[]? layerCaves)
    {
        if (buildCaves is not null)
        {
            yield return new Drawing(id, null, buildCaves, DrawingKind.Document);
        }

        if (layerCaves is not null)
        {
            yield return new Drawing(id, null, layerCaves, DrawingKind.Layer);
        }
    }
}
