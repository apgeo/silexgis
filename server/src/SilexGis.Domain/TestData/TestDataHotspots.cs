// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.TestData;

/// <summary>
/// The busy spots a run lays over its realistic spread (see <see cref="TestDataHotspotsProfile"/>):
/// which caver, which cave, and how a load is shared out between the kinds of thing that carry
/// it. Pure and seeded, so the same profile picks the same caver and the same cave every time.
/// </summary>
public static class TestDataHotspots
{
    /// <summary>
    /// The plan with one caver put on <see cref="TestDataHotspotsProfile.BusyCaverTrips"/> trips
    /// in all, as a plain participant on trips that happened and were not deleted. The caver is a
    /// club member with an account where there is one, so the busy case can be signed in as; the
    /// trips are drawn from the whole run, so the caver's list spans the years.
    /// </summary>
    public static TestDataActivityPlan WithBusyCaver(TestDataProfile profile, TestDataPeoplePlan people, TestDataActivityPlan activity)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(people);
        ArgumentNullException.ThrowIfNull(activity);
        var wanted = profile.Hotspots.BusyCaverTrips;
        if (wanted <= 0 || people.Cavers.Count == 0 || activity.Trips.Count == 0)
        {
            return activity;
        }

        var rng = TestDataRng.For(profile.Seed, "hotspot:caver");
        var members = people.Cavers.Where(c => !c.ForeignGuest && c.Memberships.Count > 0).ToList();
        var holders = members.Where(c => c.Account is not null).ToList();
        var caver = rng.Pick(holders.Count > 0 ? holders : members.Count > 0 ? members : people.Cavers).Index;

        var already = activity.Trips.Count(t => On(t, caver));
        var open = activity.Trips.Where(t => !t.Future && !t.Deleted && !On(t, caver)).Select(t => t.Index).ToList();
        var added = Take(rng, open, wanted - already).ToHashSet();
        var trips = activity.Trips
            .Select(t => added.Contains(t.Index) ? t with { Members = [.. t.Members, new PlannedTripMember(caver, null)] } : t)
            .ToList();
        return activity with { Trips = trips, BusyCaverIndex = caver };

        static bool On(PlannedTrip trip, int caver) =>
            trip.Members.Any(m => m.CaverIndex == caver) || trip.Proposers.Contains(caver);
    }

    /// <summary>
    /// The cave to load with links: of the caves <paramref name="written"/> admits, the one the
    /// most trips went to, as a cave that is busy in the register is busy in life too; the first
    /// such cave on a tie, and null when no cave qualifies. A public cave whose place is not
    /// protected goes first, so every account meets the busy case, not only the administrator.
    /// </summary>
    public static int? BusyCave(TestDataWorldPlan plan, Func<int, bool> written)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(written);
        var visits = plan.Activity.Trips.Where(t => !t.Deleted).SelectMany(t => t.CaveIndices).GroupBy(i => i).ToDictionary(g => g.Key, g => g.Count());
        return plan.Caves
            .Where(c => written(c.Index))
            .OrderByDescending(c => c.Visibility == Visibility.Public && !c.LocationProtected)
            .ThenByDescending(c => visits.GetValueOrDefault(c.Index))
            .ThenBy(c => c.Index)
            .Select(c => (int?)c.Index)
            .FirstOrDefault();
    }

    /// <summary>
    /// <paramref name="total"/> shared out between kinds by weight, no kind given more than it has
    /// available and a kind of weight zero given nothing; what a kind cannot take goes to the
    /// kinds that still can, so the total is met whenever they have enough between them.
    /// </summary>
    public static int[] Split(int total, IReadOnlyList<(int Weight, int Available)> kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        var shares = new int[kinds.Count];
        var left = Math.Min(Math.Max(total, 0), kinds.Where(k => k.Weight > 0).Sum(k => Math.Max(k.Available, 0)));
        while (left > 0)
        {
            var open = Enumerable.Range(0, kinds.Count).Where(i => kinds[i].Weight > 0 && shares[i] < kinds[i].Available).ToList();
            var weights = open.Sum(i => kinds[i].Weight);
            var round = left;
            foreach (var i in open)
            {
                var share = Math.Max(1, (int)((long)round * kinds[i].Weight / weights));
                var given = Math.Min(Math.Min(share, kinds[i].Available - shares[i]), left);
                shares[i] += given;
                left -= given;
                if (left == 0)
                {
                    break;
                }
            }
        }

        return shares;
    }

    /// <summary><paramref name="count"/> of <paramref name="items"/> drawn without repeats, in the order drawn; all of them when there are fewer.</summary>
    public static IReadOnlyList<T> Take<T>(TestDataRng rng, IReadOnlyList<T> items, int count)
    {
        ArgumentNullException.ThrowIfNull(rng);
        ArgumentNullException.ThrowIfNull(items);
        var list = items.ToList();
        var n = Math.Clamp(count, 0, list.Count);
        for (var i = 0; i < n; i++)
        {
            var j = i + rng.Next(list.Count - i);
            (list[i], list[j]) = (list[j], list[i]);
        }

        return list.GetRange(0, n);
    }
}
