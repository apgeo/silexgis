// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Activity;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Activity;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// Runs a publication: decides again what it does, stages the release's files into the file store
/// outside any transaction, and applies the plan made under the lock in one transaction.
/// </summary>
/// <remarks>
/// <para>
/// Idempotent, so the queue may run it again after a failure in passing: a publication found
/// applied ends the job with nothing more done (an earlier attempt committed and died before the
/// job was marked), one found failed ends it too, and an attempt that carries on reuses the files
/// an earlier one staged, because the row lists them.
/// </para>
/// <para>
/// A failure the queue will not retry ends the publication failed and deletes everything it
/// staged; one it will retry leaves the files for the next attempt. A host that is stopping
/// leaves both as they are: the job was interrupted, not failed, and the sweep hands it back.
/// The publication's row is the only record of what was staged, so a process killed at any point
/// leaves nothing the sweep cannot find.
/// </para>
/// </remarks>
public sealed class PipelinePublishHandler(
    SilexGisDbContext db,
    IServiceScopeFactory scopes,
    PublisherFitness fitness,
    PublishFactsReader factsReader,
    PublishStaging staging,
    PublishApply apply,
    PublicationCleanup cleanup,
    PublicationFollowUps followUps,
    ActivitySwitches switches,
    ActivityQueue activity,
    TimeProvider clock,
    ILogger<PipelinePublishHandler> logger) : IProcessingJobHandler
{
    /// <summary>The operation the activity log names a publication's run with.</summary>
    public const string ActivityOperation = "pipeline-publish";

    /// <summary>The kind of thing the activity record of a run points at.</summary>
    public const string ActivityTargetType = "pipeline-publication";

    public string Kind => ProcessingJobKinds.PipelinePublish;

    public bool RetriesPassingFailures => true;

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var payload = JsonSerializer.Deserialize<PipelinePublishPayload>(job.Payload, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("A publish job without a publication.");
        var publication = await db.PipelinePublications.FirstOrDefaultAsync(p => p.Id == payload.PublicationId, ct);
        if (publication is null || publication.Status != PipelinePublicationStatus.Applying)
        {
            // Applied: an earlier attempt committed and died before the job was marked done; what
            // follows the publication was queued by that commit. Failed or gone: nothing to do.
            return;
        }

        publication.StartedAt ??= clock.GetUtcNow();
        await db.SaveChangesAsync(ct);

        string? failedCode;
        try
        {
            failedCode = await RunAsync(publication, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && !JobRetry.WillBeRetried(job, e, ct))
        {
            // The last word on this publication: failed, and nothing it staged kept. Written apart,
            // because this context may hold the half-done rows of the apply that threw.
            logger.LogError(e, "Publication {PublicationId} failed", publication.Id);
            await FailApartAsync(publication.Id, PublishCodes.Abandoned, ct);
            Record(publication, PublishCodes.Abandoned);
            ForgetAllBut(job);
            throw;
        }

        Record(publication, failedCode);
    }

    public async Task AbandonedAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var payload = JsonSerializer.Deserialize<PipelinePublishPayload>(job.Payload, JsonSerializerOptions.Web);
        var publication = payload is null
            ? null
            : await db.PipelinePublications.FirstOrDefaultAsync(p => p.Id == payload.PublicationId, ct);
        if (publication is { Status: PipelinePublicationStatus.Applying })
        {
            await cleanup.FailAsync(publication, PublishCodes.Abandoned, ct);
            Record(publication, PublishCodes.Abandoned);
        }
    }

    /// <summary>Steps one to four: decide, stage, apply, clear. The code the publication failed with, or null.</summary>
    private async Task<string?> RunAsync(PipelinePublication publication, CancellationToken ct)
    {
        var project = await db.PipelineProjects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == publication.PipelineProjectId, ct);
        var release = await db.PipelineReleases.AsNoTracking().FirstOrDefaultAsync(r => r.Id == publication.PipelineReleaseId, ct);
        if (project is null || release is null)
        {
            return await FailAsync(publication, PublishCodes.ReleaseNotFound, ct);
        }

        if (publication.PublishedBy is not { } publisherId)
        {
            return await FailAsync(publication, PublishCodes.PublisherGone, ct);
        }

        // An automatic publication waits on the lane behind others; whoever switched automatic
        // publishing off, or took it over, meanwhile decided against it.
        var automatic = publication.Mode == PipelinePublicationMode.Automatic;
        if (automatic && !AutoPublishRules.StillAutomaticAs(
                project.PublishMode, project.AutoPublishBy, project.AutoPublishPowers, publication.PublishedBy, publication.Acknowledged))
        {
            return await FailAsync(publication, PublishCodes.DefinitionChanged, ct);
        }

        // Step one: the plan as things are now. Advice — the plan applied is made again under the lock.
        var verdict = await fitness.CheckAsync(publisherId, project, release, publication.Targets, ct);
        if (PublisherFitness.CodeOf(verdict) is { } unfit)
        {
            return await FailAsync(publication, unfit, ct);
        }

        var read = await ReleaseManifests.LoadAsync(db, release, ct);
        var publisher = await AccessContextResolver.ResolveAsync(db, publisherId, ct);
        var facts = await factsReader.ReadAsync(
            project, read.Manifest, publication.Targets, [.. release.CoveredCaves.Union(publication.CoveredCaves)], publisher, automatic, forUpdate: false, ct);
        var acknowledged = publication.Acknowledged.ToHashSet(StringComparer.Ordinal);
        var plan = PublishPlanner.Plan(
            read.Manifest, facts,
            new PublishAsk(publication.Targets, publication.Kind == PipelinePublicationKind.Rollback, acknowledged, read.CaveRecord));
        if (plan.Refusal is { } refusal)
        {
            return await FailAsync(publication, refusal, ct);
        }

        // A power acknowledged and no longer asked is ignored; one asked and not acknowledged fails it.
        if (PublishPlanner.NotAcknowledged(plan, acknowledged).Count > 0)
        {
            return await FailAsync(publication, PublishCodes.AcknowledgementRequired, ct);
        }

        // What a standing agreement may not give, held again as things are now: a person may have
        // made another model current, typed a figure or changed a thing by hand since the release
        // was decided on. The link waits for a person, as it would have had that been so then.
        if (automatic && AutoPublishRules.StandingRefusal(plan, acknowledged, facts.Settings.PublishedAutomaticallySinceSwitch) is { } standing)
        {
            await PauseAsync(project.Id, standing, ct);
            return await FailAsync(publication, standing, ct);
        }

        // Step two: the files, each listed on the row before its bytes are written — the outputs the
        // plan writes, and what a survey version is filed with when the plan reaches a cave at all.
        var reachesACave = read.Manifest.ArchiveOnly
            || plan.Actions.Any(a => a.Kind is PublishActionKind.Create or PublishActionKind.Update)
            || plan.CaveRecord.Any(c => c.WithheldCode is null);
        var sources = reachesACave ? await PublishedSurveyVersion.SourcesToStageAsync(db, release, ct) : [];
        StagedRelease files;
        try
        {
            files = await staging.StageAsync(publication, plan, read.Outputs, sources, publisherId, ct);
        }
        catch (PublishStagingException e)
        {
            return await FailAsync(publication, e.Code, ct);
        }

        // Step three: the apply, under the lock, of the plan made there.
        var outcome = await apply.ApplyAsync(publication, files, ct);

        // Step four: what no row took goes, and the list with it. A delete that fails leaves the list
        // for the sweep; the publication is what the apply made it, and is not failed for this.
        try
        {
            await cleanup.DeleteAsync(outcome.Unused, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "The unused files of publication {PublicationId} are left for the sweep", publication.Id);
            return outcome.Applied ? null : outcome.FailedCode;
        }

        if (publication.Staged != "[]")
        {
            publication.Staged = "[]";
            await db.SaveChangesAsync(ct);
        }

        return outcome.Applied ? null : outcome.FailedCode;
    }

    /// <summary>Marks the link's automatic publishing paused with <paramref name="code"/>, telling whom a pause tells; saved with the failure.</summary>
    private async Task PauseAsync(Guid projectId, string code, CancellationToken ct)
    {
        var tracked = await db.PipelineProjects.FirstOrDefaultAsync(p => p.Id == projectId, ct);
        var cave = tracked is null ? null : await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == tracked.CaveFeatureId, ct);
        if (tracked is not null && cave is not null)
        {
            await followUps.PauseAsync(tracked, code, cave, ct);
        }
    }

    private async Task<string> FailAsync(PipelinePublication publication, string code, CancellationToken ct)
    {
        await cleanup.FailAsync(publication, code, ct);
        await db.SaveChangesAsync(ct);
        return code;
    }

    private async Task FailApartAsync(Guid publicationId, string code, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var apart = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var publication = await apart.PipelinePublications.FirstOrDefaultAsync(p => p.Id == publicationId, ct);
        if (publication is not { Status: PipelinePublicationStatus.Applying })
        {
            return;
        }

        await scope.ServiceProvider.GetRequiredService<PublicationCleanup>().FailAsync(publication, code, ct);
        await apart.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Lets go of everything this context tracks but the job. The queue records a failure it will
    /// not retry on the context the handler ran on, and saves whatever else that context holds with
    /// it whenever nothing was added: an apply that changed a cave's figures, a slot's document or
    /// the publication's own row and then threw would have those changes written after all, outside
    /// the transaction that rolled them back and over the failure just recorded apart.
    /// </summary>
    private void ForgetAllBut(ProcessingJob job)
    {
        foreach (var entry in db.ChangeTracker.Entries().ToList())
        {
            if (!ReferenceEquals(entry.Entity, job))
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    /// <summary>One record per run's end: the publication it was about, and the code it failed with.</summary>
    private void Record(PipelinePublication publication, string? failedCode)
    {
        if (!switches.Current.BackgroundJobs)
        {
            return;
        }

        activity.Enqueue(new ActivityRecord(
            clock.GetUtcNow(), new ActivityWho(UserId: publication.PublishedBy), ActivityWhere.ServerItself, ActivityKind.Job, ActivityOperation)
        {
            TargetType = ActivityTargetType,
            TargetId = publication.Id,
            ProblemCode = failedCode,
        });
    }
}
