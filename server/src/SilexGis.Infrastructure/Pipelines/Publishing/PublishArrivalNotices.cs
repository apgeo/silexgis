// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// Tells the owner of every repository linked before publishing existed, once, that its builds no
/// longer reach the cave by themselves: until then a successful build wrote its cave, and from now on
/// it makes a release nobody sees until somebody given Publish publishes it.
/// </summary>
/// <remarks>
/// <para>
/// Run at start, not by the migration: a notice is a row of the inbox, written for an account that
/// may be told about the link as things are when it is sent. It goes to each link that has built
/// successfully and recorded no release, and whose row does not say it was told already.
/// </para>
/// <para>
/// The condition alone would stay true at every start until the link built again, so the link's row
/// is marked in the same transaction as the notice — and marked only by the process that finds it
/// unmarked, so two starting at once tell the owner once. An owner who may not be told about the
/// link now is not marked, and is asked again at the next start.
/// </para>
/// </remarks>
public sealed class PublishArrivalNotices(SilexGisDbContext db, PipelineAudience audience, TimeProvider clock)
{
    /// <summary>Sends what is due; answers how many owners were told.</summary>
    public async Task<int> SendAsync(CancellationToken ct)
    {
        var due = await db.PipelineProjects.AsNoTracking()
            .Where(p => p.PublishArrivalNotifiedAt == null
                && !db.PipelineReleases.Any(r => r.PipelineProjectId == p.Id)
                && db.PipelineRuns.Any(r => r.PipelineProjectId == p.Id && r.Status == PipelineStatus.Succeeded))
            .OrderBy(p => p.Id)
            .ToListAsync(ct);

        var told = 0;
        foreach (var project in due)
        {
            var cave = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == project.CaveFeatureId, ct);
            if (cave is null || await audience.MayBeToldAsync(project.OwnerUserId, project, cave, ct) is null)
            {
                continue;
            }

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var now = clock.GetUtcNow();
            var marked = await db.PipelineProjects
                .Where(p => p.Id == project.Id && p.PublishArrivalNotifiedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.PublishArrivalNotifiedAt, now), ct);
            if (marked == 0)
            {
                continue;
            }

            PipelineAudience.Enqueue(
                db,
                project.OwnerUserId,
                NotificationCategory.JobCompleted,
                MessageTemplateCatalog.NotifyPipelinePublishArrived,
                new Dictionary<string, string>
                {
                    ["projectName"] = project.Name,
                    ["caveName"] = cave.Name ?? string.Empty,
                    ["url"] = $"/caves/{cave.Id}",
                },
                cave.Id);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            told++;
        }

        return told;
    }
}
