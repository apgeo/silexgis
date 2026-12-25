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
            var named = kind == KarstAnalysisKinds.EquivalentConductance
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
    public void A_station_name_holds_no_control_character() =>
        KarstAnalysisRules.Problems(KarstAnalysisKinds.EquivalentConductance, new(FromStation: "a\0", ToStation: "b\n"))
            .Keys.ShouldBe(["fromStation", "toStation"], ignoreOrder: true);
}
