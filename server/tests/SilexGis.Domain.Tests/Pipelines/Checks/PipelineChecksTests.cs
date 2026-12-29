// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Checks;

namespace SilexGis.Domain.Tests.Pipelines.Checks;

/// <summary>What a build's checks say, from what was counted: passed, warned, failed, or not made; and what that keeps from being published by itself.</summary>
public class PipelineChecksTests
{
    private static Dictionary<string, double> Limits(params (string Kind, double Limit)[] limits) =>
        limits.ToDictionary(l => l.Kind, l => l.Limit, StringComparer.Ordinal);

    private static PipelineCheck Log(Dictionary<string, double>? fail = null, Dictionary<string, double>? warn = null, string? target = null) =>
        new(PipelineChecks.TherionLog, target, fail, warn);

    private static CheckResult One(PipelineCheck check, params (string Kind, double Limit)[] counts) =>
        PipelineChecks.Judge([check], ["main"], (_, _) => new CheckMeasure(Limits(counts))).ShouldHaveSingleItem();

    [Theory]
    [InlineData(0, 0, "passed", false)]
    [InlineData(0, 3, "warned", false)]
    [InlineData(1, 3, "failed", true)]
    public void A_count_over_a_limit_fails_or_warns_and_only_a_failure_holds_the_build_back(int errors, int warnings, string outcome, bool blocks)
    {
        var result = One(Log(Limits(("errors", 0)), Limits(("warnings", 2))), ("errors", errors), ("warnings", warnings));

        result.Outcome.ShouldBe(outcome);
        result.Blocks.ShouldBe(blocks);
        CheckReport.Blocks(CheckReport.Write([result])).ShouldBe(blocks);
    }

    [Fact]
    public void A_count_at_its_limit_is_allowed()
    {
        One(Log(Limits(("loop-closure", 2.5))), ("loop-closure", 2.5)).Outcome.ShouldBe(CheckResult.Passed);
        One(Log(Limits(("loop-closure", 2.5))), ("loop-closure", 2.51)).Findings.ShouldBe([new CheckFinding("loop-closure", "fail", 2.51, 2.5)]);
    }

    [Fact]
    public void One_kind_over_both_its_limits_is_told_once_as_a_failure()
    {
        One(Log(Limits(("warnings", 10)), Limits(("warnings", 0))), ("warnings", 12)).Findings
            .ShouldBe([new CheckFinding("warnings", "fail", 12, 10)]);
    }

    [Fact]
    public void A_check_that_could_not_be_made_holds_the_build_back_only_when_it_may_fail()
    {
        CheckResult Unmade(PipelineCheck check) =>
            PipelineChecks.Judge([check], ["main"], (_, _) => CheckMeasure.Not(CheckMeasure.TooLarge)).Single();

        var strict = Unmade(Log(Limits(("errors", 0))));
        strict.Outcome.ShouldBe(CheckResult.NotMade);
        strict.Reason.ShouldBe("too-large");
        strict.Blocks.ShouldBeTrue();
        Unmade(Log(warn: Limits(("errors", 0)))).Blocks.ShouldBeFalse();
    }

    [Fact]
    public void A_kind_asked_for_and_not_counted_is_not_passed()
    {
        var result = One(Log(Limits(("errors", 0), ("separate-parts", 1))), ("errors", 0));
        result.Outcome.ShouldBe(CheckResult.NotMade);
        result.Blocks.ShouldBeTrue();

        // Asked only as a warning, its absence holds nothing back; and a failure found is a failure whatever else is missing.
        One(Log(Limits(("errors", 0)), Limits(("separate-parts", 1))), ("errors", 0)).Blocks.ShouldBeFalse();
        One(Log(Limits(("errors", 0), ("separate-parts", 1))), ("errors", 4)).Outcome.ShouldBe(CheckResult.Failed);
    }

    [Fact]
    public void A_check_without_a_target_judges_every_target_and_one_with_a_target_that_one()
    {
        var results = PipelineChecks.Judge(
            [Log(Limits(("errors", 0))), Log(warn: Limits(("warnings", 0)), target: "b")],
            ["a", "b"],
            (_, target) => new CheckMeasure(Limits(("errors", target == "b" ? 1 : 0), ("warnings", 1))));

        results.Select(r => (r.Target, r.Outcome)).ShouldBe([("a", "passed"), ("b", "failed"), ("b", "warned")]);
    }

    [Fact]
    public void The_document_of_the_same_results_is_the_same_bytes_and_reads_back()
    {
        var results = new[] { One(Log(Limits(("errors", 0))), ("errors", 2)), One(Log(Limits(("errors", 0)))) };

        var bytes = CheckReport.ToBytes(results);

        bytes.ShouldBe(CheckReport.ToBytes([.. results]));
        var read = CheckReport.FromBytes(bytes).ShouldNotBeNull();
        read.Select(r => (r.Outcome, r.Required, r.Findings.Count)).ShouldBe([("failed", true, 1), ("not-made", true, 0)]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"schema\":\"silexgis/check-report@2\",\"results\":[]}")]
    [InlineData("{\"schema\":\"silexgis/check-report@1\"}")]
    public void Anything_else_is_no_document_of_results(string text) =>
        CheckReport.FromBytes(Encoding.UTF8.GetBytes(text)).ShouldBeNull();

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[null]")]
    [InlineData("[{\"check\":\"quality.therion-log\"}]")]
    [InlineData("{\"checks\":[null,{}]}")]
    public void Stored_results_that_are_not_what_was_written_are_read_as_none(string? stored)
    {
        CheckReport.Read(stored).ShouldBeEmpty();
        CheckReport.OfResultData(stored).ShouldBeEmpty();
        CheckReport.Blocks(stored).ShouldBeFalse();
    }

    [Theory]
    [InlineData("failed", true, PipelineRunNotes.CheckFailed)]
    [InlineData("warned", true, PipelineRunNotes.CheckWarned)]
    [InlineData("not-made", true, PipelineRunNotes.CheckNotMade)]
    [InlineData("passed", true, null)]
    public void A_build_says_in_a_note_what_its_checks_found(string outcome, bool required, string? note)
    {
        var data = JsonSerializer.Serialize(new { checks = new[] { new CheckResult(PipelineChecks.TherionLog, "main", outcome, [], null, required) } }, JsonSerializerOptions.Web);
        var step = new PipelineStepRun
        {
            StepId = PipelinePlanner.ChecksStepId, StepType = PipelineSteps.QualityCheck, Status = PipelineStatus.Succeeded, ResultData = data,
        };

        PipelineRunNotes.For([step]).Select(n => n.Code).ShouldBe(note is null ? [] : [note]);
        step.Status = PipelineStatus.Failed;
        PipelineRunNotes.For([step]).ShouldBeEmpty();
    }

    // A name that every object of the readers' own language answers to is a name like any other.
    [Theory]
    [InlineData("constructor")]
    [InlineData("__proto__")]
    [InlineData("toString")]
    [InlineData("quality.survey-report")]
    [InlineData("QUALITY.THERION-LOG")]
    public void Only_the_catalogues_own_names_are_checks(string name) => PipelineChecks.Kinds.ContainsKey(name).ShouldBeFalse();
}
