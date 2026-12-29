// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Json;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Infrastructure.Pipelines;

/// <summary>Queues builds of a pipeline project; the one way a run is started.</summary>
public static class PipelineBuilds
{
    /// <summary>Whether the project has a run that has not ended; a project builds one commit at a time.</summary>
    public static Task<bool> BusyAsync(SilexGisDbContext db, Guid projectId, CancellationToken ct) =>
        db.PipelineRuns.AnyAsync(
            r => r.PipelineProjectId == projectId && (r.Status == PipelineStatus.Queued || r.Status == PipelineStatus.Running),
            ct);

    /// <summary>
    /// The project's latest build: the one made last, in the order its builds are listed and kept,
    /// of those that are not trials. Only this one can be run again; null when it has none. A trial
    /// tries a scale, or a survey joined, on a commit and makes no version, so it never stands for
    /// the repository: the build before it stays the one to run again.
    /// </summary>
    public static Task<Guid?> LatestRunIdAsync(SilexGisDbContext db, Guid projectId, CancellationToken ct) =>
        db.PipelineRuns.AsNoTracking()
            .Where(r => r.PipelineProjectId == projectId)
            .Where(PipelineRun.IsOrdinary)
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.Id)
            .Select(r => (Guid?)r.Id)
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// Whether a save failed because the project already has a build that has not ended: the
    /// database's guard behind <see cref="BusyAsync"/>, for two callers that both found it idle.
    /// </summary>
    public static bool IsAlreadyBuilding(Exception e) =>
        e is DbUpdateException { InnerException: PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "ux_pipeline_runs_one_active",
        } };

    /// <summary>
    /// Whether a save failed because a row it names went meanwhile: the build it runs again, pruned
    /// by retention, or its project, unlinked, between the read that found it and the save.
    /// </summary>
    public static bool IsGoneMeanwhile(Exception e) =>
        e is DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } };

    /// <summary>
    /// Adds a queued run that the step engine builds, for the caller to save in one transaction:
    /// the run, its fetch step and the job that runs the fetch. The plan is made once the fetch has
    /// read the commit's pipeline file.
    /// </summary>
    /// <param name="commit">The commit wanted, or null for the branch's head when the fetch runs.</param>
    /// <param name="retryOf">The ended run this one retries, if it is a retry.</param>
    /// <param name="retryFrom">The step the retry starts again from: it and everything after it take no earlier result.</param>
    /// <param name="trialScale">For a trial build, the scale it draws at in place of its definition's; it makes no version.</param>
    /// <param name="join">For the trial build of a join, the join, whose kept set of changed files is put into the commit; it makes no version.</param>
    public static PipelineRun Queue(
        SilexGisDbContext db,
        PipelineProject project,
        PipelineTrigger trigger,
        string? commit,
        Guid? requestedBy,
        TimeProvider clock,
        Guid? retryOf = null,
        string? retryFrom = null,
        int? trialScale = null,
        PipelineJoin? join = null)
    {
        var fetchType = PipelineSteps.Find(PipelineSteps.GitFetch)
            ?? throw new InvalidOperationException("The fetch step type is not in the catalogue.");
        var reference = GitRemote.RefOf(project.Branch);
        var run = new PipelineRun
        {
            PipelineProjectId = project.Id,
            Trigger = trigger,
            Ref = reference,
            CommitSha = commit,
            RequestedBy = requestedBy,
            RetryOfRunId = retryOf,
            RetryFromStep = retryFrom,
            TrialScale = trialScale,
            TraceParent = PipelineTelemetry.Asked(trigger, trialScale is not null || join is not null),
            JoinTrial = join is not null,
            JoinId = join?.Id,
            JoinChangeSet = join?.ChangeSetSha256,
        };
        var fetch = new PipelineStepRun
        {
            PipelineRunId = run.Id,
            StepId = PipelineEngine.FetchStepId,
            StepType = StepTypeName.Of(fetchType),
            Position = 0,
            Placement = fetchType.Placement,
            ResourceClass = fetchType.ResourceClass,
            TimeoutSeconds = (int)fetchType.DefaultTimeout.TotalSeconds,
            Cancellable = fetchType.Cancellable,
            ParamsHash = CanonicalJson.Hash(JsonSerializer.SerializeToElement(
                new Dictionary<string, string?> { ["ref"] = reference, ["commit"] = commit })),
            EnqueuedAt = clock.GetUtcNow(),
        };
        db.PipelineRuns.Add(run);
        db.PipelineStepRuns.Add(fetch);
        db.ProcessingJobs.Add(PipelineEngine.StepJob(fetch.Id));
        return run;
    }
}
