// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Linq.Expressions;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Scans;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Common;

/// <summary>What came of asking for a comparison.</summary>
/// <param name="Row">The comparison, waiting or under way; null when it could not be, or no longer, asked for.</param>
/// <param name="OutlineId">The outline of the scan it is made from; null while the scan is being prepared.</param>
/// <param name="Problem">What stands in the way; null together with <paramref name="Row"/> when one of the two is gone.</param>
internal sealed record AskedComparison(ScanComparisonRow? Row, Guid? OutlineId, ProblemHttpResult? Problem);

/// <summary>
/// Asking how far apart a scan and a survey are, the same whether the survey is a line plot of the
/// cave or what a build of a linked repository made.
/// </summary>
/// <remarks>
/// <para>
/// It asks nothing about the caller: the first time it starts the scan's processing, so every route
/// that comes here has decided first that the caller sees the scan and may write its cave.
/// </para>
/// <para>
/// The first comparison of a scan needs its outline, which the scan's own run makes: the run is asked
/// to go on one step further, as it is for a surface, and what it made before is kept. The comparison
/// waits as pending until the end of that run queues it, or says that no outline came of it.
/// </para>
/// </remarks>
internal static class ScanComparisonRequests
{
    /// <summary>The scan has to be prepared first, and no worker that can do it is running.</summary>
    public const string WorkerUnavailableCode = "scan_comparison.worker_unavailable";

    /// <summary>A step of the scan's processing is being done on another computer, which preparing it would call off.</summary>
    public const string AwaitingExternalCode = "scan_comparison.awaiting_external";

    /// <summary>The code every route answers with that would start a run beside another of the same upload.</summary>
    private const string RunInProgressCode = "survey_upload.run_in_progress";

    /// <summary>How often the scan's run is looked at when it moves on under the look.</summary>
    private const int PrepareAttempts = 4;

    /// <summary>Asks for the comparison of <paramref name="scan"/> with one survey, or finds the one under way.</summary>
    /// <param name="db">The database.</param>
    /// <param name="scan">The scan.</param>
    /// <param name="ofSurvey">Which of the scan's comparisons is with this survey.</param>
    /// <param name="name">Writes the survey on a new comparison.</param>
    /// <param name="inputs">What a comparison made with this outline would be of (<c>ScanComparisons.InputsHash</c>).</param>
    /// <param name="askedBy">The caller.</param>
    /// <param name="schemas">What a recipe is checked against.</param>
    /// <param name="worker">The scans worker.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="ct">The caller's giving up.</param>
    public static async Task<AskedComparison> AskAsync(
        SilexGisDbContext db,
        SurveyModel scan,
        Expression<Func<ScanComparisonRow, bool>> ofSurvey,
        Action<ScanComparisonRow> name,
        Func<Guid, string> inputs,
        Guid askedBy,
        ITypedPropertiesValidator schemas,
        ScanWorkerHandoff worker,
        TimeProvider clock,
        CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        ScanArtifact? outline;
        for (var attempt = 1; ; attempt++)
        {
            outline = await ScanComparisons.OutlineAsync(db, scan, ct);
            if (outline is not null)
            {
                break;
            }

            var (prepared, problem) = await PrepareAsync(db, scan.SurveyUploadId, schemas, worker, ct);
            if (problem is not null)
            {
                return new AskedComparison(null, null, problem);
            }

            if (prepared)
            {
                break;
            }

            // The scan's run began or ended while this looked at it, or somebody else has just asked
            // for the same: looked at again, there is an outline, or a run that makes one.
            if (attempt == PrepareAttempts)
            {
                return new AskedComparison(null, null, InProgress());
            }
        }

        var row = await db.ScanComparisons.Where(c => c.ScanModelId == scan.Id).FirstOrDefaultAsync(ofSurvey, ct);
        if (row is not null && !await HoldAsync(db, row, ct))
        {
            // One nobody had asked for, dropped since for a newer release's.
            db.Entry(row).State = EntityState.Detached;
            row = null;
        }

        if (row is not null)
        {
            // Queued by itself for a new release, it would go on waiting behind everybody's jobs.
            await ScanComparisons.BringForwardAsync(db, row.Id, ct);
        }

        if (row is null)
        {
            row = new ScanComparisonRow { CaveFeatureId = scan.CaveFeatureId, ScanModelId = scan.Id };
            name(row);
            db.ScanComparisons.Add(row);
        }
        else if (outline is not null && await IsUnderWayAsync(db, row, inputs(outline.Id), askedBy, ct))
        {
            await transaction.CommitAsync(ct);
            return new AskedComparison(row, outline.Id, null);
        }

        row.Status = ScanComparisonStatus.Pending;
        row.ErrorCode = null;
        row.RequestedBy = askedBy;
        row.CreatedAt = clock.GetUtcNow();
        if (outline is not null)
        {
            ScanComparisons.Queue(db, row.Id, asked: true);
        }

        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Somebody asked for the same at the same moment: theirs is the one both get.
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            row = await db.ScanComparisons.AsNoTracking().Where(c => c.ScanModelId == scan.Id).FirstOrDefaultAsync(ofSurvey, ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            // The scan or the survey has just been deleted.
            row = null;
        }

        return new AskedComparison(row, row is null ? null : outline?.Id, null);
    }

    /// <summary>
    /// Takes the row, so that of two who ask at once the second sees what the first one wrote, and reads
    /// it anew; false when it is no longer there.
    /// </summary>
    private static async Task<bool> HoldAsync(SilexGisDbContext db, ScanComparisonRow row, CancellationToken ct)
    {
        if (await db.ScanComparisons.Where(c => c.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, c => c.Status), ct) == 0)
        {
            return false;
        }

        await db.Entry(row).ReloadAsync(ct);
        return true;
    }

    /// <summary>
    /// Whether a job of this comparison waits, or runs on just what it would be asked for now. Each
    /// press of the button would otherwise be a job, and they stand in the queue everybody's jobs
    /// stand in. The caller holds the row.
    /// </summary>
    private static async Task<bool> IsUnderWayAsync(
        SilexGisDbContext db, ScanComparisonRow row, string inputs, Guid askedBy, CancellationToken ct)
    {
        var jobs = (await ScanComparisons.JobsAsync(db, ct))[row.Id].ToList();
        if (jobs.Contains(ProcessingJobStatus.Queued))
        {
            // One of what it was before may have ended while this one waits: it is waited for all the same.
            row.Status = ScanComparisonStatus.Pending;
            row.RequestedBy ??= askedBy;
            await db.SaveChangesAsync(ct);
            return true;
        }

        return jobs.Contains(ProcessingJobStatus.Running) && row.Status == ScanComparisonStatus.Running && row.RunningOf == inputs;
    }

    /// <summary>
    /// Has the scan's own run make its outline, or finds that a run already under way will. Answers
    /// what stands in the way, having written nothing; or neither, when the run moved on meanwhile.
    /// </summary>
    private static async Task<(bool Prepared, ProblemHttpResult? Problem)> PrepareAsync(
        SilexGisDbContext db, Guid? uploadId, ITypedPropertiesValidator schemas, ScanWorkerHandoff worker, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var upload = await db.SurveyUploads.FirstOrDefaultAsync(u => u.Id == uploadId, ct);
        if (upload is null || !ScanOrigins.IsScan(upload.Source))
        {
            return (false, ApiProblems.Conflict(
                ScanComparisonRefusals.OutlineMissing, "The scan's original is no longer here, so it cannot be prepared for comparing."));
        }

        if (upload.Status is SurveyUploadStatus.Queued or SurveyUploadStatus.Running)
        {
            // Held, so that the run does not end between this look and the row that waits for it.
            return ScanComparisons.IsBeingPrepared(upload)
                ? (await SurveyUploadWrites.HoldAsync(db, upload.Id, upload.Status, ct), null)
                : (false, InProgress());
        }

        if (upload.Stage == SurveyUploadStage.AwaitingExternal)
        {
            // A run of its own would end the wait, and with it the offer of the files somebody may be
            // working on elsewhere.
            return (false, ApiProblems.Conflict(
                AwaitingExternalCode, "A step of this scan's processing is being done on another computer. Send its files back first, then compare."));
        }

        if (!worker.Enabled || worker.ReadCapabilities()?.Find(PointCloudOutlineStep.StepId) is null)
        {
            return (false, ApiProblems.Conflict(
                WorkerUnavailableCode, "The scan has to be prepared for comparing first, and no processing worker that can do it is running on this server."));
        }

        var recipe = ScanRecipes.FromOptionsJson(upload.Options)
            ?? (upload.Source == SurveyOrigin.Mandeye
                ? PointCloudRecipes.ForRecording(schemas, null, null, null, out _)!
                : PointCloudRecipes.Default(schemas));
        if (!await SurveyUploadWrites.ClearRunAsync(db, upload.Id, ct))
        {
            return (false, null);
        }

        upload.Options = ScanRecipes.ToOptionsJson(PointCloudRecipes.WithOutline(recipe));
        upload.Status = SurveyUploadStatus.Queued;
        SurveyUploadRunQueue.Add(db, upload);
        return (true, null);
    }

    private static ProblemHttpResult InProgress() =>
        ApiProblems.Conflict(RunInProgressCode, "This scan's processing is already queued or running. Ask again when it has ended.");
}
