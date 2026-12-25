// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>The notes a build's steps give once they have run.</summary>
public class PipelineRunNotesTests
{
    private static PipelineStepRun Step(
        string id, string type, int position, bool reused = false, string? data = null, PipelineStatus status = PipelineStatus.Succeeded) =>
        new() { StepId = id, StepType = type, Position = position, Reused = reused, ResultData = data, Status = status };

    private static List<PipelineStepRun> Build(
        bool compileReused, bool releaseReused, string? readingData = """{"complete":true,"reason":null}""", string? compileData = null) =>
    [
        Step("fetch", PipelineSteps.GitFetch, 0),
        Step("inputs.main", PipelineSteps.TherionInputs, 1, data: readingData),
        Step("compile.main", PipelineSteps.TherionCompile, 2, compileReused, compileData),
        Step("release", PipelineSteps.ReleaseRecord, 3, releaseReused),
    ];

    private static IEnumerable<string> Codes(IEnumerable<PipelineStepRun> steps) => PipelineRunNotes.For([.. steps]).Select(n => n.Code);

    [Fact]
    public void A_build_that_reused_its_compile_and_its_release_says_nothing_has_changed()
    {
        var notes = PipelineRunNotes.For(Build(compileReused: true, releaseReused: true));

        notes.Select(n => n.Code).ShouldBe([PipelineRunNotes.Unchanged]);
        notes[0].Message.ShouldStartWith("Nothing this survey reads has changed.");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Nothing_changed_needs_both_the_compile_and_the_release_reused(bool compileReused, bool releaseReused) =>
        Codes(Build(compileReused, releaseReused)).ShouldNotContain(PipelineRunNotes.Unchanged);

    [Fact]
    public void A_reading_that_could_not_tell_says_the_whole_commit_is_compiled()
    {
        Codes(Build(false, false, """{"complete":false,"reason":"budget"}""")).ShouldBe([PipelineRunNotes.CacheWholeCommit]);
    }

    [Fact]
    public void A_build_set_to_compile_every_commit_says_so_and_not_that_the_reading_failed()
    {
        Codes(Build(false, false, """{"complete":false,"reason":"policy"}""")).ShouldBe([PipelineRunNotes.EveryCommit]);
    }

    [Fact]
    public void Outputs_that_differ_from_an_equal_compile_are_noted_and_none_differing_is_not()
    {
        Codes(Build(false, false, compileData: """{"engine":{"determinism":{"comparedWith":"x","compared":25,"differing":3}}}"""))
            .ShouldBe([PipelineRunNotes.OutputsNotRepeatable]);
        Codes(Build(false, false, compileData: """{"engine":{"determinism":{"comparedWith":"x","compared":25,"differing":0}}}"""))
            .ShouldBeEmpty();
    }

    [Fact]
    public void A_compile_that_kept_the_model_and_lost_drawings_is_noted_once()
    {
        Codes(Build(false, false, compileData: """{"warning":"pipeline.outputs_missing"}"""))
            .ShouldBe([PipelinePlanner.OutputsMissingWarning]);
    }

    [Fact]
    public void A_compile_that_finished_without_writing_everything_asked_for_is_noted_once()
    {
        var steps = Build(false, false, compileData: """{"warning":"pipeline.outputs_skipped"}""");
        steps.Add(Step("compile.other", PipelineSteps.TherionCompile, 4, data: """{"warning":"pipeline.outputs_skipped"}"""));

        var note = PipelineRunNotes.For(steps).ShouldHaveSingleItem();

        note.Code.ShouldBe(PipelinePlanner.OutputsSkippedWarning);
        note.Message.ShouldBe(SurveyPipelineNotes.OutputsSkipped);
    }

    [Fact]
    public void A_compile_that_left_lines_of_the_repositorys_therion_ini_out_says_how_many_once()
    {
        var steps = Build(false, false, compileData: """{"therionIniLinesDropped":2}""");
        steps.Add(Step("compile.other", PipelineSteps.TherionCompile, 4, data: """{"therionIniLinesDropped":5}"""));

        var notes = PipelineRunNotes.For(steps);

        notes.Select(n => n.Code).ShouldBe([PipelinePlanner.TherionIniLinesDroppedWarning]);
        notes[0].Message.ShouldBe(SurveyPipelineNotes.TherionIniLinesDropped(2));
        Codes(Build(false, false, compileData: """{"therionIniLinesDropped":0}""")).ShouldBeEmpty();
        Codes(Build(false, false, compileData: """{"therionIniLinesDropped":"2"}""")).ShouldBeEmpty();
    }

    [Fact]
    public void Notes_come_in_a_fixed_order_and_a_step_that_did_not_succeed_gives_none()
    {
        var steps = Build(
            true, true, """{"complete":false,"reason":"unreadable"}""",
            """{"warning":"pipeline.outputs_missing","therionIniLinesDropped":1,"engine":{"determinism":{"differing":1}}}""");

        Codes(steps).ShouldBe([
            PipelinePlanner.OutputsMissingWarning, PipelinePlanner.TherionIniLinesDroppedWarning, PipelineRunNotes.Unchanged,
            PipelineRunNotes.CacheWholeCommit, PipelineRunNotes.OutputsNotRepeatable,
        ]);

        steps[2].Status = PipelineStatus.Failed;
        Codes(steps).ShouldBe([PipelineRunNotes.CacheWholeCommit]);
    }

    [Fact]
    public void Data_that_is_not_an_object_or_not_json_gives_no_note()
    {
        Codes([Step("compile.main", PipelineSteps.TherionCompile, 0, data: "[1]"), Step("x", PipelineSteps.GitFetch, 1, data: "{")]).ShouldBeEmpty();
    }
}
