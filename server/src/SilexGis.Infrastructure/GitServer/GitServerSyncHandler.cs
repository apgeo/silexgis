// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>
/// One reconciliation of the git server with what SilexGIS says, on the git server's own lane:
/// the first look, then each step complete before the next, then the state written — when, whether
/// every step succeeded, and what was found.
/// </summary>
/// <remarks>
/// <para>
/// Every step is "make it so": a run that dies half-way leaves a state the next run reads again,
/// and no step depends on what an earlier run remembered.
/// </para>
/// <para>
/// A run whose removals did not all succeed queues the next one at once, with a growing delay,
/// rather than leaving a person's access for the next interval.
/// </para>
/// </remarks>
public sealed class GitServerSyncHandler(
    SilexGisDbContext db,
    GitServerBootstrap bootstrap,
    IGitServer server,
    GitAccounts accounts,
    GitServerSyncQueue queue,
    TimeProvider clock,
    ILogger<GitServerSyncHandler> logger) : IProcessingJobHandler
{
    public string Kind => ProcessingJobKinds.GitServerSync;

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var standing = await bootstrap.EnsureAsync(ct);
        if (standing != GitServerStanding.Ready)
        {
            if (standing != GitServerStanding.NotEnabled)
            {
                await WriteAsync(ok: false, standing == GitServerStanding.InUse ? GitAccessCodes.ServerInUse : GitAccessCodes.ServerUnreachable, null, ct);
            }

            return;
        }

        var findings = new GitServerFindingsBuilder();
        bool complete;
        try
        {
            var users = await server.ListUsersAsync(ct);
            var repositories = await server.ListAllRepositoriesAsync(ct);
            var owners = repositories.Select(r => r.Owner).ToHashSet(StringComparer.OrdinalIgnoreCase);
            complete = await accounts.ReconcileAsync(users, owners, findings, ct);
        }
        catch (GitServerException e)
        {
            logger.LogWarning("The reconciliation of the git server stopped ({Failure}); the next run starts again", e.Failure);
            await WriteAsync(ok: false, e.Failure == GitServerFailure.Unreachable ? GitAccessCodes.ServerUnreachable : FailedCode, null, ct);
            await queue.RetryAsync(GitServerSyncQueue.RetriesOf(job), ct);
            return;
        }

        await WriteAsync(complete, complete ? null : FailedCode, findings.Build(), ct);
        if (!complete)
        {
            await queue.RetryAsync(GitServerSyncQueue.RetriesOf(job), ct);
        }
    }

    /// <summary>A run that ended with something it had to change still as it was.</summary>
    public const string FailedCode = "git_server.sync_incomplete";

    private async Task WriteAsync(bool ok, string? error, GitServerFindings? findings, CancellationToken ct)
    {
        var state = await GitServerSql.StateAsync(db, ct);
        var now = clock.GetUtcNow();
        state.LastSyncAt = now;
        if (ok)
        {
            state.LastSyncOkAt = now;
        }

        state.LastSyncError = error;
        if (findings is not null)
        {
            state.Findings = findings.Write();
        }

        state.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
    }
}
