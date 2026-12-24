// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines.Sharing;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Publishing;

namespace SilexGis.Infrastructure.Pipelines.Sharing;

/// <summary>
/// What an applied publication does to the link's open shares. A share keeps serving the newest
/// publication, so a file a full administrator never looked at becomes public with nobody asked: each
/// share a publication changed a file of gets an audit row, and the full administrators who may be
/// told of the link's cave are told once. The share's mark — published since it was opened — is not
/// written here: it is computed at every read from the hashes recorded at the last look.
/// </summary>
public sealed class PipelineShareFollowUps(SilexGisDbContext db, PipelineShareGate gate, PipelineAudience audience)
{
    /// <summary>
    /// Adds the audit rows and the notices to the context, inside the publication's transaction,
    /// after saving what the publication changed so far — the gate reads what the public read would.
    /// </summary>
    public async Task PublishedAsync(PipelinePublication publication, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(publication);
        if (publication.Status != PipelinePublicationStatus.Applied)
        {
            return;
        }

        var shares = await db.PipelineShares.AsNoTracking()
            .Where(s => s.PipelineProjectId == publication.PipelineProjectId && s.RevokedAt == null && s.OpenedAt != null)
            .OrderBy(s => s.CreatedAt)
            .ToListAsync(ct);
        if (shares.Count == 0)
        {
            return;
        }

        await db.SaveChangesAsync(ct);
        var changed = 0;
        foreach (var share in shares)
        {
            var judgement = await gate.JudgeAsync(share, ct);
            if (judgement.State != PipelineShareStates.Open)
            {
                continue;
            }

            // A file this publication serves now that is neither what was looked at nor what the
            // share served before it: one publishing the same bytes again changes nothing public.
            var items = new List<string>();
            foreach (var item in judgement.Items)
            {
                if (item.Resolved is { } r && r.PublicationNumber == publication.Number
                    && !PipelineShareRules.SameFile(r.File.Sha256, item.Item.OpenedSha256)
                    && !PipelineShareRules.SameFile(r.File.Sha256, await ServedBeforeAsync(publication, item.Item, ct)))
                {
                    items.Add(item.Item.Slug);
                }
            }

            if (items.Count == 0)
            {
                continue;
            }

            changed++;
            db.AuditEntries.Add(new AuditEntry
            {
                UserId = publication.PublishedBy,
                Action = AuditActions.PipelineShareChanged,
                EntityType = PipelineShares.AuditEntityType,
                EntityId = share.Id.ToString(),
                RootEntityType = "pipelineProject",
                RootEntityId = share.PipelineProjectId.ToString(),
                Changes = JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["act"] = "publishedSinceOpened",
                    ["title"] = share.Title,
                    ["publication"] = publication.Number,
                    ["items"] = items.ToArray(),
                }),
            });
        }

        if (changed > 0)
        {
            await TellAsync(publication, ct);
        }
    }

    /// <summary>The hash of the file the link's last applied publication before this one gave the item's output; null for none.</summary>
    private Task<string?> ServedBeforeAsync(PipelinePublication publication, PipelineShareItem item, CancellationToken ct) => (
            from output in db.PipelinePublicationOutputs.AsNoTracking()
            join earlier in db.PipelinePublications.AsNoTracking() on output.PipelinePublicationId equals earlier.Id
            where earlier.PipelineProjectId == publication.PipelineProjectId
                && earlier.Stage == publication.Stage
                && earlier.Status == PipelinePublicationStatus.Applied
                && earlier.Number < publication.Number
                && output.TargetId == item.TargetId
                && output.OutputId == item.OutputId
            orderby earlier.Number descending
            select output.Sha256)
        .FirstOrDefaultAsync(ct);

    /// <summary>
    /// One notice per publication to each live full administrator who may be told of the link's cave
    /// and of every cave it covers, never the publisher. It names the link and the cave, never a share's
    /// address.
    /// </summary>
    private async Task TellAsync(PipelinePublication publication, CancellationToken ct)
    {
        var project = await db.PipelineProjects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == publication.PipelineProjectId, ct);
        var cave = project is null ? null : await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == project.CaveFeatureId, ct);
        if (project is null || cave is null || await FullAdministrators.GroupIdAsync(db, ct) is not { } group)
        {
            return;
        }

        var values = new Dictionary<string, string>
        {
            ["projectName"] = project.Name,
            ["caveName"] = cave.Name ?? string.Empty,
            ["url"] = $"/caves/{cave.Id}",
        };
        foreach (var recipient in (await FullAdministrators.LiveMemberIds(db, group).ToListAsync(ct)).Distinct().Where(id => id != publication.PublishedBy))
        {
            if (await audience.MayBeToldAsync(recipient, project, cave, ct) is not null)
            {
                PipelineAudience.Enqueue(db, recipient, NotificationCategory.JobCompleted, MessageTemplateCatalog.NotifyPipelineSharePublished, values, cave.Id);
            }
        }
    }
}
