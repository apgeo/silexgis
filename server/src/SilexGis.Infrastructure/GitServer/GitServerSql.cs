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
}
