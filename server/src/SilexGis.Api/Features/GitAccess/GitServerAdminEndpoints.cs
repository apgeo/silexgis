// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Features.GitAccess;

/// <summary>
/// The installation's git server as its full administrators run it: how it stands, a
/// reconciliation asked for now, an archived repository removed, a cave taken out of the set a
/// repository is held to, and every token of one person revoked.
/// </summary>
/// <remarks>
/// Full administrators only. A session only: no device key reaches these routes.
/// </remarks>
public static class GitServerAdminEndpoints
{
    // The refusal every full-administrator-only route gives.
    public const string ForbiddenCode = "access.forbidden";

    // How the audit log names a hosted repository; its id there is the repository's name.
    public const string HostedRepositoryAuditType = HostedRepositoryGenerations.HostedRepositoryAuditType;

    public static RouteGroupBuilder MapGitServerAdminEndpoints(this RouteGroupBuilder api)
    {
        var admin = api.MapGroup("/admin/git-server").WithTags("Git server");
        admin.MapGet("/", StateAsync)
            .WithName("getGitServerAdmin")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithSummary("How the git server stands: its version, the last reconciliation, what is on it that SilexGIS did not make, and the hosted repositories. Full administrators only.");
        admin.MapPost("/sync", SyncAsync)
            .WithName("syncGitServer")
            .Produces(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Queues a reconciliation of the git server now. Full administrators only; git_server.not_enabled (409) on an installation without one.");
        admin.MapDelete("/repositories/{name}", DeleteRepositoryAsync)
            .WithName("deleteGitHostedRepository")
            .WithValidation<GitServerConfirmRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Deletes an archived hosted repository no link uses, with its name typed as confirmation. Full administrators only; git_server.not_enabled (409) on an installation without a git server.");
        admin.MapPost("/repositories/{name}/caves/{caveId:guid}/remove", RemoveCaveAsync)
            .WithName("removeGitHostedRepositoryCave")
            .WithValidation<GitServerConfirmRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Takes a cave out of the set a hosted repository is held to, with the repository's name typed as confirmation. Full administrators who may place the cave; git_server.not_enabled (409) on an installation without a git server.");
        admin.MapPost("/repositories/{name}/release", ReleaseAsync)
            .WithName("releaseGitHostedRepository")
            .WithValidation<GitServerConfirmRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Releases a hosted repository held because the git server's data was newer than the database, with its name typed as confirmation: a number past both sides is written to the server and the row, the act is audited and the reconciliation queued. Full administrators only; git_server.repository_not_held (409) when it is not held, git_server.not_enabled (409) on an installation without a git server.");
        admin.MapPost("/accounts/{userId:guid}/revoke-tokens", RevokeTokensAsync)
            .WithName("revokeGitTokensOfAccount")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Revokes every git token of one person, and deletes every token their account has on the git server. Full administrators only; git_server.not_enabled (409) on an installation without one.");
        return api;
    }

    private static async Task<Results<Ok<GitServerAdminDto>, UnauthorizedHttpResult, ProblemHttpResult>> StateAsync(
        IAccessContextAccessor accessAccessor,
        IOptions<GitServerOptions> options,
        IOptions<PipelineOptions> pipeline,
        SilexGisDbContext db,
        PipelineLinkRights rights,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!ctx.IsFullAdmin)
        {
            return ApiProblems.Forbidden(ForbiddenCode);
        }

        var settings = options.Value;
        if (!settings.Enabled)
        {
            return TypedResults.Ok(new GitServerAdminDto(
                false, false, false, null, false, null, null, null, false, null, 0, [], [], 0, null, []));
        }

        var state = await db.GitServerStates.AsNoTracking().FirstOrDefaultAsync(s => s.Id == GitServerState.SingleId, ct);
        var findings = GitServerFindings.Read(state?.Findings);
        var now = clock.GetUtcNow();
        var accounts = await db.GitAccounts.CountAsync(a => a.State == GitAccountState.Active, ct);
        return TypedResults.Ok(new GitServerAdminDto(
            true,
            state?.VersionSeen is not null && state.LastSyncError != GitAccessCodes.ServerUnreachable,
            state is { AdoptedAt: null, LastSyncError: GitAccessCodes.ServerInUse },
            state?.VersionSeen,
            GitServerBootstrap.VersionTested(state?.VersionSeen),
            settings.PublicUrl,
            state?.LastSyncAt,
            state?.LastSyncOkAt,
            GitServerBootstrap.IsStale(state?.LastSyncOkAt, settings.SyncInterval, now),
            state?.LastSyncError,
            accounts,
            findings.UnknownAccounts,
            findings.UnownedRepositories,
            findings.TokensRemoved,
            settings.MaxServerBytes,
            await RepositoriesAsync(ctx, db, rights, findings, pipeline.Value.MaxRepositoryBytes, ct)));
    }

    private static async Task<Results<Accepted, UnauthorizedHttpResult, ProblemHttpResult>> SyncAsync(
        IAccessContextAccessor accessAccessor,
        IOptions<GitServerOptions> options,
        SilexGisDbContext db,
        GitServerSyncQueue queue,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!ctx.IsFullAdmin)
        {
            return ApiProblems.Forbidden(ForbiddenCode);
        }

        // Asked for even while the server is found in use: the run is what looks again.
        if (!options.Value.Enabled)
        {
            return GitServerGate.NotEnabled();
        }

        await queue.NowAsync(ct);
        return TypedResults.Accepted((string?)null);
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> DeleteRepositoryAsync(
        string name,
        [FromBody] GitServerConfirmRequest request,
        IAccessContextAccessor accessAccessor,
        SilexGisDbContext db,
        GitServerBootstrap bootstrap,
        IGitServer server,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(request);
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!ctx.IsFullAdmin)
        {
            return ApiProblems.Forbidden(ForbiddenCode);
        }

        if (GitServerProblems.Of(await bootstrap.RefusalAsync(ct)) is { } refusal)
        {
            return refusal;
        }

        var row = await db.GitHostedRepositories.FirstOrDefaultAsync(r => r.Name == name, ct);
        if (row is null)
        {
            return ApiProblems.NotFound(GitAccessCodes.RepositoryNotFound);
        }

        // Only a repository no link uses and that the reconciliation has archived — or that is gone
        // from the server, whose row would otherwise hold its name and its set for good: a
        // repository a link builds is the link's, and is unlinked first.
        if (row.State == GitHostedRepositoryState.Active || await db.PipelineProjects.AnyAsync(p => p.HostedRepository == name, ct))
        {
            return ApiProblems.Conflict(GitAccessCodes.RepositoryInUse, "A link still builds this repository, or it has not been archived yet.");
        }

        if (!string.Equals(request.Confirm, name, StringComparison.Ordinal))
        {
            return ConfirmationMismatch();
        }

        try
        {
            await server.DeleteRepositoryAsync(name, ct);
        }
        catch (GitServerException e) when (e.Failure == GitServerFailure.NotFound)
        {
            // Already gone from the server: the row goes all the same.
        }
        catch (GitServerException)
        {
            return GitServerProblems.Of(GitAccessCodes.ServerUnreachable)!;
        }

        // The set of caves goes with the row.
        db.GitHostedRepositories.Remove(row);
        db.AuditEntries.Add(new AuditEntry
        {
            UserId = ctx.UserId,
            Action = AuditActions.Deleted,
            EntityType = HostedRepositoryAuditType,
            EntityId = name,
        });
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> RemoveCaveAsync(
        string name,
        Guid caveId,
        GitServerConfirmRequest request,
        IAccessContextAccessor accessAccessor,
        SilexGisDbContext db,
        GitServerBootstrap bootstrap,
        PipelineLinkRights rights,
        GitServerSyncQueue queue,
        HostedRepositoryGenerations generations,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(request);
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!ctx.IsFullAdmin)
        {
            return ApiProblems.Forbidden(ForbiddenCode);
        }

        if (GitServerProblems.Of(await bootstrap.RefusalAsync(ct)) is { } refusal)
        {
            return refusal;
        }

        // Under the row locks a publication, a binding and the removal of a link hold, taken in one order:
        // what the links wrote is read and written below, and none of them changes it meanwhile.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var id in await db.PipelineProjects.Where(p => p.HostedRepository == name).Select(p => p.Id).Order().ToListAsync(ct))
        {
            await PipelineStoreSql.LockProjectAsync(db, id, ct);
        }

        // A cave the caller may not place is answered as one that is not in the set. A cave that is
        // gone for good is placed by nobody, and any full administrator may take it out.
        var held = await db.GitHostedRepositoryCaves
            .FirstOrDefaultAsync(c => c.RepositoryName == name && c.CaveFeatureId == caveId, ct);
        if (held is null
            || (!await rights.PlacesAsync(ctx, caveId, ct) && (await PipelineCaves.GoneAsync(db, [caveId], ct)).Count == 0))
        {
            return ApiProblems.NotFound(GitAccessCodes.RepositoryNotFound);
        }

        foreach (var link in await db.PipelineProjects.AsNoTracking().Where(p => p.HostedRepository == name).ToListAsync(ct))
        {
            if ((await PipelineCaves.HeldByBuildAsync(db, link, ct)).Contains(caveId))
            {
                return ApiProblems.Conflict(GitAccessCodes.CaveStillLinked, "A link of this repository covers that cave now.");
            }
        }

        if (!string.Equals(request.Confirm, name, StringComparison.Ordinal))
        {
            return ConfirmationMismatch();
        }

        // Widens who may clone the repository: the typed act of a full administrator, and audited. The
        // things its links published before may draw the cave all the same, and go on being judged by it.
        await SlotCaves.KeepAsync(
            db, await db.PipelineProjects.Where(p => p.HostedRepository == name).Select(p => p.Id).ToListAsync(ct), ct);
        db.GitHostedRepositoryCaves.Remove(held);
        db.AuditEntries.Add(new AuditEntry
        {
            UserId = ctx.UserId,
            Action = AuditActions.Updated,
            EntityType = HostedRepositoryAuditType,
            EntityId = name,
            Changes = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["caveRemoved"] = caveId.ToString(),
            }),
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException e)
        {
            return e.Entries.Any(entry => entry.Entity is GitHostedRepositoryCave)
                ? ApiProblems.NotFound(GitAccessCodes.RepositoryNotFound)
                : ApiProblems.Conflict(PublishCodes.ChangedMeanwhile, "Something a link of this repository wrote was deleted meanwhile; try again.");
        }

        await transaction.CommitAsync(ct);
        await generations.ChangedAsync(name, ct);
        await queue.NowAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// A held repository released by a full administrator who has looked at it: from then on the
    /// reconciliation gives access on it as the database says again.
    /// </summary>
    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> ReleaseAsync(
        string name,
        [FromBody] GitServerConfirmRequest request,
        IAccessContextAccessor accessAccessor,
        GitServerBootstrap bootstrap,
        HostedRepositoryGenerations generations,
        GitServerSyncQueue queue,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(request);
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!ctx.IsFullAdmin)
        {
            return ApiProblems.Forbidden(ForbiddenCode);
        }

        if (GitServerProblems.Of(await bootstrap.RefusalAsync(ct)) is { } refusal)
        {
            return refusal;
        }

        if (!string.Equals(request.Confirm, name, StringComparison.Ordinal))
        {
            return ConfirmationMismatch();
        }

        switch (await generations.ReleaseAsync(name, ctx.UserId, ct))
        {
            case null:
                break;
            case GitAccessCodes.RepositoryNotFound:
                return ApiProblems.NotFound(GitAccessCodes.RepositoryNotFound);
            case GitAccessCodes.RepositoryNotHeld:
                return ApiProblems.Conflict(GitAccessCodes.RepositoryNotHeld, "This repository is not held.");
            default:
                return GitServerProblems.Of(GitAccessCodes.ServerUnreachable)!;
        }

        await queue.NowAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Whether any of the caves is in the bin. The page is an answer of the API, held to its floor,
    /// which closes a cave in the bin to everybody — unlike the git server, whose history keeps the
    /// cave's surveys whatever the bin holds.
    /// </summary>
    private static Task<bool> InBinAsync(SilexGisDbContext db, IReadOnlyCollection<Guid> caveIds, CancellationToken ct) =>
        db.Features.IgnoreQueryFilters().AsNoTracking().AnyAsync(f => caveIds.Contains(f.Id) && f.DeletedAt != null, ct);

    /// <summary>
    /// The hosted repositories as an administrator sees them: every name; the links and caves they
    /// may place, the rest counted.
    /// </summary>
    private static async Task<IReadOnlyList<GitServerRepositoryDto>> RepositoriesAsync(
        AccessContext ctx, SilexGisDbContext db, PipelineLinkRights rights, GitServerFindings findings, long fetchLimit, CancellationToken ct)
    {
        var rows = await db.GitHostedRepositories.AsNoTracking().OrderBy(r => r.Name).ToListAsync(ct);
        var answer = new List<GitServerRepositoryDto>(rows.Count);
        foreach (var row in rows)
        {
            var links = new List<GitServerLinkDto>();
            var hiddenLinks = 0;
            var covered = new HashSet<Guid>();
            foreach (var link in await db.PipelineProjects.AsNoTracking()
                .Where(p => p.HostedRepository == row.Name).OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync(ct))
            {
                var caves = await PipelineCaves.HeldByBuildAsync(db, link, ct);
                covered.UnionWith(caves);
                var standing = await rights.OfAsync(ctx, link, ct);
                var present = caves.Where(c => c != PipelineCaves.GoneCave).ToList();
                if (standing.See && !await InBinAsync(db, present, ct) && await rights.PlacesAllAsync(ctx, present, ct))
                {
                    links.Add(new GitServerLinkDto(link.Id, link.Name, link.CaveFeatureId, link.Branch, link.ProtectBranch));
                }
                else
                {
                    hiddenLinks++;
                }
            }

            var shownCaves = new List<GitServerCaveDto>();
            var hiddenCaves = 0;
            foreach (var caveId in await HostedRepositoryCaves.OfAsync(db, row.Name, ct))
            {
                if (!await InBinAsync(db, [caveId], ct) && await rights.PlacesAsync(ctx, caveId, ct))
                {
                    var caveName = await db.Features.AsNoTracking().Where(f => f.Id == caveId).Select(f => f.Name).FirstOrDefaultAsync(ct);
                    shownCaves.Add(new GitServerCaveDto(caveId, caveName ?? string.Empty, covered.Contains(caveId), true));
                }
                else if ((await PipelineCaves.GoneAsync(db, [caveId], ct)).Count == 1)
                {
                    // A cave gone for good has no position to protect from an administrator and no name
                    // left: it is listed, so that it can be taken out.
                    shownCaves.Add(new GitServerCaveDto(caveId, string.Empty, covered.Contains(caveId), false));
                }
                else
                {
                    hiddenCaves++;
                }
            }

            answer.Add(new GitServerRepositoryDto(
                row.Name,
                row.State,
                findings.RepositoryCollaborators?.GetValueOrDefault(row.Name) ?? 0,
                row.SizeBytes,
                row.SizeBytes > fetchLimit,
                links,
                hiddenLinks,
                shownCaves,
                hiddenCaves,
                QueuedDraftBuilds: 0,
                HeldAt: row.HeldAt));
        }

        return answer;
    }

    private static ProblemHttpResult ConfirmationMismatch() =>
        ApiProblems.UnprocessableContent(GitAccessCodes.ConfirmationMismatch, "Type the repository's name exactly to confirm.");

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> RevokeTokensAsync(
        Guid userId,
        IAccessContextAccessor accessAccessor,
        IOptions<GitServerOptions> options,
        SilexGisDbContext db,
        GitServerBootstrap bootstrap,
        GitTokens tokens,
        GitServerSyncQueue queue,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!ctx.IsFullAdmin)
        {
            return ApiProblems.Forbidden(ForbiddenCode);
        }

        if (await GitServerGate.RefusalAsync(options.Value, db, bootstrap, ct) is { } refusal)
        {
            return refusal;
        }

        if (await tokens.RevokeAllAsync(userId, ct) is { } code)
        {
            return ApiProblems.NotFound(code);
        }

        await queue.NowAsync(ct);
        return TypedResults.NoContent();
    }
}
