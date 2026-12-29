// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Terrain;

/// <summary>The kinds of run an account's limits are counted for, each by itself.</summary>
/// <remarks>The values are the namespaces of the locks, so that neither can collide with another lock's key.</remarks>
public enum TerrainRunKind
{
    WaterFlow = 0x54524C31, // "TRL1"
    GroundSearch = 0x54524C32, // "TRL2"
}

/// <summary>Raw SQL of asking for a run over the ground.</summary>
public static class TerrainRunLimitSql
{
    /// <summary>
    /// Has one account's requests for one kind of run take turns until the surrounding transaction
    /// ends, so that what it has already is counted with the request before it included.
    /// </summary>
    public static Task TakeTurnAsync(SilexGisDbContext db, TerrainRunKind kind, Guid userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0}, hashtext({1}))", [(int)kind, userId.ToString("N")], ct);
    }
}
