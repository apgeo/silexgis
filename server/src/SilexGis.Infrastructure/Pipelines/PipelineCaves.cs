// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines;

/// <summary>
/// The caves a linked repository covers: the one list every question about a link, its builds and
/// its files asks the floor of, and the one answer to which cave a target writes.
/// </summary>
/// <remarks>
/// <para>
/// A link covers its own cave and every cave one of its targets is bound to. A Therion project
/// holds the fixed points of each, and a build's log and files can quote any of them, so whoever
/// opens the link, a build or a file must be able to place every one exactly — a person who places
/// one and not another is told there is nothing there.
/// </para>
/// <para>
/// A build is held as well to the caves the link covered when it was planned, for good: unbinding a
/// target later does not open the build to people who cannot place the cave it was bound to then.
/// An id that no longer names any cave — the cave was purged for good — is passed over, since
/// nobody can place it and holding the build to it would close it to everybody.
/// </para>
/// </remarks>
public static class PipelineCaves
{
    /// <summary>The link's own cave first, then each cave a target is bound to, each once.</summary>
    public static async Task<IReadOnlyList<Guid>> CoveredAsync(SilexGisDbContext db, PipelineProject project, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        var bound = await db.PipelineProjectTargets.AsNoTracking()
            .Where(t => t.PipelineProjectId == project.Id && t.CaveFeatureId != null)
            .OrderBy(t => t.TargetId)
            .Select(t => t.CaveFeatureId!.Value)
            .ToListAsync(ct);
        return [.. new[] { project.CaveFeatureId }.Concat(bound).Distinct()];
    }

    /// <summary>
    /// <see cref="CoveredAsync(SilexGisDbContext, PipelineProject, CancellationToken)"/>, then the
    /// caves the build was planned for that the link no longer covers and that still exist.
    /// </summary>
    public static Task<IReadOnlyList<Guid>> CoveredAsync(
        SilexGisDbContext db, PipelineProject project, PipelineRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        return CoveredAsync(db, project, run.CoveredCaves, ct);
    }

    /// <summary>
    /// The link's caves together with a build's own list, given as it is stored — for a caller that
    /// read the list without loading the build.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> CoveredAsync(
        SilexGisDbContext db, PipelineProject project, IReadOnlyCollection<Guid>? planned, CancellationToken ct)
    {
        var now = await CoveredAsync(db, project, ct);
        var more = (planned ?? []).Where(id => !now.Contains(id)).Distinct().ToArray();
        if (more.Length == 0)
        {
            return now;
        }

        // Asked past the filters: a cave in the bin is still a cave, and a build of one stays closed
        // to whoever cannot place it; only a cave gone for good is left out.
        var existing = await db.Features.IgnoreQueryFilters().AsNoTracking()
            .Where(f => more.Contains(f.Id))
            .Select(f => f.Id)
            .ToListAsync(ct);
        return [.. now, .. more.Where(existing.Contains)];
    }

    /// <summary>The cave <paramref name="targetId"/> writes now; null when the cave it was bound to is gone.</summary>
    public static async Task<Guid?> CaveOfTargetAsync(
        SilexGisDbContext db, PipelineProject project, string targetId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        var binding = await db.PipelineProjectTargets.AsNoTracking()
            .Where(t => t.PipelineProjectId == project.Id && t.TargetId == targetId)
            .Select(t => new { t.CaveFeatureId })
            .FirstOrDefaultAsync(ct);
        return binding is null ? project.CaveFeatureId : binding.CaveFeatureId;
    }
}
