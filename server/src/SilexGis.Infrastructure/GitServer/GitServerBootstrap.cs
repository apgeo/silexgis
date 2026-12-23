// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>Where the git server stands before anything is changed on it.</summary>
public enum GitServerStanding
{
    /// <summary>The installation has no git server.</summary>
    NotEnabled,

    /// <summary>It did not answer; nothing was changed, and the next run tries again.</summary>
    Unreachable,

    /// <summary>
    /// It holds accounts or repositories SilexGIS did not make, and SilexGIS has never taken it:
    /// nothing is changed on it, and every route about it says so.
    /// </summary>
    InUse,

    /// <summary>It is SilexGIS's own, its organisation is there, and the service account holds its token.</summary>
    Ready,

    /// <summary>
    /// It answered, and refused SilexGIS's own account: a password that no longer matches the
    /// server's — a backup of the server restored from before the set-up script changed it — an
    /// account not yet made, or one no longer an administrator. Nothing is changed on it until the
    /// set-up script is run again.
    /// </summary>
    SignInRefused,
}

/// <summary>
/// The first look at the git server, and what has to be in place before anything else is asked of
/// it: its version; whether it is SilexGIS's own; the organisation; the service account's own token.
/// </summary>
/// <remarks>
/// <para>
/// <b>It looks before it touches.</b> The reconciliation forbids sign-in to every account no row
/// names and closes every repository outside the organisation — on a git server somebody already
/// uses, that is everybody and everything. So while SilexGIS has never taken the server, an account
/// other than the service account, or any repository at all, stops everything here, and nothing is
/// changed on the server. A server holding nothing of anybody else's is taken, once; after that the
/// reconciliation's own inventory is what finds what SilexGIS did not make.
/// </para>
/// <para>
/// <b>The service account's token.</b> Made for itself, of repository scope, with the password —
/// the one call that needs the password for this — and held in memory only. The ones earlier
/// starts made carry the same prefix and are deleted, so that only the running application's
/// token lives.
/// </para>
/// <para>
/// A git server that is not there is not an error of the application: the state says it did not
/// answer, and the next run asks again.
/// </para>
/// </remarks>
public sealed class GitServerBootstrap(
    SilexGisDbContext db,
    IGitServer server,
    GitServiceSession session,
    IOptions<GitServerOptions> options,
    TimeProvider clock,
    ILogger<GitServerBootstrap> logger)
{
    /// <summary>What the service account's own tokens are called on the server, before a number of their own.</summary>
    public const string ServiceTokenPrefix = "silexgis-service-session-";

    /// <summary>
    /// What the set-up script calls the administration token it makes for itself and deletes when it
    /// ends; one whose deletion failed is deleted here, since nobody holds its value any more.
    /// </summary>
    public const string SetUpTokenPrefix = "silexgis-set-up-";

    /// <summary>
    /// Makes sure the server is SilexGIS's own and ready, doing only what is still missing, and says
    /// where it stands. Writes the version and, when it stops, why, into the state row.
    /// </summary>
    public async Task<GitServerStanding> EnsureAsync(CancellationToken ct)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return GitServerStanding.NotEnabled;
        }

        var state = await GitServerSql.StateAsync(db, ct);
        state.UpdatedAt = clock.GetUtcNow();
        try
        {
            var info = await server.InfoAsync(ct);
            if (!info.Reachable)
            {
                state.LastSyncError = GitAccessCodes.ServerUnreachable;
                await db.SaveChangesAsync(ct);
                return GitServerStanding.Unreachable;
            }

            state.VersionSeen = Truncate(info.Version, 40);
            if (state.AdoptedAt is null)
            {
                if (await HoldsSomethingElseAsync(settings, ct))
                {
                    state.LastSyncError = GitAccessCodes.ServerInUse;
                    await db.SaveChangesAsync(ct);
                    logger.LogWarning("The git server holds accounts or repositories SilexGIS did not make; it is left as it is");
                    return GitServerStanding.InUse;
                }

                state.AdoptedAt = clock.GetUtcNow();
                if (state.LastSyncError == GitAccessCodes.ServerInUse)
                {
                    state.LastSyncError = null;
                }

                logger.LogInformation("The git server held nothing SilexGIS did not make; it is now SilexGIS's own");
            }

            await db.SaveChangesAsync(ct);
            if (session.Token is null)
            {
                await session.Making.WaitAsync(ct);
                try
                {
                    // Asked again inside: another look may have made it while this one waited.
                    if (session.Token is null)
                    {
                        await server.EnsureOrganizationAsync(ct);
                        await MakeServiceTokenAsync(settings, ct);
                    }
                }
                finally
                {
                    session.Making.Release();
                }
            }

            return GitServerStanding.Ready;
        }
        catch (GitServerException e) when (e.Failure == GitServerFailure.Unauthorized)
        {
            // Said once, when it begins: every run and every route meets it until the set-up script
            // is run again, and a line per tick would bury everything else.
            if (state.LastSyncError != GitAccessCodes.SignInRefused)
            {
                logger.LogWarning("The git server refused SilexGIS's own account; run the set-up script again");
            }

            state.LastSyncError = GitAccessCodes.SignInRefused;
            await db.SaveChangesAsync(ct);
            return GitServerStanding.SignInRefused;
        }
        catch (GitServerException e)
        {
            // Refused otherwise, or not answering: either way nothing can be asked of it now.
            logger.LogWarning("The git server could not be readied ({Failure}, {Status}); the next run tries again", e.Failure, e.Status);
            state.LastSyncError = GitAccessCodes.ServerUnreachable;
            await db.SaveChangesAsync(ct);
            return GitServerStanding.Unreachable;
        }
    }

    /// <summary>
    /// Why a request that changes something on the git server may not go on — <c>git_server.not_enabled</c>,
    /// <c>git_server.in_use</c>, <c>git_server.sign_in_refused</c> or <c>git_server.unreachable</c> —
    /// or null when it may. Until SilexGIS has
    /// taken the server as its own nothing is changed there: a request before the first look has
    /// succeeded makes that look itself, and goes on only once it has; one before this process has
    /// its token makes sure of the organisation and the token.
    /// </summary>
    public async Task<string?> RefusalAsync(CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            return GitAccessCodes.ServerNotEnabled;
        }

        var state = await db.GitServerStates.AsNoTracking()
            .Where(s => s.Id == Domain.Entities.GitServerState.SingleId)
            .Select(s => new { s.AdoptedAt, s.LastSyncError })
            .FirstOrDefaultAsync(ct);
        if (state is { AdoptedAt: null, LastSyncError: GitAccessCodes.ServerInUse })
        {
            return GitAccessCodes.ServerInUse;
        }

        // Taken already, and this process holds the service account's token: nothing to look at. A
        // process that holds none yet — the first request after a start — makes sure of the
        // organisation and makes the token first, as the first run would.
        if (state?.AdoptedAt is not null && session.Token is not null)
        {
            return null;
        }

        return await EnsureAsync(ct) switch
        {
            GitServerStanding.Ready => null,
            GitServerStanding.InUse => GitAccessCodes.ServerInUse,
            GitServerStanding.NotEnabled => GitAccessCodes.ServerNotEnabled,
            GitServerStanding.SignInRefused => GitAccessCodes.SignInRefused,
            _ => GitAccessCodes.ServerUnreachable,
        };
    }

    private async Task<bool> HoldsSomethingElseAsync(GitServerOptions settings, CancellationToken ct)
    {
        var known = await db.GitAccounts.AsNoTracking()
            .Where(a => a.RemoteId != null)
            .Select(a => a.RemoteId!.Value)
            .ToListAsync(ct);
        var users = await server.ListUsersAsync(ct);
        if (users.Any(u => !IsService(u, settings) && !known.Contains(u.Id)))
        {
            return true;
        }

        var ours = await db.GitHostedRepositories.AsNoTracking()
            .Where(r => r.RemoteId != null)
            .Select(r => r.RemoteId!.Value)
            .ToListAsync(ct);
        var repositories = await server.ListAllRepositoriesAsync(ct);
        return repositories.Any(r => !ours.Contains(r.Id));
    }

    private async Task MakeServiceTokenAsync(GitServerOptions settings, CancellationToken ct)
    {
        var users = await server.ListUsersAsync(ct);
        var service = users.FirstOrDefault(u => IsService(u, settings))
            ?? throw new GitServerException(GitServerFailure.Unauthorized);
        foreach (var earlier in await server.ListTokensAsync(service.Id, ct))
        {
            if (earlier.Name.StartsWith(ServiceTokenPrefix, StringComparison.Ordinal)
                || earlier.Name.StartsWith(SetUpTokenPrefix, StringComparison.Ordinal))
            {
                await server.DeleteTokenAsync(service.Id, earlier.Id, ct);
            }
        }

        var made = await server.CreateTokenAsync(
            service.Id, ServiceTokenPrefix + Guid.CreateVersion7().ToString("N"), GitTokenAccess.Write, ct);
        session.Use(made.Secret ?? throw new GitServerException(GitServerFailure.Refused));
    }

    /// <summary>The version line this release was tested with; another is said, never refused.</summary>
    public const string TestedVersionPrefix = "15.0.";

    /// <summary>Whether a version the server answered is of the line this release was tested with.</summary>
    public static bool VersionTested(string? version) =>
        version is not null && version.StartsWith(TestedVersionPrefix, StringComparison.Ordinal);

    /// <summary>Whether the last good reconciliation is older than three intervals — or there never was one.</summary>
    public static bool IsStale(DateTimeOffset? lastOk, TimeSpan interval, DateTimeOffset now) =>
        lastOk is not { } ok || now - ok > interval * 3;

    /// <summary>Whether an account on the server is the service account SilexGIS administers it with.</summary>
    public static bool IsService(GitRemoteUser user, GitServerOptions settings)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(settings);
        return string.Equals(user.Username, settings.ServiceUser, StringComparison.OrdinalIgnoreCase);
    }

    private static string? Truncate(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..max];
}
