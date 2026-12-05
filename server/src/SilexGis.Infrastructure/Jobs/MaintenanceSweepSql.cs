// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Jobs;

/// <summary>Raw SQL of starting a maintenance sweep.</summary>
public static class MaintenanceSweepSql
{
    /// <summary>Namespace of the per-kind lock, so it cannot collide with another lock's key.</summary>
    private const int SweepStartLockClass = 0x53575031; // "SWP1"

    /// <summary>
    /// Serialises the starting of one kind of sweep until the surrounding transaction ends.
    /// </summary>
    /// <remarks>
    /// Starting a sweep first asks whether one of its kind is already queued or running. Two
    /// presses arriving together would otherwise both find none and both queue one; with this lock
    /// taken before the question, the second waits and finds the first's job.
    /// </remarks>
    public static Task TakeStartLockAsync(SilexGisDbContext db, string kind, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0}, hashtext({1}))",
            [SweepStartLockClass, kind],
            ct);
}
