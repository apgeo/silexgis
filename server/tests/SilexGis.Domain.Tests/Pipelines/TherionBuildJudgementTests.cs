// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>
/// How a repository build judges a compile that stopped part way, and the scale it draws a
/// project's maps at when the build gives none.
/// </summary>
public class TherionBuildJudgementTests
{
    [Theory]
    [InlineData(1, true, 2, true, SurveyCompileVerdict.ModelProduced)]
    [InlineData(0, true, 1, true, SurveyCompileVerdict.ModelProduced)]
    [InlineData(1, false, 1, true, SurveyCompileVerdict.ModelProduced)]
    [InlineData(1, true, 1, false, SurveyCompileVerdict.CompilerFailed)]
    [InlineData(1, true, 0, false, SurveyCompileVerdict.CompilerFailed)]
    [InlineData(0, false, 3, true, SurveyCompileVerdict.Succeeded)]
    [InlineData(0, false, 0, false, SurveyCompileVerdict.NothingProduced)]
    public void A_build_keeps_a_model_written_before_the_compiler_failed_and_fails_without_one(
        int exitCode, bool logSaysFailed, int produced, bool modelProduced, SurveyCompileVerdict verdict) =>
        SurveyCompileOutcome.JudgeBuild(exitCode, logSaysFailed, produced, modelProduced).ShouldBe(verdict);

    [Fact]
    public void An_uploads_judgement_is_unchanged_by_a_model_having_been_written()
    {
        // A device's upload is judged by the rule it always was: any failure of the compiler fails it.
        SurveyCompileOutcome.Judge(1, true, 2).ShouldBe(SurveyCompileVerdict.CompilerFailed);
    }

    [Theory]
    [InlineData("lox", true)]
    [InlineData("3d", true)]
    [InlineData("plan-pdf", false)]
    [InlineData("extended-pdf", false)]
    [InlineData("kml", false)]
    public void Only_the_lox_and_the_3d_are_a_model(string output, bool model) =>
        SurveyCompileOutcome.IsModel(output).ShouldBe(model);

    [Theory]
    [InlineData("making map ... therion: error -- Map is too large for PDF format. Try smaller scale!\n", true)]
    [InlineData("warning -- maximal scale for this map is 1:3200\n", true)]
    [InlineData("therion: error -- invented failure\n", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_map_too_large_for_a_page_is_told_from_the_compilers_log(string? log, bool tooLarge) =>
        SurveyCompileOutcome.MapTooLarge(log).ShouldBe(tooLarge);

    [Fact]
    public void A_map_too_large_has_a_sentence_of_its_own_on_its_artefact()
    {
        SurveyPipelineNotes.ForArtefact(SurveyPipelineFailures.MapTooLarge).ShouldNotBeNull().ShouldContain("scale");
        SurveyPipelineNotes.ForArtefact(SurveyPipelineFailures.MapTooLarge)
            .ShouldNotBe(SurveyPipelineNotes.ForArtefact(SurveyPipelineFailures.OutputMissing));
    }

    [Fact]
    public void The_layout_the_configurations_own_map_export_names_gives_the_scale()
    {
        const string text = "encoding utf-8\nsource cave.th\nlayout small\n  scale 1 500\nendlayout\n"
            + "layout big\n  scale 1 5000\nendlayout\nexport map -o plan.pdf -layout big\nexport model -o cave.lox\n";

        TherionConfigText.LayoutScale(text).ShouldBe(5000);
    }

    [Fact]
    public void Without_a_map_export_naming_one_the_first_layout_giving_a_scale_gives_it()
    {
        TherionConfigText.LayoutScale("layout plain\n  symbol-set UIS\nendlayout\nlayout a\n  scale 1 1000\nendlayout\nlayout b\n  scale 1 200\nendlayout\n")
            .ShouldBe(1000);
        TherionConfigText.LayoutScale("layout a\n  scale 1 2000\nendlayout\nexport map -o plan.pdf -layout unknown\n").ShouldBe(2000);
        TherionConfigText.LayoutScale("layout a\n  scale 1 2000\nendlayout\nexport map -o plan.pdf\n").ShouldBe(2000);
    }

    [Theory]
    [InlineData("  scale 1 cm 5 m", 500)]
    [InlineData("  scale 1 cm 50 m", 5000)]
    [InlineData("  scale 2 1000", 500)]
    [InlineData("  scale [1 2500]", null)]
    [InlineData("  scale 1 10", null)]
    [InlineData("  scale 1 1000000", null)]
    [InlineData("  scale 0 500", null)]
    [InlineData("  scale 1 cm 5 furlongs", null)]
    [InlineData("  # scale 1 500", null)]
    public void A_scale_is_read_as_two_numbers_or_two_lengths_and_only_within_a_builds_range(string line, int? scale) =>
        TherionConfigText.LayoutScale($"layout a\n{line}\nendlayout\n").ShouldBe(scale);

    [Fact]
    public void A_configuration_with_no_layout_scale_gives_none()
    {
        TherionConfigText.LayoutScale("encoding utf-8\nsource cave.th\nexport model -o cave.lox\n").ShouldBeNull();

        // A scale outside a layout is not a layout's.
        TherionConfigText.LayoutScale("scale 1 5000\nsource cave.th\n").ShouldBeNull();
    }

    [Fact]
    public void A_configuration_with_windows_line_endings_is_read_the_same()
    {
        TherionConfigText.LayoutScale("layout big\r\n  scale 1 5000\r\nendlayout\r\nexport map -o plan.pdf -layout big\r\n").ShouldBe(5000);
    }
}
