// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The compile runner against a compiler that wants projects made in a shared place (path mode):
/// the project is made there, the outputs are taken from where the compiler moved them, and the
/// place is removed only once the compiler confirms the compile is over — never walked otherwise.
/// </summary>
public sealed partial class TherionCompileStepRunnerTests
{
    [Fact]
    public async Task In_path_mode_the_project_is_made_in_the_shared_place_and_the_outputs_are_taken_from_where_the_compiler_moved_them()
    {
        var compiler = new PlacingCompiler(Path.Combine(root, "shared"), new StandInCompiler()) { Confirms = true };
        var runner = Runner(compiler);

        var (outcome, folders) = await RunAsync(runner, ["lox", "plan-pdf"]);

        outcome.ExitCode.ShouldBe(StepExitCodes.Ok);
        var result = outcome.Result.ShouldNotBeNull();
        result.Status.ShouldBe(StepContract.StatusOk);
        compiler.CompiledIn.ShouldBe(compiler.ProjectPlaceFor(compiler.Attempt));
        result.Outputs.Count(o => o.Port == "outputs").ShouldBe(2);
        foreach (var output in result.Outputs.Where(o => o.Port == "outputs"))
        {
            File.ReadAllText(Path.Combine([folders.Output, .. output.Path.Split('/')])).ShouldStartWith("moved invented");
        }

        // Asked once, after the compile, and confirmed: the run's directory is gone.
        compiler.Released.ShouldBe(1);
        Directory.Exists(Path.Combine(root, "shared", "path", compiler.Attempt.ToString("N"))).ShouldBeFalse();
    }

    [Fact]
    public async Task In_path_mode_an_output_the_compiler_did_not_move_does_not_count_even_where_the_repository_has_a_file_at_its_name()
    {
        // The compile wrote the model only; the plan's name holds a file the repository brought,
        // which the compiler does not move — so the plan is missing, not produced.
        var plan = RepositoryScaffold.ExpectedOutputs(["plan-pdf"], 500).Single().RelativePath;
        var compiler = new PlacingCompiler(
            Path.Combine(root, "shared"),
            new StandInCompiler { LeaveOut = ["plan-pdf"], LogLine = $"writing {plan} ... done" })
        {
            Confirms = true,
        };

        var (outcome, _) = await RunAsync(Runner(compiler), ["lox", "plan-pdf"], extra: [(plan, "a file the repository brought")]);

        var result = outcome.Result.ShouldNotBeNull();
        result.Outputs.Where(o => o.Port == "outputs").Select(o => o.OutputId).ShouldBe(["lox"]);
        using var data = System.Text.Json.JsonDocument.Parse(result.Data!.Value.GetRawText());
        data.RootElement.GetProperty("missing").EnumerateArray().Select(e => e.GetString()).ShouldBe([plan]);
    }

    [Theory]
    [InlineData("succeeded")]
    [InlineData("failed")]
    [InlineData("timeout")]
    [InlineData("refused")]
    public async Task With_a_compiler_that_never_confirms_the_shared_place_is_left_whole_and_unwalked(string how)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("FIFOs are exercised on Linux.");
        }

        // The compiler leaves its project behind with a FIFO in it, which a walk that reads would
        // hang on; a runner that deletes or walks without the confirmation would remove or open it.
        var inner = how switch
        {
            "failed" => new StandInCompiler { LogSaysFailed = true, WritesNothing = true },
            "timeout" => new StandInCompiler { Throws = new TimeoutException() },
            _ => new StandInCompiler(),
        };
        var compiler = new PlacingCompiler(Path.Combine(root, "shared"), inner) { Confirms = false, LeavesProject = true };

        var (outcome, _) = how == "refused"
            ? await RunAsync(Runner(compiler), ["lox"], config: "source cave.th\nsystem \"touch /tmp/x\"\n")
            : await RunAsync(Runner(compiler), ["lox"]);

        outcome.ShouldNotBeNull();
        compiler.Released.ShouldBe(1);
        var run = Path.Combine(root, "shared", "path", compiler.Attempt.ToString("N"));
        Directory.Exists(run).ShouldBeTrue();
        if (how != "refused")
        {
            UntrustedFiles.EntryExists(Path.Combine(run, "project", "pipe")).ShouldBeTrue();
        }
    }

    [Fact]
    public async Task A_cancelled_compile_in_path_mode_asks_for_the_release_and_removes_the_place_only_when_confirmed()
    {
        foreach (var confirms in new[] { false, true })
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var compiler = new PlacingCompiler(Path.Combine(root, "shared-" + confirms), new StandInCompiler()) { Confirms = confirms, Waits = started };
            var runner = Runner(compiler);

            var (attempt, folders, execution) = await StartAsync(runner, ["lox"]);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await runner.CancelAsync(execution, CancellationToken.None);
            var outcome = await execution.Completion;

            outcome.Result.ShouldNotBeNull().Status.ShouldBe(StepContract.StatusCancelled);
            compiler.Released.ShouldBe(1);
            Directory.Exists(Path.Combine(root, "shared-" + confirms, "path", attempt.ToString("N"))).ShouldBe(!confirms);
            folders.ShouldNotBeNull();
        }
    }

    /// <summary>Dispatches a compile and hands back its execution without waiting for it.</summary>
    private async Task<(Guid Attempt, StepFolderPaths Folders, StepExecution Execution)> StartAsync(
        Infrastructure.Pipelines.Runners.TherionCompileStepRunner runner, IReadOnlyList<string> exports)
    {
        var attempt = Guid.NewGuid();
        var folders = StepFolders.Create(Path.Combine(root, "work"), attempt);
        var snapshot = Path.Combine(folders.Input, "source", "source.tar");
        Directory.CreateDirectory(Path.GetDirectoryName(snapshot)!);
        await using (var file = File.Create(snapshot))
        await using (var writer = new System.Formats.Tar.TarWriter(file, System.Formats.Tar.TarEntryFormat.Pax))
        {
            foreach (var (name, text) in new[] { ("thconfig", Config), ("cave.th", "survey invented\nendsurvey\n") })
            {
                await writer.WriteEntryAsync(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, name)
                {
                    DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)),
                });
            }
        }

        var parameters = System.Text.Json.JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["target"] = "main",
            ["thconfig"] = "thconfig",
            ["scale"] = 500,
            ["exports"] = exports,
            ["outputIds"] = new Dictionary<string, string>(),
        });
        var request = new StepRequest(
            StepContract.RequestSchema, attempt, Guid.NewGuid(), "compile.main", PipelineSteps.TherionCompile, 1, parameters,
            [new StepRequestInput("source", ArtefactKinds.GitSnapshot, "source.tar", "0", new FileInfo(snapshot).Length)],
            [], 600, null, Limits(), null);
        var execution = await runner.DispatchAsync(new StepInvocation(request, folders, new Lines(), new Progress<StepProgress>()), CancellationToken.None);
        return (attempt, folders, execution);
    }

    /// <summary>
    /// A compiler that wants projects made in a shared place and plays the compile service there:
    /// compiles through <paramref name="inner"/>, then moves what it wrote into <c>answer/files</c>,
    /// writes the log there and deletes the project — unless told to leave it, with a FIFO in it.
    /// </summary>
    private sealed class PlacingCompiler(string shared, StandInCompiler inner) : ISurveyCompiler
    {
        public bool Confirms { get; init; }

        public bool LeavesProject { get; init; }

        public TaskCompletionSource? Waits { get; init; }

        public Guid Attempt { get; private set; }

        public string? CompiledIn { get; private set; }

        public int Released { get; private set; }

        public bool IsAvailable => true;

        public bool Confined => true;

        public string? Version => StandInCompiler.Version1;

        public string? ProjectPlaceFor(Guid attemptId)
        {
            Attempt = attemptId;
            return Path.Combine(shared, "path", attemptId.ToString("N"), "project");
        }

        public Task<bool> ReleaseProjectPlaceAsync(Guid attemptId, CancellationToken ct)
        {
            attemptId.ShouldBe(Attempt);
            Released++;
            return Task.FromResult(Confirms);
        }

        public async Task<SurveyCompileResult> CompileAsync(SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
        {
            CompiledIn = request.ProjectDirectory;
            var project = request.ProjectDirectory;
            var run = Path.GetDirectoryName(project)!;
            if (LeavesProject)
            {
                MakeFifo(Path.Combine(project, "pipe"));
            }

            if (Waits is not null)
            {
                Waits.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }

            var compiled = await inner.CompileAsync(request, progress, ct);
            var files = Path.Combine(run, "answer", "files");
            Directory.CreateDirectory(files);
            File.WriteAllText(Path.Combine(run, "answer", "therion.log"), compiled.LogText);
            foreach (var output in compiled.OutputFiles)
            {
                var target = Path.Combine([files, .. output.Split('/')]);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllText(target, "moved " + File.ReadAllText(Path.Combine([project, .. output.Split('/')])));
            }

            if (!LeavesProject)
            {
                Directory.Delete(project, recursive: true);
            }

            return compiled with { OutputRoot = files };
        }
    }
}
