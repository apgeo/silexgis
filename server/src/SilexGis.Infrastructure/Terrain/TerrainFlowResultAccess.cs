// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Terrain;

/// <summary>The one place that decides which water-flow runs an account may read.</summary>
/// <remarks>
/// A run is made from elevation alone, but its pictures are cut to the outline of the area it was
/// run over and it carries that area's box. So it is read by an account that may read the terrain
/// and may, today, read and place that area exactly. An unfinished or failed run is shown only to
/// whoever asked for it and to full administrators: nobody else has a use for it.
/// </remarks>
public sealed class TerrainFlowResultAccess(SilexGisDbContext db, FeatureProtection protection)
{
    /// <summary>Whether this account may read water-flow runs at all.</summary>
    public static bool MayReadAny(AccessContext ctx) =>
        AccessEvaluator.Decide(ctx, AccessDomain.Terrain, AccessAction.Read, null).Allowed;

    /// <summary>Of these runs, the ones the account may read, in the order given.</summary>
    public async Task<List<TerrainFlowResult>> ReadableAsync(
        AccessContext ctx, IReadOnlyList<TerrainFlowResult> rows, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0 || !MayReadAny(ctx))
        {
            return [];
        }

        var areas = new Dictionary<Guid, bool>();
        var readable = new List<TerrainFlowResult>(rows.Count);
        foreach (var row in rows)
        {
            if (row.Status != TerrainFlowResultStatus.Ready && !ctx.IsFullAdmin && row.RequestedByUserId != ctx.UserId)
            {
                continue;
            }

            if (!areas.TryGetValue(row.AreaFeatureId, out var mayPlaceArea))
            {
                mayPlaceArea = await protection.MayScopeByAsync(ctx, row.AreaFeatureId, ct);
                areas[row.AreaFeatureId] = mayPlaceArea;
            }

            if (mayPlaceArea)
            {
                readable.Add(row);
            }
        }

        return readable;
    }

    /// <summary>
    /// Of these runs, the ones whose area has been deleted and that the account may still take away:
    /// its own, and every one for a full administrator. Nobody may read them any more.
    /// </summary>
    public async Task<HashSet<Guid>> StrandedAsync(
        AccessContext ctx, IReadOnlyList<TerrainFlowResult> rows, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(rows);
        var own = rows.Where(r => ctx.IsFullAdmin || r.RequestedByUserId == ctx.UserId).ToList();
        var deleted = await DeletedStudyAreas.AmongAsync(db, own.Select(r => r.AreaFeatureId), ct);
        return [.. own.Where(r => deleted.Contains(r.AreaFeatureId)).Select(r => r.Id)];
    }

    /// <summary>
    /// The run of this id when the account may read it, or null: for one that does not exist and
    /// for one the account may not read alike.
    /// </summary>
    public async Task<TerrainFlowResult?> ReadAsync(AccessContext ctx, Guid id, CancellationToken ct = default)
    {
        var row = await db.TerrainFlowResults.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        return row is null ? null : (await ReadableAsync(ctx, [row], ct)).FirstOrDefault();
    }

    /// <summary>
    /// The newest finished run the account may read whose computed ground holds a place, or null.
    /// </summary>
    public async Task<TerrainFlowResult?> NewestCoveringAsync(
        AccessContext ctx, double longitude, double latitude, CancellationToken ct = default)
    {
        // The upper bounds are open, like the grid's own: a place exactly on them is off it.
        var rows = await db.TerrainFlowResults.AsNoTracking()
            .Where(r => r.Status == TerrainFlowResultStatus.Ready
                && r.West <= longitude && r.East > longitude && r.South < latitude && r.North >= latitude)
            .OrderByDescending(r => r.ComputedAt).ThenByDescending(r => r.Id)
            .ToListAsync(ct);
        return (await ReadableAsync(ctx, rows, ct)).FirstOrDefault();
    }
}
