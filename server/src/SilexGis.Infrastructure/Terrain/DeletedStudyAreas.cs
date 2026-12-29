// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Terrain;

/// <summary>Which of the areas something was computed over have been deleted.</summary>
/// <remarks>
/// A run over a deleted area cannot be read any more, by anybody, and still takes up room. Whoever
/// asked for it and full administrators are shown that it is there, so that it can be deleted, and
/// nothing else of it. An area that is merely closed to a reader is <em>not</em> one of these: their
/// run over it is simply absent, since anything said of it would say something of the area.
/// </remarks>
public static class DeletedStudyAreas
{
    public static async Task<HashSet<Guid>> AmongAsync(
        SilexGisDbContext db, IEnumerable<Guid> areaIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var ids = areaIds.Distinct().ToList();
        return ids.Count == 0
            ? []
            : await db.Features.AsNoTracking().IgnoreQueryFilters()
                .Where(f => ids.Contains(f.Id) && f.DeletedAt != null)
                .Select(f => f.Id)
                .ToHashSetAsync(ct);
    }
}
