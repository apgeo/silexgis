// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>The builds a join is looked at with: the project without it, and its own newest trial.</summary>
public sealed class PipelineJoinBuilds(SilexGisDbContext db, PipelineJoinRights rights)
{
    /// <summary>
    /// The build that stands for the project before the join: the newest successful ordinary build of
    /// the join's commit, else — unless <paramref name="sameCommitOnly"/> — of any commit of the same
    /// repository and branch. Null when there is none, and when the one there is covered a cave the
    /// account cannot place.
    /// </summary>
    public async Task<PipelineRun?> BeforeAsync(AccessContext ctx, PipelineProject project, PipelineJoin join, bool sameCommitOnly, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(join);
        var ended = db.PipelineRuns.AsNoTracking()
            .Where(r => r.PipelineProjectId == project.Id && r.Status == PipelineStatus.Succeeded && r.Ref == join.BaseRef)
            .Where(PipelineRun.IsOrdinary);
        if (project.SourceChangedAt is { } changed)
        {
            ended = ended.Where(r => r.CreatedAt >= changed);
        }

        var run = join.BaseSha is not { } commit
            ? null
            : await Newest(ended.Where(r => r.CommitSha == commit)).FirstOrDefaultAsync(ct);
        if (run is null && !sameCommitOnly)
        {
            run = await Newest(ended).FirstOrDefaultAsync(ct);
        }

        return run is not null && await PlacesRunAsync(ctx, project, run, ct) ? run : null;
    }

    /// <summary>The join's newest trial build, whatever became of it; null when none was made.</summary>
    public async Task<PipelineRun?> TrialAsync(AccessContext ctx, PipelineProject project, PipelineJoin join, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(join);
        var run = await Newest(db.PipelineRuns.AsNoTracking().Where(r => r.JoinId == join.Id && r.JoinTrial)).FirstOrDefaultAsync(ct);
        return run is not null && await PlacesRunAsync(ctx, project, run, ct) ? run : null;
    }

    /// <summary>The file that holds a build's model of one target — of any, when none is named — in the form the viewers read best; null when it made none.</summary>
    public async Task<PipelineArtefact?> ModelOfAsync(Guid runId, string? target, CancellationToken ct)
    {
        var models = await db.PipelineArtefacts.AsNoTracking()
            .Where(a => a.PipelineRunId == runId && a.Kind == ArtefactKinds.TherionOutput
                && (a.Path.EndsWith(".lox") || a.Path.EndsWith(".3d")))
            .ToListAsync(ct);
        return models
            .Where(m => target is null || m.TargetId is null || m.TargetId == target)
            .OrderBy(m => m.Path.EndsWith(".lox", StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(m => m.Path, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    /// <summary>Whether the files kept for the join are those of its present request.</summary>
    public static bool HasChanges(PipelineJoin join)
    {
        ArgumentNullException.ThrowIfNull(join);
        return join is { State: PipelineJoinState.Checked, ChangeSetSha256: not null } && join.ChangeSetRevision == join.Revision;
    }

    /// <summary>Whether a trial build was made with the files as they are now.</summary>
    public static bool IsCurrent(PipelineJoin join, PipelineRun trial)
    {
        ArgumentNullException.ThrowIfNull(trial);
        return HasChanges(join) && trial.CommitSha == join.BaseSha && trial.JoinChangeSet == join.ChangeSetSha256;
    }

    private static IQueryable<PipelineRun> Newest(IQueryable<PipelineRun> runs) =>
        runs.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id);

    /// <summary>A build is seen by whoever places every cave it was planned for, not only those the link covers now.</summary>
    private async Task<bool> PlacesRunAsync(AccessContext ctx, PipelineProject project, PipelineRun run, CancellationToken ct)
    {
        foreach (var cave in PipelineCaves.Beyond(await PipelineCaves.CoveredAsync(db, project, ct), run.CoveredCaves))
        {
            if (!await rights.PlacesAsync(ctx, cave, ct))
            {
                return false;
            }
        }

        return true;
    }
}
