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
    [InlineData("####################### metapost log file ########################\n! Value is too large (4128.31).\n<recently read> ;\n", true)]
    [InlineData("invented.th [4]: a survey whose title says Value is too large\n", false)]
    [InlineData("therion: error -- invented failure\n", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_map_too_large_for_a_page_is_told_from_the_compilers_log(string? log, bool tooLarge) =>
        SurveyCompileOutcome.MapTooLarge(log, pageLongestM: null).ShouldBe(tooLarge);

    [Theory]
    [InlineData("! Value is too large (5461.40).\n", 0.7, false)]
    [InlineData("! Value is too large (5461.40).\n", 1.4, false)]
    [InlineData("! Value is too large (5461.40).\n", 1.5, true)]
    [InlineData("! Value is too large (5461.40).\n", 12.0, true)]
    [InlineData("therion: error -- Map is too large for PDF format. Try smaller scale!\n", 0.7, true)]
    [InlineData("warning -- maximal scale for this map is 1:3200\n", 0.7, true)]
    public void A_length_metapost_cannot_hold_says_the_map_is_too_large_only_when_the_map_is_as_long(string log, double pageLongestM, bool tooLarge) =>
        SurveyCompileOutcome.MapTooLarge(log, pageLongestM).ShouldBe(tooLarge);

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

    private const string Layouts = "layout sketching\n  scale 1 50\nendlayout\nlayout print\n  scale 1 500\nendlayout\n";

    [Theory]
    [InlineData("export map -fmt xvi -o back.xvi -layout sketching\nexport map -fmt pdf -o plan.pdf -layout print\n", 500)]
    [InlineData("export map -o back.XVI -layout sketching\nexport map -o plan.pdf -layout print\n", 500)]
    [InlineData("export map -format kml -o outline.kml -layout sketching\nexport map -output plan.svg -layout print\n", 500)]
    [InlineData("export atlas -o atlas.pdf -layout sketching\nexport map -o plan.pdf -layout print\n", 500)]
    [InlineData("export map -o back.xvi -layout sketching\nexport atlas -o atlas.pdf -layout print\n", 500)]
    [InlineData("export map -o plan -layout print\n", 500)]
    [InlineData("export map -fmt pdf -o plan.xvi -layout sketching\n", 50)]
    public void A_sketching_background_or_an_outline_does_not_give_the_scale_a_drawing_is_made_at(string exports, int scale) =>
        TherionConfigText.LayoutScale(Layouts + exports).ShouldBe(scale);

    [Fact]
    public void A_configuration_that_exports_backgrounds_alone_does_not_give_their_scale()
    {
        TherionConfigText.LayoutScale(Layouts + "export map -fmt xvi -o back.xvi -layout sketching\n").ShouldBe(500);
        TherionConfigText.LayoutScale("layout sketching\n  scale 1 50\nendlayout\nexport map -fmt xvi -o back.xvi -layout sketching\n").ShouldBeNull();
    }

    [Theory]
    [InlineData("export map -fmt esri -o gis -layout print\n", 500)]
    [InlineData("export map -o back.xvi -layout sketching\nexport map -o outline.kml -layout print\n", 500)]
    [InlineData("export map -o outline.kml -layout print\nexport map -o back.xvi -layout print\n", 500)]
    [InlineData("export map -o back.xvi -layout sketching\nexport map -o outline.kml\n", 500)]
    [InlineData("export model -o cave.lox\nexport map -o outline.kml\n", 50)]
    public void With_no_drawing_the_layout_of_map_data_gives_the_scale(string exports, int scale) =>
        TherionConfigText.LayoutScale(Layouts + exports).ShouldBe(scale);

    [Theory]
    [InlineData("language ro\n", "ro")]
    [InlineData("lang en_US # invented\n", "en_US")]
    [InlineData("language sk\nsource cave.th\nlanguage \"es\"\r\n", "es")]
    [InlineData("layout a\n  language ru\nendlayout\n", null)]
    [InlineData("# language ro\n", null)]
    [InlineData("language\n", null)]
    [InlineData("language ro;export\n", null)]
    [InlineData("source cave.th\n", null)]
    public void The_language_a_configuration_sets_is_its_last_outside_a_block(string text, string? language) =>
        TherionConfigText.Language(text).ShouldBe(language);

    [Fact]
    public void A_drawing_that_names_no_layout_does_not_take_a_sketching_backgrounds()
    {
        TherionConfigText.LayoutScaleAt(Layouts + "export map -o back.xvi -layout sketching\nexport map -o plan.pdf\n")
            .ShouldBe(new TherionLayoutScale(500, 5));
        TherionConfigText.LayoutScale("layout sketching\n  scale 1 50\nendlayout\nexport map -o back.xvi -layout sketching\nexport map -o plan.pdf\n")
            .ShouldBeNull();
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
