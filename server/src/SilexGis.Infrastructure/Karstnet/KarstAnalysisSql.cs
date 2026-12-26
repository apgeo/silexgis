// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Karstnet;

/// <summary>Raw SQL of asking for an analysis.</summary>
public static class KarstAnalysisSql
{
    /// <summary>Namespace of the per-account lock, so it cannot collide with another lock's key.</summary>
    private const int AskLockClass = 0x4B414E31; // "KAN1"

    /// <summary>
    /// Has one account's requests take turns until the surrounding transaction ends, so that what it has
    /// waiting is counted with the request before it included.
    /// </summary>
    public static Task TakeAskLockAsync(SilexGisDbContext db, Guid userId, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0}, hashtext({1}))", [AskLockClass, userId.ToString("N")], ct);
}
