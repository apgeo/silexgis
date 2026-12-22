// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.GitAccess;
using SilexGis.Domain.Permissions;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// The link's side of the installation's own git server: a hosted repository asked for when a link
/// is made or changed, and who may push a hosted link's branch.
/// </summary>
internal static class PipelineHostedSource
{
    /// <summary>
    /// The refusal for a request that names a hosted repository: both a repository and an address
    /// (422), or a hosted repository on an installation that has no git server (409). Null for a
    /// request that names only an address, which goes on as before.
    /// </summary>
    public static ProblemHttpResult? Refusal(PipelineProjectRequest request, GitServerOptions options)
    {
        if (request.Hosted is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(request.RepositoryUrl))
        {
            return ApiProblems.UnprocessableContent(
                GitAccessCodes.SourceAmbiguous, "Give a repository on this installation's git server or an address, not both.");
        }

        return NotEnabled(options);
    }

    /// <summary>
    /// <c>PUT /pipeline-projects/{id}/draft-settings</c>: who may push a hosted link's branch. Needs
    /// the right to change where the link fetches from.
    /// </summary>
    public static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> DraftSettingsAsync(
        Guid id,
        PipelineDraftSettingsRequest request,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IOptions<GitServerOptions> options,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.EditSource, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        return NotEnabled(options.Value);
    }

    // The git server's administration is not part of this build, so an installation that switches
    // the git server on is answered as one without it, rather than offered half of it.
    private static ProblemHttpResult NotEnabled(GitServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return ApiProblems.Conflict(GitAccessCodes.ServerNotEnabled, "This installation has no git server.");
    }
}
