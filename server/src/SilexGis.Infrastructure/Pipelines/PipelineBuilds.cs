// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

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
    /// Adds a queued run of the project's branch and the job that starts it, for the caller to
    /// save. <paramref name="commit"/> is the head the watch saw, or null for a build somebody
    /// asked for, which reads the head when it starts.
    /// </summary>
    public static PipelineRun Queue(SilexGisDbContext db, PipelineProject project, PipelineTrigger trigger, string? commit, Guid? requestedBy)
    {
        var run = new PipelineRun
        {
            PipelineProjectId = project.Id,
            Trigger = trigger,
            Ref = GitRemote.RefOf(project.Branch),
            CommitSha = commit,
            RequestedBy = requestedBy,
        };
        db.PipelineRuns.Add(run);
        db.ProcessingJobs.Add(new ProcessingJob
        {
            Kind = ProcessingJobKinds.PipelineRun,
            Payload = JsonSerializer.Serialize(new PipelineRunPayload(run.Id), JsonSerializerOptions.Web),
        });
        return run;
    }
}
