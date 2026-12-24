// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Api.Auth;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Auth;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Features.SurveyUploads;

/// <summary>Stopping a scan's processing run, and what its last run did step by step.</summary>
public static partial class SurveyUploadEndpoints
{
    /// <summary>The upload is not a scan: a survey's run takes minutes and is not stopped.</summary>
    public const string StopNotOfferedCode = "survey_upload.stop_not_offered";

    /// <summary>There is no run of the scan to stop: none is queued or running.</summary>
    public const string NotRunningCode = "survey_upload.not_running";

    // How much later than its job an upload may say it ended and still have been ended by it: a run
    // the queue gives up has its job closed a moment before its upload.
    private static readonly TimeSpan EndingGrace = TimeSpan.FromSeconds(10);

    private static void MapStopEndpoint(RouteGroupBuilder uploads) =>
        uploads.MapPost("/{id:guid}/stop", StopAsync)
            .WithName("stopSurveyUpload")
            .AddEndpointFilter<ContractFilter>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Asks a scan's queued or running processing to stop. What its finished steps made is kept, and a rerun goes on from there.");

    /// <summary>
    /// Asks the run to stop. One that waits in the queue has ended by the time this answers; one that
    /// runs ends within seconds, when the process carrying it out next looks, and the answer says
    /// that it was asked.
    /// </summary>
    /// <remarks>
    /// The right it takes is the one a rerun takes. The queued job is left where it is: when the queue
    /// comes to it, it finds an upload that waits for no run and does nothing.
    /// </remarks>
    private static async Task<Results<Accepted<SurveyUploadDto>, UnauthorizedHttpResult, ProblemHttpResult>> StopAsync(
        Guid id,
        SilexGisDbContext db,
        IOptions<SurveyUploadOptions> options,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IFileAccessTokenService tokens,
        SurveyUploadPublicLinkService links,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await VisibleUploadAsync(db, access, protection, ctx, id, ct);
        if (found is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (!await SurveyModelAccess.WritableAsync(access, ctx, found.Cave, ct))
        {
            return ApiProblems.Forbidden();
        }

        var upload = found.Upload;
        if (!ScanOrigins.IsScan(upload.Source))
        {
            return ApiProblems.Conflict(StopNotOfferedCode, "Only the processing of a scan can be stopped.");
        }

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
                return ApiProblems.NotFound(NotFoundCode);
            }

            if (!held)
            {
                continue;
            }

            // Asked already: who asked first, and when, stays.
            if (upload.StopRequestedAt is null)
            {
                await AskToStopAsync(db, upload, ctx.UserId, clock.GetUtcNow(), ct);
                await transaction.CommitAsync(ct);
            }

            return Accepted(await ToDtoAsync(db, tokens, links, options.Value, upload, found.Cave, writable: true, ct));
        }

        return ApiProblems.Conflict(NotRunningCode, "This scan's processing is neither queued nor running.");
    }

    /// <summary>
    /// Writes the request to stop and, for a run that has not started, that it has stopped. A tracked
    /// save, so the cave's history says who did it.
    /// </summary>
    private static async Task AskToStopAsync(SilexGisDbContext db, SurveyUpload upload, Guid by, DateTimeOffset now, CancellationToken ct)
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

    private static bool StopIsAsked(SurveyUpload upload) =>
        upload.StopRequestedAt is not null && upload.Status is SurveyUploadStatus.Queued or SurveyUploadStatus.Running;

    /// <summary>
    /// What a scan's last run did, or null when it did nothing yet — which is not what the run before
    /// it did: a run that waits in the queue, or was stopped there, shows no steps.
    /// </summary>
    private static async Task<IReadOnlyList<SurveyUploadStepDto>?> StepsOfLastRunAsync(
        SilexGisDbContext db, SurveyUpload upload, CancellationToken ct)
    {
        if (!ScanOrigins.IsScan(upload.Source))
        {
            return null;
        }

        var last = await db.ScanStepRuns.AsNoTracking()
            .Where(r => r.SurveyUploadId == upload.Id)
            .OrderByDescending(r => r.IssuedAt).ThenByDescending(r => r.Id)
            .Select(r => (long?)r.JobId)
            .FirstOrDefaultAsync(ct);
        if (last is not { } jobId)
        {
            return null;
        }

        // The rows are named for the run's job. Whether that is the last run is told by the job: one
        // still in hand is, and one that is over is when it ended no earlier than the upload did. A
        // job the queue has since thrown away belongs to no run under way.
        var job = await db.ProcessingJobs.AsNoTracking()
            .Where(j => j.Id == jobId)
            .Select(j => new { j.Status, j.CompletedAt })
            .FirstOrDefaultAsync(ct);
        var ended = upload.Status is not (SurveyUploadStatus.Queued or SurveyUploadStatus.Running);
        var isLast = job switch
        {
            null => ended,
            { Status: ProcessingJobStatus.Queued or ProcessingJobStatus.Running } => true,
            _ => ended && (job.CompletedAt is null || upload.FinishedAt is null || job.CompletedAt + EndingGrace >= upload.FinishedAt),
        };
        return !isLast
            ? null
            : await db.ScanStepRuns.AsNoTracking()
                .Where(r => r.SurveyUploadId == upload.Id && r.JobId == jobId)
                .OrderBy(r => r.IssuedAt).ThenBy(r => r.Id)
                .Select(r => new SurveyUploadStepDto(
                    r.StepId, r.Status, r.Attempt, r.IssuedAt, r.FinishedAt, r.Seconds, r.Tool, r.ToolVersion, r.ErrorCode))
                .ToListAsync(ct);
    }
}
