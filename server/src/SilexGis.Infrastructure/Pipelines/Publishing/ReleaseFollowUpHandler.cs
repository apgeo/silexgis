// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Checks;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Releases;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>What the follow-up of a release decided.</summary>
public enum ReleaseFollowUpOutcome
{
    /// <summary>Nothing to do: the release is not newer than what any of its targets holds.</summary>
    NothingNewer,

    /// <summary>It was handed to automatic publishing: a publication and its job were made.</summary>
    Published,

    /// <summary>It waits for somebody to publish it, and the people who may were told — once per release.</summary>
    Waits,

    /// <summary>It waits behind a publication of the link being applied; the end of that publication tries it again.</summary>
    WaitsBehindPublication,
}

/// <summary>
/// Runs the follow-up of a new release: publishes it automatically when the link's mode and
/// everything automatic publishing is held to allow it, and otherwise tells the people who may
/// publish that it waits — marking automatic publishing paused, with the reason's code, when
/// something stops it that a person has to look at.
/// </summary>
/// <remarks>
/// <para>
/// Queued by the end of the build that made the release, inside that build's own transaction, and
/// run here in a transaction of its own: deciding means the publisher's rights over every cave and
/// a plan, and making a publication can meet the one-at-a-time mark of the link — none of which may
/// keep a build from ending. A build that reused a standing release queues it too, so a release
/// that waited never needs another commit to be tried again.
/// </para>
/// <para>
/// In order, the first that holds decides: not newer than Live for any of its targets — nothing;
/// publishing by hand — it waits; the mode does not take it (after an approval, a release nobody
/// approved; every build, on a server that no longer offers that, which pauses); not the link's last
/// seen commit — a build of an older commit run again never moves Live; a check of its definition
/// holds it back, or it has not been on a stage its definition asks for first; its automatic publication
/// failed already — it waits for a person rather than failing again; a publication of the link
/// applying — it waits, and that publication's end tries it again; then, each pausing with its own
/// code: nobody to publish as, that account no longer fit to publish, a plan that refuses, a power a
/// standing agreement cannot give or was not given, a model the last publication wrote that could
/// not be read; and last, a link paused already waits for a person to publish by hand.
/// </para>
/// <para>
/// Idempotent: it publishes nothing already Live or applying, and tells nobody twice of one release
/// or of one reason.
/// </para>
/// <para>
/// After it the release's survey is put beside the scans its link names (<see cref="ReleaseScans"/>),
/// which decides nothing here.
/// </para>
/// </remarks>
public sealed class ReleaseFollowUpHandler(
    SilexGisDbContext db,
    PublisherFitness fitness,
    PublishFactsReader factsReader,
    PublicationFollowUps followUps,
    ReleaseScans scans,
    IOptions<PipelineOptions> options,
    ILogger<ReleaseFollowUpHandler> logger) : IProcessingJobHandler
{
    public string Kind => ProcessingJobKinds.PipelineReleaseFollowUp;

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var payload = JsonSerializer.Deserialize<ReleaseFollowUpPayload>(job.Payload, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("A release follow-up without a release.");
        var outcome = await FollowUpAsync(payload.ReleaseId, ct);
        logger.LogInformation("Release {ReleaseId} followed up: {Outcome}", payload.ReleaseId, outcome);

        // Last, when everything else of the release is decided and saved: how its survey lies in the
        // scans is only shown, so it neither changes what was decided nor can undo it.
        await scans.FollowUpAsync(payload.ReleaseId, ct);
    }

    /// <summary>Decides what follows <paramref name="releaseId"/>, does it and saves.</summary>
    public async Task<ReleaseFollowUpOutcome> FollowUpAsync(Guid releaseId, CancellationToken ct)
    {
        var release = await db.PipelineReleases.AsNoTracking().FirstOrDefaultAsync(r => r.Id == releaseId, ct);
        var project = release is null
            ? null
            : await db.PipelineProjects.FirstOrDefaultAsync(p => p.Id == release.PipelineProjectId, ct);
        if (release is null || project is null)
        {
            return ReleaseFollowUpOutcome.NothingNewer;
        }

        var read = await ReleaseManifests.LoadAsync(db, release, ct);
        var live = await PipelinePublications.LiveAsync(db, project.Id, ct);

        // The targets it would move: those whose Live is older, or that have none. Automatic
        // publishing covers only these, so it never has to roll a target back. A release of sources
        // alone has none, and is newer by the rule the card shows it waiting by: published with no
        // target, its sources are filed under the link's own cave.
        var targets = PublishPlanner.TargetsOf(read.Manifest);
        var liveNumbers = live.ToDictionary(l => l.Key, l => l.Value.ReleaseNumber, StringComparer.Ordinal);
        if (!await PipelineReleases.BehindAsync(db, project.Id, release.Number, targets, liveNumbers, sourcesPublishedNow: null, ct))
        {
            return ReleaseFollowUpOutcome.NothingNewer;
        }

        var newer = targets.Where(t => !liveNumbers.TryGetValue(t, out var held) || held < release.Number).ToList();

        var cave = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == project.CaveFeatureId, ct);
        if (cave is null)
        {
            return ReleaseFollowUpOutcome.NothingNewer;
        }

        var outcome = await DecideAsync(project, release, read, newer, cave, ct);
        if (outcome == ReleaseFollowUpOutcome.Waits)
        {
            await followUps.TellReleaseWaitingAsync(project, release, cave, ct);
        }

        await db.SaveChangesAsync(ct);
        return outcome;
    }

    private async Task<ReleaseFollowUpOutcome> DecideAsync(
        PipelineProject project, PipelineRelease release, ReadRelease read, List<string> newer, Feature cave, CancellationToken ct)
    {
        var gate = AutoPublishRules.ModeGate(project.PublishMode, options.Value.PublishEveryBuildOffered, release.Origin);
        if (gate.Kind != AutoPublishGateKind.Publish)
        {
            if (gate is { Kind: AutoPublishGateKind.Pause, Code: { } notOffered })
            {
                await followUps.PauseAsync(project, notOffered, cave, ct);
            }

            return ReleaseFollowUpOutcome.Waits;
        }

        // A build of an older commit run again is a release like any other, published by hand only.
        if (!string.Equals(project.LastSeenCommit, release.CommitSha, StringComparison.Ordinal))
        {
            return ReleaseFollowUpOutcome.Waits;
        }

        // A build its own definition holds back is for a person to look at and publish by hand. It is
        // no pause: the next build that passes its checks is published as any other.
        if (CheckReport.Blocks(release.Checks))
        {
            return ReleaseFollowUpOutcome.Waits;
        }

        // Its definition asks for a stage first. Putting it there queues this release once more.
        if (await ReleaseStages.LiveRefusalAsync(db, release, ct) is not null)
        {
            return ReleaseFollowUpOutcome.Waits;
        }

        // Tried automatically once: a failure is told to its publisher, and the release then waits
        // for a person instead of failing again at every publication's end.
        if (await db.PipelinePublications.AnyAsync(
                p => p.PipelineReleaseId == release.Id
                    && p.Mode == PipelinePublicationMode.Automatic
                    && p.Status == PipelinePublicationStatus.Failed,
                ct))
        {
            return ReleaseFollowUpOutcome.Waits;
        }

        if (await PipelinePublications.ApplyingAsync(db, project.Id, ct))
        {
            return ReleaseFollowUpOutcome.WaitsBehindPublication;
        }

        if (project.AutoPublishBy is not { } publisherId)
        {
            await followUps.PauseAsync(project, PublishCodes.PublisherGone, cave, ct);
            return ReleaseFollowUpOutcome.Waits;
        }

        var verdict = await fitness.CheckAsync(publisherId, project, release, newer, ct);
        if (PublisherFitness.CodeOf(verdict) is { } unfit)
        {
            await followUps.PauseAsync(project, unfit, cave, ct);
            return ReleaseFollowUpOutcome.Waits;
        }

        var publisher = await AccessContextResolver.ResolveAsync(db, publisherId, ct);
        var covered = await PipelineCaves.OfPublicationAsync(db, project, release, newer, ct);
        var facts = await factsReader.ReadAsync(project, read.Manifest, newer, covered, publisher, automatic: true, forUpdate: false, ct);
        var agreed = project.AutoPublishPowers.ToHashSet(StringComparer.Ordinal);
        var plan = PublishPlanner.Plan(read.Manifest, facts, new PublishAsk(newer, Rollback: false, agreed, read.CaveRecord));
        if (plan.Refusal is { } refusal)
        {
            await followUps.PauseAsync(project, refusal, cave, ct);
            return ReleaseFollowUpOutcome.Waits;
        }

        if (AutoPublishRules.StandingRefusal(plan, agreed, facts.Settings.PublishedAutomaticallySinceSwitch) is { } standing)
        {
            await followUps.PauseAsync(project, standing, cave, ct);
            return ReleaseFollowUpOutcome.Waits;
        }

        if (await LastModelFailedAsync(project, ct))
        {
            await followUps.PauseAsync(project, PublishCodes.ModelUnreadable, cave, ct);
            return ReleaseFollowUpOutcome.Waits;
        }

        // Nothing stops it, but a pause holds until a person publishes by hand or sets the mode again.
        if (project.PublishPausedCode is not null)
        {
            return ReleaseFollowUpOutcome.Waits;
        }

        return await PublishAsync(project, release, newer, publisherId, agreed, ct);
    }

    /// <summary>Whether a model the link's last applied publication wrote could not be read.</summary>
    private async Task<bool> LastModelFailedAsync(PipelineProject project, CancellationToken ct)
    {
        var last = await db.PipelinePublications.AsNoTracking()
            .Where(p => p.PipelineProjectId == project.Id && p.Status == PipelinePublicationStatus.Applied)
            .OrderByDescending(p => p.Number)
            .Select(p => (Guid?)p.Id)
            .FirstOrDefaultAsync(ct);
        return last is { } publicationId && await (
            from slot in db.PipelineSlots.AsNoTracking()
            join model in db.SurveyModels.AsNoTracking() on slot.SurveyModelId equals model.Id
            where slot.PipelineProjectId == project.Id
                && slot.RetiredAt == null
                && slot.LastPublicationId == publicationId
                && model.Status == SurveyModelStatus.Failed
            select slot.Id).AnyAsync(ct);
    }

    /// <summary>
    /// Makes the automatic publication and its job, under the link's lock. It waits behind another
    /// publication of the link asked for first — whose end tries this release again — and it waits
    /// for a person when the link, read again under its lock, no longer publishes automatically as
    /// it did when this was decided: switched off, taken over or paused meanwhile.
    /// </summary>
    private async Task<ReleaseFollowUpOutcome> PublishAsync(
        PipelineProject project, PipelineRelease release, List<string> targets, Guid publisherId, IReadOnlySet<string> agreed, CancellationToken ct)
    {
        var decided = (project.PublishMode, project.AutoPublishBy, project.AutoPublishSince);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // The link's lock first: a binding is changed under it, so the caves the publication is held
        // to are read as they stand when it is queued, and the apply reads the same binding.
        await PipelineStoreSql.LockProjectAsync(db, project.Id, ct);
        var covered = await PipelineCaves.OfPublicationAsync(db, project, release, targets, ct);
        var (publication, job) = await PipelinePublications.AddAsync(
            db,
            project,
            release,
            targets,
            covered,
            PipelinePublicationKind.Publish,
            PipelinePublicationMode.Automatic,
            publisherId,
            agreed,
            ct);

        // The link's row is locked now: read again, it says whether the mode route or the settings
        // route changed what this was decided on while it was being decided.
        await db.Entry(project).ReloadAsync(ct);
        if ((project.PublishMode, project.AutoPublishBy, project.AutoPublishSince) != decided || project.PublishPausedCode is not null)
        {
            await transaction.RollbackAsync(ct);
            db.Entry(publication).State = EntityState.Detached;
            db.Entry(job).State = EntityState.Detached;
            return ReleaseFollowUpOutcome.Waits;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (PipelinePublications.IsAlreadyApplying(e))
        {
            await transaction.RollbackAsync(ct);
            db.Entry(publication).State = EntityState.Detached;
            db.Entry(job).State = EntityState.Detached;
            return ReleaseFollowUpOutcome.WaitsBehindPublication;
        }

        PipelinePublications.LinkJob(publication, job);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ReleaseFollowUpOutcome.Published;
    }
}
