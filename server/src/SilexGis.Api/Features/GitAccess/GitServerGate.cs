// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.GitAccess;

/// <summary>
/// The answer every route about the git server gives, after its body is validated and before
/// anything else it checks of the git server: none on this installation, or one SilexGIS found
/// already in use by others and left alone.
/// </summary>
public static class GitServerGate
{
    /// <remarks>
    /// Until SilexGIS has taken the git server as its own nothing is changed there, by a route any
    /// more than by the reconciliation: a route reached before the first look has succeeded makes
    /// that look itself, and goes on only once it has.
    /// </remarks>
    public static async Task<ProblemHttpResult?> RefusalAsync(
        GitServerOptions options, SilexGisDbContext db, GitServerBootstrap bootstrap, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(bootstrap);
        return GitServerProblems.Of(await bootstrap.RefusalAsync(ct));
    }

    /// <summary>Whether SilexGIS found the git server holding what it did not make, and has not taken it.</summary>
    public static Task<bool> InUseAsync(SilexGisDbContext db, CancellationToken ct) =>
        db.GitServerStates.AsNoTracking().AnyAsync(
            s => s.Id == GitServerState.SingleId && s.AdoptedAt == null && s.LastSyncError == GitAccessCodes.ServerInUse, ct);

    public static ProblemHttpResult NotEnabled() => GitServerProblems.Of(GitAccessCodes.ServerNotEnabled)!;

    public static ProblemHttpResult InUse() => GitServerProblems.Of(GitAccessCodes.ServerInUse)!;
}
