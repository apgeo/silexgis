// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines.Checks;
using SilexGis.Infrastructure.Pipelines.Steps;
using Therion.Cave3D;

namespace SilexGis.Api.Tests;

/// <summary>What the checks count in a compile's log and in the model it made, and what they answer to one that is not to be trusted.</summary>
/// <remarks>Every log and model is invented by the test.</remarks>
public sealed class PipelineCheckReadersTests
{
    private const string Head = "therion 6.3.4 (2025-04-08)\nreading source files ... done\n";

    [Fact]
    public void A_log_is_counted_by_its_errors_warnings_and_a_survey_without_loops_has_none_badly_closed()
    {
        var measure = TherionLogCheckReader.Measure(
            Head + "therion: warning -- cave.th [3] -- station not fixed\ntherion: error -- cave.th [9] -- unknown command\n");

        var counts = measure.Counts.ShouldNotBeNull();
        counts[PipelineChecks.Errors].ShouldBe(1);
        counts[PipelineChecks.Warnings].ShouldBe(1);
        counts[PipelineChecks.LoopClosure].ShouldBe(0);
        counts.Keys.ShouldBeSubsetOf(PipelineChecks.Kinds[PipelineChecks.TherionLog]);
    }

    [Fact]
    public void The_worst_loop_is_the_one_counted()
    {
        var measure = TherionLogCheckReader.Measure(Head + LoopTable);

        measure.Counts.ShouldNotBeNull()[PipelineChecks.LoopClosure].ShouldBe(7.25, 0.001);
    }

    // Therion's own table of loop errors, over invented stations.
    private const string LoopTable =
        """
        ##### loop errors #####
        REL-ERR ABS-ERR TOTAL-L STS X-ERROR Y-ERROR Z-ERROR STATIONS
          1.50%     0.5m    33.3m   5     0.3m     0.3m     0.2m [1@a - 2@a - 1@a]
          7.25%     2.9m    40.0m   6     2.0m     2.0m     0.5m [4@a - 5@a - 4@a]
        ##### end of loop errors #####

        """;

    [Theory]
    [InlineData("")]
    [InlineData("nothing a compiler wrote")]
    public void A_text_that_is_no_log_is_not_counted_as_a_clean_one(string text) =>
        TherionLogCheckReader.Measure(text).ShouldBe(CheckMeasure.Not(CheckMeasure.Unreadable));

    // A project can have the compiler print what it likes: figures no number holds end the check, not the build.
    [Theory]
    [InlineData("therion: error -- cave.th [99999999999999999999999] -- x\n")]
    [InlineData("Survey has 99999999999999999999999 connected components.\n")]
    [InlineData("##### loop errors #####\nREL-ERR ABS-ERR TOTAL-L STS X-ERROR Y-ERROR Z-ERROR STATIONS\n999999999999999999999999999999999999%  1m 1m 99999999999999999 1m 1m 1m [a - b]\n##### end of loop errors #####\n")]
    public void Figures_past_any_number_are_answered_and_never_thrown(string lines)
    {
        var measure = TherionLogCheckReader.Measure(Head + lines);

        (measure.Counts is null).ShouldBe(measure.Reason is not null);
        measure.Counts?.Values.ShouldAllBe(v => double.IsFinite(v));
    }

    private static CaveShot Leg(double from, double to, CaveShotFlags flags = CaveShotFlags.None) =>
        new() { FromPosition = new CaveVector3(from, 0, 0), ToPosition = new CaveVector3(to, 0, 0), Flags = flags };

    private static CaveModel Model(params CaveShot[] shots) => Model(CaveSourceFormat.Lox, shots);

    private static CaveModel Model(CaveSourceFormat format, params CaveShot[] shots) => new() { SourceFormat = format, Shots = shots };

    [Fact]
    public void Legs_of_no_length_and_the_longest_are_counted_and_surface_legs_and_wall_shots_are_not()
    {
        var model = Model(
            Leg(0, 10),
            Leg(10, 10),
            Leg(10, 95.5),
            Leg(0, 400, CaveShotFlags.Surface),
            Leg(0, 300, CaveShotFlags.Splay));

        var counts = SurveyModelCheckReader.Measure(model).Counts.ShouldNotBeNull();

        counts[PipelineChecks.ZeroLength].ShouldBe(1);
        counts[PipelineChecks.LongestLeg].ShouldBe(85.5);
        counts[PipelineChecks.NoDimensions].ShouldBe(3);
    }

    [Fact]
    public void A_leg_with_dimensions_at_one_end_has_them_and_survex_models_do_not_say()
    {
        var measured = Leg(0, 10) with { FromLrud = new CaveLrud(1, 0, 2, 0) };

        SurveyModelCheckReader.Measure(Model(measured)).Counts![PipelineChecks.NoDimensions].ShouldBe(0);
        SurveyModelCheckReader.Measure(Model(CaveSourceFormat.Survex3d, measured)).Counts!
            .ShouldNotContainKey(PipelineChecks.NoDimensions);
    }

    [Fact]
    public void A_model_without_a_leg_and_one_with_a_leg_past_any_number_are_answered()
    {
        SurveyModelCheckReader.Measure(Model()).Counts![PipelineChecks.LongestLeg].ShouldBe(0);
        SurveyModelCheckReader.Measure(Model(Leg(0, double.PositiveInfinity))).Reason.ShouldBe(CheckMeasure.Unreadable);
        SurveyModelCheckReader.Measure(Model(Leg(double.NaN, 1))).Reason.ShouldBe(CheckMeasure.Unreadable);
    }
}
