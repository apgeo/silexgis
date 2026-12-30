// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Scans;

namespace SilexGis.Infrastructure.Pipelines.Releases;

/// <summary>
/// Has the survey of a release measured against the scans its link names, once for each scan and
/// target.
/// </summary>
/// <remarks>
/// <para>
/// A scan is not the truth and a difference is only shown: nothing here answers anything a build or
/// a publication waits for. It runs after what follows a release was decided and saved, and whatever
/// goes wrong in it is a line in the log and nothing more.
/// </para>
/// <para>
/// It never has a scan prepared for comparing. That is minutes of the scans worker, and whoever may
/// push could otherwise start it on any scan of the caves; the comparison then says that the scan is
/// not prepared, and a person has it done.
/// </para>
/// </remarks>
public sealed class ReleaseScans(SilexGisDbContext db, TimeProvider clock, ILogger<ReleaseScans> logger)
{
    /// <summary>
    /// Queues the comparisons <paramref name="releaseId"/> does not have yet, and never throws for
    /// anything but the caller's own giving up.
    /// </summary>
    public async Task FollowUpAsync(Guid releaseId, CancellationToken ct)
    {
        try
        {
            db.ChangeTracker.Clear();
            if (await QueueAsync(releaseId, ct) is > 0 and var queued)
            {
                logger.LogInformation("Release {ReleaseId} is measured against {Count} scans", releaseId, queued);
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            logger.LogWarning("Release {ReleaseId} was not measured against its scans: {ExceptionType}", releaseId, e.GetType().Name);
        }
    }

    private async Task<int> QueueAsync(Guid releaseId, CancellationToken ct)
    {
        var release = await db.PipelineReleases.AsNoTracking()
            .Where(r => r.Id == releaseId && !r.ArchiveOnly)
            .Select(r => new { r.Id, r.PipelineProjectId })
            .FirstOrDefaultAsync(ct);
        if (release is null || await ProjectScans.NamedAsync(db, release.PipelineProjectId, ct) is not { Count: > 0 } named)
        {
            return 0;
        }

        var project = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == release.PipelineProjectId, ct);
        var targets = await db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == releaseId).Select(o => o.TargetId).Distinct().ToListAsync(ct);
        var covered = await PipelineCaves.CoveredAsync(db, project, ct);
        var scans = await ProjectScans.NewestAsync(db, covered, [.. named.Select(n => n.CaveSurveyId).Distinct()], ct);
        var standing = await db.ScanComparisons.AsNoTracking()
            .Where(c => c.PipelineReleaseId == releaseId).Select(c => new { c.ScanModelId, c.TargetId }).ToListAsync(ct);
        var asked = named
            .Where(n => targets.Contains(n.TargetId) && scans.ContainsKey(n.CaveSurveyId))
            .Select(n => (Scan: scans[n.CaveSurveyId], n.TargetId))
            .DistinctBy(a => (a.Scan.Id, a.TargetId))
            .Where(a => !standing.Any(s => s.ScanModelId == a.Scan.Id && s.TargetId == a.TargetId))
            .ToList();
        foreach (var (scan, target) in asked)
        {
            var row = new ScanComparisonRow
            {
                CaveFeatureId = scan.CaveFeatureId,
                ScanModelId = scan.Id,
                PipelineReleaseId = releaseId,
                TargetId = target,
                CreatedAt = clock.GetUtcNow(),
            };
            db.ScanComparisons.Add(row);
            ScanComparisons.Queue(db, row.Id);
        }

        if (asked.Count > 0)
        {
            // Two follow-ups of one release at once: the second meets the first one's rows, writes
            // nothing, and the first one's comparisons are the ones there are.
            await db.SaveChangesAsync(ct);
        }

        return asked.Count;
    }
}
