// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Domain.Permissions;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.GitAccess;

/// <summary>
/// A person's own account on the installation's git server, and their tokens for it.
/// </summary>
/// <remarks>
/// <para>
/// None of these routes accepts a device key: a key can neither make a git account nor a token,
/// nor list them. The routes that hand out or change a credential are behind the sign-in rate limit,
/// like the other such routes; the two that read are not — the client asks one on every page load to
/// learn whether there is a git server at all, and that must not spend what a sign-in needs.
/// </para>
/// <para>
/// There is no route that gives a person a password for the git server: its pages are not offered,
/// and git is reached with a token.
/// </para>
/// </remarks>
public static class GitAccessEndpoints
{
    public static RouteGroupBuilder MapGitAccessEndpoints(this RouteGroupBuilder api)
    {
        var account = api.MapGroup("/me/git-account").WithTags("Git access");
        account.MapGet("/", AccountAsync)
            .WithName("getGitAccess")
            .WithSummary("Whether this installation has a git server, the caller's account there, and the repositories they would be let read.");
        account.MapPost("/", CreateAccountAsync)
            .RequireRateLimiting("auth")
            .WithName("createGitAccount")
            .WithValidation<GitAccountCreateRequest>()
            .Produces<GitAccessDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Makes the caller an account on the git server under the name they chose. Refused with git_account.exists or git_account.name_taken (409), git_account.name_invalid (422) for a name the git server does not take, git_server.unreachable (503); git_server.not_enabled or git_server.in_use (409) on an installation without a git server of its own.");
        account.MapDelete("/", CloseAccountAsync)
            .RequireRateLimiting("auth")
            .WithName("closeGitAccount")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Closes the caller's account on the git server; their tokens are revoked. git_account.not_found (404) for a caller with none; git_server.not_enabled or git_server.in_use (409) on an installation without a git server of its own.");

        var tokens = api.MapGroup("/me/git-tokens").WithTags("Git access");
        tokens.MapGet("/", TokensAsync)
            .WithName("listGitTokens")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("The caller's git tokens — descriptions only, never a token — and the lifetimes a new one may have. git_server.not_enabled or git_server.in_use (409) on an installation without a git server of its own.");
        tokens.MapPost("/", CreateTokenAsync)
            .RequireRateLimiting("auth")
            .WithName("createGitToken")
            .WithValidation<GitTokenCreateRequest>()
            .Produces<GitTokenCreatedDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Makes a git token for reading or for pushing; the token is answered once, never cached, and stored nowhere. git_account.not_found (404) without a git account; git_token.limit or git_token.name_taken (409); git_token.lifetime_invalid (422) for a lifetime not offered; git_server.unreachable (503); git_server.not_enabled or git_server.in_use (409) on an installation without a git server of its own.");
        tokens.MapDelete("/{id:guid}", RevokeTokenAsync)
            .RequireRateLimiting("auth")
            .WithName("revokeGitToken")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Revokes one of the caller's git tokens. git_token.not_found (404) for one that is not theirs; git_server.not_enabled or git_server.in_use (409) on an installation without a git server of its own.");

        return api;
    }

    private static async Task<Results<Ok<GitAccessDto>, UnauthorizedHttpResult>> AccountAsync(
        IUserContextAccessor userAccessor,
        IOptions<GitServerOptions> options,
        SilexGisDbContext db,
        GitAccounts accounts,
        GitServerAccessSync sync,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        return TypedResults.Ok(await AccessOfAsync(user.UserId, options.Value, db, accounts, sync, ct));
    }

    private static async Task<Results<Created<GitAccessDto>, UnauthorizedHttpResult, ProblemHttpResult>> CreateAccountAsync(
        GitAccountCreateRequest request,
        IUserContextAccessor userAccessor,
        IOptions<GitServerOptions> options,
        SilexGisDbContext db,
        GitServerBootstrap bootstrap,
        GitAccounts accounts,
        GitServerAccessSync sync,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = await userAccessor.GetAsync(ct);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        if (await GitServerGate.RefusalAsync(options.Value, db, bootstrap, ct) is { } refusal)
        {
            return refusal;
        }

        var outcome = await accounts.CreateAsync(user.UserId, request.Username.Trim(), ct);
        if (outcome.Problem is { } code)
        {
            return code switch
            {
                GitAccessCodes.AccountNameInvalid => ApiProblems.UnprocessableContent(
                    code, "That name cannot be used on the git server: lower-case letters, digits and single hyphens, 3 to 40 of them, and not a name the git server keeps for itself."),
                GitAccessCodes.ServerUnreachable => ApiProblems.ServiceUnavailable(
                    code, "The git server did not answer. Your account will be finished or cleared within a few minutes; try again then."),
                GitAccessCodes.AccountNameTaken => ApiProblems.Conflict(code, "That name is taken on the git server. Choose another."),
                _ => ApiProblems.Conflict(code, "You already have an account on the git server."),
            };
        }

        return TypedResults.Created("/api/v1/me/git-account", await AccessOfAsync(user.UserId, options.Value, db, accounts, sync, ct));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> CloseAccountAsync(
        IUserContextAccessor userAccessor,
        IOptions<GitServerOptions> options,
        SilexGisDbContext db,
        GitServerBootstrap bootstrap,
        GitAccounts accounts,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        if (await GitServerGate.RefusalAsync(options.Value, db, bootstrap, ct) is { } refusal)
        {
            return refusal;
        }

        var outcome = await accounts.CloseAsync(user.UserId, ct);
        return outcome.Problem is { } code
            ? ApiProblems.NotFound(code)
            : TypedResults.NoContent();
    }

    private static async Task<Results<Ok<GitTokenListDto>, UnauthorizedHttpResult, ProblemHttpResult>> TokensAsync(
        IUserContextAccessor userAccessor,
        IOptions<GitServerOptions> options,
        SilexGisDbContext db,
        GitServerBootstrap bootstrap,
        GitTokens tokens,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        if (await GitServerGate.RefusalAsync(options.Value, db, bootstrap, ct) is { } refusal)
        {
            return refusal;
        }

        var (offered, defaultDays) = tokens.Lifetimes;
        var live = await tokens.LiveAsync(user.UserId, ct);
        return TypedResults.Ok(new GitTokenListDto(offered, defaultDays, [.. live.Select(ToDto)]));
    }

    private static async Task<Results<Created<GitTokenCreatedDto>, UnauthorizedHttpResult, ProblemHttpResult>> CreateTokenAsync(
        GitTokenCreateRequest request,
        HttpContext http,
        IUserContextAccessor userAccessor,
        IOptions<GitServerOptions> options,
        SilexGisDbContext db,
        GitServerBootstrap bootstrap,
        GitTokens tokens,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(http);
        var user = await userAccessor.GetAsync(ct);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        if (await GitServerGate.RefusalAsync(options.Value, db, bootstrap, ct) is { } refusal)
        {
            return refusal;
        }

        var outcome = await tokens.CreateAsync(user.UserId, request.Name, request.Access, request.ExpiresInDays, ct);
        if (outcome.Problem is { } code)
        {
            return code switch
            {
                GitAccessCodes.AccountNotFound => ApiProblems.NotFound(code),
                GitAccessCodes.TokenLifetimeInvalid => ApiProblems.UnprocessableContent(code, "Choose one of the lifetimes offered."),
                GitAccessCodes.TokenLimit => ApiProblems.Conflict(code, "You hold as many git tokens as one account may. Revoke one first."),
                GitAccessCodes.TokenNameTaken => ApiProblems.Conflict(code, "You already have a git token of that name."),
                _ => ApiProblems.ServiceUnavailable(code, "The git server did not answer. No token was made; try again in a moment."),
            };
        }

        // The one answer the token is ever in: not to be kept by anything between here and the person.
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.Pragma = "no-cache";
        return TypedResults.Created(
            $"/api/v1/me/git-tokens/{outcome.Token!.Id}", new GitTokenCreatedDto(ToDto(outcome.Token), outcome.Secret!));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> RevokeTokenAsync(
        Guid id,
        IUserContextAccessor userAccessor,
        IOptions<GitServerOptions> options,
        SilexGisDbContext db,
        GitServerBootstrap bootstrap,
        GitTokens tokens,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        if (await GitServerGate.RefusalAsync(options.Value, db, bootstrap, ct) is { } refusal)
        {
            return refusal;
        }

        return await tokens.RevokeAsync(user.UserId, id, ct) is { } code
            ? ApiProblems.NotFound(code)
            : TypedResults.NoContent();
    }

    private static async Task<GitAccessDto> AccessOfAsync(
        Guid userId, GitServerOptions options, SilexGisDbContext db, GitAccounts accounts, GitServerAccessSync sync, CancellationToken ct)
    {
        if (!options.Enabled)
        {
            return new GitAccessDto(false, false, null, string.Empty, null, []);
        }

        var state = await db.GitServerStates.AsNoTracking().FirstOrDefaultAsync(s => s.Id == GitServerState.SingleId, ct);
        var reachable = state is not null && state.VersionSeen is not null && state.LastSyncError != GitAccessCodes.ServerUnreachable;
        var row = await db.GitAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.UserId == userId, ct);
        var account = row is null
            ? null
            : new GitAccountDto(
                row.Username,
                row.State,
                await accounts.StandingAsync(userId, ct) == GitAccountStanding.Suspended,
                row.CreatedAt);

        // The repositories this person would be let read are the reconciliation's own answer for them.
        var repositories = (await sync.ForAccountAsync(userId, ct))
            .Select(r => new GitRepositoryAccessDto(r.Name, HostedRepositories.CloneUrl(options, r.Name), r.Level, r.PushableBranches))
            .ToList();
        return new GitAccessDto(
            true,
            reachable,
            options.PublicUrl,
            await accounts.ProposedUsernameAsync(userId, ct),
            account,
            repositories);
    }

    private static GitTokenDto ToDto(GitToken t) =>
        new(t.Id, t.Name, t.Access, t.LastEight ?? string.Empty, t.CreatedAt, t.ExpiresAt);
}
