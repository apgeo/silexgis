// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Notifications;

/// <summary>Who asked to be told when a cave's map changes.</summary>
public static class CaveWatchers
{
    /// <summary>
    /// The accounts watching the cave. Who of them may still see it, and how much, is the caller's to
    /// decide: a watch is a wish, not a right.
    /// </summary>
    public static Task<List<Guid>> OfCaveAsync(SilexGisDbContext db, Guid caveFeatureId, CancellationToken ct) =>
        db.CaveWatches
            .Where(w => w.CaveFeatureId == caveFeatureId)
            .Select(w => w.UserId)
            .ToListAsync(ct);
}
