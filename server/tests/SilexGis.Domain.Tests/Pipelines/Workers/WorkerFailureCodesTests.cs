// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Tests.Pipelines.Workers;

/// <summary>Which reasons of a failure a build worker may give, and what the others become.</summary>
public sealed class WorkerFailureCodesTests
{
    [Fact]
    public void Every_code_is_one_the_server_has_words_for()
    {
        foreach (var code in WorkerFailureCodes.All)
        {
            WorkerFailureCodes.IsACompiles(code).ShouldBeTrue(code);
            StepContract.IsUsableErrorCode(code).ShouldBeTrue(code);
            PipelineFailureSentences.For(code).ShouldNotBe(PipelineFailureSentences.For("invented.reason"), code);
        }
    }

    [Theory]
    [InlineData(PipelineFailureSentences.StoreFull)]
    [InlineData(PipelineFailureSentences.ProjectStoreFull)]
    [InlineData(PipelineFailureSentences.RunCancelled)]
    [InlineData(PipelineFailureSentences.WorkerLost)]
    [InlineData("invented.reason")]
    [InlineData("Not A Code")]
    [InlineData("")]
    public void What_is_the_servers_to_say_is_a_refusal_when_a_worker_says_it(string code)
    {
        WorkerFailureCodes.IsACompiles(code).ShouldBeFalse();
        WorkerFailureCodes.OfTransient(code).ShouldBe(PipelineFailureSentences.WorkerRefused);
    }

    [Fact]
    public void A_step_given_back_for_a_compiles_reason_keeps_it_and_with_none_no_worker_was_there()
    {
        WorkerFailureCodes.OfTransient(SurveyPipelineFailures.CompilerUnavailable).ShouldBe(SurveyPipelineFailures.CompilerUnavailable);
        WorkerFailureCodes.OfTransient(PipelineFailureSentences.WorkerUnavailable).ShouldBe(PipelineFailureSentences.WorkerUnavailable);
        WorkerFailureCodes.OfTransient(null).ShouldBe(PipelineFailureSentences.WorkerUnavailable);
    }
}
