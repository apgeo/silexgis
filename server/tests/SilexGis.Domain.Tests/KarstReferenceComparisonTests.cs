// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Tests;

public class KarstReferenceComparisonTests
{
    [Fact]
    public void The_same_figures_agree()
    {
        var ours = Measured();
        KarstReferenceComparison.Differences(ours, ReferenceOf(ours)).ShouldBeEmpty();
    }

    [Fact]
    public void Every_figure_that_can_be_measured_is_compared()
    {
        // Each figure in turn is given another value by the reference. One that was left out of the
        // comparison, or read from the wrong column, would let its own change pass.
        var ours = Measured();
        foreach (var (figure, value) in KarstReferenceComparison.Figures)
        {
            var reference = ReferenceOf(ours);
            reference[figure] = value(ours)!.Value + 1;

            KarstReferenceComparison.Differences(ours, reference).ShouldHaveSingleItem()
                .ShouldBe(new KarstFigureDifference(figure, value(ours), value(ours) + 1));
        }

        // No two figures of the invented survey are alike, or a crossed pair could go unseen.
        KarstReferenceComparison.Figures.Select(f => f.Ours(ours)).Distinct().Count()
            .ShouldBe(KarstReferenceComparison.Figures.Count);
    }

    [Theory]
    [InlineData(1e-11, true)]
    [InlineData(1e-7, false)]
    public void Only_the_last_digits_of_a_sum_may_differ(double relative, bool agrees)
    {
        var ours = Measured();
        var reference = ReferenceOf(ours);
        reference["branches.maxLengthM"] = ours.MaxBranchLengthM * (1 + relative);

        KarstReferenceComparison.Differences(ours, reference).Count.ShouldBe(agrees ? 0 : 1);
    }

    [Fact]
    public void Undefined_on_both_sides_agrees_and_on_one_side_differs()
    {
        var ours = Measured();
        ours.MeanTortuosity = null;
        var reference = ReferenceOf(ours);
        KarstReferenceComparison.Differences(ours, reference).ShouldBeEmpty();

        reference["metrics.meanTortuosity"] = 0;
        KarstReferenceComparison.Differences(ours, reference).ShouldHaveSingleItem()
            .ShouldBe(new KarstFigureDifference("metrics.meanTortuosity", null, 0));
    }

    [Fact]
    public void The_two_ratios_of_a_single_passage_are_not_compared()
    {
        // The reference prints a nought for them there; it stands for a division by nought.
        var ours = Measured();
        ours.ReducedNodeCount = 2;
        ours.Alpha = null;
        ours.Gamma = null;
        var reference = ReferenceOf(ours);
        reference["howard.alpha"] = 0;
        reference["howard.gamma"] = 0;

        KarstReferenceComparison.Differences(ours, reference).ShouldBeEmpty();

        ours.ReducedNodeCount = 3;
        reference["reducedGraph.nodeCount"] = 3;
        KarstReferenceComparison.Differences(ours, reference).Select(d => d.Figure).ShouldBe(["howard.alpha", "howard.gamma"]);
    }

    [Fact]
    public void A_survey_of_plumb_legs_has_no_spread_of_bearings_on_either_side()
    {
        // The reference prints a nought for it; any other value is a difference.
        var ours = Measured();
        ours.OrientationEntropy = null;
        var reference = ReferenceOf(ours);
        reference["metrics.orientationEntropy"] = 0;
        KarstReferenceComparison.Differences(ours, reference).ShouldBeEmpty();

        reference["metrics.orientationEntropy"] = 0.5;
        KarstReferenceComparison.Differences(ours, reference).ShouldHaveSingleItem();
    }

    [Fact]
    public void A_leg_on_the_line_between_two_bins_leaves_only_the_spreads_of_direction_undecided()
    {
        var ours = Measured();
        var reference = ReferenceOf(ours);
        reference["metrics.orientationEntropy"] += 0.1;
        reference["metrics.orientation3dEntropy"] += 0.1;
        KarstReferenceComparison.Differences(ours, reference).Count.ShouldBe(2);
        KarstReferenceComparison.Differences(ours, reference, directionOnBinEdge: true).ShouldBeEmpty();

        reference["metrics.lengthEntropy"] += 0.1;
        KarstReferenceComparison.Differences(ours, reference, directionOnBinEdge: true)
            .ShouldHaveSingleItem().Figure.ShouldBe("metrics.lengthEntropy");
    }

    [Fact]
    public void A_figure_the_reference_does_not_name_is_an_error_and_never_an_agreement()
    {
        var ours = Measured();
        ours.LengthEntropy = null;
        var reference = ReferenceOf(ours);
        reference.Remove("metrics.lengthEntropy");

        Should.Throw<ArgumentException>(() => KarstReferenceComparison.Differences(ours, reference));
    }

    private static Dictionary<string, double?> ReferenceOf(SurveyTopology ours) =>
        KarstReferenceComparison.Figures.ToDictionary(f => f.Figure, f => f.Ours(ours));

    private static SurveyTopology Measured() => new()
    {
        NodeCount = 41,
        EdgeCount = 47,
        ComponentCount = 2,
        ReducedNodeCount = 12,
        ReducedEdgeCount = 18,
        ReducedComponentCount = 3,
        CyclomaticNumber = 8,
        ExtremityCount = 7,
        JunctionCount = 5,
        Alpha = 0.15,
        Beta = 0.92,
        Gamma = 0.37,
        MeanDegree = 1.83,
        DegreeStandardDeviation = 0.94,
        DegreeCoefficientOfVariation = 0.51,
        CorrelationOfVertexDegree = -0.33,
        BranchCount = 11,
        LoopingBranchCount = 1,
        MeanBranchLengthM = 15.87,
        BranchLengthCoefficientOfVariation = 1.04,
        MinBranchLengthM = 2.5,
        MaxBranchLengthM = 61.4,
        LengthEntropy = 0.618,
        OrientationEntropy = 0.926,
        OrientationEntropy3D = 0.871,
        MeanTortuosity = 1.2066,
        AverageShortestPathLength = 3.0151,
        CentralPointDominance = 0.4744,
        AverageClusteringCoefficient = 0.01,
    };
}
