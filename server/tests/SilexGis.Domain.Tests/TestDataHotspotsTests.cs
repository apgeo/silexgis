// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.TestData;

namespace SilexGis.Domain.Tests;

/// <summary>
/// The busy spots a run lays over its realistic spread: one caver on far more trips than anybody,
/// chosen and placed the same way every time, without disturbing anything else the run plans; the
/// cave most trips went to; and loads shared out between the kinds of thing that carry them.
/// </summary>
public class TestDataHotspotsTests
{
    private static readonly TestDataWorldPlan Default = TestDataPlanner.Plan(TestDataProfiles.Default);

    private static readonly TestDataWorldPlan Small = TestDataPlanner.Plan(TestDataProfiles.Small);

    private static int TripsOf(TestDataActivityPlan activity, int caver) =>
        activity.Trips.Count(t => t.Members.Any(m => m.CaverIndex == caver) || t.Proposers.Contains(caver));

    [Theory]
    [InlineData(TestDataProfiles.DefaultName)]
    [InlineData(TestDataProfiles.SmallName)]
    public void The_busy_caver_is_on_the_profiles_number_of_trips_and_nobody_else_comes_close(string name)
    {
        var plan = name == TestDataProfiles.DefaultName ? Default : Small;
        var caver = plan.Activity.BusyCaverIndex.ShouldNotBeNull();

        TripsOf(plan.Activity, caver).ShouldBe(plan.Profile.Hotspots.BusyCaverTrips);
        var others = plan.People.Cavers.Where(c => c.Index != caver).Max(c => TripsOf(plan.Activity, c.Index));
        others.ShouldBeLessThan(plan.Profile.Hotspots.BusyCaverTrips);

        // A club member who can sign in, so the busy case is one an account can look at.
        var planned = plan.People.Cavers[caver];
        planned.Account.ShouldNotBeNull();
        planned.Memberships.ShouldNotBeEmpty();
        planned.ForeignGuest.ShouldBeFalse();
    }

    [Fact]
    public void The_busy_caver_joins_only_trips_that_happened_and_as_a_plain_participant()
    {
        var zero = TestDataPlanner.Plan(TestDataProfiles.Default with { Hotspots = new TestDataHotspotsProfile { BusyCaverTrips = 0 } });
        var caver = Default.Activity.BusyCaverIndex!.Value;
        zero.Activity.BusyCaverIndex.ShouldBeNull();
        zero.Activity.Trips.Count.ShouldBe(Default.Activity.Trips.Count);

        var added = 0;
        for (var i = 0; i < Default.Activity.Trips.Count; i++)
        {
            var with = Default.Activity.Trips[i];
            var without = zero.Activity.Trips[i];
            if (with.Members.Count == without.Members.Count)
            {
                with.Members.ShouldBe(without.Members, with.Title);
                continue;
            }

            // Nothing about the trip changes but the one more person on it.
            added++;
            with.Future.ShouldBeFalse(with.Title);
            with.Deleted.ShouldBeFalse(with.Title);
            with.Members.Count.ShouldBe(without.Members.Count + 1, with.Title);
            with.Members[^1].ShouldBe(new PlannedTripMember(caver, null), with.Title);
            with.Members.Take(without.Members.Count).ShouldBe(without.Members, with.Title);
            (with.Title, with.Date, with.State, with.Visibility, with.Description, with.Results)
                .ShouldBe((without.Title, without.Date, without.State, without.Visibility, without.Description, without.Results));
        }

        added.ShouldBe(Default.Profile.Hotspots.BusyCaverTrips - TripsOf(zero.Activity, caver));
    }

    [Fact]
    public void The_same_profile_picks_the_same_busy_caver_on_the_same_trips()
    {
        var again = TestDataPlanner.Plan(TestDataProfiles.Default).Activity;
        var caver = Default.Activity.BusyCaverIndex!.Value;

        again.BusyCaverIndex.ShouldBe(caver);
        again.Trips.Where(t => t.Members.Any(m => m.CaverIndex == caver)).Select(t => t.Index)
            .ShouldBe(Default.Activity.Trips.Where(t => t.Members.Any(m => m.CaverIndex == caver)).Select(t => t.Index));
    }

    [Fact]
    public void A_busy_caver_cannot_go_on_more_trips_than_there_are()
    {
        var plan = TestDataPlanner.Plan(TestDataProfiles.Small with { Hotspots = new TestDataHotspotsProfile { BusyCaverTrips = 5000 } });
        var caver = plan.Activity.BusyCaverIndex!.Value;

        TripsOf(plan.Activity, caver).ShouldBe(plan.Activity.Trips.Count(t => (!t.Future && !t.Deleted) || t.Members.Any(m => m.CaverIndex == caver) || t.Proposers.Contains(caver)));
    }

    [Fact]
    public void The_busy_cave_is_the_open_cave_most_trips_went_to()
    {
        static bool Open(PlannedCave c) => c.Visibility == Visibility.Public && !c.LocationProtected;
        var visits = Default.Activity.Trips.Where(t => !t.Deleted).SelectMany(t => t.CaveIndices).GroupBy(i => i).ToDictionary(g => g.Key, g => g.Count());
        var busy = TestDataHotspots.BusyCave(Default, _ => true).ShouldNotBeNull();

        Open(Default.Caves[busy]).ShouldBeTrue("every account should meet the busy cave");
        visits[busy].ShouldBe(Default.Caves.Where(Open).Max(c => visits.GetValueOrDefault(c.Index)));
        var closed = Default.Caves.Where(c => !Open(c)).Select(c => c.Index).ToHashSet();
        closed.ShouldNotBeEmpty();
        TestDataHotspots.BusyCave(Default, closed.Contains).ShouldNotBeNull().ShouldBeOneOf([.. closed], "with no open cave, a closed one still carries the load");
        TestDataHotspots.BusyCave(Default, i => i != busy).ShouldNotBe(busy);
        TestDataHotspots.BusyCave(Default, _ => false).ShouldBeNull();
    }

    [Fact]
    public void A_load_is_shared_by_weight_and_what_a_kind_lacks_goes_to_the_others()
    {
        TestDataHotspots.Split(100, [(60, 1000), (40, 1000)]).ShouldBe([60, 40]);
        TestDataHotspots.Split(150, [(60, 99), (15, 30), (15, 40), (10, 20)]).Sum().ShouldBe(150);
        TestDataHotspots.Split(150, [(60, 10), (15, 1000), (15, 1000), (10, 1000)]).ShouldSatisfyAllConditions(
            s => s[0].ShouldBe(10),
            s => s.Sum().ShouldBe(150));
        TestDataHotspots.Split(100, [(40, 5), (40, 3), (20, 0)]).ShouldBe([5, 3, 0]);
        TestDataHotspots.Split(10, [(0, 100), (1, 100)]).ShouldBe([0, 10]);
        TestDataHotspots.Split(0, [(1, 100)]).ShouldBe([0]);
        TestDataHotspots.Split(-3, [(1, 100)]).ShouldBe([0]);
        TestDataHotspots.Split(7, []).ShouldBeEmpty();
    }

    [Fact]
    public void Taking_draws_distinct_items_the_same_way_every_time()
    {
        var items = Enumerable.Range(0, 50).ToList();
        var first = TestDataHotspots.Take(TestDataRng.For(1, "x"), items, 20);

        first.Count.ShouldBe(20);
        first.Distinct().Count().ShouldBe(20);
        TestDataHotspots.Take(TestDataRng.For(1, "x"), items, 20).ShouldBe(first);
        TestDataHotspots.Take(TestDataRng.For(1, "x"), items, 500).Count.ShouldBe(50);
        TestDataHotspots.Take(TestDataRng.For(1, "x"), items, -1).ShouldBeEmpty();
    }

    [Fact]
    public void The_shipped_profiles_scale_the_busy_spots_with_their_size()
    {
        TestDataProfiles.Default.Hotspots.ShouldBe(new TestDataHotspotsProfile { BusyCaverTrips = 400, BusyTagItems = 100, BusyCaveLinks = 150, ResourceLinks = 1200 });
        TestDataProfiles.Small.Hotspots.BusyCaverTrips.ShouldBeLessThan(TestDataProfiles.Default.Hotspots.BusyCaverTrips);
        TestDataProfiles.Large.Hotspots.ResourceLinks.ShouldBeGreaterThan(TestDataProfiles.Default.Hotspots.ResourceLinks);
        TestDataProfile.FromJson("{}").Hotspots.ShouldBe(TestDataProfiles.Default.Hotspots);
        TestDataProfile.FromJson("""{"hotspots":{"busyTagItems":0}}""").Hotspots.ShouldBe(TestDataProfiles.Default.Hotspots with { BusyTagItems = 0 });
    }

    [Theory]
    [InlineData("""{"hotspots":{"busyCaverTrips":-1}}""", "hotspots.busyCaverTrips")]
    [InlineData("""{"hotspots":{"busyTagItems":5001}}""", "hotspots.busyTagItems")]
    [InlineData("""{"hotspots":{"busyCaveLinks":-5}}""", "hotspots.busyCaveLinks")]
    [InlineData("""{"hotspots":{"resourceLinks":200001}}""", "hotspots.resourceLinks")]
    public void A_busy_spot_out_of_range_is_refused(string json, string named)
    {
        TestDataProfileRules.Problems(TestDataProfile.FromJson(json), 1000).ShouldContain(p => p.StartsWith(named, StringComparison.Ordinal));
        TestDataProfileRules.Problems(TestDataProfiles.Default, 1000).ShouldBeEmpty();
    }
}
