// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Tests;

public class KarstAnalysisRulesTests
{
    [Fact]
    public void Every_analysis_has_parameters_and_a_cost()
    {
        foreach (var kind in KarstAnalysisKinds.All)
        {
            var defaults = KarstAnalysisRules.Complete(kind, null);
            KarstAnalysisRules.EstimateSeconds(kind, 500, defaults).ShouldBeInRange(1, KarstAnalysisRules.ConfirmAboveSeconds);
            KarstAnalysisRules.TooLarge(kind, 500, defaults, 3600, 100_000).ShouldBeFalse();
            var named = KarstAnalysisKinds.IsBetweenStations(kind)
                ? defaults with { FromStation = "a", ToStation = "b" }
                : defaults;
            KarstAnalysisRules.Problems(kind, named).ShouldBeEmpty();
        }
    }

    [Fact]
    public void A_kind_that_is_not_on_the_list_is_refused() =>
        KarstAnalysisRules.Problems("reference-figures", null).Keys.ShouldBe(["kind"]);

    [Fact]
    public void A_parameter_the_analysis_does_not_take_is_refused_rather_than_ignored() =>
        KarstAnalysisRules.Problems(KarstAnalysisKinds.FractalDimension, new(Walks: 500, FromStation: "a"))
            .Keys.ShouldBe(["walks", "fromStation"], ignoreOrder: true);

    [Fact]
    public void Values_out_of_range_are_refused()
    {
        KarstAnalysisRules.Problems(KarstAnalysisKinds.FractalDimension, new(Seed: -1, MaxRadius: 51))
            .Keys.ShouldBe(["seed", "maxRadius"], ignoreOrder: true);
        KarstAnalysisRules.Problems(KarstAnalysisKinds.RandomWalkDimension, new(Walks: 99)).Keys.ShouldBe(["walks"]);
        KarstAnalysisRules.Problems(KarstAnalysisKinds.ConductanceExponent, new(Pairs: 200_001, Conductance: "width"))
            .Keys.ShouldBe(["pairs", "conductance"], ignoreOrder: true);
    }

    [Fact]
    public void Two_different_stations_are_needed()
    {
        const string kind = KarstAnalysisKinds.EquivalentConductance;
        KarstAnalysisRules.Problems(kind, null).Keys.ShouldBe(["fromStation", "toStation"], ignoreOrder: true);
        KarstAnalysisRules.Problems(kind, new(FromStation: "a", ToStation: "a")).Keys.ShouldBe(["toStation"]);
    }

    [Fact]
    public void The_same_question_is_stored_the_same_way()
    {
        const string between = KarstAnalysisKinds.EquivalentConductance;
        KarstAnalysisRules.Complete(between, new(FromStation: "b", ToStation: "a")).Serialize()
            .ShouldBe(KarstAnalysisRules.Complete(between, new(FromStation: "a", ToStation: "b", Conductance: "length")).Serialize());

        const string fractal = KarstAnalysisKinds.FractalDimension;
        var stored = KarstAnalysisRules.Complete(fractal, null).Serialize();
        stored.ShouldBe(KarstAnalysisRules.Complete(fractal, new(Seed: 1, MaxRadius: 10)).Serialize());
        stored.ShouldNotContain("null");
        KarstAnalysisParameters.Deserialize(stored).ShouldBe(new KarstAnalysisParameters(Seed: 1, MaxRadius: 10));
    }

    [Fact]
    public void A_large_network_costs_more_and_is_refused_in_the_end()
    {
        const string fractal = KarstAnalysisKinds.FractalDimension;
        var defaults = KarstAnalysisRules.Complete(fractal, null);
        // Timed: 223 s for five thousand stations.
        KarstAnalysisRules.EstimateSeconds(fractal, 5000, defaults).ShouldBeInRange(200, 250);
        KarstAnalysisRules.TooLarge(fractal, 5000, defaults, 3600, 100_000).ShouldBeFalse();
        KarstAnalysisRules.TooLarge(fractal, 20_000, defaults, 3600, 100_000).ShouldBeTrue();

        const string exponent = KarstAnalysisKinds.ConductanceExponent;
        KarstAnalysisRules.TooLarge(exponent, 6_000, KarstAnalysisRules.Complete(exponent, null), 3600, 100_000).ShouldBeFalse();
        KarstAnalysisRules.TooLarge(exponent, 6_001, KarstAnalysisRules.Complete(exponent, null), 1_000_000, 100_000).ShouldBeTrue();
    }

    [Fact]
    public void A_random_walk_costs_by_the_legs_walked_and_a_large_one_is_asked_about()
    {
        const string walk = KarstAnalysisKinds.RandomWalkDimension;
        KarstAnalysisRules.EstimateSeconds(walk, 5_000, new(Walks: 50_000)).ShouldBeGreaterThan(KarstAnalysisRules.ConfirmAboveSeconds);
        KarstAnalysisRules.EstimateSeconds(walk, 5_000, new(Walks: 5_000)).ShouldBeLessThan(KarstAnalysisRules.ConfirmAboveSeconds);
        // No walk goes further than its limit, however large the cave.
        KarstAnalysisRules.EstimateSeconds(walk, 90_000, new(Walks: 5_000))
            .ShouldBe(KarstAnalysisRules.EstimateSeconds(walk, KarstAnalysisRules.MaxWalkSteps, new(Walks: 5_000)));
    }

    [Fact]
    public void A_clean_up_costs_more_the_further_it_looks()
    {
        const string cleanUp = KarstAnalysisKinds.CleanUp;
        // Timed at worst: 11 s for ten thousand stations and 37 s for twenty, all within a hundred metres of each other.
        KarstAnalysisRules.EstimateSeconds(cleanUp, 10_000, new(JoinWithinM: 100)).ShouldBeInRange(9, 14);
        KarstAnalysisRules.EstimateSeconds(cleanUp, 20_000, new(JoinWithinM: 100)).ShouldBeInRange(33, 42);
        KarstAnalysisRules.EstimateSeconds(cleanUp, 20_000, new(JoinWithinM: 15)).ShouldBeLessThan(10);
        KarstAnalysisRules.EstimateSeconds(cleanUp, 50_000, new(JoinWithinM: 100)).ShouldBeGreaterThan(KarstAnalysisRules.ConfirmAboveSeconds);
    }

    [Fact]
    public void A_network_past_what_is_handed_over_is_too_large_for_every_analysis()
    {
        foreach (var kind in KarstAnalysisKinds.All)
        {
            KarstAnalysisRules.TooLarge(kind, 501, KarstAnalysisRules.Least(kind), 3600, 500).ShouldBeTrue();
            KarstAnalysisRules.EstimateSeconds(kind, 500, KarstAnalysisRules.Least(kind))
                .ShouldBeLessThanOrEqualTo(KarstAnalysisRules.EstimateSeconds(kind, 500, KarstAnalysisRules.Complete(kind, null)));
        }
    }

    [Fact]
    public void The_analyses_leg_by_leg_take_what_they_say_and_no_more()
    {
        KarstAnalysisRules.Complete(KarstAnalysisKinds.Sectors, null).Serialize().ShouldBe("""{"seed":1,"conductance":"length","sectors":6}""");
        KarstAnalysisRules.Complete(KarstAnalysisKinds.CleanUp, null).Serialize().ShouldBe("""{"joinWithinM":15}""");
        KarstAnalysisRules.Complete(KarstAnalysisKinds.PassageSize, null).Serialize().ShouldBe("{}");
        KarstAnalysisRules.Complete(KarstAnalysisKinds.PassageSizeEstimate, null).Serialize().ShouldBe("""{"seed":1}""");
        KarstAnalysisRules.Problems(KarstAnalysisKinds.Sectors, new(Sectors: 31)).Keys.ShouldBe(["sectors"]);
        KarstAnalysisRules.Problems(KarstAnalysisKinds.CleanUp, new(JoinWithinM: 0)).Keys.ShouldBe(["joinWithinM"]);
        KarstAnalysisRules.Problems(KarstAnalysisKinds.CleanUp, new(JoinWithinM: double.NaN)).Keys.ShouldBe(["joinWithinM"]);
        KarstAnalysisRules.Problems(KarstAnalysisKinds.PassageSize, new(Seed: 1)).Keys.ShouldBe(["seed"]);
        KarstAnalysisRules.Problems(KarstAnalysisKinds.Flow, null).Keys.ShouldBe(["fromStation", "toStation"], ignoreOrder: true);
    }

    [Fact]
    public void A_leg_is_drawn_by_its_share_its_sector_or_the_size_at_its_ends()
    {
        KarstLegElement[] legs = [new(1, 2), new(2, 3), new(3, 4)];
        new KarstElements([new(1, 2, 0.25), new(2, 3, 0)]).LegValues().ShouldBe([0.25, 0]);

        // A leg from one sector to another lies in neither.
        new KarstElements(legs, [new(1, 0), new(2, 0), new(3, 1), new(4, 1)]).LegValues().ShouldBe([0, null, 1]);

        // The measured end speaks for the leg; a junction's reach is no cross-section, and 4 was not measured.
        new KarstElements(legs, [new(1, WidthM: 4, HeightM: 1), new(2, WidthM: 8, HeightM: 2, Junction: false), new(3, WidthM: 9, HeightM: 9, Junction: true)])
            .LegValues().ShouldBe([3, 4, null]);
    }

    [Fact]
    public void A_leg_of_an_estimate_has_a_range_formed_as_its_figure_is()
    {
        KarstLegElement[] legs = [new(1, 2), new(2, 3), new(3, 4)];
        var estimate = new KarstElements(
            legs,
            [
                new(1, WidthM: 4, HeightM: 1, Range: new(1, 9, 1, 4)),
                new(2, WidthM: 8, HeightM: 2, Range: new(4, 16, 1, 4)),
            ]);
        estimate.LegValues().ShouldBe([3, 4, null]);
        estimate.LegRanges().ShouldBe([(1.5, 7), (2, 8), null]);
        KarstElements.Deserialize(estimate.Serialize()).LegRanges().ShouldBe(estimate.LegRanges());

        // Something measured has none.
        new KarstElements(legs, [new(1, WidthM: 4, HeightM: 1)]).LegRanges().ShouldBe([null, null, null]);
    }

    [Fact]
    public void A_station_name_holds_no_control_character() =>
        KarstAnalysisRules.Problems(KarstAnalysisKinds.EquivalentConductance, new(FromStation: "a\0", ToStation: "b\n"))
            .Keys.ShouldBe(["fromStation", "toStation"], ignoreOrder: true);
}
