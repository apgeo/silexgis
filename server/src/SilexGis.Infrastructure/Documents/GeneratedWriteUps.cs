// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Documents;

/// <summary>
/// What a write-up the application generated says about itself: which trip or camp it is of.
/// </summary>
public static class GeneratedWriteUps
{
    /// <summary>
    /// Writes on the documents behind <paramref name="fileIds"/> that they are write-ups of
    /// <paramref name="recordId"/>. Nothing is saved here: a caller that is taking an earlier
    /// write-up off its trip or camp marks it in the same save, so there is no moment at which the
    /// document hangs on nothing and says nothing.
    /// </summary>
    /// <remarks>
    /// Asked both of the write-up just filed and of the ones it replaces: a write-up filed before
    /// documents carried this says so from the moment it is replaced.
    /// </remarks>
    public static async Task MarkAsync(
        SilexGisDbContext db, Guid recordId, IReadOnlyCollection<Guid> fileIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(fileIds);

        // Past the filter: a write-up somebody deleted is still attached until its bytes go, and
        // can be put back.
        var documents = await (
            from file in db.StoredFiles
            join version in db.DocumentVersions on file.DocumentVersionId equals version.Id
            join document in db.Documents.IgnoreQueryFilters() on version.DocumentId equals document.Id
            where fileIds.Contains(file.Id) && document.WriteUpOfId == null
            select document)
            .Distinct()
            .ToListAsync(ct);
        foreach (var document in documents)
        {
            document.WriteUpOfId = recordId;
        }
    }

    /// <summary>
    /// Writes on the version holding a file just filed that the application wrote it. Not saved.
    /// Asked of nothing filed earlier: whether a person has replaced such a file since is not
    /// something its name can say.
    /// </summary>
    public static void MarkVersion(SilexGisDbContext db, DocumentFile filed)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(filed);
        db.DocumentVersions.Attach(filed.Version).Entity.IsWriteUp = true;
    }

    /// <summary>
    /// Files a write-up as the next version of the one already on its trip or camp, when that one
    /// is still nothing but what the application made of it. Saves. Null when there is none it may
    /// follow, and the caller files a document of its own.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A new version is read by whoever reads the document, so it is made only where the document
    /// has no audience beyond its trip or camp and the person filing it. One somebody else owns is
    /// not followed: its owner would go on reading what is written later after losing the trip.
    /// Neither is one whose audience was widened, one a rule names, one hung, filed, linked or put
    /// in an album elsewhere, nor one whose current version a person sent in place of ours, which
    /// is their text and stays the current version of their document.
    /// </para>
    /// <para>
    /// A document whose title nobody changed is given the new file's name, as it had the old one's.
    /// </para>
    /// </remarks>
    /// <param name="onRecord">The attachments of the generated write-ups filed on the trip or camp.</param>
    public static async Task<DocumentFile?> FileAsNextVersionAsync(
        SilexGisDbContext db,
        DocumentWriteService documents,
        Guid recordId,
        Guid userId,
        IReadOnlyCollection<Attachment> onRecord,
        StoredContent content,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(onRecord);
        ArgumentNullException.ThrowIfNull(content);

        foreach (var attachment in onRecord.OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id))
        {
            var held = await (
                from file in db.StoredFiles.AsNoTracking()
                join version in db.DocumentVersions.AsNoTracking() on file.DocumentVersionId equals version.Id
                join document in db.Documents.AsNoTracking() on version.DocumentId equals document.Id
                where file.Id == attachment.FileId
                    && version.IsCurrent
                    && version.IsWriteUp
                    && document.WriteUpOfId == recordId
                    && document.OwnerUserId == userId
                    && document.Visibility == Visibility.Private
                    && document.CavingGroupId == null
                select new { file.OriginalName, VersionId = version.Id, document.Id, document.Title })
                .FirstOrDefaultAsync(ct);
            if (held is null || await HasAnotherHoldAsync(db, held.Id, held.VersionId, attachment.Id, ct))
            {
                continue;
            }

            DocumentFile made;
            try
            {
                made = await documents.AddVersionAsync(held.VersionId, content, userId, ct);
            }
            catch (DocumentWriteException)
            {
                // Somebody replaced that version a moment ago. What they sent stays, beside this one.
                return null;
            }

            if (held.Title == held.OriginalName)
            {
                var document = await db.Documents.FirstAsync(d => d.Id == held.Id, ct);
                document.Title = content.OriginalName;
            }

            return made;
        }

        return null;
    }

    /// <summary>
    /// Whether anything but its trip or camp has hold of a document: another attachment, a cabinet,
    /// an album, a link, or a rule written about it. Asked past the filters, because what is in the
    /// bin can be put back.
    /// </summary>
    private static async Task<bool> HasAnotherHoldAsync(
        SilexGisDbContext db, Guid documentId, Guid versionId, Guid attachmentId, CancellationToken ct) =>
        await db.Attachments.IgnoreQueryFilters().AnyAsync(
            a => a.Id != attachmentId
                && db.StoredFiles.IgnoreQueryFilters().Any(f => f.Id == a.FileId && f.DocumentVersionId == versionId),
            ct)
        || await db.CabinetDocuments.IgnoreQueryFilters().AnyAsync(c => c.DocumentId == documentId, ct)
        || await db.AlbumItems.IgnoreQueryFilters().AnyAsync(i => i.DocumentId == documentId, ct)
        || await db.ResLinkMembers.IgnoreQueryFilters().AnyAsync(
            m => m.EntityType == AttachedEntityType.Document && m.EntityId == documentId, ct)
        || await db.AccessEntries.AnyAsync(
            e => e.Domain == AccessDomain.Documents && e.ScopeId == documentId, ct);
}
