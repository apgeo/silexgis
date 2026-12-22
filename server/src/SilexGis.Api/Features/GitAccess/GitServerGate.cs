// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using SilexGis.Api.Common;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Api.Features.GitAccess;

/// <summary>
/// The answer every route about the git server gives, before anything else it checks of the git
/// server, on an installation that has none.
/// </summary>
/// <remarks>
/// The git server's administration — accounts, tokens, hosted repositories — is not part of this
/// build, so an installation that switches the git server on is answered the same way rather than
/// offered half of it.
/// </remarks>
public static class GitServerGate
{
    public static ProblemHttpResult? Refusal(GitServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return NotEnabled();
    }

    public static ProblemHttpResult NotEnabled() =>
        ApiProblems.Conflict(GitAccessCodes.ServerNotEnabled, "This installation has no git server.");
}
