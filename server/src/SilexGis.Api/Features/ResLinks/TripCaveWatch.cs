// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.ResLinks;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.ResLinks;

/// <summary>
/// Notices when writing a link puts a cave on a trip, and has whoever can open the cave to the
/// people asked on that trip told, exactly as naming the cave on the trip's own form does.
/// </summary>
/// <remarks>
/// Begun before the link is written and finished after, because the question is what the trip
/// names now and did not name before: a link's members, its relation and the trip's other links
/// all have a say in it, and comparing the two readings asks for none of them by name. A link
/// with no trip in it, or whose relation is not one of a trip's, costs no read at all.
/// </remarks>
internal sealed class TripCaveWatch
{
    private static readonly TripCaveWatch Nothing = new([], new HashSet<TripFeaturePair>());

    private readonly IReadOnlyCollection<Guid> trips;
    private readonly IReadOnlySet<TripFeaturePair> before;

    private TripCaveWatch(IReadOnlyCollection<Guid> trips, IReadOnlySet<TripFeaturePair> before) =>
        (this.trips, this.before) = (trips, before);

    /// <param name="db">The context the link is about to be written through.</param>
    /// <param name="relation">The relation the link will have.</param>
    /// <param name="members">The members the link will have.</param>
    /// <param name="ct">Cancels the read.</param>
    public static async Task<TripCaveWatch> BeginAsync(
        SilexGisDbContext db, ResLinkRelationType? relation, IEnumerable<ResLinkMember> members, CancellationToken ct)
    {
        if (relation is null || !ResLinkRelationTypeSeeds.TripRoleCodes.Contains(relation.Code))
        {
            return Nothing;
        }

        var trips = members
            .Where(m => m is { EntityType: AttachedEntityType.TripLog, EntityId: not null })
            .Select(m => m.EntityId!.Value)
            .Distinct()
            .ToList();
        return trips.Count == 0
            ? Nothing
            : new TripCaveWatch(trips, await TripCaveAccessNotifier.NamedCavesAsync(db, trips, ct));
    }

    /// <summary>Queues and saves the messages, inside the caller's transaction.</summary>
    public async Task TellAsync(
        SilexGisDbContext db, IAccessService access, IUserContextAccessor users, CancellationToken ct)
    {
        if (trips.Count == 0 || await users.GetAsync(ct) is not { } user)
        {
            return;
        }

        await TripCaveAccessNotifier.CavesLinkedAsync(db, access, user, trips, before, ct);
        await db.SaveChangesAsync(ct);
    }
}
