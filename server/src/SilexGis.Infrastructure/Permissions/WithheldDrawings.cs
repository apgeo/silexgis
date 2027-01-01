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
/// that a repository wrote it is read off <see cref="Document.BuildCaves"/>, which the removal fills. A
/// drawing a person saved out of a build is not here: that person decides who reads it.
/// </para>
/// </remarks>
internal static class WithheldDrawings
{
    public static async Task<DrawingDocuments> ResolveAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(caller);
        if (caller.IsFullAdmin)
        {
            return DrawingDocuments.None;
        }

        List<DrawingDocument> held =
        [
            .. await GeofileReads.DocumentsAsync(db, ct),
            .. await GeoreferencedMapReads.DocumentsAsync(db, ct),
            .. await db.Documents.AsNoTracking().IgnoreQueryFilters()
                .Where(d => d.WrittenByRepository)
                .Select(d => new DrawingDocument(new Drawing(d.Id, null, d.BuildCaves), d.Id, d.OwnerUserId, true))
                .ToListAsync(ct),
            .. await db.Documents.AsNoTracking().IgnoreQueryFilters()
                .Where(d => d.LayerCaves != null)
                .Select(d => new DrawingDocument(new Drawing(d.Id, null, d.LayerCaves), d.Id, d.OwnerUserId, d.BuildCaves != null))
                .ToListAsync(ct),
        ];
        held.RemoveAll(h => !h.Published && h.OwnerUserId == caller.UserId);
        if (held.Count == 0)
        {
            return DrawingDocuments.None;
        }

        var (_, open) = await DrawnCaves.JudgeAsync(db, protection, caller, [.. held.Select(h => h.Drawing)], ct);
        var withheld = held.Where(h => !open.Contains(h.Drawing.Id)).ToLookup(h => h.Published, h => h.DocumentId);
        return new DrawingDocuments(withheld[false].ToHashSet(), withheld[true].ToHashSet());
    }
}
