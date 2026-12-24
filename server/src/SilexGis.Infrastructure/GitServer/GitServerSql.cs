// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>Raw SQL of the git server's bookkeeping (raw SQL lives only in *Sql.cs files).</summary>
public static class GitServerSql
{
    /// <summary>
    /// The git server's one state row, made when it is missing. Made by an insert that does nothing
    /// when the row is there, so that two starts racing to make it cannot fail each other.
    /// </summary>
    public static async Task<GitServerState> StateAsync(SilexGisDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (await db.GitServerStates.FirstOrDefaultAsync(s => s.Id == GitServerState.SingleId, ct) is { } found)
        {
            return found;
        }

        // The braces are doubled because the raw form reads the text as a format string.
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO git_server_state (id, findings, sync_alert_level, updated_at) "
            + "VALUES (1, '{{}}'::jsonb, 0, now()) ON CONFLICT (id) DO NOTHING",
            ct);
        return await db.GitServerStates.FirstAsync(s => s.Id == GitServerState.SingleId, ct);
    }

    /// <summary>
    /// Adds <paramref name="caveIds"/> to the set of the hosted repository <paramref name="repository"/>,
    /// each one that is not in it yet; one another request added meanwhile is left as it is, and
    /// costs the others nothing.
    /// </summary>
    /// <returns>How many it added.</returns>
    public static Task<int> AddRepositoryCavesAsync(
        SilexGisDbContext db, string repository, IReadOnlyCollection<Guid> caveIds, Guid projectId, DateTimeOffset at, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(caveIds);
        if (caveIds.Count == 0)
        {
            return Task.FromResult(0);
        }

        var caves = caveIds.Distinct().ToArray();
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO git_hosted_repository_caves (repository_name, cave_feature_id, added_at, added_by_project)
            SELECT {repository}, cave, {at}, {projectId} FROM unnest({caves}) AS cave
            ON CONFLICT (repository_name, cave_feature_id) DO NOTHING
            """,
            ct);
    }
}
