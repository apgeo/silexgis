// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Permissions;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// Who owns a linked repository, and handing links to another owner: one link, or every link of an
/// account that is to be deleted.
/// </summary>
/// <remarks>
/// <para>
/// These routes answer whether or not builds are switched on. An account that owns a link cannot
/// be deleted — the link's owner is held by a restricting key — so the way to free it must not
/// disappear with the switch. They move rows and start nothing.
/// </para>
/// <para>
/// Ownership gives every action on a link, so handing one over is a grant of all of them, and is
/// bounded like one: only the owner, a full administrator, or somebody who holds every action an
/// owner holds may give it, and only to an account that could build it — one that could not would
/// pause the link's automatic builds the moment it took it. It takes effect at once; the new owner
/// is told, by whom and what owning it means.
/// </para>
/// </remarks>
public static class PipelineOwnerEndpoints
{
    /// <summary>The caller manages the link but does not hold everything its owner holds.</summary>
    public const string HandOverExceedsCode = "pipeline_project.hand_over_exceeds";

    public const string OwnerUnfitCode = PipelineProjectRules.OwnerUnfitCode;

    public static RouteGroupBuilder MapPipelineOwnerEndpoints(this RouteGroupBuilder api)
    {
        api.MapPut("/pipeline-projects/{id:guid}/owner", HandOverAsync)
            .WithTags("Pipelines")
            .WithName("handOverPipelineProject")
            .WithValidation<HandOverPipelineProjectRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Makes another account the owner of a linked repository, at once; the new owner is told. Needs managing the link and holding everything its owner holds, and an owner who could build it.");

        var users = api.MapGroup("/users/{id:guid}/pipeline-projects").WithTags("Pipelines");
        users.MapGet("/", ListOwnedAsync)
            .WithName("listUserPipelineProjects")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithSummary("The linked repositories an account owns: those the caller could see by name, and how many others. Needs the right to delete accounts.");
        users.MapPost("/hand-over", HandOverAllAsync)
            .WithName("handOverUserPipelineProjects")
            .WithValidation<HandOverUserPipelineProjectsRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithSummary("Hands every linked repository of an account, that the caller may hand over and the new owner could build, to another account. Needs the right to delete accounts.");
        return api;
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> HandOverAsync(
        Guid id,
        HandOverPipelineProjectRequest request,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        PipelineOwnerFitness fitness,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        GitServerSyncQueue gitSync,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        if (ctx is null || user is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.Manage, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var project = found.Value!;
        if (!await PipelineAccess.MayGiveAsync(access, ctx, project, ct))
        {
            return ApiProblems.Forbidden(HandOverExceedsCode,
                "Handing a repository over gives the new owner every right on it; only its owner, a full administrator or somebody who holds all of them may.");
        }

        if (request.UserId == project.OwnerUserId)
        {
            return TypedResults.NoContent();
        }

        if (await fitness.CheckAsync(project, request.UserId, ct) != PipelineOwnerVerdict.Fit)
        {
            return ApiProblems.UnprocessableContent(OwnerUnfitCode,
                "That account could not build this repository, so it cannot own it.");
        }

        await PipelineOwnership.HandOverAsync(db, user, project, found.Cave!, request.UserId, ct);
        await db.SaveChangesAsync(ct);

        // The owner holds every right on the link, on the git server too.
        await gitSync.NowAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<UserPipelineProjectsDto>, UnauthorizedHttpResult, ProblemHttpResult>> ListOwnedAsync(
        Guid id,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!MayDeleteAccounts(ctx))
        {
            return ApiProblems.Forbidden();
        }

        var owned = await db.PipelineProjects.AsNoTracking()
            .Where(p => p.OwnerUserId == id)
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .ToListAsync(ct);
        var visible = new List<UserPipelineProjectDto>();
        foreach (var project in owned)
        {
            var (_, refused) = await PipelineAccess.CheckLinkAsync(
                db, access, protection, ctx, project, PipelineRight.See, PipelineAccess.ProjectNotFoundCode, ct);
            if (refused is null)
            {
                visible.Add(new UserPipelineProjectDto(project.Id, project.Name, project.CaveFeatureId));
            }
        }

        return TypedResults.Ok(new UserPipelineProjectsDto(visible, owned.Count - visible.Count));
    }

    private static async Task<Results<Ok<HandOverResultDto>, UnauthorizedHttpResult, ProblemHttpResult>> HandOverAllAsync(
        Guid id,
        HandOverUserPipelineProjectsRequest request,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        PipelineOwnerFitness fitness,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        GitServerSyncQueue gitSync,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        if (ctx is null || user is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!MayDeleteAccounts(ctx))
        {
            return ApiProblems.Forbidden();
        }

        var owned = await db.PipelineProjects
            .Where(p => p.OwnerUserId == id)
            .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .ToListAsync(ct);
        int moved = 0, unfit = 0, outOfReach = 0;
        foreach (var project in owned)
        {
            // Each link is judged as the single hand-over judges it: the caller sees it, manages
            // it and holds what its owner holds; and the new owner could build it.
            var (cave, refused) = await PipelineAccess.CheckLinkAsync(
                db, access, protection, ctx, project, PipelineRight.Manage, PipelineAccess.ProjectNotFoundCode, ct);
            if (refused is not null || !await PipelineAccess.MayGiveAsync(access, ctx, project, ct))
            {
                outOfReach++;
                continue;
            }

            if (request.ToUserId == project.OwnerUserId)
            {
                moved++;
                continue;
            }

            if (await fitness.CheckAsync(project, request.ToUserId, ct) != PipelineOwnerVerdict.Fit)
            {
                unfit++;
                continue;
            }

            await PipelineOwnership.HandOverAsync(db, user, project, cave!, request.ToUserId, ct);
            moved++;
        }

        await db.SaveChangesAsync(ct);
        await gitSync.NowAsync(ct);
        return TypedResults.Ok(new HandOverResultDto(moved, unfit, outOfReach));
    }

    /// <summary>
    /// The right these routes ask: deleting accounts. They exist for an administrator clearing
    /// the way for a deletion that a link's owner blocks.
    /// </summary>
    private static bool MayDeleteAccounts(AccessContext ctx) =>
        AccessEvaluator.Decide(ctx, AccessDomain.Users, AccessAction.Delete, null).Allowed;
}

/// <summary>
/// The changes to a link that move rights without an access entry — its owner, its audience, its
/// club — written to the audit trail, because the link's row is kept out of the change history
/// (it holds a stored token).
/// </summary>
internal static class PipelineOwnership
{
    /// <summary>The audit trail's name for a linked repository.</summary>
    public const string AuditEntityType = nameof(PipelineProject);

    /// <summary>
    /// Makes <paramref name="newOwnerId"/> the link's owner: the pause the old owner may have
    /// caused is cleared, so the next look judges the new one; the change is recorded; and the
    /// new owner, unless they made the change themselves, is told. The caller saves.
    /// </summary>
    public static async Task HandOverAsync(
        SilexGisDbContext db, UserContext actor, PipelineProject project, Feature cave, Guid newOwnerId, CancellationToken ct)
    {
        RecordChange(db, actor.UserId, project, new()
        {
            ["ownerUserId"] = (project.OwnerUserId.ToString(), newOwnerId.ToString()),
        });
        project.OwnerUserId = newOwnerId;
        project.WatchPausedCode = null;
        project.WatchPausedSince = null;

        if (newOwnerId == actor.UserId)
        {
            return;
        }

        var actorName = (await ProfileDirectory.ResolveLabelsAsync(db, actor, [actor.UserId], ct))
            .GetValueOrDefault(actor.UserId) ?? string.Empty;

        // The new owner was just found able to place the cave exactly, so naming it tells them
        // nothing they may not read; the notice points at the cave as a placed cave, so the inbox
        // decides again, when it is opened, whether they still read the cave and its position.
        NotificationQueue.Enqueue(
            db,
            newOwnerId,
            NotificationCategory.PermissionGranted,
            MessageTemplateCatalog.NotifyPipelineProjectHandedOver,
            new Dictionary<string, string>
            {
                ["actorName"] = actorName,
                ["projectName"] = project.Name,
                ["caveName"] = cave.Name ?? string.Empty,
                ["url"] = $"/caves/{cave.Id}",
            },
            NotificationTargetKind.PlacedCave,
            cave.Id);
    }

    /// <summary>One audit row for a change of who holds rights on a link, with each member before and after.</summary>
    public static void RecordChange(
        SilexGisDbContext db, Guid actorId, PipelineProject project, Dictionary<string, (string? Old, string? New)> changes) =>
        db.AuditEntries.Add(new AuditEntry
        {
            UserId = actorId,
            Action = AuditActions.PermissionChanged,
            EntityType = AuditEntityType,
            EntityId = project.Id.ToString(),
            Changes = JsonSerializer.Serialize(changes.ToDictionary(
                c => c.Key,
                c => new Dictionary<string, string?> { ["old"] = c.Value.Old, ["new"] = c.Value.New })),
        });
}
