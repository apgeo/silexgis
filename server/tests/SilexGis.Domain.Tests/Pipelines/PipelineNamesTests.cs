// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.RegularExpressions;
using Shouldly;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>The one grammar of a target's or an output's name, and the end of the text every pattern is anchored at.</summary>
public class PipelineNamesTests
{
    [Theory]
    [InlineData("main")]
    [InlineData("a")]
    [InlineData("plan-2")]
    [InlineData("survey-2024-north")]
    [InlineData("a1b2")]
    [InlineData("null")]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdefghijklmn")]
    public void A_name_starts_with_a_letter_and_holds_letters_digits_and_single_hyphens(string name) =>
        PipelineNames.IsName(name).ShouldBeTrue();

    [Theory]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("2024-main")]
    [InlineData("3d")]
    [InlineData("main-")]
    [InlineData("-main")]
    [InlineData("a--b")]
    [InlineData("Main")]
    [InlineData("a_b")]
    [InlineData("a.b")]
    [InlineData("main\n")]
    [InlineData("main\r\n")]
    [InlineData("main\r")]
    [InlineData("ma\nin")]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdefghijklmno")]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdefghijklmn\n")]
    public void Anything_else_is_not_a_name(string text) =>
        PipelineNames.IsName(text).ShouldBeFalse();

    [Fact]
    public void An_outputs_id_is_a_name_or_the_catalogue_name_of_an_export()
    {
        PipelineNames.IsOutputId("plan").ShouldBeTrue();
        PipelineNames.IsOutputId("3d").ShouldBeTrue();
        PipelineNames.IsOutputId("4d").ShouldBeFalse();
        PipelineNames.IsOutputId("3d\n").ShouldBeFalse();
    }

    // In .NET '$' also matches before a final line feed; the anchor used instead must not.
    [Fact]
    public void The_end_of_text_anchor_does_not_match_before_a_final_line_feed_where_a_dollar_does()
    {
        Regex.IsMatch("main\n", "^main$").ShouldBeTrue();
        Regex.IsMatch("main\n", "^main" + PipelineNames.EndOfText).ShouldBeFalse();
        Regex.IsMatch("main", "^main" + PipelineNames.EndOfText).ShouldBeTrue();
    }

    [Fact]
    public void A_step_made_for_any_name_is_a_valid_step_id()
    {
        RunPlan.IsStepId("compile.main").ShouldBeTrue();
        RunPlan.IsStepId("compile." + new string('a', PipelineNames.MaxLength)).ShouldBeTrue();
        RunPlan.IsStepId("compile.main\n").ShouldBeFalse();
        RunPlan.IsStepId("main\n").ShouldBeFalse();
    }

    [Fact]
    public void A_plan_refuses_a_step_made_for_a_target_whose_id_is_not_a_name()
    {
        var parameters = JsonDocument.Parse("{}").RootElement;
        RunPlan Plan(string target) => new(
            RunPlan.CurrentSchema,
            new RunPlanIdentity(Guid.NewGuid(), "main", new string('c', 40), new string('d', 64)),
            [new RunPlanStep("compile.x", "test.make@1", [], StepPlacements.Api, parameters, null, Target: target)]);
        IStepType? NoType(string _) => null;

        RunPlan.Problems(Plan("main"), NoType).ShouldNotContain(p => p.Contains("target", StringComparison.Ordinal));
        RunPlan.Problems(Plan("main\n"), NoType).ShouldContain(p => p.Contains("target whose id is not a name", StringComparison.Ordinal));
        RunPlan.Problems(Plan("2024-main"), NoType).ShouldContain(p => p.Contains("target whose id is not a name", StringComparison.Ordinal));
    }
}
