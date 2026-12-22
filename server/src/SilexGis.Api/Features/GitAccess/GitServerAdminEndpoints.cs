// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Infrastructure.GitServer;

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

    public static RouteGroupBuilder MapGitServerAdminEndpoints(this RouteGroupBuilder api)
    {
        var admin = api.MapGroup("/admin/git-server").WithTags("Git server");
        admin.MapGet("/", StateAsync)
            .WithName("getGitServerAdmin")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithSummary("How the git server stands: its version, the last reconciliation, what is on it that SilexGIS did not make, and the hosted repositories. Full administrators only.");
        admin.MapPost("/sync", SyncAsync)
            .WithName("syncGitServer")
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
        admin.MapPost("/accounts/{userId:guid}/revoke-tokens", RevokeTokensAsync)
            .WithName("revokeGitTokensOfAccount")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Revokes every git token of one person, and deletes every token their account has on the git server. Full administrators only; git_server.not_enabled (409) on an installation without one.");
        return api;
    }

    private static async Task<Results<Ok<GitServerAdminDto>, UnauthorizedHttpResult, ProblemHttpResult>> StateAsync(
        IAccessContextAccessor accessAccessor,
        IOptions<GitServerOptions> options,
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

        // The same as every other route says (GitServerGate): no git server here.
        ArgumentNullException.ThrowIfNull(options);
        return TypedResults.Ok(new GitServerAdminDto(
            false, false, false, null, false, null, null, null, false, null, 0, [], [], 0, null, []));
    }

    private static async Task<Results<Accepted, UnauthorizedHttpResult, ProblemHttpResult>> SyncAsync(
        IAccessContextAccessor accessAccessor,
        IOptions<GitServerOptions> options,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        return ctx.IsFullAdmin ? GitServerGate.Refusal(options.Value)! : ApiProblems.Forbidden(ForbiddenCode);
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> DeleteRepositoryAsync(
        string name,
        [FromBody] GitServerConfirmRequest request,
        IAccessContextAccessor accessAccessor,
        IOptions<GitServerOptions> options,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(request);
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        return ctx.IsFullAdmin ? GitServerGate.Refusal(options.Value)! : ApiProblems.Forbidden(ForbiddenCode);
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> RemoveCaveAsync(
        string name,
        Guid caveId,
        GitServerConfirmRequest request,
        IAccessContextAccessor accessAccessor,
        IOptions<GitServerOptions> options,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(request);
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        return ctx.IsFullAdmin ? GitServerGate.Refusal(options.Value)! : ApiProblems.Forbidden(ForbiddenCode);
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> RevokeTokensAsync(
        Guid userId,
        IAccessContextAccessor accessAccessor,
        IOptions<GitServerOptions> options,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        return ctx.IsFullAdmin ? GitServerGate.Refusal(options.Value)! : ApiProblems.Forbidden(ForbiddenCode);
    }
}
