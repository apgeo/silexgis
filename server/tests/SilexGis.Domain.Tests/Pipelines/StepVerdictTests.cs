// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>How an attempt ended: the launcher's word against the step's, row by row, the first match winning.</summary>
public class StepVerdictTests
{
    private static readonly Guid Attempt = Guid.CreateVersion7();

    private static readonly OutputCheck Good = OutputCheck.Good;

    private static StepResult Result(string status, string? code = null) =>
        new(StepContract.ResultSchema, Attempt, status, code, "the step's own words", [], null, null);

    private static StepVerdict Judge(int exit, bool timedOut, bool cancel, ResultReading reading, StepResult? result, OutputCheck? outputs = null) =>
        StepVerdict.Judge(new LaunchObservation(exit, timedOut, cancel), reading, result, outputs ?? Good);

    [Fact]
    public void Row_1_a_timeout_fails_whatever_the_step_says_and_wins_over_a_delivered_cancel()
    {
        Judge(0, true, false, ResultReading.Valid, Result("ok")).ShouldBe(Failed(PipelineFailureSentences.StepTimeout));
        Judge(124, true, true, ResultReading.Missing, null).ShouldBe(Failed(PipelineFailureSentences.StepTimeout));
    }

    [Fact]
    public void Row_2_a_delivered_cancel_turns_a_non_zero_exit_or_a_missing_result_into_a_cancellation()
    {
        Judge(130, false, true, ResultReading.Valid, Result("cancelled")).ShouldBe(Cancelled());
        Judge(-1, false, true, ResultReading.Missing, null).ShouldBe(Cancelled());
        Judge(0, false, true, ResultReading.Unreadable, null).ShouldBe(Cancelled());

        // Without a cancel delivered, the same exit is a failure.
        Judge(130, false, false, ResultReading.Valid, Result("cancelled")).ShouldBe(Failed(PipelineFailureSentences.StepFailed));
    }

    [Fact]
    public void A_cancellation_whose_runner_could_not_confirm_everything_ended_says_so()
    {
        var unsettled = new StepVerdict(
            PipelineAttemptStatus.Cancelled,
            PipelineFailureSentences.CompileUnsettled,
            PipelineFailureSentences.For(PipelineFailureSentences.CompileUnsettled));
        StepVerdict.Judge(new LaunchObservation(1, false, true, Unsettled: true), ResultReading.Valid, Result("failed", PipelineFailureSentences.CompileUnsettled), Good)
            .ShouldBe(unsettled);
        StepVerdict.Judge(new LaunchObservation(StepExitCodes.NotSeen, false, true, Unsettled: true), ResultReading.Missing, null, Good)
            .ShouldBe(unsettled);
        StepVerdict.Judge(new LaunchObservation(0, false, true, Unsettled: true), ResultReading.Valid, Result("cancelled"), Good)
            .ShouldBe(unsettled);

        // A timeout is still a timeout, and an unsettled end nobody asked to stop keeps its own code.
        StepVerdict.Judge(new LaunchObservation(124, true, true, Unsettled: true), ResultReading.Missing, null, Good)
            .ShouldBe(Failed(PipelineFailureSentences.StepTimeout));
        StepVerdict.Judge(new LaunchObservation(1, false, false, Unsettled: true), ResultReading.Valid, Result("failed", PipelineFailureSentences.CompileUnsettled), Good)
            .ShouldBe(Failed(PipelineFailureSentences.CompileUnsettled));
    }

    [Fact]
    public void Rows_3_and_4_a_refusal_exit_takes_the_steps_code_only_beside_a_refused_result()
    {
        Judge(65, false, false, ResultReading.Valid, Result("refused", "survey_pipeline.config_refused"))
            .ShouldBe(Failed("survey_pipeline.config_refused"));
        Judge(65, false, false, ResultReading.Valid, Result("refused")).ShouldBe(Failed(PipelineFailureSentences.StepRefusedInput));
        Judge(65, false, false, ResultReading.Valid, Result("failed", "survey_pipeline.config_refused"))
            .ShouldBe(Failed(PipelineFailureSentences.StepRefusedInput));
        Judge(65, false, false, ResultReading.Missing, null).ShouldBe(Failed(PipelineFailureSentences.StepRefusedInput));
    }

    [Fact]
    public void Rows_5_and_6_a_non_zero_exit_fails_even_beside_an_ok_result()
    {
        Judge(1, false, false, ResultReading.Valid, Result("failed", "survey_pipeline.compile_failed")).ShouldBe(Failed("survey_pipeline.compile_failed"));
        Judge(1, false, false, ResultReading.Valid, Result("failed")).ShouldBe(Failed(PipelineFailureSentences.StepFailed));
        Judge(1, false, false, ResultReading.Valid, Result("ok")).ShouldBe(Failed(PipelineFailureSentences.StepFailed));
        Judge(1, false, false, ResultReading.WrongAttempt, null).ShouldBe(Failed(PipelineFailureSentences.StepFailed));
    }

    [Theory]
    [InlineData(ResultReading.Missing)]
    [InlineData(ResultReading.Unreadable)]
    [InlineData(ResultReading.WrongAttempt)]
    public void Row_7_exit_0_without_a_usable_result_fails(ResultReading reading) =>
        Judge(0, false, false, reading, null).ShouldBe(Failed(PipelineFailureSentences.ResultInvalid));

    [Fact]
    public void Row_8_exit_0_with_a_failed_or_refused_result_fails_with_its_code()
    {
        Judge(0, false, false, ResultReading.Valid, Result("failed", "pipeline.git_auth")).ShouldBe(Failed("pipeline.git_auth"));
        Judge(0, false, false, ResultReading.Valid, Result("refused")).ShouldBe(Failed(PipelineFailureSentences.StepFailed));
    }

    [Fact]
    public void Row_9_a_cancelled_result_is_believed_only_when_a_cancel_was_delivered()
    {
        Judge(0, false, true, ResultReading.Valid, Result("cancelled")).ShouldBe(Cancelled());
        Judge(0, false, false, ResultReading.Valid, Result("cancelled")).ShouldBe(Failed(PipelineFailureSentences.StepFailed));
    }

    [Fact]
    public void Row_10_an_output_that_fails_its_check_fails_with_the_checks_code() =>
        Judge(0, false, false, ResultReading.Valid, Result("ok"), new OutputCheck(PipelineFailureSentences.OutputRefused, "a link"))
            .ShouldBe(Failed(PipelineFailureSentences.OutputRefused));

    [Fact]
    public void Row_11_good_outputs_succeed_even_when_a_cancel_was_asked_meanwhile()
    {
        Judge(0, false, false, ResultReading.Valid, Result("ok")).ShouldBe(new StepVerdict(PipelineAttemptStatus.Succeeded, null, null));
        Judge(0, false, true, ResultReading.Valid, Result("ok")).ShouldBe(new StepVerdict(PipelineAttemptStatus.Succeeded, null, null));
    }

    [Theory]
    [InlineData("Survey.Bad", PipelineFailureSentences.StepFailed)]
    [InlineData("nodot", PipelineFailureSentences.StepFailed)]
    [InlineData("a.b c", PipelineFailureSentences.StepFailed)]
    [InlineData("survey_pipeline.compile_failed", "survey_pipeline.compile_failed")]
    public void A_steps_own_code_is_taken_only_when_it_is_of_the_codes_form(string code, string expected)
    {
        Judge(0, false, false, ResultReading.Valid, Result("failed", code)).ErrorCode.ShouldBe(expected);
        Judge(0, false, false, ResultReading.Valid, Result("failed", "a." + new string('b', 99))).ErrorCode.ShouldBe(PipelineFailureSentences.StepFailed);
    }

    [Fact]
    public void The_message_is_always_the_fixed_sentence_never_the_steps_own_words()
    {
        var verdict = Judge(0, false, false, ResultReading.Valid, Result("failed", "survey_pipeline.compile_failed"));
        verdict.Message.ShouldBe(PipelineFailureSentences.For("survey_pipeline.compile_failed"));
        verdict.Message!.ShouldNotContain("own words");
    }

    private static StepVerdict Failed(string code) => new(PipelineAttemptStatus.Failed, code, PipelineFailureSentences.For(code));

    private static StepVerdict Cancelled() => new(PipelineAttemptStatus.Cancelled, null, null);
}
