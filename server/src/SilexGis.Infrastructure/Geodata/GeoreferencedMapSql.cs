// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Geodata;

/// <summary>The raw statements of the map sheets' writers (raw SQL lives only in *Sql.cs files).</summary>
public static class GeoreferencedMapSql
{
    /// <summary>
    /// Takes the map's row lock for the rest of the surrounding transaction, so that "is it busy, and
    /// what file does it hold" and the write that follows are decided by one writer at a time: a
    /// person replacing the sheet's file and a publication replacing it queue here, and the second
    /// sees the first's file and status.
    /// </summary>
    public static Task LockAsync(SilexGisDbContext db, Guid mapId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM georeferenced_maps WHERE id = {mapId} FOR UPDATE", ct);
    }
}
