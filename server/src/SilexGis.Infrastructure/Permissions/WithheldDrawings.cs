// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Documents;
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
        var open = (await DrawnCaves.JudgeAsync(db, protection, caller, [.. layers, .. maps], ct)).Open;
        var kept = await GeofileReads.DocumentsAsync(db, Closed(layers), ct);
        kept.AddRange(await GeoreferencedMapReads.DocumentsAsync(db, Closed(maps), ct));

        // What the documents say themselves is read last. Deleting a layer or a sheet writes its caves on the
        // document it leaves in the same transaction, so one deleted at any moment of these reads is found
        // either in its own row or here; read first, it could be missing from both, and its document open.
        var documents = await db.Documents.AsNoTracking().IgnoreQueryFilters()
            .Where(d => d.WrittenByRepository || d.LayerCaves != null)
            .Select(d => new { d.Id, d.OwnerUserId, d.WrittenByRepository, d.BuildCaves, d.LayerCaves })
            .ToListAsync(ct);
        var openDocuments = (await DrawnCaves.JudgeAsync(
            db, protection, caller, [.. documents.SelectMany(d => OfDocument(d.Id, d.WrittenByRepository ? d.BuildCaves : null, d.LayerCaves))], ct)).Open;

        var withheld = kept
            .Concat(documents.Where(d => !openDocuments.Contains(d.Id)).Select(d => new DrawingDocument(d.Id, d.OwnerUserId, d.WrittenByRepository || d.BuildCaves != null)))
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
    /// cave a picture map is of or a survey upload was made for, and, for a drawing saved out of a build, every
    /// cave of that build. A layer's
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
        List<(Guid DocumentId, Drawing Drawing)> drawn = await GeoreferencedMapReads.DrawnInAsync(db, documentIds, ct);

        // A picture map in the bin counts as well: hiding too much is the safe side of a public page.
        drawn.AddRange((await db.RasterMaps.AsNoTracking().IgnoreQueryFilters()
                .Where(m => documentIds.Contains(m.DocumentId))
                .Select(m => new { m.DocumentId, m.CaveFeatureId })
                .ToListAsync(ct))
            .Select(m => (m.DocumentId, new Drawing(m.DocumentId, m.CaveFeatureId, null, DrawingKind.Document))));
        drawn.AddRange((await SurveyUploadDocuments.UploadedForAsync(db, documentIds, ct))
            .Select(u => (u.DocumentId, new Drawing(u.DocumentId, u.CaveFeatureId, null, DrawingKind.Document))));

        // Last, for the same reason as above: a sheet deleted meanwhile has left its caves here.
        drawn.AddRange((await db.Documents.AsNoTracking().IgnoreQueryFilters()
                .Where(d => (d.BuildCaves != null || d.LayerCaves != null) && documentIds.Contains(d.Id))
                .Select(d => new { d.Id, d.BuildCaves, d.LayerCaves })
                .ToListAsync(ct))
            .SelectMany(d => OfDocument(d.Id, d.BuildCaves, d.LayerCaves))
            .Select(d => (d.Id, d)));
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
