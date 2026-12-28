// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Trips;

/// <summary>
/// Which trips and camps a reader may be shown the drawn points of, and what they are shown
/// instead. The decision is Domain's (<see cref="DrawnPointProtection"/>); this resolves what it
/// needs — the places each record names, the guarded places of the installation — and asks
/// <see cref="FeatureProtection"/> once for the whole batch which of them the reader may place.
/// </summary>
/// <remarks>
/// <para>
/// Every surface that hands out a trip's sketch, its meeting point or a camp's area asks here, and
/// nothing hands one out without asking: a list, a page, a map, a document and a timeline that
/// disagreed would be as good as the most generous of them.
/// </para>
/// <para>
/// A reader who owns the record, or administers the installation, is shown it as drawn, the way the
/// location rule answers the owner of a cave. Everybody else is asked about, whoever they are to
/// the trip: being invited to it, or being allowed to edit it, is not being told where a protected
/// cave is.
/// </para>
/// </remarks>
public sealed class DrawnPointDisclosure(
    SilexGisDbContext db, FeatureProtection protection, LocationProtectionGrid grid)
{
    /// <summary>The protection grid the coarse points stand on.</summary>
    public double GridMeters => grid.Meters;

    /// <summary>What this reader is shown of each of the given trips.</summary>
    /// <param name="ctx">The reader, or null for somebody without an account.</param>
    /// <param name="trips">
    /// The trips, each with the shapes it states, so that one with no point in it costs nothing.
    /// </param>
    /// <param name="ct">Cancellation.</param>
    public Task<DrawnPoints> ForTripsAsync(
        AccessContext? ctx, IReadOnlyCollection<DrawnRecord> trips, CancellationToken ct = default) =>
        ResolveAsync(ctx, trips, async (ids, token) =>
            (await TripRoleLinks.PairsForAsync(db, ids, kind: null, token)).ToLookup(p => p.TripId, p => p.FeatureId), ct);

    /// <summary>
    /// What this reader is shown of each of the given camps. A camp names no place itself: the
    /// places are the ones its trips name. A deleted trip that can still be restored counts, since
    /// the camp worked where it worked either way and a deletion must not hand a position over.
    /// </summary>
    public Task<DrawnPoints> ForCampsAsync(
        AccessContext? ctx, IReadOnlyCollection<DrawnRecord> camps, CancellationToken ct = default) =>
        ResolveAsync(ctx, camps, async (ids, token) =>
        {
            var members = await db.ExpeditionTrips.AsNoTracking().IgnoreQueryFilters()
                .Where(m => ids.Contains(m.ExpeditionId))
                .Select(m => new { m.ExpeditionId, m.TripLogId })
                .ToListAsync(token);
            var named = (await TripRoleLinks.PairsForAsync(
                    db, [.. members.Select(m => m.TripLogId).Distinct()], kind: null, token))
                .ToLookup(p => p.TripId, p => p.FeatureId);
            return members
                .SelectMany(m => named[m.TripLogId].Select(id => (m.ExpeditionId, FeatureId: id)))
                .ToLookup(x => x.ExpeditionId, x => x.FeatureId);
        }, ct);

    private async Task<DrawnPoints> ResolveAsync(
        AccessContext? ctx,
        IReadOnlyCollection<DrawnRecord> records,
        Func<List<Guid>, CancellationToken, Task<ILookup<Guid, Guid>>> placesOf,
        CancellationToken ct)
    {
        // A record with no point in it is shown as drawn whoever asks, and most are.
        var asked = records
            .Where(r => r.HoldsPoint && ctx is not { IsFullAdmin: true } && (ctx is null || r.OwnerUserId != ctx.UserId))
            .Select(r => r.Id)
            .Distinct()
            .ToList();
        if (asked.Count == 0)
        {
            return new DrawnPoints(new HashSet<Guid>(), grid.Meters);
        }

        var places = await placesOf(asked, ct);
        var guarded = asked.Any(id => !places[id].Any())
            ? await protection.GuardedFeatureIdsAsync(ct)
            : [];
        var candidates = places.SelectMany(p => p).Concat(guarded).Distinct().ToList();
        var placeable = await protection.ExactViewIdsAsync(ctx, candidates, ct);

        // Being shown where a place is presupposes being allowed to read it: a trip naming a cave
        // that is private and not protected names something this reader is told nothing about.
        if (ctx is not null && placeable.Count > 0)
        {
            placeable.ExceptWith(await protection.UnreadableIdsAsync(ctx, placeable, ct));
        }

        return new DrawnPoints(
            asked.Where(id => !DrawnPointProtection.MayBeShownExactly([.. places[id]], guarded, placeable)).ToHashSet(),
            grid.Meters);
    }
}

/// <summary>One trip or camp whose shapes are about to be shown to somebody.</summary>
public readonly record struct DrawnRecord(Guid Id, Guid OwnerUserId, bool HoldsPoint)
{
    /// <summary>A trip, by what it states of itself.</summary>
    public static DrawnRecord Of(TripLog trip) => new(
        trip.Id,
        trip.OwnerUserId,
        DrawnPointProtection.HoldsPoint(trip.Geom) || DrawnPointProtection.HoldsPoint(trip.MeetingGeom));

    /// <summary>A camp, by the area it states.</summary>
    public static DrawnRecord Of(Expedition camp) =>
        new(camp.Id, camp.OwnerUserId, DrawnPointProtection.HoldsPoint(camp.Geom));
}

/// <summary>The answer for one batch: whose points are coarse for this reader.</summary>
public sealed class DrawnPoints(IReadOnlySet<Guid> coarse, double gridMeters)
{
    /// <summary>Whether this reader is kept from the exact points of the record.</summary>
    public bool AreCoarse(Guid recordId) => coarse.Contains(recordId);

    /// <summary>
    /// The shape as this reader is shown it, and whether that is anything other than as it was drawn.
    /// </summary>
    public (Geometry? Shape, bool Approximate) Shown(Guid recordId, Geometry? shape) =>
        shape is not null && coarse.Contains(recordId) && DrawnPointProtection.HoldsPoint(shape)
            ? (DrawnPointProtection.Coarsen(shape, gridMeters), true)
            : (shape, false);
}
