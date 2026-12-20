// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>The payload of a <c>pipeline-release-followup</c> job.</summary>
public sealed record ReleaseFollowUpPayload(Guid ReleaseId);

/// <summary>
/// What follows a build that ended with a release: one job, which decides whether the release is
/// published automatically and who is told of it.
/// </summary>
public static class ReleaseFollowUps
{
    /// <summary>
    /// Adds the follow-up job of a build that succeeded with a release to the context, so it is
    /// committed with the build's end or not at all. Nothing for any other build.
    /// </summary>
    public static void Queue(SilexGisDbContext db, PipelineRun run)
    {
        if (run.Status != PipelineStatus.Succeeded || run.ReleaseId is not { } release)
        {
            return;
        }

        db.ProcessingJobs.Add(Job(release));
    }

    /// <summary>
    /// Adds the follow-up job of <paramref name="releaseId"/> to the context once more — for a release
    /// that waited behind a publication that has now ended — unless one is already queued for it.
    /// The caller saves.
    /// </summary>
    public static async Task QueueReleaseAsync(SilexGisDbContext db, Guid releaseId, CancellationToken ct)
    {
        var job = Job(releaseId);
        if (await db.ProcessingJobs.AnyAsync(
                j => j.Kind == job.Kind && j.Status == ProcessingJobStatus.Queued && EF.Functions.JsonContains(j.Payload, job.Payload), ct)
            || db.ProcessingJobs.Local.Any(j => j.Kind == job.Kind && j.Payload == job.Payload && j.Id == 0))
        {
            return;
        }

        db.ProcessingJobs.Add(job);
    }

    private static ProcessingJob Job(Guid releaseId) => new()
    {
        Kind = ProcessingJobKinds.PipelineReleaseFollowUp,
        Payload = JsonSerializer.Serialize(new ReleaseFollowUpPayload(releaseId), JsonSerializerOptions.Web),
    };
}
