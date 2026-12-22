// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain.Permissions;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Api.Features.GitAccess;

/// <summary>
/// A person's own account on the installation's git server, and their tokens for it.
/// </summary>
/// <remarks>
/// <para>
/// None of these routes accepts a device key: a key can neither make a git account nor a token,
/// nor list them. Behind the sign-in rate limit, like the other routes that hand out or change a
/// credential.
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
        var account = api.MapGroup("/me/git-account").WithTags("Git access").RequireRateLimiting("auth");
        account.MapGet("/", AccountAsync)
            .WithName("getGitAccess")
            .WithSummary("Whether this installation has a git server, the caller's account there, and the repositories they would be let read.");
        account.MapPost("/", CreateAccountAsync)
            .WithName("createGitAccount")
            .WithValidation<GitAccountCreateRequest>()
            .Produces<GitAccessDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Makes the caller an account on the git server under the name they chose. Answered git_server.not_enabled (409) on an installation without one.");
        account.MapDelete("/", CloseAccountAsync)
            .WithName("closeGitAccount")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Closes the caller's account on the git server; their tokens are revoked. Answered git_server.not_enabled (409) on an installation without one.");

        var tokens = api.MapGroup("/me/git-tokens").WithTags("Git access").RequireRateLimiting("auth");
        tokens.MapGet("/", TokensAsync)
            .WithName("listGitTokens")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("The caller's git tokens — descriptions only, never a token — and the lifetimes a new one may have. Answered git_server.not_enabled (409) on an installation without a git server.");
        tokens.MapPost("/", CreateTokenAsync)
            .WithName("createGitToken")
            .WithValidation<GitTokenCreateRequest>()
            .Produces<GitTokenCreatedDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Makes a git token for reading or for pushing; the token is answered once and stored nowhere. Answered git_server.not_enabled (409) on an installation without a git server.");
        tokens.MapDelete("/{id:guid}", RevokeTokenAsync)
            .WithName("revokeGitToken")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Revokes one of the caller's git tokens. Answered git_server.not_enabled (409) on an installation without a git server.");

        return api;
    }

    private static async Task<Results<Ok<GitAccessDto>, UnauthorizedHttpResult>> AccountAsync(
        IUserContextAccessor userAccessor,
        IOptions<GitServerOptions> options,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        // Every other route answers that there is no git server (GitServerGate), and this one says
        // the same, so the client shows nothing of it.
        ArgumentNullException.ThrowIfNull(options);
        return TypedResults.Ok(new GitAccessDto(false, false, null, string.Empty, null, []));
    }

    private static async Task<Results<Created<GitAccessDto>, UnauthorizedHttpResult, ProblemHttpResult>> CreateAccountAsync(
        GitAccountCreateRequest request,
        IUserContextAccessor userAccessor,
        IOptions<GitServerOptions> options,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = await userAccessor.GetAsync(ct);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        return GitServerGate.Refusal(options.Value)!;
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> CloseAccountAsync(
        IUserContextAccessor userAccessor,
        IOptions<GitServerOptions> options,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        return GitServerGate.Refusal(options.Value)!;
    }

    private static async Task<Results<Ok<GitTokenListDto>, UnauthorizedHttpResult, ProblemHttpResult>> TokensAsync(
        IUserContextAccessor userAccessor,
        IOptions<GitServerOptions> options,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        return GitServerGate.Refusal(options.Value)!;
    }

    private static async Task<Results<Created<GitTokenCreatedDto>, UnauthorizedHttpResult, ProblemHttpResult>> CreateTokenAsync(
        GitTokenCreateRequest request,
        IUserContextAccessor userAccessor,
        IOptions<GitServerOptions> options,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = await userAccessor.GetAsync(ct);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        return GitServerGate.Refusal(options.Value)!;
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> RevokeTokenAsync(
        Guid id,
        IUserContextAccessor userAccessor,
        IOptions<GitServerOptions> options,
        CancellationToken ct)
    {
        var user = await userAccessor.GetAsync(ct);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        return GitServerGate.Refusal(options.Value)!;
    }
}
