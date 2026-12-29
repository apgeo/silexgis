// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Domain.Pipelines.Sharing;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Sharing;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// A link's public shares, for the people who make and manage them: the list, making one, changing
/// and confirming one, withdrawing one.
/// </summary>
/// <remarks>
/// Every route asks what seeing the link asks first — the floor on every cave it covers, then See —
/// and answers not-found before it answers forbidden. Making, changing and confirming are then asked
/// of <see cref="PipelineShares.MayShareAsync"/>, the one function the card's flag asks too; listing
/// and withdrawing need Publish or Manage on the link. A share's address is shown again only to
/// somebody who may share the link now.
/// </remarks>
internal static class PipelineShareEndpoints
{
    internal static RouteGroupBuilder MapPipelineShareEndpoints(this RouteGroupBuilder api)
    {
        var shares = api.MapGroup("/pipeline-projects/{projectId:guid}/shares")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>();
        shares.MapGet("", ListAsync)
            .WithName("listPipelineShares")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("A linked repository's public shares with each one's state and files, for a caller who holds Publish or Manage on it; anybody else who sees it is told only how many there are. The address is given only to a caller who may share the repository now.");
        shares.MapGet("/options", OptionsAsync)
            .WithName("getPipelineShareOptions")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("What a share of a linked repository may list: each target's published files that may be shared publicly, the caves the repository covers now by id and name — the ones the share dialog asks the person to confirm — those of the files' caves whose location is protected, the published versions a share can be fixed to, and the longest life this server allows a share. With a publication, the files that publication published (409 pipeline_share.version_not_available when a share cannot be fixed to it). Needs Publish on the repository by a rule.");
        shares.MapPost("", MakeAsync)
            .WithName("makePipelineShare")
            .WithValidation<PipelineShareRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Makes a public share of published files of a linked repository. It stays closed to the public until a full administrator opens it. Both acknowledgements must be ticked and the caves named must be the repository's caves now (else 409 pipeline_share.caves_changed). Files of a cave whose location is protected are refused (409 pipeline_share.cave_protected) unless the request names exactly the protected caves (else 409 pipeline_share.protected_caves_changed) and the caller may see exactly where each is and may share each; the share stays open only while they still may. With a publication the share keeps serving that version. The answer carries the share's address.");
        shares.MapPut("/{shareId:guid}", ChangeAsync)
            .WithName("changePipelineShare")
            .WithValidation<PipelineShareRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Changes a share and confirms it again over the repository's caves now. When those caves differ from the ones it was confirmed for, a file is added, or a protected cave or one the repository is no longer linked to is confirmed that was not before, it is closed until a full administrator opens it again. Its address does not change, nor whether it follows the newest version or keeps one (409 pipeline_share.version_fixed). A withdrawn or ended share is refused with pipeline_share.closed, and one somebody else changed or opened at the same moment with pipeline_share.changed_since_seen.");
        shares.MapDelete("/{shareId:guid}", WithdrawAsync)
            .WithName("withdrawPipelineShare")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Withdraws a share for good: its address stops working at once. Withdrawing a withdrawn share changes nothing.");
        return api;
    }

    private static async Task<Results<Ok<PipelineSharesDto>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        Guid projectId,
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

        var link = await PipelineAccess.ProjectAsync(db, access, protection, ctx, projectId, PipelineRight.See, ct);
        if (link.Problem is { } problem)
        {
            return problem;
        }

        var project = link.Value!;
        var rows = await db.PipelineShares.AsNoTracking()
            .Where(s => s.PipelineProjectId == projectId)
            .OrderByDescending(s => s.CreatedAt)
            .ToListAsync(ct);
        if (!await MayManageAsync(db, access, ctx, project, link.Cave!, ct))
        {
            return TypedResults.Ok(new PipelineSharesDto(rows.Count, null, null));
        }

        var refusal = await shares.MayShareAsync(ctx, project, ct);
        var showAddress = refusal is null;
        var user = await userAccessor.GetAsync(ct);
        var answer = new List<PipelineShareDto>(rows.Count);
        foreach (var row in rows)
        {
            answer.Add(await ToDtoAsync(db, access, protection, ctx, user, shares, gate, row, showAddress, ct));
        }

        return TypedResults.Ok(new PipelineSharesDto(rows.Count, answer, refusal?.Code));
    }

    private static async Task<Results<Ok<PipelineShareOptionsDto>, UnauthorizedHttpResult, ProblemHttpResult>> OptionsAsync(
        Guid projectId,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        PipelineShares shares,
        IOptionsMonitor<PipelineOptions> options,
        CancellationToken ct,
        int? publication = null)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var link = await PipelineAccess.ProjectAsync(db, access, protection, ctx, projectId, PipelineRight.See, ct);
        if (link.Problem is { } problem)
        {
            return problem;
        }

        if (!shares.SwitchedOn)
        {
            return ApiProblems.Conflict(DataOutCodes.Share.SwitchedOff);
        }

        var project = link.Value!;
        if (!await PipelineAccess.MayPublishAsync(access, ctx, project, ct))
        {
            return ApiProblems.Forbidden(PublishCodes.PublishRightRequired);
        }

        if (await shares.OfferAsync(ctx, project, publication, ct) is not { } offer)
        {
            return ApiProblems.Conflict(DataOutCodes.Share.VersionNotAvailable);
        }

        var caves = await shares.CavesNowAsync(project, ct);
        return TypedResults.Ok(new PipelineShareOptionsDto(
            [.. offer.Outputs.Select(o => new PipelineShareOptionDto(o.TargetId, o.OutputId, PipelineRunEndpoints.FileNameOf(o.Path), o.ReleaseNumber))],
            [.. caves.Select(c => new PipelineShareCaveDto(c.Id, c.Name))],
            options.CurrentValue.EffectivePublicSharingMaxLifetimeDays,
            [.. offer.ProtectedCaves.Select(c => new PipelineShareCaveDto(c.Id, c.Name))],
            [.. offer.HeldCaves.Select(c => new PipelineShareCaveDto(c.Id, c.Name))],
            [.. offer.Versions.Select(v => new PipelineShareVersionOptionDto(v.PublicationNumber, v.ReleaseNumber, v.PublishedAt))]));
    }

    private static async Task<Results<Created<PipelineShareDto>, UnauthorizedHttpResult, ProblemHttpResult>> MakeAsync(
        Guid projectId,
        PipelineShareRequest request,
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

        var link = await PipelineAccess.ProjectAsync(db, access, protection, ctx, projectId, PipelineRight.See, ct);
        if (link.Problem is { } problem)
        {
            return problem;
        }

        var user = await userAccessor.GetAsync(ct);
        var (result, token) = await shares.MakeAsync(ctx, link.Value!, DraftOf(request), await ActorNameAsync(db, user, ctx, ct), ct);
        if (result.Refusal is { } refusal)
        {
            return Refused(refusal);
        }

        var share = result.Share!;
        var dto = await ToDtoAsync(db, access, protection, ctx, user, shares, gate, share, showAddress: false, ct);
        return TypedResults.Created($"/api/v1/pipeline-projects/{projectId}/shares/{share.Id}", dto with { Address = shares.AddressFor(token!) });
    }

    private static async Task<Results<Ok<PipelineShareDto>, UnauthorizedHttpResult, ProblemHttpResult>> ChangeAsync(
        Guid projectId,
        Guid shareId,
        PipelineShareRequest request,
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

        var link = await PipelineAccess.ProjectAsync(db, access, protection, ctx, projectId, PipelineRight.See, ct);
        if (link.Problem is { } problem)
        {
            return problem;
        }

        var share = await db.PipelineShares.FirstOrDefaultAsync(s => s.Id == shareId && s.PipelineProjectId == projectId, ct);
        if (share is null)
        {
            return ApiProblems.NotFound(DataOutCodes.Share.NotFound);
        }

        var user = await userAccessor.GetAsync(ct);
        var result = await shares.ChangeAsync(ctx, link.Value!, share, DraftOf(request), await ActorNameAsync(db, user, ctx, ct), ct);
        if (result.Refusal is { } refusal)
        {
            return Refused(refusal);
        }

        return TypedResults.Ok(await ToDtoAsync(db, access, protection, ctx, user, shares, gate, share, showAddress: true, ct));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> WithdrawAsync(
        Guid projectId,
        Guid shareId,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        PipelineShares shares,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var link = await PipelineAccess.ProjectAsync(db, access, protection, ctx, projectId, PipelineRight.See, ct);
        if (link.Problem is { } problem)
        {
            return problem;
        }

        var share = await db.PipelineShares.FirstOrDefaultAsync(s => s.Id == shareId && s.PipelineProjectId == projectId, ct);
        if (share is null)
        {
            return ApiProblems.NotFound(DataOutCodes.Share.NotFound);
        }

        if (!await MayManageAsync(db, access, ctx, link.Value!, link.Cave!, ct))
        {
            return ApiProblems.Forbidden(PublishCodes.PublishRightRequired);
        }

        await shares.WithdrawAsync(ctx.UserId, share, ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// The link's answer with what it shows of sharing: whether the caller may share it now and may
    /// manage its shares, and — while this server shares at all — how many shares are live.
    /// </summary>
    internal static async Task<PipelineProjectDto> WithSharesAsync(
        PipelineProjectDto dto, IAccessService access, AccessContext ctx, PipelineProject project, PipelineShares shares, CancellationToken ct)
    {
        var counts = shares.SwitchedOn ? await shares.CountsAsync(project.Id, ct) : ((int Live, int Waiting, int Fixed)?)null;
        return dto with
        {
            Shares = counts is { } c ? new PipelineShareCountsDto(c.Live, c.Waiting, c.Fixed) : null,
            Can = dto.Can with
            {
                Share = await shares.MayShareAsync(ctx, project, ct) is null,
                ManageShares = dto.Can.Manage || await PipelineAccess.MayPublishAsync(access, ctx, project, ct),
            },
        };
    }

    /// <summary>Whether the caller may see a link's shares and withdraw one: Publish on it by a rule, or Manage.</summary>
    internal static async Task<bool> MayManageAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, PipelineProject project, Feature cave, CancellationToken ct) =>
        await PipelineAccess.MayPublishAsync(access, ctx, project, ct)
        || (await PipelineAccess.RightsAsync(db, access, ctx, project, cave, ct)).Manage;

    /// <summary>One share as its managers see it, with the state and the items the public read would give now.</summary>
    internal static async Task<PipelineShareDto> ToDtoAsync(
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        AccessContext ctx,
        UserContext? user,
        PipelineShares shares,
        PipelineShareGate gate,
        PipelineShare share,
        bool showAddress,
        CancellationToken ct)
    {
        var judgement = await gate.JudgeAsync(share, ct);

        // A cave is named only to a caller who may see it: one the repository was unbound from may be
        // one they may not place. While there is such a cave, nothing is said that would tell them
        // something of it — not that a cave of the share is protected, nor which rule closed it.
        var names = new Dictionary<Guid, string>();
        foreach (var caveId in judgement.Caves)
        {
            if ((await PipelineAccess.SeeCaveAsync(db, access, protection, ctx, caveId, ct)).Value is { } cave)
            {
                names[caveId] = cave.Name ?? string.Empty;
            }
        }

        List<string> NamesOf(IEnumerable<Guid> caves) => [.. caves.Where(names.ContainsKey).Select(id => names[id])];

        // A cave in the bin or gone is seen by nobody: the state says that there is one, and it is the
        // confirmation that must not say it was protected.
        var unseen = judgement.Caves.Where(id => !names.ContainsKey(id)).ToList();
        var withheld = unseen.Count > 0 && await db.Features.AsNoTracking().AnyAsync(f => unseen.Contains(f.Id) && f.Kind == FeatureKind.Cave, ct);
        var confirmation = withheld || judgement.Confirmation.Caves.Any(unseen.Contains) ? ShareConfirmation.None : judgement.Confirmation;

        var people = new[] { share.CreatedBy, confirmation.By }.OfType<Guid>().Distinct().ToArray();
        var labels = people.Length > 0 ? await ProfileDirectory.ResolveLabelsAsync(db, user, people, ct) : [];
        PipelineOwnerDto? Person(Guid? id) => id is { } known && labels.TryGetValue(known, out var label) ? new PipelineOwnerDto(known, label) : null;

        return new PipelineShareDto(
            share.Id,
            share.Title,
            share.Text,
            share.ExpiresAt,
            share.CreatedAt,
            Person(share.CreatedBy),
            share.RevokedAt,
            share.OpenedAt,
            share.UpdatedAt,
            judgement.PublishedSinceOpenedAt,
            share.ChangedSinceOpenedAt,
            withheld ? PipelineShareStates.WithCaveWithheld(judgement.State) : judgement.State,
            showAddress ? shares.AddressOf(share) : null,
            NamesOf(share.CoveredCaves),
            NamesOf(share.HeldCaves),
            withheld,
            [.. judgement.Items.Select(i => new PipelineShareItemDto(
                i.Item.Slug,
                i.Item.Label,
                i.Item.TargetId,
                i.Item.OutputId,
                i.State,
                i.Resolved is { } r ? PipelineRunEndpoints.FileNameOf(r.File.Path) : null,
                i.Resolved?.File.SizeBytes,
                i.Resolved?.ReleaseNumber,
                i.Resolved?.File.Sha256))],
            judgement.Fixed is { } version
                ? new PipelineShareVersionDto(version.PublicationNumber, version.ReleaseNumber, version.PublishedAt, version.NewerExists)
                : null,
            confirmation.At is { } confirmedAt
                ? new PipelineShareProtectionDto(NamesOf(confirmation.Caves), Person(confirmation.By), confirmedAt, confirmation.LapsedAt)
                : null);
    }

    /// <summary>The caller's name as a notice says it.</summary>
    private static async Task<string> ActorNameAsync(SilexGisDbContext db, UserContext? user, AccessContext ctx, CancellationToken ct) =>
        (await ProfileDirectory.ResolveLabelsAsync(db, user, [ctx.UserId], ct)).GetValueOrDefault(ctx.UserId) ?? string.Empty;

    private static ShareDraft DraftOf(PipelineShareRequest request) => new(
        request.Title,
        request.Text,
        request.ExpiresAt,
        [.. request.Items.Select(i => new ShareItemDraft(i.Target, i.Output, i.Label, i.Slug))],
        request.Understood,
        request.Checked,
        request.CoveredCaves,
        request.Publication,
        request.ProtectedCaves,
        request.HeldCaves);

    private static ProblemHttpResult Refused(ShareRefusal refusal) => refusal.Status switch
    {
        StatusCodes.Status403Forbidden => ApiProblems.Forbidden(refusal.Code),
        StatusCodes.Status409Conflict => ApiProblems.Conflict(refusal.Code),
        _ when refusal.Index is { } index => TypedResults.Problem(
            statusCode: StatusCodes.Status422UnprocessableEntity,
            extensions: new Dictionary<string, object?> { ["code"] = refusal.Code, ["index"] = index }),
        _ => ApiProblems.UnprocessableContent(refusal.Code),
    };
}
