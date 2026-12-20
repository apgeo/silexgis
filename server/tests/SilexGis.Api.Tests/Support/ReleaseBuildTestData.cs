// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// The build a made-up release would have come from: an ended run of the link naming the release,
/// with a compile step per target whose artefact rows name every file of the release's manifest by
/// hash — so the build store keeps the files and the release has them, as one a real build recorded would.
/// </summary>
public static class ReleaseBuildTestData
{
    /// <summary>
    /// A succeeded build of <paramref name="release"/>'s link that recorded it — or, with
    /// <paramref name="recorded"/> false, a later build that reused it — naming each of its files.
    /// </summary>
    public static async Task<PipelineRun> BuildOfAsync(
        SilexGisDbContext db, PipelineRelease release, bool recorded = true, DateTimeOffset? createdAt = null, bool kept = false)
    {
        var at = createdAt ?? DateTimeOffset.UtcNow;
        var run = new PipelineRun
        {
            PipelineProjectId = release.PipelineProjectId,
            Trigger = PipelineTrigger.Manual,
            Ref = release.SourceRef,
            CommitSha = release.CommitSha,
            Status = PipelineStatus.Succeeded,
            ReleaseId = release.Id,
            CoveredCaves = release.CoveredCaves,
            StartedAt = at,
            FinishedAt = at,
            KeptAt = kept ? at : null,
        };
        db.PipelineRuns.Add(run);
        var files = await db.PipelineReleaseOutputs.AsNoTracking().Where(o => o.PipelineReleaseId == release.Id).ToListAsync();
        var steps = new Dictionary<string, PipelineStepRun>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            // One compile per target, as a build of several targets has.
            if (!steps.TryGetValue(file.TargetId, out var step))
            {
                steps[file.TargetId] = step = new PipelineStepRun
                {
                    PipelineRunId = run.Id,
                    StepId = PipelinePlanner.CompileStepPrefix + file.TargetId,
                    StepType = PipelineSteps.TherionCompile,
                    TargetId = file.TargetId,
                    Status = PipelineStatus.Succeeded,
                };
                db.PipelineStepRuns.Add(step);
            }

            db.PipelineArtefacts.Add(new PipelineArtefact
            {
                PipelineRunId = run.Id,
                PipelineStepRunId = step.Id,
                Port = "outputs",
                Kind = ArtefactKinds.TherionOutput,
                Path = $"files/{file.OutputId}/{file.Path}",
                Sha256 = file.Sha256,
                SizeBytes = file.SizeBytes,
                TargetId = file.TargetId,
                OutputId = file.OutputId,
            });
        }

        if (recorded)
        {
            var tracked = await db.PipelineReleases.SingleAsync(r => r.Id == release.Id);
            tracked.RunId = run.Id;
            release.RunId = run.Id;
        }

        await db.SaveChangesAsync();
        if (createdAt is not null)
        {
            // The context stamps the creation time when it saves; the order of builds is by it.
            await db.PipelineRuns.Where(r => r.Id == run.Id).ExecuteUpdateAsync(x => x.SetProperty(r => r.CreatedAt, at));
        }

        return run;
    }
}
