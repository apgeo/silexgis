// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Pipelines.Checks;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Domain.Pipelines.Stages;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Releases;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// Publishing a linked repository's release into its caves: what a publication would do, asking
/// for one, and the publications made.
/// </summary>
/// <remarks>
/// <para>
/// The preview and the request decide with the same function the job applies, from the facts as
/// they are when asked: what the dialog shows is what would be done. The request's plan is advice
/// all the same — the job plans again when it starts and once more under the link's lock, and
/// that last plan is the one applied. A withheld output is never an error: it is in the plan and
/// in the result, with its code.
/// </para>
/// <para>
/// In order: the floor over every cave the link covers, See, Publish on the link, the publisher's
/// fitness for the targets asked (Write on each of their caves among it), the release and its
/// files, the plan.
/// </para>
/// </remarks>
internal static class PipelinePublishEndpoints
{
    internal static RouteGroupBuilder MapPipelinePublishEndpoints(this RouteGroupBuilder api)
    {
        var projects = api.MapGroup("/pipeline-projects/{id:guid}")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>();
        projects.MapGet("/releases/{number:int}/publish-preview", PreviewAsync)
            .WithName("previewPipelinePublication")
            .WithValidation<PublishPreviewQuery>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("What publishing a release would do for the caller, per target and output, and the powers it would need agreed to. Changes nothing.");
        projects.MapPost("/publications", PublishAsync)
            .WithName("publishPipelineRelease")
            .WithValidation<PipelinePublishRequest>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Publishes a release into its caves: answered at once with the publication, which a job then applies. A power the release needs and the request did not acknowledge is answered 409 pipeline_publish.acknowledgement_required with the powers. A release older than what a target named holds needs rollback, which switches automatic publishing off.");
        projects.MapGet("/publications", ListAsync)
            .WithName("listPipelinePublications")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The repository's publications, newest first, without what each did.");
        projects.MapPut("/publish-mode", SetModeAsync)
            .WithName("setPipelinePublishMode")
            .WithValidation<PipelinePublishModeRequest>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Sets how the repository's releases reach its caves. Publishing by hand needs the right to change the link. Either automatic mode needs Publish and the right to change every cave the link covers, and runs in the caller's name with the powers acknowledged; publishing every build is refused with pipeline_publish.mode_not_offered unless the server offers it. Choosing a mode clears a pause.");
        projects.MapGet("/publications/{number:int}", GetAsync)
            .WithName("getPipelinePublication")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("One publication of the repository, with what it did to each output and to the caves' records.");
        return api;
    }

    /// <summary>What a publication would do, decided for the caller as things are now.</summary>
    private sealed record Decision(
        PipelineProject Project,
        PipelineRelease Release,
        ReadRelease Read,
        IReadOnlyList<string> Targets,
        PublishPlan Plan,
        IReadOnlyDictionary<string, TargetLive> Live,
        bool OlderThanLive,
        IReadOnlySet<string> ProtectedTargets,
        LinkDrawing Drawing,
        StageRefusal? StageRefusal);

    private static async Task<Results<Ok<PublishPreviewDto>, UnauthorizedHttpResult, ProblemHttpResult>> PreviewAsync(
        Guid id,
        int number,
        [AsParameters] PublishPreviewQuery query,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        PublisherFitness fitness,
        PublishFactsReader factsReader,
        PipelineArtefactStore buildStore,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var targets = query.Targets is { Length: > 0 } named ? named : null;
        var (decision, problem) = await PlanAsync(
            db, access, protection, fitness, factsReader, buildStore, ctx, id, number, targets, query.Rollback == true, new HashSet<string>(),
            asShown: true, ct);
        if (problem is not null)
        {
            return problem;
        }

        var plan = decision!.Plan;
        var (actions, record) = await ViewAsync(db, protection, ctx, decision, ct);
        return TypedResults.Ok(new PublishPreviewDto(
            decision.Release.Number,
            LiveOf(decision.Read.Manifest.Targets, decision.Live),
            query.Rollback == true,
            plan.Refusal ?? decision.StageRefusal?.Code,
            actions,
            record,
            [.. plan.PowersAsked.Select(p => new PowerAskedDto(
                p.Name,
                PublicationResult.HolderName(p.From.Kind),
                p.From.RepositoryName,
                p.TargetId is { } target && decision.ProtectedTargets.Contains(target)))],
            PipelineCheckResultDto.Of(CheckReport.Read(decision.Release.Checks)),
            plan.Refusal is null ? decision.StageRefusal?.Stages ?? [] : []));
    }

    private static async Task<Results<Accepted<PipelinePublicationDto>, UnauthorizedHttpResult, ProblemHttpResult>> PublishAsync(
        Guid id,
        PipelinePublishRequest request,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        PublisherFitness fitness,
        PublishFactsReader factsReader,
        PipelineArtefactStore buildStore,
        PipelineAutoPublish autoPublish,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var acknowledged = (request.Acknowledge ?? []).ToHashSet(StringComparer.Ordinal);
        var (decision, problem) = await PlanAsync(
            db, access, protection, fitness, factsReader, buildStore, ctx, id, request.Release, request.Targets, request.Rollback,
            acknowledged, asShown: false, ct);
        if (problem is not null)
        {
            return problem;
        }

        var plan = decision!.Plan;
        if (plan.Refusal is { } refusal)
        {
            return RefusalOf(refusal);
        }

        if (decision.StageRefusal is { } waits)
        {
            return ApiProblems.Conflict(waits.Code, waits.Detail, "stages", waits.Stages);
        }

        if (PublishPlanner.NotAcknowledged(plan, acknowledged) is { Count: > 0 } powers)
        {
            return ApiProblems.Conflict(
                PublishCodes.AcknowledgementRequired, "This release does things that need your agreement first.", "powers", powers);
        }

        if (await PipelinePublications.ApplyingAsync(db, id, ct))
        {
            return ApiProblems.Conflict(PublishCodes.InProgress, "A publication of this repository is under way.");
        }

        var project = decision.Project;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // The link's lock first: a binding is changed under it, so the caves the publication is held
        // to are read as they stand when it is queued, and the apply reads the same binding.
        await PipelineStoreSql.LockProjectAsync(db, id, ct);
        var change = decision.OlderThanLive
            ? await autoPublish.OnRollbackAsync(project, ctx.UserId, ct)
            : AutoPublishChange.Unchanged;
        var covered = await PipelineCaves.OfPublicationAsync(db, project, decision.Release, decision.Targets, ct);
        var (publication, job) = await PipelinePublications.AddAsync(
            db,
            project,
            decision.Release,
            decision.Targets,
            covered,
            decision.OlderThanLive ? PipelinePublicationKind.Rollback : PipelinePublicationKind.Publish,
            PipelinePublicationMode.Manual,
            ctx.UserId,
            acknowledged,
            ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (PipelinePublications.IsAlreadyApplying(e))
        {
            return ApiProblems.Conflict(PublishCodes.InProgress, "A publication of this repository is under way.");
        }

        PipelinePublications.LinkJob(publication, job);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        var labels = await ProfileDirectory.ResolveLabelsAsync(db, await userAccessor.GetAsync(ct), [ctx.UserId], ct);
        var dto = ToDto(publication, decision.Release.Number, previousReleaseNumber: null, labels, result: null) with
        {
            AutoPublish = PipelineAutoPublish.Word(change),
        };
        return TypedResults.Accepted($"/api/v1/pipeline-projects/{id}/publications/{publication.Number}", dto);
    }

    private static async Task<Results<Ok<PagedResult<PipelinePublicationDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        Guid id,
        int? page,
        int? pageSize,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.See, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        // A publication is held to the caves on its own row: one made over a cave the caller may not
        // place is left out, as its page would be not found, and the count leaves it out too.
        var (p, size) = Paging.Normalize(page, pageSize);
        var all = await db.PipelinePublications.AsNoTracking()
            .Where(x => x.PipelineProjectId == id && x.Stage == PipelineStageNames.Live)
            .OrderByDescending(x => x.Number)
            .Select(x => new { x.Id, x.CoveredCaves })
            .ToListAsync(ct);
        var floor = await PipelineRowFloor.OfAsync(db, access, protection, ctx, found.Value!, ct);
        var open = (await floor.OpenAsync(all, row => row.CoveredCaves, ct)).Select(row => row.Id).ToList();

        var total = open.Count;
        var shownIds = open.Skip(Paging.Offset(p, size)).Take(size).ToList();
        var publications = await db.PipelinePublications.AsNoTracking()
            .Where(x => shownIds.Contains(x.Id))
            .OrderByDescending(x => x.Number)
            .ToListAsync(ct);
        var releases = await ReleaseNumbersAsync(db, publications, ct);
        var labels = await ProfileDirectory.ResolveLabelsAsync(
            db, await userAccessor.GetAsync(ct), publications.Select(x => x.PublishedBy).OfType<Guid>().Distinct(), ct);
        return TypedResults.Ok(new PagedResult<PipelinePublicationDto>(
            [.. publications.Select(x => ToDto(
                x,
                releases.GetValueOrDefault(x.PipelineReleaseId),
                x.PreviousReleaseId is { } previous ? releases.GetValueOrDefault(previous) : null,
                labels,
                result: null))],
            p,
            size,
            total));
    }

    private static async Task<Results<Ok<PipelinePublicationDto>, UnauthorizedHttpResult, ProblemHttpResult>> GetAsync(
        Guid id,
        int number,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.PublicationAsync(db, access, protection, ctx, id, number, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var publication = found.Value!;
        var releases = await ReleaseNumbersAsync(db, [publication], ct);
        var labels = await ProfileDirectory.ResolveLabelsAsync(
            db, await userAccessor.GetAsync(ct), publication.PublishedBy is { } by ? [by] : [], ct);
        var result = await ResultViewAsync(db, protection, ctx, publication, ct);
        return TypedResults.Ok(ToDto(
            publication,
            releases.GetValueOrDefault(publication.PipelineReleaseId),
            publication.PreviousReleaseId is { } previous ? releases.GetValueOrDefault(previous) : null,
            labels,
            result));
    }

    /// <summary>
    /// Sets the link's publishing mode. Stopping automatic publishing is the safe direction and
    /// needs only the right to change the link; starting it runs in the caller's name, so the caller
    /// must be able to publish every target the link's settings have now — Publish, and Write on
    /// every cave it covers — exactly as a publication by hand would ask.
    /// </summary>
    private static async Task<Results<Ok<PipelineProjectDto>, UnauthorizedHttpResult, ProblemHttpResult>> SetModeAsync(
        Guid id,
        PipelinePublishModeRequest request,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        IAppSettingsService settings,
        IOptions<PipelineOptions> options,
        PublisherFitness fitness,
        PipelineAutoPublish autoPublish,
        Infrastructure.Pipelines.Sharing.PipelineShares shares,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var automatic = AutoPublishRules.IsAutomatic(request.Mode);
        var right = automatic ? PipelineRight.Publish : PipelineRight.Edit;
        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, right, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        // The link's row is held to the end of the change, as a publication's apply and the settings
        // route hold it: two changes that cross are made one after the other, the second on what the
        // first left, and a publication being applied finishes on the mode it began under.
        await using var hold = await Concurrency.HoldIfMatchAsync(http, db, VersionedTable.PipelineProjects, id, ct);
        if (hold.Refusal is { } stale)
        {
            return stale;
        }

        found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, right, ct);
        if (found.Problem is { } changed)
        {
            return changed;
        }

        var project = found.Value!;
        if (request.Mode == PipelinePublishMode.EveryBuild && !options.Value.PublishEveryBuildOffered)
        {
            return ApiProblems.Conflict(PublishCodes.ModeNotOffered, "This server does not offer publishing every build.");
        }

        if (automatic && PublisherFitness.CodeOf(await fitness.CheckAsync(ctx.UserId, project, release: null, targets: null, ct)) is { } unfit)
        {
            return ApiProblems.Forbidden(unfit);
        }

        await autoPublish.SetModeAsync(project, request.Mode, ctx.UserId, automatic ? request.Acknowledge ?? [] : [], ct);
        await db.SaveChangesAsync(ct);
        await hold.AnswerAsync(ct);
        return TypedResults.Ok(await PipelineEndpoints.AnswerAsync(
            db, access, protection, settings, ctx, await userAccessor.GetAsync(ct), project, found.Cave!, shares, ct));
    }

    /// <summary>
    /// The checks every publishing route makes, in order, and the plan: the problem to answer, or
    /// the decision. A planner's refusal is not a problem here — the preview shows it, the request
    /// answers it.
    /// </summary>
    /// <param name="asShown">
    /// For a plan that is shown and not carried out: a document, a sheet or a layer the caller is not shown
    /// does not exist for them, so the plan is made as of a link that has made no such thing. A publication is planned on what
    /// is there.
    /// </param>
    private static async Task<(Decision? Decision, ProblemHttpResult? Problem)> PlanAsync(
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        PublisherFitness fitness,
        PublishFactsReader factsReader,
        PipelineArtefactStore buildStore,
        AccessContext ctx,
        Guid id,
        int number,
        IReadOnlyList<string>? targets,
        bool rollback,
        IReadOnlySet<string> acknowledged,
        bool asShown,
        CancellationToken ct)
    {
        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.Publish, ct);
        if (found.Problem is { } problem)
        {
            return (null, problem);
        }

        var project = found.Value!;

        var release = await db.PipelineReleases.AsNoTracking()
            .FirstOrDefaultAsync(r => r.PipelineProjectId == id && r.Number == number, ct);
        // A release made over a cave the link no longer covers is held to it: not found to whoever
        // cannot place that cave, before anything is said of their fitness.
        if (release is not null && !await PipelineAccess.PlacesHeldAsync(db, access, protection, ctx, project, release.CoveredCaves, ct))
        {
            return (null, ApiProblems.NotFound(PublishCodes.ReleaseNotFound));
        }

        var read = release is null ? null : await ReleaseManifests.LoadAsync(db, release, ct);
        var wanted = targets ?? (read is null ? null : PublishPlanner.TargetsOf(read.Manifest));

        // The publisher's fitness for the targets asked: Write on each of their caves, and every
        // cave the release was built over placed.
        var verdict = await fitness.CheckAsync(ctx.UserId, project, release, wanted?.ToList(), ct);
        if (PublisherFitness.CodeOf(verdict) is { } unfit)
        {
            return (null, ApiProblems.Forbidden(unfit));
        }

        if (release is null || read is null || wanted is null)
        {
            return (null, ApiProblems.NotFound(PublishCodes.ReleaseNotFound));
        }

        var live = await PipelinePublications.LiveAsync(db, id, ct);
        var facts = await factsReader.ReadAsync(project, read.Manifest, wanted, ctx, automatic: false, forUpdate: false, ct);
        if (asShown)
        {
            var hidden = await SlotCaves.WithheldIdsAsync(db, protection, ctx, [.. facts.Slots.Select(s => (s.Role, s.EntityId))], ct);
            facts = facts with
            {
                Slots = [.. facts.Slots.Where(s => s.EntityId is not { } thing || !hidden.Contains(thing))],
            };
        }

        var plan = PublishPlanner.Plan(read.Manifest, facts, new PublishAsk(targets, rollback, acknowledged, read.CaveRecord));

        // A file the plan writes must still be in the build store: a build no longer kept takes its
        // files with it, and a rollback to it can then put back only what nothing changed since.
        foreach (var action in plan.Actions.Where(a => a.Kind is PublishActionKind.Create or PublishActionKind.Update))
        {
            var output = read.Outputs.FirstOrDefault(o => o.TargetId == action.TargetId && o.OutputId == action.OutputId && o.Sha256 == action.Sha256);
            if (output is null || !buildStore.Holds(output.Sha256, output.SizeBytes))
            {
                return (null, ApiProblems.Conflict(PublishCodes.ReleaseFilesGone, "This release's files were removed with its build."));
            }
        }

        var older = wanted.Any(t => live.TryGetValue(t, out var held) && held.ReleaseNumber > release.Number);
        var protectedTargets = facts.Targets.Where(t => t.Protected).Select(t => t.TargetId).ToHashSet(StringComparer.Ordinal);
        var stageRefusal = await ReleaseStages.LiveRefusalAsync(db, release, ct);

        // The caves the publication would be held to, as the publish route records them on its row: every
        // document, sheet and layer it writes may draw every one of them.
        var covered = await PipelineCaves.OfPublicationAsync(db, project, release, wanted, ct);
        var drawing = await LinkDrawingAsync(db, protection, id, covered, ct);
        return (new Decision(project, release, read, wanted, plan, live, older, protectedTargets, drawing, stageRefusal), null);
    }

    /// <summary>The status a planner's refusal is answered with.</summary>
    private static ProblemHttpResult RefusalOf(string code) => code switch
    {
        PublishCodes.TargetUnknown => ApiProblems.BadRequest(code, "The release has no such target."),
        PublishCodes.CaveWriteRequired or PublishCodes.PublishRightRequired or PublishCodes.PublisherUnfit => ApiProblems.Forbidden(code),
        PublishCodes.OlderThanLive => ApiProblems.Conflict(code, "This release is older than what is published. Roll back to it instead."),
        PublishCodes.CurrentTwice or PublishCodes.CaveRecordTwice => ApiProblems.Conflict(code, "Two targets ask for the same thing of one cave."),
        _ => ApiProblems.Conflict(code),
    };

    private static IReadOnlyList<TargetLiveDto> LiveOf(IReadOnlyList<string> targets, IReadOnlyDictionary<string, TargetLive> live) =>
        [.. targets.Select(t => live.TryGetValue(t, out var held)
            ? new TargetLiveDto(t, held.ReleaseNumber, held.PublicationNumber)
            : new TargetLiveDto(t, null, null))];

    /// <summary>
    /// The plan as the result a publication would keep — written by the same function — with each
    /// slot's thing, its cave's name and, for a thing changed by hand, the release last written into it.
    /// </summary>
    private static async Task<(IReadOnlyList<PublishActionDto> Actions, IReadOnlyList<CaveRecordChangeDto> Record)> ViewAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext ctx, Decision decision, CancellationToken ct)
    {
        var (manifest, targets, plan) = (decision.Read.Manifest, decision.Targets, decision.Plan);
        var slotIds = plan.Actions.Select(a => a.SlotId).OfType<Guid>().ToList();
        var slots = await db.PipelineSlots.AsNoTracking().Where(s => slotIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        var lastReleases = slots.Values.Select(s => s.LastReleaseId).OfType<Guid>().Distinct().ToList();
        var releaseNumbers = await db.PipelineReleases.AsNoTracking()
            .Where(r => lastReleases.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Number, ct);
        var applied = plan.Actions
            .Select(a => new AppliedAction(a, a.SlotId is { } slotId && slots.TryGetValue(slotId, out var slot) ? EntityOf(slot) : null))
            .ToList();
        var (result, _) = PublicationResult.Build(Guid.Empty, manifest, targets, applied, plan.CaveRecord);

        var cavesOfTargets = plan.Actions.Where(a => a.CaveId is not null)
            .GroupBy(a => a.TargetId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().CaveId, StringComparer.Ordinal);
        var caveIds = plan.Actions.Select(a => a.CaveId).Concat(plan.CaveRecord.Select(c => (Guid?)c.CaveId)).OfType<Guid>().Distinct().ToList();
        var names = await CaveNamesAsync(db, caveIds, ct);
        var protectedCaves = await ProtectedCavesAsync(db, caveIds, ct);
        var drawings = await DrawingsAsync(db, protection, ctx, result, decision.Drawing, caveIds, ct);

        var actions = new List<PublishActionDto>();
        for (var i = 0; i < result.Actions.Count; i++)
        {
            var planned = i < plan.Actions.Count ? plan.Actions[i] : null;
            var caveId = planned is not null ? planned.CaveId : cavesOfTargets.GetValueOrDefault(result.Actions[i].Target);
            int? since = planned is { ChangedByHand: true, SlotId: { } slotId }
                && slots.TryGetValue(slotId, out var slot) && slot.LastReleaseId is { } last
                && releaseNumbers.TryGetValue(last, out var lastNumber)
                    ? lastNumber
                    : null;
            actions.Add(ActionOf(result.Actions[i], caveId, names, protectedCaves, decision.Drawing, drawings, since));
        }

        return (actions, [.. result.CaveRecord.Select(RecordOf)]);
    }

    /// <summary>
    /// What a publication did, from its result, with the caves of the slots its rows name. A document,
    /// a sheet and a layer keep the caves of every publication that wrote them, so a publication may be open
    /// to a person whom one of them is not shown: what it did to that one is left out for them.
    /// </summary>
    private static async Task<(IReadOnlyList<PublishActionDto> Actions, IReadOnlyList<CaveRecordChangeDto> Record)?> ResultViewAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext ctx, PipelinePublication publication, CancellationToken ct)
    {
        if (publication.Status != PipelinePublicationStatus.Applied)
        {
            return null;
        }

        var result = PublicationResult.Parse(publication.Result);
        var caves = await (
            from row in db.PipelinePublicationOutputs.AsNoTracking()
            join slot in db.PipelineSlots.AsNoTracking() on row.PipelineSlotId equals slot.Id
            where row.PipelinePublicationId == publication.Id
            select new { row.TargetId, row.OutputId, slot.CaveFeatureId })
            .ToListAsync(ct);
        var caveOf = caves
            .GroupBy(c => (c.TargetId, c.OutputId))
            .ToDictionary(g => g.Key, g => (Guid?)g.First().CaveFeatureId);
        var caveOfTarget = caves
            .GroupBy(c => c.TargetId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (Guid?)g.First().CaveFeatureId, StringComparer.Ordinal);
        var names = await CaveNamesAsync(
            db, [.. caves.Select(c => c.CaveFeatureId).Concat(result.CaveRecord.Select(c => c.Cave)).Distinct()], ct);
        var protectedCaves = await ProtectedCavesAsync(db, [.. caves.Select(c => c.CaveFeatureId).Distinct()], ct);
        var link = await LinkDrawingAsync(db, protection, publication.PipelineProjectId, publication.CoveredCaves, ct);
        var drawings = await DrawingsAsync(db, protection, ctx, result, link, [.. caves.Select(c => c.CaveFeatureId).Distinct()], ct);
        var actions = result.Actions
            .Where(a => !(a.EntityId is { } entity && drawings.Hidden.Contains(entity)))
            .Select(a => ActionOf(
                a,
                caveOf.GetValueOrDefault((a.Target, a.Output)) ?? caveOfTarget.GetValueOrDefault(a.Target),
                names,
                protectedCaves,
                link,
                drawings,
                since: null))
            .ToList();
        return (actions, [.. result.CaveRecord.Select(RecordOf)]);
    }

    private static PublishActionDto ActionOf(
        PublicationResultAction action,
        Guid? caveId,
        IReadOnlyDictionary<Guid, string?> names,
        IReadOnlySet<Guid> protectedCaves,
        LinkDrawing link,
        ResultDrawings drawings,
        int? since)
    {
        // A protected cave's document is never attached to the cave: the publisher is told it is
        // not among the cave's documents, and where the people who may place the cave find it. That says
        // who sees it, so what is said of a file that draws a protected cave is not said as well.
        var written = action.Outcome != PublicationResult.OutcomeName(PipelinePublishOutcome.Withheld);
        var notOnCaveDocuments = written
            && action.Role == PublicationResult.RoleName(PipelineSlotRole.Document)
            && caveId is { } documentCave
            && protectedCaves.Contains(documentCave);
        var onlyForPlacers = written && !notOnCaveDocuments && DrawingRoles.ContainsKey(action.Role)
            && (link.Protected || (action.EntityId is { } held && drawings.OfProtected.Contains(held)));
        return new(
        action.Target,
        caveId,
        caveId is { } cave ? names.GetValueOrDefault(cave) : null,
        action.Output,
        action.Role,
        action.Outcome switch
        {
            "created" => "create",
            "updated" => "update",
            _ => action.Outcome,
        },
        action.Code,
        action.EntityId,
        action.ChangedByHand,
        since,
        action.Notes is { } notes
            ? new SlotNotesDto(notes.Narrowed, notes.Detached, notes.AttachedElsewhere, notes.TieRestored, notes.AdoptedFromVersion)
            : null,
        action.StationLinksLost,
        action.ReadingFailed,
        NotOnCaveDocuments: notOnCaveDocuments,
        OnlyForPlacers: onlyForPlacers,
        ReadByFewer: written && !onlyForPlacers && action.Role == PublicationResult.RoleName(PipelineSlotRole.VectorLayer)
            && caveId is { } layerCave && drawings.ReadByFewer(layerCave, action.EntityId));
    }

    /// <summary>The kinds of thing that may draw every cave of their repository, as a result names them.</summary>
    private static readonly IReadOnlyDictionary<string, PipelineSlotRole> DrawingRoles =
        new[] { PipelineSlotRole.Document, PipelineSlotRole.MapSheet, PipelineSlotRole.VectorLayer }
            .ToDictionary(PublicationResult.RoleName, StringComparer.Ordinal);

    /// <summary>
    /// The caves a file of the link may draw, and whether the location of one of them is protected, or that
    /// cave is gone for good: a document or a sheet is then shown only to whoever may place each protected
    /// one, and a layer only to whoever may place every one.
    /// </summary>
    private sealed record LinkDrawing(IReadOnlyList<Guid> Caves, bool Protected);

    private static async Task<LinkDrawing> LinkDrawingAsync(
        SilexGisDbContext db, FeatureProtection protection, Guid projectId, IReadOnlyCollection<Guid> covered, CancellationToken ct)
    {
        var caves = await SlotCaves.DrawnAsync(db, projectId, covered, ct);
        return new LinkDrawing(caves, (await SlotCaves.ProtectedAsync(db, protection, caves, ct)).Count > 0);
    }

    /// <summary>
    /// Of the documents, sheets and layers a result names: those the caller is not shown, those that draw a cave whose
    /// location is protected — of an earlier publication too, whose cave the link covers no more — and the layers
    /// that draw a cave fewer people read than the one they are published to, which such a layer then has for readers.
    /// </summary>
    private sealed record ResultDrawings(
        IReadOnlySet<Guid> Hidden, IReadOnlySet<Guid> OfProtected, Func<Guid, Guid?, bool> ReadByFewer);

    private static async Task<ResultDrawings> DrawingsAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext ctx, PublicationResult result, LinkDrawing link,
        IReadOnlyCollection<Guid> targetCaves, CancellationToken ct)
    {
        var things = result.Actions
            .Where(a => a.EntityId is not null && DrawingRoles.ContainsKey(a.Role))
            .Select(a => (DrawingRoles[a.Role], a.EntityId)).Distinct().ToList();
        var caves = await SlotCaves.OfAsync(db, things, ct);
        Guid[] all = [.. caves.Values.SelectMany(c => c).Distinct()];
        var protectedCaves = await SlotCaves.ProtectedAsync(db, protection, all, ct);
        var fewer = await SlotCaves.ReadByFewerAsync(db, [.. all.Concat(link.Caves).Concat(targetCaves).Distinct()], ct);
        return new ResultDrawings(
            await SlotCaves.WithheldIdsAsync(db, protection, ctx, things, ct),
            caves.Where(c => c.Value.Overlaps(protectedCaves)).Select(c => c.Key).ToHashSet(),
            (cave, thing) => link.Caves.Concat(thing is { } id ? caves.GetValueOrDefault(id) ?? [] : []).Any(c => fewer(c, cave)));
    }

    private static CaveRecordChangeDto RecordOf(PublicationResultRecord change) => new(
        change.Target,
        change.Cave,
        change.Field,
        change.Old is { } old ? Math.Round((decimal)old, 2) : null,
        change.New is { } value ? Math.Round((decimal)value, 2) : null,
        change.Agreement,
        change.Code,
        change.LastWrittenBy);

    private static PipelinePublicationDto ToDto(
        PipelinePublication publication,
        int releaseNumber,
        int? previousReleaseNumber,
        IReadOnlyDictionary<Guid, string> labels,
        (IReadOnlyList<PublishActionDto> Actions, IReadOnlyList<CaveRecordChangeDto> Record)? result) => new(
        publication.Number,
        releaseNumber,
        previousReleaseNumber,
        publication.Kind == PipelinePublicationKind.Rollback ? "rollback" : "publish",
        publication.Mode == PipelinePublicationMode.Automatic ? "automatic" : "manual",
        publication.Status switch
        {
            PipelinePublicationStatus.Applied => "applied",
            PipelinePublicationStatus.Failed => "failed",
            _ => "applying",
        },
        publication.Status == PipelinePublicationStatus.Applying && publication.StartedAt is null,
        publication.ErrorCode,
        publication.PublishedBy is { } by ? new PipelineOwnerDto(by, labels.GetValueOrDefault(by) ?? string.Empty) : null,
        publication.StartedAt,
        publication.FinishedAt,
        publication.Targets,
        publication.Acknowledged,
        result?.Actions,
        result?.Record,
        Tag: publication.TagName is { } tag ? new PublicationTagDto(tag, publication.TaggedAt, publication.TagErrorCode) : null);

    private static async Task<Dictionary<Guid, int>> ReleaseNumbersAsync(
        SilexGisDbContext db, IReadOnlyCollection<PipelinePublication> publications, CancellationToken ct)
    {
        var ids = publications.Select(p => p.PipelineReleaseId)
            .Concat(publications.Select(p => p.PreviousReleaseId).OfType<Guid>())
            .Distinct()
            .ToList();
        return await db.PipelineReleases.AsNoTracking().Where(r => ids.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Number, ct);
    }

    private static async Task<IReadOnlyDictionary<Guid, string?>> CaveNamesAsync(SilexGisDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        await db.Features.AsNoTracking().Where(f => ids.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.Name, ct);

    /// <summary>Of these caves, those whose location is protected now.</summary>
    private static async Task<IReadOnlySet<Guid>> ProtectedCavesAsync(SilexGisDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct) =>
        (await db.Features.AsNoTracking().Where(f => ids.Contains(f.Id) && f.IsProtectedEffective).Select(f => f.Id).ToListAsync(ct)).ToHashSet();

    private static Guid? EntityOf(PipelineSlot slot) => slot.Role switch
    {
        PipelineSlotRole.Model => slot.SurveyModelId,
        PipelineSlotRole.Document => slot.DocumentId,
        PipelineSlotRole.MapSheet => slot.GeoreferencedMapId,
        PipelineSlotRole.VectorLayer => slot.GeofileId,
        _ => null,
    };
}
