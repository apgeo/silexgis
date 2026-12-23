// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using SilexGis.Domain.GitAccess;

namespace SilexGis.Api.Common;

/// <summary>
/// The answers a route gives when the installation's own git server cannot be asked: none here,
/// one SilexGIS found already in use by others, or one that does not answer. Shared by the git
/// access routes and the link routes, which both reach the server.
/// </summary>
public static class GitServerProblems
{
    /// <summary>The answer for a refusal code of the git server's gate; null for none.</summary>
    public static ProblemHttpResult? Of(string? code) => code switch
    {
        null => null,
        GitAccessCodes.ServerNotEnabled => ApiProblems.Conflict(code, "This installation has no git server."),
        GitAccessCodes.ServerInUse => ApiProblems.Conflict(code, "This git server is already in use. SilexGIS needs a git server of its own."),
        GitAccessCodes.SignInRefused => ApiProblems.ServiceUnavailable(
            code, "The git server refused SilexGIS's own account. An administrator has to set it up again."),
        _ => ApiProblems.ServiceUnavailable(GitAccessCodes.ServerUnreachable, "The git server did not answer. Try again in a moment."),
    };
}
