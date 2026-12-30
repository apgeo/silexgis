// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Data;
using SilexGis.Infrastructure.Pipelines.Events;
using SilexGis.Infrastructure.Pipelines.Releases;
using SilexGis.Infrastructure.Pipelines.Sharing;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// What follows a publication: the notices to those who watch its caves, the follow-up of a release
/// that waited for it, and what is done when a model it put in place cannot be read — and the two
/// things the follow-up of a release shares with it, marking automatic publishing paused and telling
/// the people who may publish that a release waits.
/// </summary>
/// <remarks>
/// <para>
/// Scoped, so whatever it comes to need is given to it without its callers changing. Every method
/// adds to the context it shares with its caller; only <see cref="ModelReadAsync"/>, which is told
/// from outside any transaction, saves — and <see cref="QueueAsync"/> when the link has an open
/// share, whose judgement reads what is saved, inside the publication's transaction.
/// </para>
/// <para>
/// Every notice goes through <see cref="PipelineAudience"/>: whoever is told may see the surveys of
/// the caves it names, and the inbox decides that again when it is read.
/// </para>
/// </remarks>
public sealed class PublicationFollowUps(
    SilexGisDbContext db,
    PipelineAudience audience,
    PipelineShareFollowUps shares,
    IOptions<PipelineOptions> options,
    IOptions<GitServerOptions> gitServer,
    TimeProvider clock)
{
    /// <summary>
    /// Adds what follows an applied publication to the context, inside the publication's
    /// transaction, so nothing of it is sent unless the publication commits: each cave in
    /// <paramref name="writtenCaves"/> — those an output was written into or a figure of whose
    /// record changed — tells its watchers, once each, and a newer release that waited behind this
    /// publication is tried again.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A watcher is told only of the one cave it watches, and only while it may see that cave's
    /// surveys; the link's other caves are not asked of it and nothing of the link is said. The
    /// publisher is not told of what they did. A publication that wrote nothing tells nobody.
    /// </para>
    /// <para>
    /// Outside addresses the link tells hear of every applied publication, one that changed
    /// nothing too, and the reading of the survey's data is queued for each target that asks for it
    /// and was allowed to. Both test that the publication applied, whoever calls them.
    /// </para>
    /// <para>
    /// A link of a repository on the installation's own git server leaves a tag on the release's commit,
    /// by a job of its own.
    /// </para>
    /// <para>
    /// An open share of the link that now serves a file of this publication its last look did not
    /// see is audited and the full administrators are told: the share stays open and public.
    /// </para>
    /// </remarks>
    public async Task QueueAsync(PipelinePublication publication, IReadOnlyCollection<Guid> writtenCaves, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(publication);
        ArgumentNullException.ThrowIfNull(writtenCaves);
        var now = clock.GetUtcNow();
        foreach (var caveId in writtenCaves.Distinct())
        {
            var cave = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == caveId, ct);
            if (cave is null)
            {
                continue;
            }

            var watchers = await CaveWatchers.OfCaveAsync(db, caveId, ct);
            var open = await db.Users.AsNoTracking()
                .Where(u => watchers.Contains(u.Id) && (u.LockoutEnd == null || u.LockoutEnd <= now))
                .Select(u => u.Id)
                .ToListAsync(ct);
            foreach (var watcher in open.Where(w => w != publication.PublishedBy).Order())
            {
                if (await audience.MayBeToldAsync(watcher, cave, ct) is null)
                {
                    continue;
                }

                PipelineAudience.Enqueue(
                    db,
                    watcher,
                    NotificationCategory.MapUpdated,
                    MessageTemplateCatalog.NotifyCaveMapUpdated,
                    new Dictionary<string, string>
                    {
                        ["caveName"] = cave.Name ?? string.Empty,
                        ["url"] = $"/caves/{cave.Id}",
                    },
                    cave.Id);
            }
        }

        if (await db.PipelineProjects.FindAsync([publication.PipelineProjectId], ct) is { } project)
        {
            await PipelineEventWriter.ReleasePublishedAsync(db, project, publication, options.Value.WebhookDeliveryOn, ct);

            // One that put the release already Live there again and wrote nothing changed nothing to tell of.
            if (writtenCaves.Count > 0 || publication.PreviousReleaseId != publication.PipelineReleaseId)
            {
                GitPublishTagHandler.Queue(db, project, publication, gitServer.Value.Enabled);
            }
        }

        await PipelineDataReads.QueueAsync(db, publication, ct);
        await shares.PublishedAsync(publication, ct);
        await RetryWaitingAsync(publication, applied: true, ct);
    }

    /// <summary>
    /// Adds what follows a publication that failed to the context, to be saved with its failure:
    /// its publisher is told, and a newer release that waited behind it is tried again.
    /// </summary>
    public async Task FailedAsync(PipelinePublication publication, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(publication);
        var project = await db.PipelineProjects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == publication.PipelineProjectId, ct);
        if (project is null)
        {
            return;
        }

        var cave = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == project.CaveFeatureId, ct);
        if (cave is not null && publication.PublishedBy is { } publisher && await TellableAsync(publisher, project, cave, ct))
        {
            PipelineAudience.Enqueue(
                db,
                publisher,
                NotificationCategory.JobCompleted,
                MessageTemplateCatalog.NotifyPipelinePublishFailed,
                Values(project, cave),
                cave.Id);
        }

        await RetryWaitingAsync(publication, applied: false, ct);
    }

    /// <summary>
    /// Told once when the reading of a model a publication wrote has ended, either way, with the
    /// slot that names it. A model that could not be read is now the cave's model under a
    /// publication that says it applied: the publisher and the people who may publish are told,
    /// with the remedy, and automatic publishing — which would otherwise publish the next build over
    /// a broken state nobody has looked at — is paused. Saves what it adds.
    /// </summary>
    public async Task ModelReadAsync(PipelineSlot slot, bool succeeded, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(slot);
        if (succeeded)
        {
            return;
        }

        var project = await db.PipelineProjects.FirstOrDefaultAsync(p => p.Id == slot.PipelineProjectId, ct);
        var cave = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == slot.CaveFeatureId, ct);
        var publication = slot.LastPublicationId is { } publicationId
            ? await db.PipelinePublications.AsNoTracking().FirstOrDefaultAsync(p => p.Id == publicationId, ct)
            : null;
        if (project is null || cave is null || publication is null)
        {
            return;
        }

        var release = await db.PipelineReleases.AsNoTracking()
            .Where(r => r.Id == publication.PipelineReleaseId)
            .Select(r => (int?)r.Number)
            .FirstOrDefaultAsync(ct);
        var url = $"/caves/{cave.Id}?repository={project.Id}&publication={publication.Number}";
        if (!await AlreadyToldAsync(MessageTemplateCatalog.NotifyPipelineModelUnreadable, cave.Id, url, ct))
        {
            var told = new List<Guid>();
            if (publication.PublishedBy is { } publisher && await TellableAsync(publisher, project, cave, ct))
            {
                told.Add(publisher);
            }

            told.AddRange(await audience.PublishersAsync(project, cave, ct));
            var values = Values(project, cave, url);
            values["releaseNumber"] = release?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            foreach (var recipient in told.Distinct())
            {
                PipelineAudience.Enqueue(
                    db, recipient, NotificationCategory.JobCompleted, MessageTemplateCatalog.NotifyPipelineModelUnreadable, values, cave.Id);
            }
        }

        // Paused without a second notice: the one just sent says what happened and what to do.
        if (AutoPublishRules.IsAutomatic(project.PublishMode))
        {
            await PauseAsync(project, PublishCodes.ModelUnreadable, cave, ct, tell: false);
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Marks automatic publishing of <paramref name="project"/> (tracked) paused with
    /// <paramref name="code"/> and, unless <paramref name="tell"/> is false, tells the account it runs
    /// as and the people who may publish. The same reason a second time marks nothing again and tells
    /// nobody; another reason replaces it. The caller saves.
    /// </summary>
    /// <remarks>
    /// A pause holds until a person publishes by hand or sets the mode again: while the link is
    /// paused no release is published automatically, even one nothing would stop.
    /// </remarks>
    public async Task PauseAsync(PipelineProject project, string code, Feature cave, CancellationToken ct, bool tell = true)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(cave);
        if (string.Equals(project.PublishPausedCode, code, StringComparison.Ordinal))
        {
            return;
        }

        project.PublishPausedCode = code;
        project.PublishPausedSince = clock.GetUtcNow();
        if (!tell)
        {
            return;
        }

        var told = new List<Guid>();
        if (project.AutoPublishBy is { } publisher && await TellableAsync(publisher, project, cave, ct))
        {
            told.Add(publisher);
        }

        told.AddRange(await audience.PublishersAsync(project, cave, ct));
        foreach (var recipient in told.Distinct())
        {
            PipelineAudience.Enqueue(
                db, recipient, NotificationCategory.JobCompleted, MessageTemplateCatalog.NotifyPipelinePublishPaused, Values(project, cave), cave.Id);
        }
    }

    /// <summary>
    /// Tells the people who may publish <paramref name="project"/> that <paramref name="release"/>
    /// waits to be published — once per release, however often its follow-up runs. The caller saves.
    /// </summary>
    public async Task TellReleaseWaitingAsync(PipelineProject project, PipelineRelease release, Feature cave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(cave);
        var url = $"/caves/{cave.Id}?repository={project.Id}&release={release.Number}";
        if (await AlreadyToldAsync(MessageTemplateCatalog.NotifyPipelineReleaseWaiting, cave.Id, url, ct))
        {
            return;
        }

        var values = Values(project, cave, url);
        values["releaseNumber"] = release.Number.ToString(CultureInfo.InvariantCulture);
        foreach (var recipient in await audience.PublishersAsync(project, cave, release.CoveredCaves, ct))
        {
            PipelineAudience.Enqueue(
                db, recipient, NotificationCategory.JobCompleted, MessageTemplateCatalog.NotifyPipelineReleaseWaiting, values, cave.Id);
        }
    }

    /// <summary>
    /// When a publication ends, applied or failed, under automatic publishing: the link's newest
    /// release, if it is newer than what one of its targets holds now, is handed to its follow-up
    /// again — so a release that waited behind this publication is tried now, not at the next push.
    /// </summary>
    private async Task RetryWaitingAsync(PipelinePublication publication, bool applied, CancellationToken ct)
    {
        var project = await db.PipelineProjects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == publication.PipelineProjectId, ct);
        if (project is null || !AutoPublishRules.IsAutomatic(project.PublishMode))
        {
            return;
        }

        var newest = await db.PipelineReleases.AsNoTracking()
            .Where(r => r.PipelineProjectId == project.Id)
            .OrderByDescending(r => r.Number)
            .FirstOrDefaultAsync(ct);
        if (newest is null)
        {
            return;
        }

        // Live as it stands once this publication's end commits: an applied one holds its targets,
        // or, published with none, has filed the sources of its release.
        var live = (await PipelinePublications.LiveAsync(db, project.Id, ct))
            .ToDictionary(l => l.Key, l => l.Value.ReleaseNumber, StringComparer.Ordinal);
        int? sourcesNow = null;
        if (applied)
        {
            var number = await db.PipelineReleases.AsNoTracking()
                .Where(r => r.Id == publication.PipelineReleaseId).Select(r => r.Number).FirstAsync(ct);
            foreach (var target in publication.Targets)
            {
                live[target] = number;
            }

            sourcesNow = publication.Targets.Length == 0 ? number : null;
        }

        var read = await ReleaseManifests.LoadAsync(db, newest, ct);
        if (await PipelineReleases.BehindAsync(db, project.Id, newest.Number, PublishPlanner.TargetsOf(read.Manifest), live, sourcesNow, ct))
        {
            await ReleaseFollowUps.QueueReleaseAsync(db, newest.Id, ct);
        }
    }

    private async Task<bool> TellableAsync(Guid accountId, PipelineProject project, Feature cave, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return await db.Users.AsNoTracking().AnyAsync(u => u.Id == accountId && (u.LockoutEnd == null || u.LockoutEnd <= now), ct)
            && await audience.MayBeToldAsync(accountId, project, cave, ct) is not null;
    }

    /// <summary>Whether a notice of <paramref name="templateKey"/> pointing at <paramref name="url"/> was queued already, to anybody.</summary>
    private Task<bool> AlreadyToldAsync(string templateKey, Guid caveId, string url, CancellationToken ct)
    {
        var marker = JsonSerializer.Serialize(new Dictionary<string, string> { ["url"] = url }, JsonSerializerOptions.Web);
        return db.Notifications.AsNoTracking().AnyAsync(
            n => n.TemplateKey == templateKey
                && n.TargetId == caveId
                && EF.Functions.JsonContains(n.Placeholders, marker),
            ct);
    }

    private static Dictionary<string, string> Values(PipelineProject project, Feature cave, string? url = null) => new()
    {
        ["projectName"] = project.Name,
        ["caveName"] = cave.Name ?? string.Empty,
        ["url"] = url ?? $"/caves/{cave.Id}",
    };
}
