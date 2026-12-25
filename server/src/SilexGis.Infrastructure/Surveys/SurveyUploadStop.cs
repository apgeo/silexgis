// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>What became of a request to stop a scan's run.</summary>
public enum SurveyUploadStopAnswer
{
    /// <summary>Asked now or before: a run that waited in the queue has ended, one that runs ends within seconds.</summary>
    Asked,

    /// <summary>Nothing to stop: no run is queued or running.</summary>
    NotRunning,

    /// <summary>The upload was deleted meanwhile.</summary>
    Gone,
}

/// <summary>
/// Asking a scan's run to stop: the one act behind everything that wants a run ended, whoever wants
/// it. The caller has decided that it may be asked for.
/// </summary>
/// <remarks>
/// The queued job is left where it is: when the queue comes to it, it finds an upload that waits for
/// no run and does nothing.
/// </remarks>
public static class SurveyUploadStop
{
    /// <summary>Asks the run of <paramref name="upload"/> to stop. Commits on its own.</summary>
    /// <param name="db">The context the upload is tracked by. It must not be in a transaction.</param>
    /// <param name="upload">The upload, tracked; it carries what was written, or what it was found to be, afterwards.</param>
    /// <param name="by">
    /// Who asks. Null for the application itself, taking the scan away: then nobody is told that the
    /// run was stopped.
    /// </param>
    /// <param name="clock">The clock the request is dated by.</param>
    /// <param name="ct">The caller's giving up.</param>
    public static async Task<SurveyUploadStopAnswer> AskAsync(
        SilexGisDbContext db, SurveyUpload upload, Guid? by, TimeProvider clock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(upload);
        ArgumentNullException.ThrowIfNull(clock);

        // The run writes this row from another process, so what was read may be over by now. The row
        // is held in the status it was read with; when it has moved on, what it moved to is looked at
        // instead. A second look is needed only when the run started or ended in between.
        while (upload.Status is SurveyUploadStatus.Queued or SurveyUploadStatus.Running)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var held = await SurveyUploadWrites.HoldAsync(db, upload.Id, upload.Status, ct);
            await db.Entry(upload).ReloadAsync(ct);
            if (db.Entry(upload).State == EntityState.Detached)
            {
                return SurveyUploadStopAnswer.Gone;
            }

            if (!held)
            {
                continue;
            }

            // Asked already: who asked first, and when, stays.
            if (upload.StopRequestedAt is null)
            {
                await WriteAsync(db, upload, by, clock.GetUtcNow(), ct);
                await transaction.CommitAsync(ct);
            }

            return SurveyUploadStopAnswer.Asked;
        }

        return SurveyUploadStopAnswer.NotRunning;
    }

    /// <summary>
    /// Writes the request to stop and, for a run that has not started, that it has stopped. A tracked
    /// save, so the cave's history says who did it.
    /// </summary>
    private static async Task WriteAsync(SilexGisDbContext db, SurveyUpload upload, Guid? by, DateTimeOffset now, CancellationToken ct)
    {
        upload.StopRequestedAt = now;
        upload.StopRequestedBy = by;
        if (upload.Status == SurveyUploadStatus.Queued)
        {
            upload.Status = SurveyUploadStatus.Failed;
            // A run that ended names the stage it ended at; this one had not come to its first.
            upload.Stage ??= SurveyUploadStage.Archive;
            upload.Message = null;
            upload.ErrorCode = SurveyPipelineFailures.Stopped;
            upload.ErrorMessage = SurveyPipelineNotes.Stopped;
            upload.FinishedAt = now;
            if (SurveyUploadNotices.TellsOfStop(upload, by))
            {
                await SurveyUploadNotices.QueueAsync(db, upload, succeeded: false, ct);
            }
        }

        await db.SaveChangesAsync(ct);
    }
}
