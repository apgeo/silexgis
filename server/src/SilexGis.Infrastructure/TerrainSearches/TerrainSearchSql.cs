// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.TerrainSearches;

/// <summary>The row lock every transaction that accepts candidates of a search, or takes them back, holds.</summary>
public static class TerrainSearchSql
{
    /// <summary>
    /// Locks the search until the transaction ends. Two presses of the same button would otherwise
    /// each find the candidate undecided and each make a feature of it.
    /// </summary>
    public static Task LockAsync(SilexGisDbContext db, Guid searchId, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("SELECT 1 FROM terrain_searches WHERE id = {0} FOR UPDATE", [searchId], ct);
}
