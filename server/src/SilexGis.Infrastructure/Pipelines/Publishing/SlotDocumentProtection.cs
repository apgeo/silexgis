// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// What must hold of a slot's document of a protected cave, however the publication left it: private,
/// bound to no club, and attached to no thing of the cave by any of its revisions' files.
/// </summary>
/// <remarks>
/// <para>
/// The pipeline made the document and goes on writing the cave's plan into it, so it is the
/// pipeline's to keep from reaching readers who may not place the cave. A cave can become protected
/// after its document was made — wide, and attached to the cave — and nothing of that moment reaches
/// back into the repository's documents; so every publication applies this to every live document
/// slot of a protected cave, whether the document was written, unchanged or withheld.
/// </para>
/// <para>
/// An attachment to something else — a trip, a report — is somebody's deliberate act, and stays: the
/// count is reported so the publisher sees where else the plan is reachable from. Everything goes
/// through the change tracker, so the document's history has it.
/// </para>
/// </remarks>
public static class SlotDocumentProtection
{
    /// <summary>
    /// Narrows <paramref name="documentId"/> and takes it off <paramref name="caveId"/>; tracked, not
    /// saved. A document that is gone or in the bin is left as it is.
    /// </summary>
    public static async Task<SlotNotes> ApplyAsync(SilexGisDbContext db, Guid documentId, Guid caveId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var document = await db.Documents.FirstOrDefaultAsync(d => d.Id == documentId, ct);
        if (document is null)
        {
            return new SlotNotes();
        }

        var narrowed = false;
        if (document.Visibility != Visibility.Private || document.CavingGroupId is not null)
        {
            document.Visibility = Visibility.Private;
            document.CavingGroupId = null;
            narrowed = true;
        }

        var fileIds = await (
                from version in db.DocumentVersions.AsNoTracking()
                where version.DocumentId == documentId
                join file in db.StoredFiles.AsNoTracking() on version.Id equals file.DocumentVersionId
                select file.Id)
            .ToListAsync(ct);
        var attachments = await db.Attachments.Where(a => fileIds.Contains(a.FileId)).ToListAsync(ct);
        var onTheCave = attachments.Where(a => a.FeatureId == caveId).ToList();
        db.Attachments.RemoveRange(onTheCave);
        return new SlotNotes(
            Narrowed: narrowed,
            Detached: onTheCave.Count > 0,
            AttachedElsewhere: attachments.Count - onTheCave.Count);
    }
}
