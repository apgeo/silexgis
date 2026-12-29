// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Stages;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Releases;

/// <summary>Where the releases of a link have been, and what keeps one from being published.</summary>
/// <remarks>
/// A release is held to the stages of the definition it was built by, kept on its row: changing the
/// pipeline file changes what the next release is asked, never what an older one was. A release
/// built before the file had stages is asked nothing.
/// </remarks>
public static class ReleaseStages
{
    /// <summary>The stages <paramref name="releaseId"/> has ever been put on.</summary>
    public static async Task<IReadOnlySet<string>> BeenAsync(SilexGisDbContext db, Guid releaseId, CancellationToken ct) =>
        (await db.PipelineStageMoves.AsNoTracking()
            .Where(m => m.PipelineReleaseId == releaseId)
            .Select(m => m.Name)
            .Distinct()
            .ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// What keeps <paramref name="release"/> from being published by the conditions its own
    /// definition put on publishing; null when nothing does.
    /// </summary>
    /// <remarks>
    /// A release that was published before may be published again whatever its conditions: going back
    /// to what the cave showed must never wait on a stage.
    /// </remarks>
    public static async Task<StageRefusal?> LiveRefusalAsync(SilexGisDbContext db, PipelineRelease release, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(release);
        var live = StageRules.Read(release.Stages).FirstOrDefault(s => s.Id == StageRules.Live);
        if (live is null)
        {
            return null;
        }

        var refusal = StageRules.Refusal(live, release.Checks, await BeenAsync(db, release.Id, ct));
        return refusal is not null
            && await db.PipelinePublications.AsNoTracking().AnyAsync(
                p => p.PipelineReleaseId == release.Id && p.Status == PipelinePublicationStatus.Applied, ct)
                ? null
                : refusal;
    }

    /// <summary>Per stage of the link, its newest move.</summary>
    public static async Task<IReadOnlyDictionary<string, PipelineStageMove>> NewestMovesAsync(
        SilexGisDbContext db, Guid projectId, CancellationToken ct)
    {
        var newest = await db.PipelineStageMoves.AsNoTracking()
            .Where(m => m.PipelineProjectId == projectId)
            .GroupBy(m => m.Name)
            .Select(g => g.Max(m => m.CreatedAt))
            .ToListAsync(ct);
        var moves = await db.PipelineStageMoves.AsNoTracking()
            .Where(m => m.PipelineProjectId == projectId && newest.Contains(m.CreatedAt))
            .OrderBy(m => m.CreatedAt).ThenBy(m => m.Id)
            .ToListAsync(ct);
        var points = new Dictionary<string, PipelineStageMove>(StringComparer.Ordinal);
        foreach (var move in moves)
        {
            points[move.Name] = move;
        }

        return points;
    }
}
