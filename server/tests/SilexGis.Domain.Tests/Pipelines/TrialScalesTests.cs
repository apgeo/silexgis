// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>
/// A map too large for its page: the scales offered from the survey's size, what a compile's result
/// says of it, Therion's own hint, the layout line that sets a scale, and the trial build's plan.
/// </summary>
public class TrialScalesTests
{
    private static readonly CompilerState Compiler = new(Available: true, Confined: true, TimeoutSeconds: 600);

    [Fact]
    public void A_three_kilometre_cave_drawn_at_1_500_is_offered_the_three_smallest_standard_scales_that_fit()
    {
        // About 6 m long at 1:500 with its frame, about 3.3 m at 1:1000.
        var extent = new SurveyExtent(3000, 1100, 250);
        TrialScales.Fits(extent, 500).ShouldBeFalse();

        var offered = TrialScales.Propose(500, extent, null);

        offered.Select(p => p.Scale).ShouldBe([1000, 2000, 2500]);
        offered[0].WidthM.ShouldBe(3.0);
        offered[0].HeightM!.Value.ShouldBe(1.1, 1e-9);
        offered.ShouldAllBe(p => TrialScales.Fits(extent, p.Scale));
    }

    [Theory]
    [InlineData(4500, 1000)] // 4.95 m on the page at 1:1000, its frame included: it fits
    [InlineData(4600, 2000)] // 5.06 m at 1:1000: too long, so 1:2000 is the first
    [InlineData(2200, 1000)] // it would fit at 1:500, but that is the scale it was too large at
    public void The_first_scale_offered_is_the_smallest_above_the_one_drawn_at_whose_page_holds_the_longest_side(double longest, int first) =>
        TrialScales.Propose(500, new SurveyExtent(longest, 10, 10), null)[0].Scale.ShouldBe(first);

    [Fact]
    public void A_deep_cave_is_measured_by_its_depth_when_that_is_its_longest_side()
    {
        var shaft = new SurveyExtent(200, 150, 3000);

        TrialScales.LongestM(shaft).ShouldBe(3000);
        TrialScales.Propose(500, shaft, null)[0].Scale.ShouldBe(1000);
    }

    [Fact]
    public void Only_scales_smaller_than_the_one_drawn_at_and_within_therions_own_hint_are_offered()
    {
        var small = new SurveyExtent(100, 100, 10);

        // Everything fits, so the offers are the next scales above the one it drew at.
        TrialScales.Propose(2000, small, null).Select(p => p.Scale).ShouldBe([2500, 5000, 10000]);

        // Therion said nothing larger than 1:3200 fits: 1:2500 is left out though the reckoning lets it.
        TrialScales.Propose(2000, small, 3200).Select(p => p.Scale).ShouldBe([5000, 10000, 20000]);
    }

    [Fact]
    public void Without_the_surveys_extent_the_next_three_standard_scales_are_offered_with_no_size()
    {
        var offered = TrialScales.Propose(500, null, null);

        offered.Select(p => p.Scale).ShouldBe([1000, 2000, 2500]);
        offered.ShouldAllBe(p => p.WidthM == null && p.HeightM == null);
    }

    [Fact]
    public void A_survey_no_standard_scale_fits_is_offered_the_largest_and_one_drawn_at_the_largest_is_offered_none()
    {
        var huge = new SurveyExtent(400_000, 10, 10);

        TrialScales.Propose(500, huge, null).Select(p => p.Scale).ShouldBe([50000]);
        TrialScales.Propose(50000, huge, null).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(100_000, false)]
    [InlineData(100_001, true)]
    [InlineData(int.MaxValue, true)]
    public void Nothing_is_offered_when_therions_own_limit_rules_out_every_scale_a_build_draws_at(int maximal, bool none)
    {
        var read = TrialScales.Read(JsonDocument.Parse($$"""{"mapTooLarge":true,"scale":500,"maximalScale":{{maximal}}}""").RootElement).ShouldNotBeNull();

        read.MaximalScale.ShouldBe(maximal);
        read.NoScaleFits.ShouldBe(none);
        // With the survey's extent known the reckoning alone would offer scales.
        TrialScales.Propose(500, new SurveyExtent(3000, 1000, 100), maximal).ShouldBeEmpty();
        TrialScales.Propose(500, null, maximal).ShouldBeEmpty();
        new MapTooLarge(500, null, null).NoScaleFits.ShouldBeFalse();
    }

    [Theory]
    [InlineData(49, false)]
    [InlineData(50, true)]
    [InlineData(100_000, true)]
    [InlineData(100_001, false)]
    public void A_scale_may_be_tried_within_the_range_a_build_draws_at(int scale, bool allowed) =>
        TrialScales.Allowed(scale).ShouldBe(allowed);

    [Fact]
    public void A_compiles_result_is_read_back_into_the_scale_drawn_at_the_extent_and_the_hint()
    {
        var data = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["warning"] = PipelinePlanner.OutputsMissingWarning,
            [TrialScales.MapTooLargeMember] = true,
            [TrialScales.ScaleMember] = 500,
            [TrialScales.ExtentMember] = TrialScales.ExtentData(new SurveyExtent(3012.345, 1100.04, 251.26)),
            [TrialScales.MaximalScaleMember] = 1300,
        });

        var read = TrialScales.Read(data).ShouldNotBeNull();

        read.DrawnAt.ShouldBe(500);
        read.Extent.ShouldBe(new SurveyExtent(3012.3, 1100.0, 251.3));
        read.MaximalScale.ShouldBe(1300);
    }

    [Theory]
    [InlineData("""{"mapTooLarge":false,"scale":500}""")]
    [InlineData("""{"scale":500}""")]
    [InlineData("""{"mapTooLarge":true}""")]
    [InlineData("""{"mapTooLarge":true,"scale":"500"}""")]
    [InlineData("""{"mapTooLarge":true,"scale":10}""")]
    [InlineData("""[1,2]""")]
    public void A_result_that_does_not_say_a_map_was_too_large_at_a_scale_says_nothing(string json) =>
        TrialScales.Read(JsonDocument.Parse(json).RootElement).ShouldBeNull();

    [Fact]
    public void Members_of_an_unexpected_shape_are_left_out_rather_than_failing_the_reading()
    {
        var read = TrialScales.Read(JsonDocument.Parse(
            """{"mapTooLarge":true,"scale":500,"extent":{"eastWest":"far","northSouth":1},"maximalScale":"big"}""").RootElement).ShouldNotBeNull();

        read.Extent.ShouldBeNull();
        read.MaximalScale.ShouldBeNull();
    }

    [Theory]
    [InlineData("warning -- maximal scale for this map is 1:3200\n", 3200)]
    [InlineData("making map ... therion: error -- Map is too large for PDF format. Try smaller scale!\n", null)]
    [InlineData("maximal scale for this map is 1:1200\nmaximal scale for this map is 1:4800\n", 4800)]
    [InlineData("maximal scale for this map is 1 : 2500", 2500)]
    [InlineData("maximal scale for this map is 1:20", null)]
    [InlineData("scale too large -- maximal scale for this configuration is 1 : 250000", 250_000)]
    [InlineData("scale too large -- maximal scale for this configuration is 1 : 123456789", 123_456_789)]
    [InlineData("scale too large -- maximal scale for this configuration is 1 : 99999999999", int.MaxValue)]
    [InlineData("", null)]
    public void Therions_hint_of_the_largest_scale_that_fits_is_read_from_its_log(string log, int? scale) =>
        SurveyCompileOutcome.MaximalScale(log).ShouldBe(scale);

    [Fact]
    public void The_layouts_scale_is_read_with_the_line_that_sets_it()
    {
        const string config = "encoding utf-8\nsource cave.th\nlayout plan\n  symbol-set UIS\n  scale 1 500\nendlayout\nexport map -o plan.pdf -layout plan\n";

        TherionConfigText.LayoutScaleAt(config).ShouldBe(new TherionLayoutScale(500, 5));
        TherionConfigText.LayoutScale(config).ShouldBe(500);
        TherionConfigText.LayoutScaleAt("source cave.th\nexport model -o cave.lox\n").ShouldBeNull();
    }

    [Fact]
    public void The_layout_the_first_map_export_names_gives_its_line_rather_than_the_first_layout()
    {
        const string config = "layout a\n  scale 1 1000\nendlayout\nlayout b\n  scale 1 200\nendlayout\nexport map -o p.pdf -layout b\n";

        TherionConfigText.LayoutScaleAt(config).ShouldBe(new TherionLayoutScale(200, 5));
    }

    private static PlannerInput Input(PipelineTarget target, int? trialScale = null, CompilerState? compiler = null)
    {
        var definition = new PipelineFileDefinition(1, "therion-project", null, [target]);
        return new PlannerInput(
            Guid.Parse("018f0000-0000-7000-8000-000000000001"),
            Guid.Parse("018f0000-0000-7000-8000-000000000002"),
            "refs/heads/main",
            "0123456789abcdef0123456789abcdef01234567",
            null,
            JsonSerializer.SerializeToElement(new Dictionary<string, string?> { ["ref"] = "refs/heads/main", ["commit"] = null }),
            [target.ToPlannerTarget()],
            definition.Hash(),
            PipelineDefinitionSource.Project,
            null,
            500,
            ["lox", "plan-pdf"],
            [],
            compiler ?? Compiler,
            null,
            null,
            TrialScale: trialScale);
    }

    [Fact]
    public void A_trial_is_planned_without_the_import_and_draws_at_its_scale_as_the_builds_own()
    {
        var plan = PipelinePlanner.Plan(Input(new PipelineTarget("main", "cave.thconfig", null, null), trialScale: 2000)).Plan.ShouldNotBeNull();

        plan.Steps.Select(s => s.Id).ShouldBe(["fetch", "inputs.main", "compile.main"]);
        plan.Run.TrialScale.ShouldBe(2000);
        foreach (var id in new[] { "inputs.main", "compile.main" })
        {
            var parameters = plan.Steps.Single(s => s.Id == id).Parameters;
            parameters.GetProperty("scale").GetInt32().ShouldBe(2000);
            parameters.GetProperty("scaleGiven").GetBoolean().ShouldBeTrue();
        }

        RunPlan.Problems(plan, PipelineSteps.Find).ShouldBeEmpty();
        RunPlan.Parse(plan.ToJson())!.Run.TrialScale.ShouldBe(2000);
    }

    [Fact]
    public void A_trials_reading_and_compile_are_keyed_as_an_ordinary_build_at_that_scale_is_so_adopting_it_reuses_them()
    {
        var trial = PipelinePlanner.Plan(Input(new PipelineTarget("main", "cave.thconfig", 500, null), trialScale: 2000)).Plan.ShouldNotBeNull();
        var adopted = PipelinePlanner.Plan(Input(new PipelineTarget("main", "cave.thconfig", 2000, null))).Plan.ShouldNotBeNull();

        foreach (var id in new[] { "inputs.main", "compile.main" })
        {
            trial.Steps.Single(s => s.Id == id).ParamsHash.ShouldBe(adopted.Steps.Single(s => s.Id == id).ParamsHash);
        }

        adopted.Steps.Select(s => s.Id).ShouldContain(PipelinePlanner.ReleaseStepId);
        adopted.Run.TrialScale.ShouldBeNull();
    }

    [Fact]
    public void A_trial_on_an_installation_that_cannot_compile_is_refused_rather_than_archived()
    {
        var result = PipelinePlanner.Plan(Input(
            new PipelineTarget("main", "cave.thconfig", null, null), trialScale: 2000, compiler: new CompilerState(true, false, 600)));

        result.Plan.ShouldBeNull();
        result.Problems.Single().Code.ShouldBe(PipelineFailureSentences.TrialNeedsCompiler);
        PipelineFailureSentences.Codes.ShouldContain(PipelineFailureSentences.TrialNeedsCompiler);
    }
}
