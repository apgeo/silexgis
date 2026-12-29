// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Joins;
using Joins = SilexGis.Infrastructure.Pipelines.Joins.PipelineJoins;

namespace SilexGis.Api.Features.PipelineJoins;

/// <summary>
/// A join as its maker is answered it, with what they may do with it now. Every name of a file the
/// answer holds is of the repository or of the survey, which its maker may read both; no answer holds
/// a coordinate but the ones its maker typed into the request.
/// </summary>
internal sealed class PipelineJoinMapping(SilexGisDbContext db, PipelineJoinBuilds builds, StepRouter router)
{
    public async Task<PipelineJoinDto> ToDtoAsync(AccessContext ctx, OwnJoin own, CancellationToken ct)
    {
        var (join, project, upload) = own;
        var summary = JoinSummary.Parse(join.Summary);
        var before = await builds.BeforeAsync(ctx, project, join, sameCommitOnly: false, ct);
        var trial = await builds.TrialAsync(ctx, project, join, ct);
        var beforeModel = before is null ? null : await builds.ModelOfAsync(before.Id, summary.Reading?.Target, ct);
        var trialModel = trial is null ? null : await builds.ModelOfAsync(trial.Id, summary.Reading?.Target, ct);
        var cannotTry = await CannotTryAsync(own, ct);
        return new PipelineJoinDto(
            join.Id,
            project.Id,
            project.Name,
            project.Branch,
            upload.Id,
            upload.SurveyTitle,
            upload.CaveFeatureId,
            join.State,
            join.ErrorCode,
            join.BaseSha,
            Moved(join, project, before),
            join.Revision,
            JoinRequest.Parse(join.Request),
            summary.Reading,
            summary.Check,
            summary.Check?.Revision == join.Revision,
            before is null
                ? null
                : new PipelineJoinBuildDto(before.Id, before.CommitSha, before.CommitSha == join.BaseSha, beforeModel?.Id, NameOf(beforeModel)),
            trial is null
                ? null
                : new PipelineJoinTrialDto(
                    trial.Id, trial.Status, trial.ErrorCode, PipelineJoinBuilds.IsCurrent(join, trial), trial.CreatedAt, trial.FinishedAt, trialModel?.Id, NameOf(trialModel)),
            cannotTry is null,
            cannotTry,
            PipelineJoinBuilds.HasChanges(join) && !RepositoryChanged(join, project),
            join.AskedAt + Joins.RefreshInterval,
            join.CreatedAt,
            join.ExpiresAt);
    }

    public static PipelineJoinStationDto ToDto(PipelineJoinStation station)
    {
        ArgumentNullException.ThrowIfNull(station);
        var at = station.Name.IndexOf('@', StringComparison.Ordinal);
        return new PipelineJoinStationDto(
            station.Name,
            at < 0 ? station.Name : station.Name[..at],
            at < 0 ? string.Empty : station.Name[(at + 1)..],
            station.Path,
            station.File,
            station.Hint);
    }

    /// <summary>Why no trial of the join can be started now, as a code; null when one can.</summary>
    public async Task<string?> CannotTryAsync(OwnJoin own, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(own);
        var (join, project, _) = own;
        if (!PipelineJoinBuilds.HasChanges(join))
        {
            return NoChangesCode(join);
        }

        if (RepositoryChanged(join, project))
        {
            return PipelineJoinEndpoints.RepositoryChangedCode;
        }

        if (await PipelineBuilds.BusyAsync(db, project.Id, ct))
        {
            return PipelineJoinEndpoints.BusyCode;
        }

        var (available, confined, _) = await router.CompileStateAsync(project.Id, ct);
        return available && confined ? null : PipelineJoinEndpoints.TrialNeedsCompilerCode;
    }

    /// <summary>
    /// Whether the link names another repository or another branch than the one the join was read from:
    /// a trial would fetch the join's commit from there, and its files would be put into the wrong place.
    /// </summary>
    public static bool RepositoryChanged(PipelineJoin join, PipelineProject project)
    {
        ArgumentNullException.ThrowIfNull(join);
        ArgumentNullException.ThrowIfNull(project);
        return join.BaseRef != GitRemote.RefOf(project.Branch) || project.SourceChangedAt > join.PreparedAt;
    }

    /// <summary>Why the join has no changed files of its present request.</summary>
    public static string NoChangesCode(PipelineJoin join)
    {
        ArgumentNullException.ThrowIfNull(join);
        return !Joins.IsRead(join) ? PipelineJoinEndpoints.NotReadyCode
            : join.State == PipelineJoinState.Checked && JoinSummary.Parse(join.Summary).Check is { Stopped: true } ? PipelineJoinEndpoints.StoppedCode
            : PipelineJoinEndpoints.NotCheckedCode;
    }

    /// <summary>
    /// Whether the branch is known to have moved since the join read it: by the last look at the
    /// branch, or by a newer build. Nothing is asked of the repository's host for it.
    /// </summary>
    private static bool Moved(PipelineJoin join, PipelineProject project, PipelineRun? before) =>
        join.BaseSha is { } commit
        && (RepositoryChanged(join, project)
            || (project.LastSeenCommit is { } seen && seen != commit && project.LastPolledAt > join.PreparedAt)
            || (before is not null && before.CommitSha is { } built && built != commit && before.CreatedAt > join.PreparedAt));

    private static string? NameOf(PipelineArtefact? artefact) => artefact is null ? null : artefact.Path[(artefact.Path.LastIndexOf('/') + 1)..];
}
