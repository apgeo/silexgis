// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines;

/// <summary>
/// Writes a run's compile and ingest steps from the survey upload that carries them out, when
/// that upload's run starts and when it ends — including a rerun asked for from the upload's own
/// page, which counts as another attempt of the same steps.
/// </summary>
/// <remarks>
/// Changes are added to the caller's context and saved with what the caller saves, so a run never
/// says more than the upload it reports on.
/// </remarks>
public static class PipelineRunProgress
{
    public static async Task UploadStartedAsync(SilexGisDbContext db, Guid uploadId, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var run in await db.PipelineRuns.Where(r => r.SurveyUploadId == uploadId).ToListAsync(ct))
        {
            var steps = await StepsAsync(db, run.Id, ct);
            run.Status = PipelineStatus.Running;
            run.ErrorCode = null;
            run.ErrorMessage = null;
            run.FinishedAt = null;
            if (steps.TryGetValue(RunPlan.CompileStep, out var compile))
            {
                compile.Status = PipelineStatus.Running;
                compile.Attempt++;
                compile.StartedAt = now;
                compile.FinishedAt = null;
                compile.ErrorCode = null;
                compile.ExitCode = null;
            }

            if (steps.TryGetValue(RunPlan.IngestStep, out var ingest))
            {
                ingest.Status = PipelineStatus.Queued;
                ingest.StartedAt = null;
                ingest.FinishedAt = null;
                ingest.ErrorCode = null;
            }
        }
    }

    /// <summary>The run's steps and verdict, from where the upload's run ended.</summary>
    public static async Task UploadEndedAsync(SilexGisDbContext db, Guid uploadId, DateTimeOffset now, CancellationToken ct)
    {
        var upload = await db.SurveyUploads.AsNoTracking()
            .Where(u => u.Id == uploadId)
            .Select(u => new { u.Status, u.Stage, u.ErrorCode, u.ErrorMessage, u.CompilerVersion })
            .FirstOrDefaultAsync(ct);
        if (upload is null)
        {
            return;
        }

        var succeeded = upload.Status == SurveyUploadStatus.Succeeded;
        var failedBeforeStore = !succeeded && upload.Stage is null or < SurveyUploadStage.Store;

        // A build on a server with no compiler is archived and ends before compiling, as an
        // upload does; its steps say they did not run rather than that they did.
        var notCompiled = succeeded && upload.Stage is < SurveyUploadStage.Compile;
        foreach (var run in await db.PipelineRuns.Where(r => r.SurveyUploadId == uploadId).ToListAsync(ct))
        {
            var steps = await StepsAsync(db, run.Id, ct);
            run.Status = succeeded ? PipelineStatus.Succeeded : PipelineStatus.Failed;
            run.ErrorCode = succeeded ? null : upload.ErrorCode;
            run.ErrorMessage = succeeded ? null : Clipped(upload.ErrorMessage);
            run.FinishedAt = now;

            if (steps.TryGetValue(RunPlan.CompileStep, out var compile))
            {
                compile.Status = notCompiled ? PipelineStatus.Skipped
                    : failedBeforeStore ? PipelineStatus.Failed
                    : PipelineStatus.Succeeded;
                compile.ErrorCode = failedBeforeStore ? upload.ErrorCode : null;
                compile.ToolVersion = upload.CompilerVersion;
                compile.StartedAt ??= now;
                compile.FinishedAt = now;
            }

            if (steps.TryGetValue(RunPlan.IngestStep, out var ingest))
            {
                ingest.Status = notCompiled || failedBeforeStore ? PipelineStatus.Skipped
                    : succeeded ? PipelineStatus.Succeeded
                    : PipelineStatus.Failed;
                ingest.ErrorCode = succeeded || failedBeforeStore ? null : upload.ErrorCode;
                if (!failedBeforeStore && !notCompiled)
                {
                    ingest.Attempt++;
                    ingest.StartedAt ??= now;
                    ingest.FinishedAt = now;
                }
            }
        }
    }

    private static async Task<Dictionary<string, PipelineStepRun>> StepsAsync(SilexGisDbContext db, Guid runId, CancellationToken ct) =>
        await db.PipelineStepRuns.Where(s => s.PipelineRunId == runId).ToDictionaryAsync(s => s.StepId, StringComparer.Ordinal, ct);

    private static string? Clipped(string? message) =>
        message is { Length: > Persistence.Configurations.PipelineRunConfiguration.MessageLength }
            ? message[..Persistence.Configurations.PipelineRunConfiguration.MessageLength]
            : message;
}
