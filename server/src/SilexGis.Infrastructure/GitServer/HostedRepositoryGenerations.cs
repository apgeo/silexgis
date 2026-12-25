// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Notifications;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>
/// The number that tells SilexGIS's database and its git server's data apart when they come from
/// different moments (<see cref="GitRepositoryGeneration"/>): raised and written by the requests that
/// change what a repository covers, a repository held when the server's number is found ahead, and a
/// held repository released by a full administrator.
/// </summary>
/// <remarks>
/// <para>
/// <b>The server is read before the row.</b> A request that changes what a repository covers first
/// asks the server for its number, then compares it with the row's: ahead, the database is older than
/// the git data and the repository is held at once — writing the request's number would bury the
/// evidence. Two requests raising the same repository together cannot hold it by mistake in that
/// order, because a request writes its number to the server only after raising the row, so whatever
/// number one of them reads on the server the row already has.
/// </para>
/// <para>
/// <b>A server that does not answer</b> leaves the row ahead of the server, which is the safe side:
/// the reconciliation writes the row's number when it next reaches the server.
/// </para>
/// </remarks>
public sealed class HostedRepositoryGenerations(
    SilexGisDbContext db,
    IGitServer server,
    TimeProvider clock,
    ILogger<HostedRepositoryGenerations> logger)
{
    /// <summary>
    /// After a request changed what the repository <paramref name="name"/> covers — a link attached or
    /// removed, a cave added to its set or taken out: its number raised on the row and written to the
    /// server, or the repository held when the server's number shows a database older than the git
    /// data. A held repository is left as it is: the release writes past both numbers.
    /// </summary>
    public async Task ChangedAsync(string name, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        long? onServer = null;
        var reached = true;
        try
        {
            onServer = (await server.RepositoryAsync(name, ct)).Generation;
        }
        catch (GitServerException e)
        {
            logger.LogWarning("A hosted repository's number could not be read now ({Failure}); the reconciliation writes it", e.Failure);
            reached = false;
        }

        var row = await db.GitHostedRepositories.AsNoTracking()
            .Where(r => r.Name == name)
            .Select(r => new { r.Generation, r.HeldAt })
            .FirstOrDefaultAsync(ct);
        if (row is null || row.HeldAt is not null)
        {
            return;
        }

        if (GitRepositoryGeneration.DatabaseIsOlder(row.Generation, onServer))
        {
            await HoldAsync([(name, onServer!.Value)], ct);
            return;
        }

        var raised = await RaiseAsync(name, ct);
        if (!reached)
        {
            return;
        }

        try
        {
            await server.SetGenerationAsync(name, raised, ct);
        }
        catch (GitServerException e)
        {
            logger.LogWarning("A hosted repository's number could not be written now ({Failure}); the reconciliation writes it", e.Failure);
        }
    }

    /// <summary>
    /// Raises the row's number by one, by statement so that two raising together both count, and
    /// answers the number it has now. Writes nothing to the server.
    /// </summary>
    public async Task<long> RaiseAsync(string name, CancellationToken ct)
    {
        await db.GitHostedRepositories
            .Where(r => r.Name == name)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Generation, r => r.Generation + 1), ct);
        return await db.GitHostedRepositories.AsNoTracking()
            .Where(r => r.Name == name)
            .Select(r => r.Generation)
            .FirstAsync(ct);
    }

    /// <summary>
    /// Holds each repository not held yet, recording the server's number, and tells the full
    /// administrators once about the ones held by this call. Changes nothing else and saves.
    /// </summary>
    public async Task HoldAsync(IReadOnlyCollection<(string Name, long ServerGeneration)> found, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(found);
        var now = clock.GetUtcNow();
        var held = 0;
        foreach (var (name, serverGeneration) in found)
        {
            // By statement and only from "not held", so that two holders racing tell once.
            held += await db.GitHostedRepositories
                .Where(r => r.Name == name && r.HeldAt == null)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(r => r.HeldAt, now).SetProperty(r => r.HeldServerGeneration, serverGeneration),
                    ct);
        }

        if (held == 0)
        {
            return;
        }

        logger.LogWarning(
            "{Count} hosted repositories hold data newer than the database; access to them is only being taken away until a full administrator releases them",
            held);
        foreach (var administrator in await FullAdministrators.LiveMemberIdsAsync(db, ct))
        {
            NotificationQueue.Enqueue(
                db,
                administrator,
                NotificationCategory.SecurityAlerts,
                MessageTemplateCatalog.NotifyGitServerHeld,
                new Dictionary<string, string>
                {
                    ["count"] = held.ToString(System.Globalization.CultureInfo.InvariantCulture),
                });
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// A full administrator's release of a held repository, after looking: a number past both sides
    /// written to the server, then to the row, the hold cleared and the act audited. Null when done;
    /// otherwise the stable code it was refused with — <c>git_server.repository_not_held</c>, or
    /// <c>git_server.unreachable</c> when the server could not be written, in which case the
    /// repository stays held.
    /// </summary>
    public async Task<string?> ReleaseAsync(string name, Guid administratorId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var row = await db.GitHostedRepositories.FirstOrDefaultAsync(r => r.Name == name, ct);
        if (row is null)
        {
            return GitAccessCodes.RepositoryNotFound;
        }

        if (row.HeldAt is null)
        {
            return GitAccessCodes.RepositoryNotHeld;
        }

        long released;
        try
        {
            var onServer = (await server.RepositoryAsync(name, ct)).Generation;
            released = GitRepositoryGeneration.Released(row.Generation, onServer);
            await server.SetGenerationAsync(name, released, ct);
        }
        catch (GitServerException e)
        {
            logger.LogWarning("A held repository could not be released ({Failure}); it stays held", e.Failure);
            return GitAccessCodes.ServerUnreachable;
        }

        var heldAt = row.HeldAt;
        var serverGeneration = row.HeldServerGeneration;
        row.Generation = released;
        row.HeldAt = null;
        row.HeldServerGeneration = null;
        db.AuditEntries.Add(new AuditEntry
        {
            UserId = administratorId,
            Action = AuditActions.Updated,
            EntityType = HostedRepositoryAuditType,
            EntityId = name,
            Changes = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["released"] = true,
                ["heldAt"] = heldAt,
                ["serverGeneration"] = serverGeneration,
                ["generation"] = released,
            }),
        });
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>How the audit log names a hosted repository; its id there is the repository's name.</summary>
    public const string HostedRepositoryAuditType = "GitHostedRepository";
}
