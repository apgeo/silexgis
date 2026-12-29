// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Sharing;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Sharing;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>Every public share that is neither withdrawn nor ended, for a full administrator.</summary>
/// <param name="SwitchedOn">Whether this server shares build files publicly at all — the operator's switch, not a setting.</param>
/// <param name="Live">How many shares are neither withdrawn nor ended.</param>
/// <param name="Waiting">How many of them wait for a full administrator to open them.</param>
/// <param name="Items">The shares, those that wait first, newest first within each.</param>
public sealed record PipelineShareAdminListDto(bool SwitchedOn, int Live, int Waiting, IReadOnlyList<PipelineShareAdminItemDto> Items);

/// <param name="ShareId">The share.</param>
/// <param name="State">Its state, by the steps the public read takes; which rule about its caves closed it is said only to a caller who may see them all.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="ExpiresAt">When it ends by itself, if it does.</param>
/// <param name="ProjectId">The repository's link — only to a caller who may see it.</param>
/// <param name="ProjectName">Its name — only to a caller who may see it.</param>
/// <param name="CaveId">The link's own cave, for the files' signed-in downloads — only to a caller who may see the link.</param>
/// <param name="ProtectedCave">Whether somebody confirmed that files of a cave whose location is protected are shared by it — said of a share whose repository the caller may not see as well, which names no cave; not said when they see the repository and not one of the share's caves.</param>
/// <param name="Share">The share as its managers see it, without its address — only to a caller who may see the link.</param>
public sealed record PipelineShareAdminItemDto(
    Guid ShareId,
    string State,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    Guid? ProjectId,
    string? ProjectName,
    Guid? CaveId,
    bool ProtectedCave,
    PipelineShareDto? Share);

/// <param name="Revoked">How many shares were withdrawn.</param>
public sealed record PipelineSharesRevokedDto(int Revoked);

/// <summary>
/// The full administrators' part of public sharing: the shares across the installation, opening one
/// to the public, and withdrawing every one at once.
/// </summary>
/// <remarks>
/// <para>
/// A share is closed to the public until a full administrator has looked at it, because nothing on
/// the server can see what a drawing shows besides the caves the repository is linked to; the person
/// who opens it is the one who looked. So these routes ask for a full administrator and for nothing
/// else — not the right to change the installation's settings, which administrators without that
/// standing hold.
/// </para>
/// <para>
/// A share's repository, its caves and its files are named only behind what seeing the link asks —
/// the floor on every cave it covers, then See. Behind it a share is only its state and its dates.
/// </para>
/// </remarks>
internal static class PipelineShareAdminEndpoints
{
    internal static RouteGroupBuilder MapPipelineShareAdminEndpoints(this RouteGroupBuilder api)
    {
        var admin = api.MapGroup("/admin/pipelines/shares").WithTags("Admin");
        admin.MapGet("", ListAsync)
            .WithName("listPipelineSharesAdmin")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithSummary("Every public share of a repository's files that is neither withdrawn nor ended, those waiting to be opened first, and whether this server shares at all. Full administrators only. A share's repository and files are named only where the caller may see the repository.");
        admin.MapPost("/{shareId:guid}/open", OpenAsync)
            .WithName("openPipelineShare")
            .WithValidation<PipelineShareOpenRequest>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Opens a share to the public after a full administrator has looked at its files, or records that they looked again at an open share marked as changed since its opening, which stays open. The request names the share's last change and each file's hash as the page showed them; a share or a file that changed since is refused (409 pipeline_share.changed_since_seen). Refused too while it would stay closed for another reason (409 pipeline_share.not_openable, carrying that state), and for a withdrawn or ended share (pipeline_share.closed). Full administrators only.");
        admin.MapPost("/revoke-all", RevokeAllAsync)
            .WithName("revokeAllPipelineShares")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithSummary("Withdraws every public share of the installation at once; their addresses stop working and cannot be brought back. Full administrators only.");
        return api;
    }

    private static async Task<Results<Ok<PipelineShareAdminListDto>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        PipelineShares shares,
        PipelineShareGate gate,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!ctx.IsFullAdmin)
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        var rows = await db.PipelineShares.AsNoTracking()
            .Where(s => s.RevokedAt == null)
            .OrderByDescending(s => s.CreatedAt)
            .ToListAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        var links = new Dictionary<Guid, Found<Domain.Entities.PipelineProject>>();
        var items = new List<PipelineShareAdminItemDto>(rows.Count);
        foreach (var row in rows)
        {
            var judgement = await gate.JudgeAsync(row, ct);
            var state = judgement.State;
            if (state is PipelineShareStates.Withdrawn or PipelineShareStates.Ended)
            {
                continue;
            }

            if (!links.TryGetValue(row.PipelineProjectId, out var link))
            {
                link = await PipelineAccess.ProjectAsync(db, access, protection, ctx, row.PipelineProjectId, PipelineRight.See, ct);
                links[row.PipelineProjectId] = link;
            }

            items.Add(link.Problem is null
                ? ItemOf(row, link, await PipelineShareEndpoints.ToDtoAsync(db, access, protection, ctx, user, shares, gate, row, showAddress: false, ct))
                : new PipelineShareAdminItemDto(
                    row.Id, PipelineShareStates.WithCaveWithheld(state), row.CreatedAt, row.ExpiresAt, null, null, null,
                    judgement.Confirmation.At is not null, null));
        }

        var ordered = items.OrderBy(i => i.State != PipelineShareStates.WaitingForAdministrator).ThenByDescending(i => i.CreatedAt).ToList();
        return TypedResults.Ok(new PipelineShareAdminListDto(
            shares.SwitchedOn,
            ordered.Count,
            ordered.Count(i => i.State == PipelineShareStates.WaitingForAdministrator),
            ordered));
    }

    private static async Task<Results<Ok<PipelineShareAdminItemDto>, UnauthorizedHttpResult, ProblemHttpResult>> OpenAsync(
        Guid shareId,
        PipelineShareOpenRequest request,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        PipelineShares shares,
        PipelineShareGate gate,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!ctx.IsFullAdmin)
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        // A share of a repository the caller may not see is not found: opening it would be opening
        // files of caves they may not place.
        var share = await db.PipelineShares.FirstOrDefaultAsync(s => s.Id == shareId, ct);
        var link = share is null
            ? null
            : await PipelineAccess.ProjectAsync(db, access, protection, ctx, share.PipelineProjectId, PipelineRight.See, ct);
        if (share is null || link is not { Problem: null })
        {
            return ApiProblems.NotFound(DataOutCodes.Share.NotFound);
        }

        var seen = new ShareSeen(request.UpdatedAt, request.Items.ToDictionary(i => i.Slug, i => i.Sha256, StringComparer.Ordinal));
        var refusal = await shares.OpenAsync(ctx.UserId, share, seen, ct);
        if (refusal is { State: { } closedBy })
        {
            var sight = await PipelineShareEndpoints.ToDtoAsync(
                db, access, protection, ctx, await userAccessor.GetAsync(ct), shares, gate, share, showAddress: false, ct);
            return ApiProblems.Conflict(refusal.Code, null, "state", sight.CaveWithheld ? PipelineShareStates.WithCaveWithheld(closedBy) : closedBy);
        }

        if (refusal is not null)
        {
            return ApiProblems.Conflict(refusal.Code);
        }

        return TypedResults.Ok(ItemOf(share, link, await PipelineShareEndpoints.ToDtoAsync(
            db, access, protection, ctx, await userAccessor.GetAsync(ct), shares, gate, share, showAddress: false, ct)));
    }

    /// <summary>A share of a repository the caller may see, with the state and the mark its own answer gives.</summary>
    private static PipelineShareAdminItemDto ItemOf(
        Domain.Entities.PipelineShare share, Found<Domain.Entities.PipelineProject> link, PipelineShareDto dto) => new(
            share.Id, dto.State, share.CreatedAt, share.ExpiresAt, link.Value!.Id, link.Value.Name, link.Cave!.Id, dto.Protection is not null, dto);

    private static async Task<Results<Ok<PipelineSharesRevokedDto>, UnauthorizedHttpResult, ProblemHttpResult>> RevokeAllAsync(
        IAccessContextAccessor accessAccessor,
        PipelineShares shares,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!ctx.IsFullAdmin)
        {
            return ApiProblems.Forbidden("access.forbidden");
        }

        return TypedResults.Ok(new PipelineSharesRevokedDto(await shares.RevokeAllAsync(ctx.UserId, ct)));
    }
}
