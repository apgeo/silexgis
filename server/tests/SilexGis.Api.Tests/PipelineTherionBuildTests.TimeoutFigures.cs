// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

public sealed partial class PipelineTherionBuildTests
{
    [Fact]
    public async Task A_compile_stopped_for_its_time_keeps_the_launchers_figures_in_the_steps_summary_marked_as_a_timeout()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        var measured = StepResourceSummary.Empty(StepResourceSummary.SourceWait4) with
        {
            WallMs = 600_400,
            UserMs = 590_000,
            SysMs = 4_000,
            MaxRssKiB = 1_250_000,
            ExitCode = StepExitCodes.TimedOut,
            KilledBy = StepResourceSummary.KilledByTimeout,
            LeftoversRemaining = 0,
        };
        using var host = Factory(s => s.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(new OutOfTimeCompiler(measured))));

        var runId = await QueueAsync(projectId, PipelineTrigger.Manual, ownerId);
        await DrainAsync(host);

        (await RunsAsync(projectId)).Single().Status.ShouldBe(PipelineStatus.Failed);
        var compile = (await StepsAsync(runId))["compile.main"];
        compile.ErrorCode.ShouldBe(PipelineFailureSentences.StepTimeout);
        var stored = StepContract.ParseResources(compile.Resources.ShouldNotBeNull()).ShouldNotBeNull();
        stored.Source.ShouldBe(StepResourceSummary.SourceWait4);
        stored.KilledBy.ShouldBe(StepResourceSummary.KilledByTimeout);
        stored.UserMs.ShouldBe(590_000);
        stored.SysMs.ShouldBe(4_000);
        stored.MaxRssKiB.ShouldBe(1_250_000);
        stored.WallMs.ShouldBe(600_400);
        stored.ExitCode.ShouldBe(StepExitCodes.TimedOut);
    }

    /// <summary>A compiler whose every compile runs out of time, after the launcher measured it.</summary>
    private sealed class OutOfTimeCompiler(StepResourceSummary measured) : ISurveyCompiler
    {
        public bool IsAvailable => true;

        public bool Confined => true;

        public string? Version => FakeSurveyCompiler.FakeVersion;

        public Task<SurveyCompileResult> CompileAsync(SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct) =>
            throw new SurveyCompileTimeoutException("Therion did not finish within 600 seconds.", measured);
    }
}
