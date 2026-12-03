// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SilexGis.Domain;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Files;

/// <summary>What became of one expired upload session a sweep asked to collect.</summary>
public enum ExpiredSessionOutcome
{
    /// <summary>Somebody else took the row first, or its expiry moved; nothing was done.</summary>
    NotClaimed,

    /// <summary>The row is gone and its partial bytes were deleted (or tried to be).</summary>
    Deleted,

    /// <summary>The row is gone and its bytes were kept, because a stored file uses them.</summary>
    BytesKept,
}

/// <summary>
/// Collects one expired upload session: claims its row, then deletes the bytes it staged — unless
/// a stored file is using them.
/// </summary>
/// <remarks>
/// Two things collect expired sessions — the hourly sweep and an administrator's reclaim from the
/// storage page — and both must keep the same promise, so it is kept here once. A session's bytes
/// become a document's by the document's row taking over the same path, and adoption removes the
/// session row in the same transaction; a claimed session still naming a stored file's path is a
/// defect somewhere upstream, and deleting the blob then would leave a document that serves
/// nothing. The row goes either way; the bytes stay when anything uses them.
/// </remarks>
public static class ExpiredUploadSessions
{
    public static async Task<ExpiredSessionOutcome> CollectAsync(
        SilexGisDbContext db,
        IFileStore fileStore,
        ThumbnailService thumbnails,
        ILogger logger,
        Guid sessionId,
        string storagePath,
        DateTimeOffset now,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(fileStore);
        ArgumentNullException.ThrowIfNull(thumbnails);
        ArgumentNullException.ThrowIfNull(logger);

        // Re-checked against the expiry, so a session whose retention moved since it was read is
        // not claimed; zero rows means somebody else took it — an upload that adopted the bytes,
        // or another sweep — and its blob is not this pass's to delete.
        var claimed = await db.UploadSessions
            .Where(s => s.Id == sessionId && s.ExpiresAt <= now)
            .ExecuteDeleteAsync(ct);
        if (claimed == 0)
        {
            return ExpiredSessionOutcome.NotClaimed;
        }

        if (await db.StoredFiles.AnyAsync(f => f.StoragePath == storagePath, ct))
        {
            logger.LogWarning(
                "Upload session {SessionId} expired naming bytes a stored file uses; the bytes were kept",
                sessionId);
            return ExpiredSessionOutcome.BytesKept;
        }

        try
        {
            await fileStore.DeleteAsync(storagePath, ct);

            // Bytes a held line kept may have been rendered for a reviewer, under the staged
            // upload's own id; the renderings go with the bytes they were drawn from.
            thumbnails.Purge(sessionId);
        }
        catch (IOException e)
        {
            // A blob that will not delete is a stranded file an operator can sweep; the row is
            // gone already, so the same failure is not retried for ever.
            logger.LogWarning(e, "Could not delete the partial content of upload session {SessionId}", sessionId);
        }

        return ExpiredSessionOutcome.Deleted;
    }
}
