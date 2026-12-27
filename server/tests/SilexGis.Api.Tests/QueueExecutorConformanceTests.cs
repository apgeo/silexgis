// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Json;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Api.Tests;

/// <summary>
/// The executor conformance suite on the production executor: the step engine, each step a job on
/// the queue's pipeline lane, every row in PostgreSQL.
/// </summary>
public sealed class QueueExecutorConformanceTests(PostgresFixture postgres) : ExecutorConformance, IClassFixture<PostgresFixture>
{
    protected override IConformanceExecutor Create(ConformanceSetup setup) => new Adapter(setup, postgres);

    private sealed class Adapter(ConformanceSetup setup, PostgresFixture postgres) : IConformanceExecutor
    {
        private QueuePipeline? pipeline;

        private async Task<QueuePipeline> PipelineAsync() => pipeline ??= await QueuePipeline.CreateAsync(postgres, setup);

        public async Task<Guid> StartAsync(string commit) => await (await PipelineAsync()).StartAsync(commit);

        public async Task<Guid> RetryAsync(Guid runId, string fromStep) => await (await PipelineAsync()).RetryAsync(runId, fromStep);

        public async Task DrainAsync() => await (await PipelineAsync()).DrainAsync();

        public async Task<bool> CancelAsync(Guid runId) => await (await PipelineAsync()).CancelAsync(runId);

        public async Task ClaimAgainAsync(Guid stepRunId) => await (await PipelineAsync()).ClaimAgainAsync(stepRunId);

        public async Task<ConformanceRun> ReadAsync(Guid runId) => await (await PipelineAsync()).ReadAsync(runId);

        public async Task<IReadOnlyList<ConformanceLogChunk>> ReadLogAsync(Guid stepRunId, long offset, int limit) =>
            await (await PipelineAsync()).ReadLogAsync(stepRunId, offset, limit);

        public async ValueTask DisposeAsync()
        {
            if (pipeline is not null)
            {
                await pipeline.DisposeAsync();
            }
        }
    }
}

/// <summary>Everything an executor under test is built from.</summary>
/// <param name="Catalogue">The step types it looks up — the real fetch and the test's own types.</param>
/// <param name="Runner">The one runner, serving the api placement and the test's worker placement.</param>
/// <param name="Plan">The plan a run is given once its fetch has succeeded.</param>
/// <param name="WorkRoot">Where attempts' folders are made.</param>
/// <param name="StoreRoot">Where the artefact store is.</param>
/// <param name="CancelGrace">How long a step asked to stop is given.</param>
/// <param name="AfterInputs">Called with a step's id and its attempt's folders once its inputs are in place.</param>
public sealed record ConformanceSetup(
    IStepCatalogue Catalogue,
    InMemoryStepRunner Runner,
    Func<PipelineRun, RunPlan> Plan,
    string WorkRoot,
    string StoreRoot,
    TimeSpan CancelGrace,
    Action<string, StepFolderPaths>? AfterInputs);

/// <summary>An executor as the conformance suite drives it: start, retry, run, cancel, read back.</summary>
public interface IConformanceExecutor : IAsyncDisposable
{
    /// <summary>Starts a build of <paramref name="commit"/> of the suite's project.</summary>
    Task<Guid> StartAsync(string commit);

    /// <summary>Runs an ended run again from <paramref name="fromStep"/>.</summary>
    Task<Guid> RetryAsync(Guid runId, string fromStep);

    /// <summary>Runs queued steps until none is left.</summary>
    Task DrainAsync();

    /// <summary>Asks a run to stop; false when it has ended.</summary>
    Task<bool> CancelAsync(Guid runId);

    /// <summary>Claims the job that ran a step's latest attempt once more, with the same attempt count.</summary>
    Task ClaimAgainAsync(Guid stepRunId);

    Task<ConformanceRun> ReadAsync(Guid runId);

    /// <summary>A step's log from <paramref name="offset"/>, at most <paramref name="limit"/> chunks.</summary>
    Task<IReadOnlyList<ConformanceLogChunk>> ReadLogAsync(Guid stepRunId, long offset, int limit);
}

public sealed record ConformanceRun(
    Guid Id, PipelineStatus Status, string? ErrorCode, string? ErrorMessage, IReadOnlyList<ConformanceStep> Steps, IReadOnlyList<ConformanceArtefact> Artefacts)
{
    public ConformanceStep Step(string stepId) => Steps.Single(s => s.StepId == stepId);
}

public sealed record ConformanceStep(
    Guid Id,
    string StepId,
    PipelineStatus Status,
    string? ErrorCode,
    string? ErrorMessage,
    Guid? ReusedFrom,
    string? ReuseKey,
    long LogBytes,
    IReadOnlyList<ConformanceAttempt> Attempts);

public sealed record ConformanceAttempt(int Attempt, PipelineAttemptStatus Status, int? ExitCode, bool TimedOut, string? ErrorCode, long LogOffset);

public sealed record ConformanceArtefact(string StepId, string Port, string Path, string Sha256, long SizeBytes);

public sealed record ConformanceLogChunk(int Attempt, int Stream, long Offset, string Content);

/// <summary>
/// What every executor of run plans must do, whatever carries the steps: the same list of
/// behaviours run against each executor, so that what passes is a property of the plan, the step
/// contract and the run model — not of the queue the production executor happens to use.
/// </summary>
/// <remarks>
/// The plans here are a diamond of the test's own step types after the real fetch: <c>fetch</c>
/// feeds <c>a</c> and <c>b</c>, which feed <c>c</c>. Every step runs in the in-memory runner,
/// scripted per step id. A subclass supplies the executor.
/// <para>
/// The list lives in this file, beside its production subclass, because only a top-level
/// <c>*Tests.cs</c> file is dealt to a shard of the integration run: tests declared anywhere else
/// would run in no shard. <see cref="InMemoryExecutorConformanceTests"/> runs the same list.
/// </para>
/// </remarks>
public abstract class ExecutorConformance : IDisposable
{
    protected const string Commit = "0123456789abcdef0123456789abcdef01234567";

    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-pipeexec-{Guid.NewGuid():N}");

    protected ExecutorConformance()
    {
        Directory.CreateDirectory(root);
        Runner = new InMemoryStepRunner(StepPlacements.Api, ConformanceSteps.Placement);
    }

    protected InMemoryStepRunner Runner { get; }

    protected abstract IConformanceExecutor Create(ConformanceSetup setup);

    /// <summary>
    /// What an attempt records whose step was asked to stop and did not: nothing was seen of its end.
    /// Another code for an executor that has an ending of its own for such a step.
    /// </summary>
    protected virtual int ExitCodeOfAStepThatIgnoresItsCancel => StepExitCodes.NotSeen;

    /// <summary>What an attempt records whose runner said "not now" with the code <paramref name="given"/>: that code.</summary>
    protected virtual string CodeOfAnAttemptHandedBack(string given) => given;

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private IConformanceExecutor Executor(
        Func<PipelineRun, RunPlan>? plan = null, TimeSpan? cancelGrace = null, Action<string, StepFolderPaths>? afterInputs = null) =>
        Create(new ConformanceSetup(
            ConformanceSteps.Catalogue,
            Runner,
            plan ?? ConformancePlans.Diamond,
            Path.Combine(root, "work"),
            Path.Combine(root, "store"),
            cancelGrace ?? TimeSpan.FromSeconds(15),
            afterInputs));

    private string[] DispatchedSteps() => [.. Runner.Dispatched.Select(d => d.StepId)];

    [Fact]
    public async Task Ordering_a_diamond_runs_in_dependency_order_and_independent_steps_both_run()
    {
        await using var executor = Executor();
        var runId = await executor.StartAsync(Commit);
        await executor.DrainAsync();

        var run = await executor.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Succeeded);
        run.Steps.Select(s => s.Status).ShouldAllBe(s => s == PipelineStatus.Succeeded);
        var order = DispatchedSteps();
        order.ShouldBe(["fetch", "a", "b", "c"], ignoreOrder: true);
        order[0].ShouldBe("fetch");
        order[^1].ShouldBe("c");

        // Every output port of every step is recorded once, with the hash the engine computed.
        run.Artefacts.Select(a => (a.StepId, a.Port)).ShouldBe(
            [("fetch", "source"), ("fetch", "definition"), ("a", "out"), ("b", "out"), ("c", "out")], ignoreOrder: true);
        run.Artefacts.ShouldAllBe(a => a.Sha256.Length == 64);
    }

    [Fact]
    public async Task A_failing_step_skips_what_comes_after_it_and_fails_the_run_with_its_code_and_a_fixed_sentence()
    {
        // A compile's own code: one a step may give wherever it runs, also on a build worker.
        Runner.Scripts["b"] = InMemoryScripts.Fail(exitCode: 1, errorCode: SurveyPipelineFailures.CompileFailed, message: "the step's own words");
        await using var executor = Executor();
        var runId = await executor.StartAsync(Commit);
        await executor.DrainAsync();

        var run = await executor.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.ErrorCode.ShouldBe(SurveyPipelineFailures.CompileFailed);
        run.Step("a").Status.ShouldBe(PipelineStatus.Succeeded);
        run.Step("b").Status.ShouldBe(PipelineStatus.Failed);
        run.Step("c").Status.ShouldBe(PipelineStatus.Skipped);
        DispatchedSteps().ShouldNotContain("c");

        // The step's own words reach its log, never its error message or the run's.
        run.ErrorMessage.ShouldBe(PipelineFailureSentences.For(SurveyPipelineFailures.CompileFailed));
        run.Step("b").ErrorMessage.ShouldBe(run.ErrorMessage);
        run.ErrorMessage!.ShouldNotContain("own words");
        var log = string.Concat((await executor.ReadLogAsync(run.Step("b").Id, 0, 100)).Select(c => c.Content));
        log.ShouldContain("the step's own words");
    }

    [Fact]
    public async Task Retry_from_a_step_reuses_what_came_before_it_by_key_and_runs_the_rest_leaving_the_old_run_unchanged()
    {
        Runner.Scripts["c"] = InMemoryScripts.Fail();
        await using var executor = Executor();
        var first = await executor.StartAsync(Commit);
        await executor.DrainAsync();
        var before = await executor.ReadAsync(first);
        before.Status.ShouldBe(PipelineStatus.Failed);

        Runner.Scripts.TryRemove("c", out _);
        Runner.Dispatched.Clear();
        var second = await executor.RetryAsync(first, "c");
        await executor.DrainAsync();

        var retried = await executor.ReadAsync(second);
        retried.Status.ShouldBe(PipelineStatus.Succeeded);
        retried.Step("a").ReusedFrom.ShouldBe(before.Step("a").Id);
        retried.Step("b").ReusedFrom.ShouldBe(before.Step("b").Id);
        retried.Step("c").ReusedFrom.ShouldBeNull();
        DispatchedSteps().ShouldBe(["fetch", "c"]);

        // A reused step lists the earlier step's artefacts as its own.
        retried.Artefacts.Where(a => a.StepId == "a").Select(a => a.Sha256)
            .ShouldBe(before.Artefacts.Where(a => a.StepId == "a").Select(a => a.Sha256));

        (await executor.ReadAsync(first)).ShouldBeEquivalentTo(before);

        // From the first step nothing may be reused.
        Runner.Dispatched.Clear();
        var third = await executor.RetryAsync(second, "fetch");
        await executor.DrainAsync();
        (await executor.ReadAsync(third)).Steps.ShouldAllBe(s => s.ReusedFrom == null && s.Status == PipelineStatus.Succeeded);
        DispatchedSteps().ShouldBe(["fetch", "a", "b", "c"], ignoreOrder: true);
    }

    [Fact]
    public async Task Cancel_in_the_middle_of_a_step_stops_it_through_the_marker_and_cancels_what_is_queued()
    {
        var markerSeen = false;
        Runner.Scripts["a"] = InMemoryScripts.BlockUntilCancelled(seen => markerSeen = seen);
        await using var executor = Executor();
        var runId = await executor.StartAsync(Commit);
        var draining = executor.DrainAsync();
        await Runner.WhenStarted("a").WaitAsync(TimeSpan.FromSeconds(30));

        (await executor.CancelAsync(runId)).ShouldBeTrue();
        await draining.WaitAsync(TimeSpan.FromSeconds(30));

        var run = await executor.ReadAsync(runId);
        markerSeen.ShouldBeTrue();
        run.Status.ShouldBe(PipelineStatus.Cancelled);
        run.Step("fetch").Status.ShouldBe(PipelineStatus.Succeeded);
        run.Step("a").Status.ShouldBe(PipelineStatus.Cancelled);
        run.Step("a").ErrorCode.ShouldBeNull();
        run.Step("b").Status.ShouldBe(PipelineStatus.Cancelled);
        run.Step("c").Status.ShouldBe(PipelineStatus.Cancelled);
        DispatchedSteps().ShouldBe(["fetch", "a"]);

        // Asked again, or of an ended run, a cancel changes nothing.
        (await executor.CancelAsync(runId)).ShouldBeFalse();
    }

    [Fact]
    public async Task A_step_that_ignores_a_cancel_ends_cancelled_after_the_grace_not_timed_out()
    {
        var release = new TaskCompletionSource();
        Runner.Scripts["a"] = InMemoryScripts.IgnoreCancellation(release.Task);
        try
        {
            await using var executor = Executor(cancelGrace: TimeSpan.FromMilliseconds(200));
            var runId = await executor.StartAsync(Commit);
            var draining = executor.DrainAsync();
            await Runner.WhenStarted("a").WaitAsync(TimeSpan.FromSeconds(30));

            await executor.CancelAsync(runId);
            await draining.WaitAsync(TimeSpan.FromSeconds(30));

            var run = await executor.ReadAsync(runId);
            run.Status.ShouldBe(PipelineStatus.Cancelled);
            var step = run.Step("a");
            step.Status.ShouldBe(PipelineStatus.Cancelled);
            step.ErrorCode.ShouldBeNull();
            var attempt = step.Attempts.ShouldHaveSingleItem();
            attempt.TimedOut.ShouldBeFalse();
            attempt.ExitCode.ShouldBe(ExitCodeOfAStepThatIgnoresItsCancel);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task A_sandbox_requirement_the_runner_cannot_meet_is_refused_before_anything_runs()
    {
        Runner.Capabilities = InMemoryStepRunner.Holding(null) with { PerJobIsolation = false };
        await using var executor = Executor(plan: ConformancePlans.DiamondWithPerJobStep);
        var runId = await executor.StartAsync(Commit);
        await executor.DrainAsync();

        var run = await executor.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.ErrorCode.ShouldBe(PipelineFailureSentences.RequirementRefused);
        var refused = run.Step("b");
        refused.Status.ShouldBe(PipelineStatus.Failed);
        refused.ErrorCode.ShouldBe(PipelineFailureSentences.RequirementRefused);
        refused.Attempts.ShouldHaveSingleItem().ExitCode.ShouldBeNull();
        DispatchedSteps().ShouldNotContain("b");
        run.Step("c").Status.ShouldBe(PipelineStatus.Skipped);
    }

    [Fact]
    public async Task The_same_attempt_claimed_twice_does_nothing_the_second_time()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Runner.Scripts["a"] = async call =>
        {
            await release.Task.WaitAsync(call.Aborted);
            return await InMemoryScripts.Succeed()(call);
        };
        await using var executor = Executor();
        var runId = await executor.StartAsync(Commit);
        var draining = executor.DrainAsync();
        Task again;
        try
        {
            // Claimed again while the attempt is running: not opened a second time, not run twice.
            // An executor may answer the second claim at once or keep it waiting until the first
            // attempt has let the step go; either way nothing of it shows while the first runs.
            await Runner.WhenStarted("a").WaitAsync(TimeSpan.FromSeconds(30));
            var running = (await executor.ReadAsync(runId)).Step("a");
            again = executor.ClaimAgainAsync(running.Id);
            await Task.WhenAny(again, Task.Delay(TimeSpan.FromSeconds(1)));
            var during = (await executor.ReadAsync(runId)).Step("a");
            during.Status.ShouldBe(PipelineStatus.Running);
            during.Attempts.ShouldHaveSingleItem().Status.ShouldBe(PipelineAttemptStatus.Running);
            DispatchedSteps().Count(s => s == "a").ShouldBe(1);
        }
        finally
        {
            release.TrySetResult();
        }

        await draining.WaitAsync(TimeSpan.FromSeconds(30));
        await again.WaitAsync(TimeSpan.FromSeconds(30));

        // The second claim, once let in, found the attempt closed and did nothing with it.
        var after = (await executor.ReadAsync(runId)).Step("a");
        after.Attempts.ShouldHaveSingleItem().Status.ShouldBe(PipelineAttemptStatus.Succeeded);
        DispatchedSteps().Count(s => s == "a").ShouldBe(1);

        // And claimed again once everything has ended.
        var before = await executor.ReadAsync(runId);
        before.Status.ShouldBe(PipelineStatus.Succeeded);
        var dispatched = Runner.Dispatched.Count;

        foreach (var step in before.Steps)
        {
            await executor.ClaimAgainAsync(step.Id);
        }

        (await executor.ReadAsync(runId)).ShouldBeEquivalentTo(before);
        Runner.Dispatched.Count.ShouldBe(dispatched);
    }

    [Theory]
    [InlineData("ok-result-but-exit-3", PipelineFailureSentences.StepFailed)]
    [InlineData("no-result", PipelineFailureSentences.ResultInvalid)]
    [InlineData("another-attempts-result", PipelineFailureSentences.ResultInvalid)]
    public async Task The_exit_code_and_the_result_are_both_believed_only_when_they_agree(string script, string code)
    {
        Runner.Scripts["a"] = script switch
        {
            "ok-result-but-exit-3" => InMemoryScripts.OkResultButExit(3),
            "no-result" => InMemoryScripts.NoResult(),
            _ => InMemoryScripts.ResultForAnotherAttempt(),
        };
        await using var executor = Executor();
        var runId = await executor.StartAsync(Commit);
        await executor.DrainAsync();

        var run = await executor.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.Step("a").ErrorCode.ShouldBe(code);
        run.Artefacts.ShouldNotContain(a => a.StepId == "a");
    }

    [Fact]
    public async Task A_link_among_the_inputs_is_refused_before_the_step_is_started()
    {
        var target = Path.Combine(root, "elsewhere.txt");
        File.WriteAllText(target, "invented");
        var planted = true;
        await using var executor = Executor(afterInputs: (stepId, folders) =>
        {
            if (stepId != "c")
            {
                return;
            }

            try
            {
                File.CreateSymbolicLink(Path.Combine(folders.Input, "left", "planted"), target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                planted = false;
            }
        });
        var runId = await executor.StartAsync(Commit);
        await executor.DrainAsync();
        Assert.SkipUnless(planted, "This platform cannot make a link without privilege.");

        var run = await executor.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.Step("c").ErrorCode.ShouldBe(PipelineFailureSentences.InputRefused);
        DispatchedSteps().ShouldNotContain("c");
    }

    [Fact]
    public async Task Log_chunks_are_gap_free_and_ordered_across_two_attempts_and_read_from_any_offset_without_repeats()
    {
        Runner.Scripts["a"] = InMemoryScripts.Transient(1, InMemoryScripts.Log(["line one\n", "line two, é\n"], InMemoryScripts.Succeed()));
        await using var executor = Executor();
        var runId = await executor.StartAsync(Commit);
        await executor.DrainAsync();

        var step = (await executor.ReadAsync(runId)).Step("a");
        step.Status.ShouldBe(PipelineStatus.Succeeded);
        step.Attempts.Select(a => a.Status).ShouldBe([PipelineAttemptStatus.Failed, PipelineAttemptStatus.Succeeded]);
        step.Attempts[0].ErrorCode.ShouldBe(CodeOfAnAttemptHandedBack("test.not_now"));

        var all = await executor.ReadLogAsync(step.Id, 0, 1000);
        all.Select(c => c.Attempt).ShouldBe(all.Select(c => c.Attempt).Order());
        all.Select(c => c.Attempt).Distinct().ShouldBe([1, 2]);
        long expected = 0;
        foreach (var chunk in all)
        {
            chunk.Offset.ShouldBe(expected);
            expected += Encoding.UTF8.GetByteCount(chunk.Content);
        }

        expected.ShouldBe(step.LogBytes);
        step.Attempts[1].LogOffset.ShouldBe(all.Where(c => c.Attempt == 1).Sum(c => Encoding.UTF8.GetByteCount(c.Content)));

        // Paging one chunk at a time from each next offset gives the whole log once.
        var paged = new StringBuilder();
        long offset = 0;
        while (await executor.ReadLogAsync(step.Id, offset, 1) is [var next])
        {
            paged.Append(next.Content);
            offset = next.Offset + Encoding.UTF8.GetByteCount(next.Content);
        }

        paged.ToString().ShouldBe(string.Concat(all.Select(c => c.Content)));
        paged.ToString().ShouldContain("attempt 1 could not start");
        paged.ToString().ShouldContain("line two, é");
    }

    [Theory]
    [InlineData("wrong-hash")]
    [InlineData("wrong-size")]
    [InlineData("missing")]
    public async Task An_artefact_that_is_not_what_the_result_says_fails_the_step_and_records_nothing(string how)
    {
        Runner.Scripts["a"] = InMemoryScripts.Misreport((call, outputs) =>
        [
            .. outputs.Select(o => how switch
            {
                "wrong-hash" => o with { Sha256 = new string('0', 64) },
                "wrong-size" => o with { SizeBytes = o.SizeBytes + 1 },
                _ => o with { Path = "not-written.txt" },
            }),
        ]);
        await using var executor = Executor();
        var runId = await executor.StartAsync(Commit);
        await executor.DrainAsync();

        var run = await executor.ReadAsync(runId);
        run.Step("a").Status.ShouldBe(PipelineStatus.Failed);
        run.Step("a").ErrorCode.ShouldBe(PipelineFailureSentences.ArtefactMismatch);
        run.Artefacts.ShouldNotContain(a => a.StepId == "a");
        run.Status.ShouldBe(PipelineStatus.Failed);
    }
}

/// <summary>The test's own step types: not in the real catalogue, and never planned by the real planner.</summary>
public static class ConformanceSteps
{
    public const string Placement = "worker:test";

    public const string BlobKind = "test.blob";

    /// <summary><c>test.make@1</c>: takes a snapshot, makes one file.</summary>
    public static IStepType Make { get; } = new ConformanceStepType("test.make", [new StepPort("source", ArtefactKinds.GitSnapshot)]);

    /// <summary><c>test.join@1</c>: takes two files, makes one.</summary>
    public static IStepType Join { get; } = new ConformanceStepType(
        "test.join", [new StepPort("left", BlobKind), new StepPort("right", BlobKind)]);

    /// <summary><c>test.isolated@1</c>: as <see cref="Make"/>, asking to be fenced off from other jobs.</summary>
    public static IStepType Isolated { get; } = new ConformanceStepType(
        "test.isolated",
        [new StepPort("source", ArtefactKinds.GitSnapshot)],
        new StepSandbox(StepSandbox.NoNetwork, StepSandbox.ReadOnlyInputs, StepSandbox.PerJob));

    public static IStepCatalogue Catalogue { get; } =
        new ListedStepCatalogue(PipelineSteps.Find(PipelineSteps.GitFetch)!, Make, Join, Isolated);

    private sealed class ConformanceStepType(string id, IReadOnlyList<StepPort> inputs, StepSandbox? sandbox = null) : IStepType
    {
        public string Id => id;

        public int Version => 1;

        public string DisplayName => id;

        public string Placement => ConformanceSteps.Placement;

        public IReadOnlyList<StepPort> Inputs => inputs;

        public IReadOnlyList<StepPort> Outputs { get; } = [new("out", BlobKind)];

        public string ParameterSchemaJson =>
            """{"type":"object","additionalProperties":false,"required":["step"],"properties":{"step":{"type":"string"}}}""";

        public string ResourceClass => StepResourceClasses.Small;

        public TimeSpan DefaultTimeout => TimeSpan.FromMinutes(5);

        public bool Cancellable => true;

        public bool Reusable => true;

        public bool ReuseIncludesToolVersion => false;

        public StepSandbox? Sandbox => sandbox;
    }
}

/// <summary>Plans of the conformance suite, made as a planner makes them: every member a second-format plan needs.</summary>
public static class ConformancePlans
{
    public static RunPlan Diamond(PipelineRun run) => DiamondOf(run, ConformanceSteps.Make);

    public static RunPlan DiamondWithPerJobStep(PipelineRun run) => DiamondOf(run, ConformanceSteps.Isolated);

    private static RunPlan DiamondOf(PipelineRun run, IStepType right)
    {
        var fetch = PipelineSteps.Find(PipelineSteps.GitFetch)!;
        return new RunPlan(
            RunPlan.CurrentSchema,
            new RunPlanIdentity(
                run.PipelineProjectId,
                run.Ref,
                run.CommitSha!,
                new string('d', 64),
                Id: run.Id,
                Kind: PipelineDefinition.TherionProjectKind,
                DefinitionSource: "project"),
            [
                Step("fetch", fetch, [], [], new Dictionary<string, object?> { ["ref"] = run.Ref, ["commit"] = run.CommitSha }),
                Step("a", ConformanceSteps.Make, ["fetch"], [new("source", "fetch", "source")]),
                Step("b", right, ["fetch"], [new("source", "fetch", "source")]),
                Step("c", ConformanceSteps.Join, ["a", "b"], [new("left", "a", "out"), new("right", "b", "out")]),
            ]);
    }

    public static RunPlanStep Step(
        string id, IStepType type, IReadOnlyList<string> dependsOn, IReadOnlyList<StepInputRef> inputs, Dictionary<string, object?>? parameters = null)
    {
        var element = JsonSerializer.SerializeToElement(parameters ?? new Dictionary<string, object?> { ["step"] = id });
        return new RunPlanStep(
            id,
            StepTypeName.Of(type),
            dependsOn,
            type.Placement,
            element,
            type.Sandbox,
            CanonicalJson.Hash(element),
            new StepRunnerSpec(type.Placement == StepPlacements.Api ? StepRunnerSpec.InProcess : StepRunnerSpec.Service, StepPlacements.CapabilityOf(type.Placement)),
            inputs,
            [.. type.Outputs.Select(p => new StepOutputSpec(p.Name, p.Kind, p.Many))],
            new StepResources(type.ResourceClass, (int)type.DefaultTimeout.TotalSeconds),
            type.Cancellable);
    }
}
