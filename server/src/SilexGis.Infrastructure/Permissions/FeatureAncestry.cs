// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Permissions;

/// <summary>
/// What the access rule needs to know of the rows above a feature: the audience each lends to
/// what is inside it, and the facts by which a rule about that row is matched, since a row denied
/// to the caller lends none. One reader for everything that builds a feature's facts, so that no
/// two of them hand the rule a different ancestry.
/// </summary>
public static class FeatureAncestry
{
    /// <summary>
    /// The link of each of these rows in the visibility chain of a feature beneath it. A row that is
    /// missing or deleted has none, as it contributes nothing to what the list filter reads.
    /// </summary>
    public static async Task<Dictionary<Guid, VisibilityFact>> LinksAsync(
        SilexGisDbContext db, IReadOnlyCollection<Guid> ancestorIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ancestorIds);
        if (ancestorIds.Count == 0)
        {
            return [];
        }

        var ids = ancestorIds.Distinct().ToArray();
        var rows = await db.Features.AsNoTracking()
            .Where(a => ids.Contains(a.Id))
            .Select(a => new
            {
                a.Id, a.Visibility, a.CavingGroupId, a.AncestorIds, a.OwnerUserId, a.Kind, a.FeatureTypeId,
            })
            .ToListAsync(ct);
        var sets = await SetsOfAsync(db, ids, ct);
        return rows.ToDictionary(
            a => a.Id,
            a => new VisibilityFact(a.Visibility, a.CavingGroupId, a.Id, a.AncestorIds, new AccessTargetFacts
            {
                ObjectId = a.Id,
                OwnerUserId = a.OwnerUserId,
                CavingGroupId = a.CavingGroupId,
                AncestorIds = a.AncestorIds,
                FeatureKind = a.Kind,
                FeatureTypeId = a.FeatureTypeId,
                FeatureSetIds = sets.GetValueOrDefault(a.Id, []),
            }));
    }

    /// <summary>The sets each of these features is in; one that is in none is left out.</summary>
    public static async Task<Dictionary<Guid, Guid[]>> SetsOfAsync(
        SilexGisDbContext db, IReadOnlyCollection<Guid> featureIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(featureIds);
        return (await db.FeatureSetMembers.AsNoTracking()
                .Where(m => featureIds.Contains(m.FeatureId))
                .Select(m => new { m.FeatureId, m.FeatureSetId })
                .ToListAsync(ct))
            .GroupBy(m => m.FeatureId)
            .ToDictionary(g => g.Key, g => g.Select(m => m.FeatureSetId).ToArray());
    }
}
