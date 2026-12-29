// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines.Joins;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>The sentences drawn from a trial's figures, with figures chosen to be just inside and just outside each.</summary>
public class JoinComparisonsTests
{
    private static JoinMeasured Measured(
        double? length = 1000, int? loops = 0, double? average = null, int? pieces = 1, bool? noFixedPoint = false, params JoinLoop[] listed) =>
        new(new JoinFigures(length, 50, loops, average, pieces), listed, noFixedPoint);

    private static string[] Codes(JoinComparison comparison) => [.. comparison.Remarks.Select(r => r.Code)];

    [Fact]
    public void One_tie_that_closes_no_loop_is_said_to_prove_nothing()
    {
        var comparison = JoinComparisons.Of(Measured(1000, 2), Measured(100), Measured(1100, 2), links: 1, selected: true);

        comparison.NewLoops.ShouldBe(0);
        Codes(comparison).ShouldBe([JoinRemarks.OneTie]);
    }

    [Fact]
    public void Several_ties_that_close_no_loop_are_said_to_prove_nothing()
    {
        Codes(JoinComparisons.Of(Measured(1000, 2), Measured(100, 1), Measured(1100, 3), links: 2, selected: true)).ShouldBe([JoinRemarks.NoNewLoops]);

        // A loop fewer than the two had is no better sign.
        var fewer = JoinComparisons.Of(Measured(1000, 2), Measured(100, 1), Measured(1100, 2), links: 3, selected: true);
        fewer.NewLoops.ShouldBe(-1);
        Codes(fewer).ShouldBe([JoinRemarks.NoNewLoops]);
    }

    [Fact]
    public void Several_ties_whose_loops_nobody_counted_are_said_to_be_unproven()
    {
        Codes(JoinComparisons.Of(null, Measured(100), Measured(1100, 4), links: 2, selected: true)).ShouldBe([JoinRemarks.LoopsUnknown]);
        Codes(JoinComparisons.Of(Measured(), null, Measured(1100, 4), links: 2, selected: true)).ShouldBe([JoinRemarks.LoopsUnknown]);
        Codes(JoinComparisons.Of(Measured(), Measured(100), Measured(1100, null), links: 2, selected: true)).ShouldBe([JoinRemarks.LoopsUnknown]);
    }

    [Fact]
    public void Two_ties_that_close_a_loop_are_counted_without_the_loops_each_side_had()
    {
        var comparison = JoinComparisons.Of(Measured(1000, 2, 1), Measured(100, 1), Measured(1100, 5, 1), links: 3, selected: true);

        comparison.NewLoops.ShouldBe(2);
        comparison.Remarks.ShouldBe([new JoinRemark(JoinRemarks.NewLoops, 2)]);
    }

    [Theory]
    [InlineData(5.0, 2.0, false)]
    [InlineData(5.1, 2.0, true)]
    [InlineData(3.0, 1.0, false)]
    [InlineData(3.1, 1.0, true)]
    public void A_new_loop_is_pointed_out_above_five_percent_or_three_times_the_average(double error, double average, bool said)
    {
        var old = new JoinLoop(9, 1, 11, "1 - 2 - 1");
        var own = new JoinLoop(8, 0.5, 6.25, "a - b - a");
        var ownRenamed = own with { Stations = "a@new.system - b@new.system - a@new.system" };
        var made = new JoinLoop(error, 1, 40, "1 - a@new.system - 1");

        var comparison = JoinComparisons.Of(
            Measured(1000, 1, average, 1, false, old), Measured(100, 1, 8, 1, false, own), Measured(1100, 3, 3, 1, false, old, ownRenamed, made), 2, true);

        comparison.NewLoops.ShouldBe(1);
        comparison.Remarks.Any(r => r.Code == JoinRemarks.LoopErrorHigh).ShouldBe(said);
        if (said)
        {
            comparison.Remarks[0].ShouldBe(new JoinRemark(JoinRemarks.LoopErrorHigh, error, average));
        }
    }

    [Fact]
    public void More_pieces_than_before_say_that_the_join_did_not_hold() =>
        JoinComparisons.Of(Measured(pieces: 2), Measured(100), Measured(1100, pieces: 3), 2, true).Remarks
            .ShouldBe([new JoinRemark(JoinRemarks.MorePieces, 3, 2), new JoinRemark(JoinRemarks.NoNewLoops)]);

    [Theory]
    [InlineData(1089.1, false)]
    [InlineData(1088.9, true)]
    public void A_length_more_than_one_percent_short_is_pointed_out(double joined, bool said) =>
        Codes(JoinComparisons.Of(Measured(1000), Measured(100), Measured(joined), 2, true)).Contains(JoinRemarks.PartMissing).ShouldBe(said);

    [Fact]
    public void A_length_lost_to_the_error_of_a_loop_is_no_missing_part()
    {
        // 28 m of error spread over 34 m of shots: the model is far shorter than what was measured.
        var made = new JoinLoop(82.93, 28, 33.8, "1 - 2 - a@new.system - 1");
        var comparison = JoinComparisons.Of(
            Measured(31.5) with { ShotsM = 31.5 }, Measured(9.3) with { ShotsM = 9.3 }, Measured(29.23, 1, 82.93, listed: made) with { ShotsM = 40.8 }, 2, true);

        Codes(comparison).ShouldBe([JoinRemarks.LoopErrorHigh, JoinRemarks.NewLoops]);

        // Shots that are not there are missing whatever the loops did.
        Codes(JoinComparisons.Of(
            Measured(31.5) with { ShotsM = 31.5 }, Measured(9.3) with { ShotsM = 9.3 }, Measured(31.5) with { ShotsM = 31.5 }, 2, true))
            .ShouldBe([JoinRemarks.NoNewLoops, JoinRemarks.PartMissing]);
    }

    [Fact]
    public void Where_the_log_lists_no_loops_their_average_says_that_one_is_bad()
    {
        Codes(JoinComparisons.Of(Measured(), Measured(100), Measured(1100, 1, 82.93), 2, true)).ShouldBe([JoinRemarks.LoopErrorHigh, JoinRemarks.NewLoops]);
        Codes(JoinComparisons.Of(Measured(), Measured(100), Measured(1100, 1, 1.5), 2, true)).ShouldBe([JoinRemarks.NewLoops]);
    }

    [Fact]
    public void A_survey_the_configuration_leaves_out_is_said_so_once_and_not_as_a_missing_length() =>
        Codes(JoinComparisons.Of(Measured(1000), Measured(100), Measured(1000), 2, selected: false)).ShouldBe([JoinRemarks.NotSelected, JoinRemarks.NoNewLoops]);

    [Fact]
    public void A_model_with_no_fixed_point_says_that_heights_are_not_above_the_sea() =>
        Codes(JoinComparisons.Of(Measured(), Measured(100), Measured(1100, noFixedPoint: true), 2, true)).ShouldBe([JoinRemarks.NoNewLoops, JoinRemarks.NoFixedPoint]);

    [Fact]
    public void Without_a_build_of_the_project_nothing_is_compared_and_one_tie_still_proves_nothing()
    {
        var comparison = JoinComparisons.Of(null, Measured(100), Measured(1100, 4), 1, null);

        comparison.Project.ShouldBeNull();
        comparison.NewLoops.ShouldBeNull();
        Codes(comparison).ShouldBe([JoinRemarks.OneTie]);
        JoinComparisons.Of(Measured(), Measured(), null, 1, null).Remarks.ShouldBeEmpty();
    }

    [Fact]
    public void The_five_worst_loops_of_each_side_are_shown_the_worst_first()
    {
        JoinLoop[] loops = [.. Enumerable.Range(1, 8).Select(i => new JoinLoop(i, 1, 10, $"{i}"))];

        var comparison = JoinComparisons.Of(Measured(listed: loops), null, Measured(listed: loops), 1, true);

        comparison.LoopsBefore.Select(l => l.ErrorPercent).ShouldBe([8, 7, 6, 5, 4]);
        comparison.LoopsAfter.Select(l => l.ErrorPercent).ShouldBe([8, 7, 6, 5, 4]);
    }
}
