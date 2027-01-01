// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Releases;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>Binds one target of a linked repository to a cave other than the link's own.</summary>
/// <param name="CaveId">The cave the target is to publish to; the link's own cave unbinds it.</param>
public sealed record PipelineTargetCaveRequest(Guid? CaveId);

public sealed class PipelineTargetCaveRequestValidator : AbstractValidator<PipelineTargetCaveRequest>
{
    public PipelineTargetCaveRequestValidator()
    {
        RuleFor(x => x.CaveId).NotNull().NotEqual(Guid.Empty).WithMessage("Name the cave the target is to publish to.");
    }
}

/// <summary>A link's targets after one was bound or unbound, and what that did to its automatic publishing.</summary>
/// <param name="Targets">The targets, each with the cave it publishes to.</param>
/// <param name="AutoPublish">
/// <c>unchanged</c>; <c>switchedOff</c>, because the caller could not publish the link themselves
/// and it ran in somebody else's name; <c>takenOver</c>, because the caller could, and it now runs
/// in theirs with nothing agreed to yet; <c>powersCleared</c>, because it runs in the caller's name
/// and what they had agreed to it creating was for the caves the link fed before.
/// </param>
public sealed record PipelineTargetsAnswerDto(IReadOnlyList<PipelineTargetDto> Targets, string AutoPublish);

/// <summary>
/// Binding a link's target to another cave, and unbinding it back to the link's own.
/// </summary>
/// <remarks>
/// <para>
/// A binding is a change of what the link builds for whom: the cave it binds to is then covered by
/// the link, so its fixed points are in the link's builds, and whoever cannot place that cave
/// exactly no longer sees the link. Both routes ask the right to change the link's source — the
/// floor, Write on the link, Write on its own cave — and Write on every cave the binding touches:
/// the cave bound to, which must be placed exactly, and the cave left. A cave left that is in the
/// bin or gone for good asks nothing more: nobody can place it.
/// </para>
/// <para>
/// Binding retires the target's slots: what it published into the cave it leaves stays there, no
/// longer tended by the link. It is a change of the link's definition for automatic publishing, as
/// an edit of the settings is: done by somebody else than the account it runs as, it is taken over
/// by a caller who could publish it, and switched off otherwise. A binding is changed under the
/// link's row lock, and never while a publication of the link applies.
/// </para>
/// </remarks>
internal static class PipelineTargetEndpoints
{
    internal static RouteGroupBuilder MapPipelineTargetEndpoints(this RouteGroupBuilder api)
    {
        var link = api.MapGroup("/pipeline-projects/{id:guid}")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>();
        link.MapPut("/targets/{targetId}/cave", BindAsync)
            .WithName("bindPipelineTarget")
            .WithValidation<PipelineTargetCaveRequest>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Binds one target of the repository's definition to another cave. Needs the right to change the repository's source and Write on the cave bound to, which the caller must place exactly, and on the cave left. Retires the target's slots. People who cannot place the cave bound to no longer see the repository; refused when that would take it from the repository's owner or from the account its automatic publishing runs as.");
        link.MapDelete("/targets/{targetId}/cave", UnbindAsync)
            .WithName("unbindPipelineTarget")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Unbinds one target, back to the repository's own cave — also a target the definition no longer names, whose binding still holds the repository to its cave. Needs what binding needs of the cave left. Builds, releases and publications made while it was bound stay hidden from people who cannot place that cave.");
        return api;
    }

    private static Task<Results<Ok<PipelineTargetsAnswerDto>, UnauthorizedHttpResult, ProblemHttpResult>> BindAsync(
        Guid id,
        string targetId,
        PipelineTargetCaveRequest request,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        PipelineAutoPublish autoPublish,
        PipelineOwnerFitness ownerFitness,
        TimeProvider clock,
        IGitServer gitServer,
        GitServerSyncQueue gitSync,
        HostedRepositoryGenerations generations,
        CancellationToken ct) =>
        ChangeAsync(id, targetId, request.CaveId!.Value, db, access, protection, accessAccessor, autoPublish, ownerFitness, clock, gitServer, gitSync, generations, ct);

    private static Task<Results<Ok<PipelineTargetsAnswerDto>, UnauthorizedHttpResult, ProblemHttpResult>> UnbindAsync(
        Guid id,
        string targetId,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        PipelineAutoPublish autoPublish,
        PipelineOwnerFitness ownerFitness,
        TimeProvider clock,
        IGitServer gitServer,
        GitServerSyncQueue gitSync,
        HostedRepositoryGenerations generations,
        CancellationToken ct) =>
        ChangeAsync(id, targetId, null, db, access, protection, accessAccessor, autoPublish, ownerFitness, clock, gitServer, gitSync, generations, ct);

    /// <param name="caveId">The cave to bind to; null, or the link's own cave, unbinds.</param>
    private static async Task<Results<Ok<PipelineTargetsAnswerDto>, UnauthorizedHttpResult, ProblemHttpResult>> ChangeAsync(
        Guid id,
        string targetId,
        Guid? caveId,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        PipelineAutoPublish autoPublish,
        PipelineOwnerFitness ownerFitness,
        TimeProvider clock,
        IGitServer gitServer,
        GitServerSyncQueue gitSync,
        HostedRepositoryGenerations generations,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!PipelineNames.IsName(targetId))
        {
            return ApiProblems.BadRequest(ProblemCodeRules.GenericCode, "A target's id is a lower-case name: letters, digits and single hyphens.");
        }

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.EditSource, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var project = found.Value!;
        var own = found.Cave!;
        var wanted = caveId ?? own.Id;

        // Binding asks the definition to name the target; unbinding asks only that a binding is
        // there, so a binding kept for a target the definition no longer names can be taken back —
        // it holds the link to its cave until it is.
        if (!(await PipelineCaves.DefinitionTargetsAsync(db, id, ct)).Contains(targetId, StringComparer.Ordinal)
            && (wanted != own.Id || !await db.PipelineProjectTargets.AnyAsync(t => t.PipelineProjectId == id && t.TargetId == targetId, ct)))
        {
            return ApiProblems.NotFound(PublishCodes.TargetNotFound);
        }

        if (wanted != own.Id && (await PipelineAccess.LinkCaveAsync(db, access, protection, ctx, wanted, ct)).Problem is { } bindProblem)
        {
            return bindProblem;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PipelineStoreSql.LockProjectAsync(db, id, ct);
        if (await PipelinePublications.ApplyingAsync(db, id, ct))
        {
            return ApiProblems.Conflict(PublishCodes.InProgress, "A publication of this repository is under way.");
        }

        // Read again under the lock: how the link publishes is decided on its row as it stands now.
        await db.Entry(project).ReloadAsync(ct);
        var binding = await db.PipelineProjectTargets.FirstOrDefaultAsync(t => t.PipelineProjectId == id && t.TargetId == targetId, ct);
        Guid? current = binding is null ? own.Id : binding.CaveFeatureId;
        var change = AutoPublishChange.Unchanged;
        if (current != wanted)
        {
            // The cave left is asked what the cave bound to was: whoever may not change it may not
            // take its target away from it. One in the bin or gone for good is placed by nobody.
            if (current is { } left && left != own.Id
                && await db.Features.AsNoTracking().AnyAsync(f => f.Id == left, ct)
                && (await PipelineAccess.LinkCaveAsync(db, access, protection, ctx, left, ct)).Problem is { } leaveProblem)
            {
                return leaveProblem;
            }

            if (wanted != own.Id && await WhoWouldLoseAsync(db, ownerFitness, project, ctx.UserId, targetId, wanted, ct) is { } lost)
            {
                return lost;
            }

            if (wanted == own.Id)
            {
                db.PipelineProjectTargets.Remove(binding!);
            }
            else if (binding is null)
            {
                db.PipelineProjectTargets.Add(new PipelineProjectTarget
                {
                    PipelineProjectId = id,
                    TargetId = targetId,
                    CaveFeatureId = wanted,
                    BoundBy = ctx.UserId,
                });
            }
            else
            {
                binding.CaveFeatureId = wanted;
                binding.CaveSurveyId = null;
                binding.BoundBy = ctx.UserId;
            }

            if (wanted != own.Id)
            {
                await SlotCaves.AddAsync(db, id, wanted, ct);
            }

            // What the target published into the cave it leaves stays there, no longer the link's to tend.
            var now = clock.GetUtcNow();
            foreach (var slot in await db.PipelineSlots
                .Where(s => s.PipelineProjectId == id && s.TargetId == targetId && s.RetiredAt == null)
                .ToListAsync(ct))
            {
                slot.RetiredAt = now;
            }

            db.AuditEntries.Add(new AuditEntry
            {
                UserId = ctx.UserId,
                Action = AuditActions.Updated,
                EntityType = PipelineOwnership.AuditEntityType,
                EntityId = id.ToString(),
                Changes = JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["binding"] = new Dictionary<string, string?>
                    {
                        ["target"] = targetId,
                        ["old"] = current?.ToString(),
                        ["new"] = wanted.ToString(),
                    },
                }),
            });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // The link itself is held by its lock: what is gone is something it wrote.
                return ApiProblems.Conflict(PublishCodes.ChangedMeanwhile, "Something this repository's link wrote was deleted meanwhile; try again.");
            }

            // Saved first: whether the caller could publish the link is asked of the caves it covers now.
            change = await autoPublish.OnBindingAsync(project, ctx.UserId, toAnotherCave: wanted != own.Id, ct);
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);

        // A binding is a change of the link's caves: on a hosted link the cave joins its
        // repository's set — which only narrows who may clone it — and the git server follows at once.
        await PipelineHostedSource.LinkedAsync(project, db, gitServer, gitSync, generations, clock, ct);
        var floor = await PipelineRowFloor.OfAsync(db, access, protection, ctx, project, ct);
        var live = await floor.LiveAsync(id, ct);
        return TypedResults.Ok(new PipelineTargetsAnswerDto(
            await PipelineReleaseMapping.TargetsAsync(db, id, own, live, ct), PipelineAutoPublish.Word(change)));
    }

    /// <summary>
    /// The refusal when binding <paramref name="targetId"/> to <paramref name="caveId"/> would take
    /// the link from its owner, or from the account its automatic publishing runs as, without a
    /// word: they cannot place that cave, so the link would answer them "not found", its branch
    /// watch would pause and nobody would be told. Null when nobody would lose it by this binding —
    /// somebody who cannot place a cave the link covers already is not counted.
    /// </summary>
    /// <remarks>
    /// The caller is not asked: the route has just asked them to place the cave. A full administrator
    /// is refused the same way, and hands the link over first. The refusal names the role that would
    /// lose the link, never why that account cannot place the cave.
    /// </remarks>
    private static async Task<ProblemHttpResult?> WhoWouldLoseAsync(
        SilexGisDbContext db, PipelineOwnerFitness ownerFitness, PipelineProject project, Guid callerId,
        string targetId, Guid caveId, CancellationToken ct)
    {
        var after = await PipelineCaves.CoveredWithAsync(db, project, targetId, caveId, ct);
        async Task<bool> LosesAsync(Guid accountId) =>
            await ownerFitness.CheckAsync(project, accountId, after, ct) == PipelineOwnerVerdict.CannotPlaceCave
            && await ownerFitness.CheckAsync(project, accountId, ct) != PipelineOwnerVerdict.CannotPlaceCave;

        if (project.OwnerUserId != callerId && await LosesAsync(project.OwnerUserId))
        {
            return ApiProblems.Conflict(
                PublishCodes.OwnerWouldLoseLink,
                "The repository's owner cannot see that cave's exact position, so binding the target to it would take the repository from them. Hand the repository over first.");
        }

        if (project.PublishMode != PipelinePublishMode.Manual
            && project.AutoPublishBy is { } publisher
            && publisher != callerId
            && await LosesAsync(publisher))
        {
            return ApiProblems.Conflict(
                PublishCodes.AutoPublisherWouldLoseLink,
                "The account automatic publishing runs as cannot see that cave's exact position, so binding the target to it would take the repository from them. Switch automatic publishing to by hand first.");
        }

        return null;
    }
}
