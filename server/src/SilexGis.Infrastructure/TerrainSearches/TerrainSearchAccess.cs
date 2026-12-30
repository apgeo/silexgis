// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;

namespace SilexGis.Infrastructure.TerrainSearches;

/// <summary>Who may search the ground, read a search and decide its candidates.</summary>
/// <remarks>
/// Searching needs what probing the ground needs, the right to read the terrain, and an area the
/// account may place. A search is then read by its asker and by full administrators and decided by
/// its asker alone; why nobody else reads it is written on <see cref="TerrainSearch"/>.
/// </remarks>
public static class TerrainSearchAccess
{
    public static bool MayAsk(AccessContext ctx) =>
        AccessEvaluator.Decide(ctx, AccessDomain.Terrain, AccessAction.Read, null).Allowed;

    public static IQueryable<TerrainSearch> ReadableBy(this IQueryable<TerrainSearch> searches, AccessContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.IsFullAdmin ? searches : searches.Where(s => s.RequestedByUserId == ctx.UserId);
    }
}
