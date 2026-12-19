// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Documents;

/// <summary>
/// The documents a survey upload stored — the plan and elevation the compiler draws and the
/// exports a device sends along — and what happens to them when the cave they hang on becomes
/// location-protected.
/// </summary>
/// <remarks>
/// Such a document is recognised by the upload batch it was stored in, which outlives the upload's
/// own list of its files: a batch that a survey upload opened. Every rule about these documents
/// asks this one test, so the reach through an attachment and the narrowing on protection can
/// never disagree about which documents they mean.
/// </remarks>
public static class SurveyUploadDocuments
{
    /// <summary>Of some documents, the ones a survey upload stored.</summary>
    public static IQueryable<Document> StoredBySurveyUpload(this IQueryable<Document> documents, SilexGisDbContext db)
    {
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(db);
        return documents.Where(d => d.UploadBatchId != null
            && db.SurveyUploads.Any(u => u.UploadBatchId == d.UploadBatchId));
    }

    /// <summary>
    /// Narrows the survey-upload documents hung on features that have just become
    /// location-protected to their uploader alone: private and bound to no caving group, the
    /// audience an upload onto a protected cave gives them in the first place. Returns how many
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
            .StoredBySurveyUpload(db)
            .Where(d => hung.Contains(d.Id) && (d.Visibility != Visibility.Private || d.CavingGroupId != null))
            .ToListAsync(ct);
        foreach (var document in documents)
        {
            document.Visibility = Visibility.Private;
            document.CavingGroupId = null;
        }

        return documents.Count;
    }
}
