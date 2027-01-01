// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Documents;

/// <summary>
/// The documents that draw a cave's survey — the plan and elevation the compiler draws, the exports
/// a device sends along, and the drawings a linked repository's build made, saved by a person or published — and
/// what happens to them when a cave they draw becomes location-protected.
/// </summary>
/// <remarks>
/// A survey upload's document is recognised by the upload batch it was stored in, which outlives the
/// upload's own list of its files: a batch that a survey upload opened. One saved out of a build is
/// recognised by the caves the build covered, kept on the document itself. Every rule about these
/// documents asks this one test, so the reach through an attachment and the narrowing on protection
/// can never disagree about which documents they mean.
/// </remarks>
public static class SurveyUploadDocuments
{
    /// <summary>Of some documents, the ones that draw a survey: stored by a survey upload, or made of a build's file.</summary>
    public static IQueryable<Document> DrawingASurvey(this IQueryable<Document> documents, SilexGisDbContext db)
    {
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(db);
        return documents.Where(d => d.BuildCaves != null
            || (d.UploadBatchId != null && db.SurveyUploads.Any(u => u.UploadBatchId == d.UploadBatchId)));
    }

    /// <summary>
    /// Of some documents, those a survey upload stored, each with the cave it was uploaded for: the cave it
    /// draws, wherever it hangs. Nothing for one saved out of a build, which keeps its caves itself.
    /// </summary>
    internal static async Task<List<(Guid DocumentId, Guid CaveFeatureId)>> UploadedForAsync(
        SilexGisDbContext db, IQueryable<Guid> documentIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(documentIds);
        var uploaded = await (
                from document in db.Documents.AsNoTracking().IgnoreQueryFilters()
                where documentIds.Contains(document.Id)
                join upload in db.SurveyUploads.AsNoTracking() on document.UploadBatchId equals (Guid?)upload.UploadBatchId
                select new { document.Id, upload.CaveFeatureId })
            .ToListAsync(ct);
        return [.. uploaded.Select(u => (u.Id, u.CaveFeatureId))];
    }

    /// <summary>
    /// Narrows the survey documents hung on features that have just become location-protected, and
    /// those saved out of a build that covered one of them wherever they hang, to their owner alone:
    /// private and bound to no caving group, the audience one made of a protected cave is given in the
    /// first place. Returns how many
    /// documents it changed. The rows are changed on the tracked context, so they are saved — and
    /// written to the change history — with the protection that caused it, in the same transaction.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A drawing stored while the cave was open took the cave's audience, and the protection
    /// switched on later would otherwise leave it at that audience: readable by name, by search and
    /// by its file to everyone the audience admits, though no longer through the cave. The drawing
    /// is the cave's passages over a grid, so it goes where a fresh upload onto the protected cave
    /// would have put it.
    /// </para>
    /// <para>
    /// It is one-way on purpose. Lifting the protection does not widen the documents back: nothing
    /// records which audience each had before, and a protection lifted by mistake must not publish
    /// what it was protecting. Their owner widens them again by hand where that is meant.
    /// </para>
    /// <para>
    /// Deleted documents are narrowed too, so that a restore does not bring one back at the
    /// audience the protection took away. A document's own access entries, given to named people
    /// on purpose, are left as they are.
    /// </para>
    /// <para>
    /// One a repository's publications write is not narrowed for a cave it merely may draw: every read
    /// of it asks each of those caves already, so the protection withholds it at once, and lifting it
    /// shows it again. It is narrowed, like any other, for the cave it hangs on.
    /// </para>
    /// </remarks>
    public static async Task<int> NarrowOnProtectionAsync(
        SilexGisDbContext db, IReadOnlyCollection<Guid> newlyProtectedFeatureIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(newlyProtectedFeatureIds);
        if (newlyProtectedFeatureIds.Count == 0)
        {
            return 0;
        }

        var hung = db.Attachments
            .Where(a => a.FeatureId != null && newlyProtectedFeatureIds.Contains(a.FeatureId.Value))
            .Join(db.StoredFiles, a => a.FileId, f => f.Id, (a, f) => f.DocumentVersionId)
            .Join(db.DocumentVersions, versionId => versionId, v => v.Id, (versionId, v) => v.DocumentId);
        var documents = await db.Documents.IgnoreQueryFilters()
            .DrawingASurvey(db)
            .Where(d => (hung.Contains(d.Id) || (d.BuildCaves != null && !d.WrittenByRepository && d.BuildCaves.Any(c => newlyProtectedFeatureIds.Contains(c))))
                && (d.Visibility != Visibility.Private || d.CavingGroupId != null))
            .ToListAsync(ct);
        foreach (var document in documents)
        {
            document.Visibility = Visibility.Private;
            document.CavingGroupId = null;
        }

        return documents.Count;
    }
}
