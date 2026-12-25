// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Surveys;
using SilexGis.TherionService;

namespace SilexGis.Api.Tests;

/// <summary>
/// The compiler service's path mode, in this process on a test server with a stand-in compiler: a
/// project the application made in the shared work directory is compiled in place, and what the
/// compile made reaches the application only through the answer folder the service fills once the
/// compile is settled. The projects are invented.
/// </summary>
public sealed class TherionServicePathModeTests
{
    private const string Config = "proba.thconfig";

    private const string Epoch = "1700000000";

    private static readonly (string Name, string Text)[] Project =
    [
        (Config, "source proba.th\nexport model -o \"out/proba.lox\"\nexport map -o proba-plan.pdf\n"),
        ("proba.th", "survey proba\nendsurvey\n"),
    ];

    /// <summary>The launcher at a Landlock version that fences TCP and signals, as path mode needs.</summary>
    private static readonly ConfinementFacts Launcher8 = ConfinementFacts.ByLauncher(new LauncherProbe(8));

    private static readonly IReadOnlyDictionary<string, string?> PathMode = new Dictionary<string, string?>
    {
        ["TherionService:PathMode"] = "true",
        ["TherionService:EndLeftoverProcesses"] = "true",
    };

    [Fact]
    public async Task A_project_is_compiled_in_place_and_answered_from_the_answer_folder_once_settled()
    {
        var ct = TestContext.Current.CancellationToken;
        var run = Run();
        string? compiledIn = null;
        var answerWhileCompiling = true;
        var progressWhileCompiling = false;
        TherionServiceHarness? harness = null;
        var compiler = new FakeSurveyCompiler
        {
            Confinement = Launcher8,
            WhileCompiling = r =>
            {
                compiledIn = r.ProjectDirectory;
                answerWhileCompiling = Directory.Exists(Answer(harness!, run));
                progressWhileCompiling = File.Exists(Path.Combine(harness!.PathDir, run, StepContract.ProgressFile));
            },
        };
        await using var service = await TherionServiceHarness.StartAsync(compiler, PathMode);
        harness = service;
        var answerAtSettling = true;
        service.Ending.OnCall = () => answerAtSettling = Directory.Exists(Answer(service, run));
        MakeProject(service, run, Project);

        using var response = await CompilePathAsync(service, run);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var result = JsonSerializer.Deserialize<SurveyCompilerServiceResult>(await response.Content.ReadAsStringAsync(ct), JsonSerializerOptions.Web)!;
        result.Succeeded.ShouldBeTrue();
        result.OutputFiles.ShouldBe(["out/proba.lox", "proba-plan.pdf"]);
        result.Dropped.ShouldBe(0);

        compiledIn.ShouldBe(Path.Combine(service.PathDir, run, "project"));
        compiler.LastRequest!.SourceDateEpoch.ShouldBe(long.Parse(Epoch, System.Globalization.CultureInfo.InvariantCulture));
        answerWhileCompiling.ShouldBeFalse();
        answerAtSettling.ShouldBeFalse();
        service.Ending.Calls.ShouldBe(1);
        progressWhileCompiling.ShouldBeTrue();

        var answer = Answer(service, run);
        File.ReadAllText(Path.Combine(answer, "files", "out", "proba.lox")).ShouldBe("invented out/proba.lox");
        File.ReadAllText(Path.Combine(answer, "files", "proba-plan.pdf")).ShouldBe("invented proba-plan.pdf");
        File.ReadAllText(Path.Combine(answer, "therion.log")).ShouldContain("writing out/proba.lox ... done");
        Directory.Exists(Path.Combine(service.PathDir, run, "project")).ShouldBeFalse();

        // Beside the project, never inside it, and in the shape the application reads.
        var progress = StepContract.ParseProgress(File.ReadAllText(Path.Combine(service.PathDir, run, StepContract.ProgressFile)));
        progress.ShouldNotBeNull().AttemptId.ShouldBe(Guid.ParseExact(run, "N"));

        // The last stage said, however soon after the one before it.
        progress.Fraction.ShouldBe(0.75);
        progress.Code.ShouldBe(StepProgressCodes.CompileWriting);

        // Compiled once: a second request for the same run has nothing to compile.
        using var again = await CompilePathAsync(service, run);
        again.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CodeAsync(again)).ShouldBe(SurveyCompilerServiceProtocol.RunMissingCode);
    }

    [Theory]
    [InlineData("setting")]
    [InlineData("landlock")]
    [InlineData("setpriv")]
    [InlineData("launcher-abi-3")]
    [InlineData("leftovers")]
    [InlineData("leftovers-launcher-abi-8")]
    public async Task Without_each_condition_of_path_mode_a_path_compile_is_refused_before_anything_runs(string missing)
    {
        // Landlock through setpriv says no version, and one below 4 lets a compile call this
        // service over TCP; the launcher alone, whatever its version, is no way to end what a
        // compile left before its answer is made.
        var confinement = missing switch
        {
            "landlock" => ConfinementFacts.Unconfined,
            "setpriv" => ConfinementFacts.BySetpriv,
            "launcher-abi-3" => ConfinementFacts.ByLauncher(new LauncherProbe(3)),
            _ => Launcher8,
        };
        var compiler = new FakeSurveyCompiler { Confinement = confinement, MeasuresResources = missing != "setpriv" };
        await using var service = await TherionServiceHarness.StartAsync(compiler, new Dictionary<string, string?>
        {
            ["TherionService:PathMode"] = missing == "setting" ? "false" : "true",
            ["TherionService:EndLeftoverProcesses"] = missing.StartsWith("leftovers", StringComparison.Ordinal) ? "false" : "true",
        });
        var run = Run();
        MakeProject(service, run, Project);

        using var response = await CompilePathAsync(service, run);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(response)).ShouldBe(SurveyCompilerServiceProtocol.PathModeOffCode);
        compiler.Calls.ShouldBe(0);
        Directory.Exists(Path.Combine(service.PathDir, run, "project")).ShouldBeTrue();
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    [InlineData(5, true)]
    [InlineData(6, true)]
    [InlineData(7, true)]
    public async Task Path_mode_is_offered_from_the_landlock_version_that_fences_tcp_and_only_with_leftovers_ended(int abi, bool offered)
    {
        var compiler = new FakeSurveyCompiler { Confinement = ConfinementFacts.ByLauncher(new LauncherProbe(abi)), MeasuresResources = true };
        var work = new TherionServiceOptions { PathMode = true, EndLeftoverProcesses = true };
        await using var service = await TherionServiceHarness.StartAsync(compiler, PathMode);
        var directory = service.App.Services.GetRequiredService<ServiceWorkDirectory>();

        TherionServiceHost.PathModeOffered(compiler, work, directory).ShouldBe(offered);
        TherionServiceHost.PathModeOffered(compiler, new TherionServiceOptions { PathMode = true }, directory).ShouldBeFalse();
        (await StatusAsync(service)).PathMode.ShouldBe(offered);
        if (!offered)
        {
            TherionServiceHost.PathModeRefusals(compiler, work, directory).ShouldHaveSingleItem().ShouldContain("TCP");
        }
    }

    [Fact]
    public async Task A_launcher_whose_landlock_fences_signals_is_no_way_to_end_what_a_compile_left_and_path_mode_is_not_offered_without_it()
    {
        var compiler = new FakeSurveyCompiler { Confinement = ConfinementFacts.ByLauncher(new LauncherProbe(6)), MeasuresResources = true };
        await using var service = await TherionServiceHarness.StartAsync(compiler, new Dictionary<string, string?>
        {
            ["TherionService:PathMode"] = "true",
            ["TherionService:EndLeftoverProcesses"] = "false",
        });

        var status = await StatusAsync(service);

        status.PathMode.ShouldBe(false);
        status.Launcher.ShouldBe(true);
        status.LandlockAbi.ShouldBe(6);
        service.Warnings().ShouldContain(w => w.Contains("Path mode was asked for and is not offered", StringComparison.Ordinal)
            && w.Contains("EndLeftoverProcesses is off", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ABCDEF0123456789ABCDEF0123456789")]
    [InlineData("0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdef0")]
    [InlineData("../0123456789abcdef0123456789abc")]
    [InlineData("")]
    public async Task A_run_that_is_not_32_lower_case_hexadecimal_digits_is_refused_on_both_routes(string run)
    {
        var compiler = new FakeSurveyCompiler { Confinement = Launcher8 };
        await using var service = await TherionServiceHarness.StartAsync(compiler, PathMode);

        using (var compile = await CompilePathAsync(service, run))
        {
            compile.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await CodeAsync(compile)).ShouldBe(SurveyCompilerServiceProtocol.RunInvalidCode);
        }

        using (var end = await EndAsync(service, run))
        {
            end.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await CodeAsync(end)).ShouldBe(SurveyCompilerServiceProtocol.RunInvalidCode);
        }

        compiler.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task A_configuration_or_a_time_that_cannot_be_used_is_refused_before_anything_runs()
    {
        var compiler = new FakeSurveyCompiler { Confinement = Launcher8 };
        await using var service = await TherionServiceHarness.StartAsync(compiler, PathMode);
        var run = Run();
        MakeProject(service, run, Project);

        using (var nested = await CompilePathAsync(service, run, config: "out/proba.thconfig"))
        {
            (await CodeAsync(nested)).ShouldBe("therion_service.config_invalid");
        }

        using (var noTime = await CompilePathAsync(service, run, epoch: null))
        {
            noTime.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await CodeAsync(noTime)).ShouldBe(SurveyCompilerServiceProtocol.EpochInvalidCode);
        }

        using (var early = await CompilePathAsync(service, run, epoch: "315532799"))
        {
            (await CodeAsync(early)).ShouldBe(SurveyCompilerServiceProtocol.EpochInvalidCode);
        }

        // Missing, and present only as a link: both are no configuration file. Looking for it is
        // looking into the project, so from then on the project is answered and deleted as after
        // any compile, and the application never reads it again.
        using (var missing = await CompilePathAsync(service, run, config: "other.thconfig"))
        {
            missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await CodeAsync(missing)).ShouldBe("therion_service.config_missing");
        }

        Directory.Exists(Path.Combine(service.PathDir, run, "project")).ShouldBeFalse();
        Directory.Exists(Answer(service, run)).ShouldBeTrue();

        var linkedRun = Run();
        MakeProject(service, linkedRun, Project);
        File.CreateSymbolicLink(Path.Combine(service.PathDir, linkedRun, "project", "linked.thconfig"), Config);
        using (var linked = await CompilePathAsync(service, linkedRun, config: "linked.thconfig"))
        {
            (await CodeAsync(linked)).ShouldBe("therion_service.config_missing");
        }

        compiler.Calls.ShouldBe(0);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("no-project")]
    [InlineData("run-link")]
    [InlineData("project-link")]
    [InlineData("answered")]
    public async Task A_run_whose_directory_or_project_is_missing_or_a_link_or_already_answered_is_refused(string kind)
    {
        var compiler = new FakeSurveyCompiler { Confinement = Launcher8 };
        await using var service = await TherionServiceHarness.StartAsync(compiler, PathMode);
        var run = Run();
        var outside = Path.Combine(TestScratch.Root, $"silexgis-test-pathmode-outside-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(outside, "project"));
        foreach (var (name, text) in Project)
        {
            File.WriteAllText(Path.Combine(outside, "project", name), text);
        }

        try
        {
            var directory = Path.Combine(service.PathDir, run);
            switch (kind)
            {
                case "no-project":
                    Directory.CreateDirectory(directory);
                    break;
                case "run-link":
                    File.CreateSymbolicLink(directory, outside);
                    break;
                case "project-link":
                    Directory.CreateDirectory(directory);
                    File.CreateSymbolicLink(Path.Combine(directory, "project"), Path.Combine(outside, "project"));
                    break;
                case "answered":
                    MakeProject(service, run, Project);
                    Directory.CreateDirectory(Path.Combine(directory, "answer"));
                    break;
            }

            using var response = await CompilePathAsync(service, run);

            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await CodeAsync(response)).ShouldBe(SurveyCompilerServiceProtocol.RunMissingCode);
            compiler.Calls.ShouldBe(0);
            File.Exists(Path.Combine(outside, "project", Config)).ShouldBeTrue();
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public async Task A_project_past_the_limit_is_refused_before_anything_runs()
    {
        var compiler = new FakeSurveyCompiler { Confinement = Launcher8 };
        await using var service = await TherionServiceHarness.StartAsync(compiler, new Dictionary<string, string?>(PathMode)
        {
            ["TherionService:MaxProjectBytes"] = "1048576",
        });
        var run = Run();
        MakeProject(service, run, [.. Project, ("big.th2", new string('x', 2 * 1024 * 1024))]);

        using var response = await CompilePathAsync(service, run);

        response.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        (await CodeAsync(response)).ShouldBe("therion_service.project_too_large");
        compiler.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task A_second_request_for_a_run_at_work_is_refused_as_busy()
    {
        var ct = TestContext.Current.CancellationToken;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var compiler = new FakeSurveyCompiler
        {
            Confinement = Launcher8,
            WhileCompiling = _ =>
            {
                entered.TrySetResult();
                gate.Task.Wait(TimeSpan.FromSeconds(30));
            },
        };
        await using var service = await TherionServiceHarness.StartAsync(compiler, PathMode);
        var run = Run();
        MakeProject(service, run, Project);

        var first = CompilePathAsync(service, run);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        using (var second = await CompilePathAsync(service, run))
        {
            second.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await CodeAsync(second)).ShouldBe(SurveyCompilerServiceProtocol.RunBusyCode);
        }

        gate.TrySetResult();
        using var answered = await first;
        answered.StatusCode.ShouldBe(HttpStatusCode.OK);
        compiler.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task An_output_that_is_a_link_a_fifo_or_behind_a_linked_folder_is_not_moved_and_is_counted()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Links and FIFOs are exercised on Linux.");
        }

        var ct = TestContext.Current.CancellationToken;
        var outside = Path.Combine(TestScratch.Root, $"silexgis-test-pathmode-outside-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.pdf"), "invented, outside the run");
        try
        {
            // The compile leaves, at the names its log gives: a link to a file outside, a FIFO, a
            // folder reached through a link, and an output of its own for the control.
            var compiler = new LeavingCompiler(project =>
            {
                File.CreateSymbolicLink(Path.Combine(project, "plan.pdf"), Path.Combine(outside, "secret.pdf"));
                MakeFifo(Path.Combine(project, "pipe.pdf"));
                Directory.CreateSymbolicLink(Path.Combine(project, "linked"), outside);
                File.WriteAllText(Path.Combine(project, "model.lox"), "invented model");
            }, ["plan.pdf", "pipe.pdf", "linked/secret.pdf", "model.lox", "../escape.pdf"]);
            await using var service = await TherionServiceHarness.StartAsync(compiler, PathMode);
            var run = Run();
            MakeProject(service, run, Project);

            using var response = await CompilePathAsync(service, run);

            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            var result = JsonSerializer.Deserialize<SurveyCompilerServiceResult>(await response.Content.ReadAsStringAsync(ct), JsonSerializerOptions.Web)!;
            result.OutputFiles.ShouldBe(["model.lox"]);
            result.Dropped.ShouldBe(4);
            var files = Path.Combine(Answer(service, run), "files");
            Directory.EnumerateFileSystemEntries(files, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(files, f)).ShouldBe(["model.lox"]);
            File.ReadAllText(Path.Combine(outside, "secret.pdf")).ShouldBe("invented, outside the run");
            Directory.Exists(Path.Combine(service.PathDir, run, "project")).ShouldBeFalse();
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("timeout")]
    public async Task After_a_compile_that_failed_or_ran_out_of_time_the_project_is_gone_too(string how)
    {
        var compiler = how == "failed"
            ? new LeavingCompiler(_ => { }, [], succeeded: false)
            : new LeavingCompiler(_ => throw new TimeoutException("invented"), []);
        await using var service = await TherionServiceHarness.StartAsync(compiler, PathMode);
        var run = Run();
        MakeProject(service, run, Project);

        using var response = await CompilePathAsync(service, run);

        response.StatusCode.ShouldBe(how == "failed" ? HttpStatusCode.OK : HttpStatusCode.GatewayTimeout);
        Directory.Exists(Path.Combine(service.PathDir, run, "project")).ShouldBeFalse();
        Directory.Exists(Answer(service, run)).ShouldBeTrue();
    }

    [Fact]
    public async Task Ending_a_compile_in_flight_stops_it_and_answers_after_its_project_is_gone()
    {
        var ct = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var compiler = new WaitingCompiler(entered);
        await using var service = await TherionServiceHarness.StartAsync(compiler, PathMode);
        var run = Run();
        MakeProject(service, run, Project);

        var compile = CompilePathAsync(service, run);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        using (var end = await EndAsync(service, run))
        {
            end.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await end.Content.ReadAsStringAsync(ct)).ShouldContain("\"ended\":true");
            Directory.Exists(Path.Combine(service.PathDir, run, "project")).ShouldBeFalse();
        }

        compiler.Stopped.ShouldBeTrue();
        using var stopped = await compile;
        stopped.StatusCode.ShouldNotBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Ending_a_run_never_compiled_or_never_made_answers_ended_and_a_compile_afterwards_finds_nothing()
    {
        var compiler = new FakeSurveyCompiler { Confinement = Launcher8 };
        await using var service = await TherionServiceHarness.StartAsync(compiler, PathMode);
        var run = Run();
        MakeProject(service, run, Project);

        using (var end = await EndAsync(service, run))
        {
            end.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        Directory.Exists(Path.Combine(service.PathDir, run, "project")).ShouldBeFalse();
        using (var nothing = await EndAsync(service, Run()))
        {
            nothing.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using var compile = await CompilePathAsync(service, run);
        (await CodeAsync(compile)).ShouldBe(SurveyCompilerServiceProtocol.RunMissingCode);
        compiler.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task The_size_watch_stops_a_compile_in_path_mode_that_grows_past_the_cap_and_its_project_is_gone()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("Landlock and the invented compiler are Linux's.");
        }

        var launcher = NativeLauncher.Path ?? "";
        if (launcher.Length == 0)
        {
            Assert.Skip("The launcher could not be built here, and path mode is offered only through it.");
        }

        var ct = TestContext.Current.CancellationToken;
        // Written from a pipe, not from /dev/zero: Landlock lets a compile read no device but /dev/null.
        var compiler = RunSizeWatchTests.Compiler(
            "i=0; while true; do i=$((i+1)); yes 0123456789abcdef | head -c 16777216 > \"big$i.bin\"; sleep 0.2; done",
            runCap: 64L * 1024 * 1024,
            timeoutSeconds: 120,
            landlock: true,
            launcherPath: launcher);
        if (compiler.Confinement is not { Mechanism: ConfinementFacts.Landlock, LandlockAbi: >= LauncherProbe.TcpAbi })
        {
            Assert.Skip("The launcher finds no Landlock that fences TCP here, so path mode is not offered.");
        }

        await using var service = await TherionServiceHarness.StartAsync(compiler, PathMode);
        var run = Run();
        MakeProject(service, run, Project);

        using var response = await CompilePathAsync(service, run);

        response.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        (await CodeAsync(response)).ShouldBe(SurveyCompilerServiceProtocol.RunTooLargeCode);
        Directory.Exists(Path.Combine(service.PathDir, run, "project")).ShouldBeFalse();
        Directory.Exists(Answer(service, run)).ShouldBeTrue();
        _ = ct;
    }

    private static string Run() => Guid.NewGuid().ToString("N");

    private static string Answer(TherionServiceHarness service, string run) => Path.Combine(service.PathDir, run, "answer");

    private static void MakeProject(TherionServiceHarness service, string run, IEnumerable<(string Name, string Text)> files)
    {
        var project = Path.Combine(service.PathDir, run, "project");
        Directory.CreateDirectory(project);
        foreach (var (name, text) in files)
        {
            File.WriteAllText(Path.Combine(project, name), text);
        }
    }

    private static async Task<HttpResponseMessage> CompilePathAsync(
        TherionServiceHarness service, string run, string config = Config, string? epoch = Epoch)
    {
        using var client = service.Client();
        return await client.PostAsync(
            $"{SurveyCompilerServiceProtocol.CompilePathPath}?{SurveyCompilerServiceProtocol.RunParameter}={Uri.EscapeDataString(run)}"
            + $"&{SurveyCompilerServiceProtocol.ConfigParameter}={Uri.EscapeDataString(config)}"
            + $"&{SurveyCompilerServiceProtocol.TimeoutParameter}=30"
            + (epoch is null ? "" : $"&{SurveyCompilerServiceProtocol.EpochParameter}={epoch}"),
            null);
    }

    private static async Task<HttpResponseMessage> EndAsync(TherionServiceHarness service, string run)
    {
        using var client = service.Client();
        return await client.PostAsync(
            $"{SurveyCompilerServiceProtocol.CompilePathEndPath}?{SurveyCompilerServiceProtocol.RunParameter}={Uri.EscapeDataString(run)}", null);
    }

    private static async Task<SurveyCompilerServiceStatus> StatusAsync(TherionServiceHarness service)
    {
        using var client = service.Client();
        var status = await System.Net.Http.Json.HttpClientJsonExtensions.GetFromJsonAsync<SurveyCompilerServiceStatus>(
            client, "/" + SurveyCompilerServiceProtocol.VersionPath, JsonSerializerOptions.Web, TestContext.Current.CancellationToken);
        return status.ShouldNotBeNull();
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static void MakeFifo(string path)
    {
        using var mkfifo = Process.Start(new ProcessStartInfo("mkfifo", [path]) { UseShellExecute = false })
            ?? throw new InvalidOperationException("mkfifo did not start.");
        mkfifo.WaitForExit(10_000).ShouldBeTrue();
        mkfifo.ExitCode.ShouldBe(0);
    }

    /// <summary>A Landlock-confined stand-in whose compile leaves what it is told to and names the outputs it is given.</summary>
    private sealed class LeavingCompiler(Action<string> leave, IReadOnlyList<string> named, bool succeeded = true) : ISurveyCompiler
    {
        public bool IsAvailable => true;

        public string? Version => "leaving 1.0";

        public ConfinementFacts? Confinement => Launcher8;

        public Task<SurveyCompileResult> CompileAsync(
            SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
        {
            leave(request.ProjectDirectory);
            return Task.FromResult(new SurveyCompileResult(succeeded, succeeded ? 0 : 1, "an invented log\n", named, "invented tail"));
        }
    }

    /// <summary>A Landlock-confined stand-in whose compile runs until it is stopped.</summary>
    private sealed class WaitingCompiler(TaskCompletionSource entered) : ISurveyCompiler
    {
        public bool Stopped { get; private set; }

        public bool IsAvailable => true;

        public string? Version => "waiting 1.0";

        public ConfinementFacts? Confinement => Launcher8;

        public async Task<SurveyCompileResult> CompileAsync(
            SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
        {
            entered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                Stopped = true;
                throw;
            }

            throw new InvalidOperationException("unreachable");
        }
    }
}
