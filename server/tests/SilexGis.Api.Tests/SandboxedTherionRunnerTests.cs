// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using Shouldly;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// A stopped compile: the stop is answered only once nothing of the run still works in the project,
/// since whoever catches it reads or deletes the project next. The compiler is a shell script in
/// Therion's place, run without the sandbox so that a process it leaves behind outlives the run's
/// own processes.
/// </summary>
public sealed class SandboxedTherionRunnerTests : IDisposable
{
    private const string Config = "proba.thconfig";

    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-sandboxedrunner-{Guid.NewGuid():N}");
    private readonly string project;

    public SandboxedTherionRunnerTests()
    {
        project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        File.WriteAllText(Path.Combine(project, Config), "source proba.th\n");
    }

    public void Dispose() => UntrustedFiles.DeleteTree(root);

    [Fact]
    public async Task A_stopped_run_is_answered_only_once_what_it_left_working_in_the_project_has_ended()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("Processes are looked for through /proc.");
        }

        // The background sleep is started in a session of its own from a subshell that ends at
        // once, so it belongs to no process or process group of the run when the run is killed; it
        // works in the project for two seconds more. The run's own long sleep is started before
        // the run says it has started, so the stop never lands between the two and leaves that
        // sleep outside the process tree the stop ends.
        var program = Program(
            "cd \"$(dirname \"$1\")\"",
            "( setsid sleep 2 & )",
            "sleep 60 &",
            "touch started",
            "wait");
        var runner = new SandboxedTherionRunner(program, bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true });
        using var stop = new CancellationTokenSource();
        var stopped = Stopwatch.StartNew();
        var watcher = Task.Run(async () =>
        {
            while (!File.Exists(Path.Combine(project, "started")))
            {
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }

            stopped.Restart();
            await stop.CancelAsync();
        }, TestContext.Current.CancellationToken);

        await Should.ThrowAsync<OperationCanceledException>(
            runner.RunAsync(project, Config, TimeSpan.FromSeconds(60), CompileEpoch.Floor, _ => { }, stop.Token));
        await watcher;

        SandboxedTherionRunner.ProcessesIn(project).ShouldBeEmpty();
        stopped.Elapsed.ShouldBeGreaterThan(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task The_wait_for_a_projects_processes_gives_up_at_its_limit()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("Processes are looked for through /proc.");
        }

        using var sleeper = Process.Start(new ProcessStartInfo("sleep", "30") { WorkingDirectory = project })!;
        try
        {
            SandboxedTherionRunner.ProcessesIn(project).ShouldContain(sleeper.Id);
            (await SandboxedTherionRunner.WaitForProcessesToEndAsync(project, TimeSpan.FromMilliseconds(300))).ShouldBeFalse();
        }
        finally
        {
            sleeper.Kill();
            await sleeper.WaitForExitAsync(TestContext.Current.CancellationToken);
        }

        (await SandboxedTherionRunner.WaitForProcessesToEndAsync(project, TimeSpan.FromSeconds(5))).ShouldBeTrue();
    }

    [Fact]
    public async Task A_stopped_runs_leftover_still_in_this_session_is_ended_rather_than_waited_for()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("Processes are looked for through /proc.");
        }

        // Started from here, the sleep is in this process's session, as a run's own processes are
        // even once the tree they were started in has been cut and they were handed to init.
        using var sleeper = Process.Start(new ProcessStartInfo("sleep", "30") { WorkingDirectory = project })!;
        try
        {
            (await SandboxedTherionRunner.WaitForProcessesToEndAsync(project, TimeSpan.FromSeconds(10), endThoseOfThisSession: true)).ShouldBeTrue();
            sleeper.WaitForExit(TimeSpan.FromSeconds(5)).ShouldBeTrue();
        }
        finally
        {
            if (!sleeper.HasExited)
            {
                sleeper.Kill();
            }
        }
    }

    [Fact]
    public async Task A_project_that_brings_its_own_scratch_folder_with_something_in_it_is_refused_before_anything_runs()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The stand-in compiler is a shell script.");
        }

        var settings = Directory.CreateDirectory(Path.Combine(project, SandboxedTherionRunner.ScratchDirectoryName, ".therion")).FullName;
        File.WriteAllText(Path.Combine(settings, "therion.ini"), "mpost-path \"/nowhere/mpost\"\n");
        var runner = new SandboxedTherionRunner(
            Program("touch \"$(dirname \"$1\")/ran\""), bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true });

        var refused = await Should.ThrowAsync<SurveyPipelineException>(
            runner.RunAsync(project, Config, TimeSpan.FromSeconds(60), CompileEpoch.Floor, _ => { }, TestContext.Current.CancellationToken));

        refused.Code.ShouldBe(SurveyPipelineFailures.SourceInvalid);
        File.Exists(Path.Combine(project, "ran")).ShouldBeFalse();
    }

    [Fact]
    public async Task An_empty_scratch_folder_is_the_runs_own_and_the_run_goes_on()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The stand-in compiler is a shell script.");
        }

        Directory.CreateDirectory(Path.Combine(project, SandboxedTherionRunner.ScratchDirectoryName));
        var runner = new SandboxedTherionRunner(
            Program("touch \"$(dirname \"$1\")/ran\""), bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true });

        var run = await runner.RunAsync(project, Config, TimeSpan.FromSeconds(60), CompileEpoch.Floor, _ => { }, TestContext.Current.CancellationToken);

        run.ExitCode.ShouldBe(0);
        File.Exists(Path.Combine(project, "ran")).ShouldBeTrue();
    }

    [Fact]
    public void Inside_bubblewrap_the_compiles_time_is_one_of_the_sandboxs_own_settings()
    {
        var start = new SandboxedTherionRunner("/usr/bin/therion", "/usr/bin/bwrap", new SurveyCompilerOptions())
            .Wrap(Therion(), project, Path.Combine(project, SandboxedTherionRunner.ScratchDirectoryName), TimeSpan.FromMinutes(1), Epoch);
        List<string> command = [start.FileName, .. start.ArgumentList];

        var setenv = command.Select((argument, at) => (argument, at)).Where(a => a.argument == "--setenv").Select(a => command[a.at + 1]).ToList();
        setenv.ShouldContain("SOURCE_DATE_EPOCH");
        command[command.IndexOf("SOURCE_DATE_EPOCH") + 1].ShouldBe("1700000000");
        // Set before the sandbox starts the compiler, so the compiler and all it runs have it.
        command.IndexOf("SOURCE_DATE_EPOCH").ShouldBeLessThan(command.IndexOf("--chdir"));
    }

    [Fact]
    public void Without_bubblewrap_the_compiles_time_is_in_its_environment_and_nothing_else_of_the_servers_is()
    {
        var setting = $"SILEXGIS_RUNNER_PROBE_{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable(setting, "invented");
        try
        {
            var scratch = Path.Combine(project, SandboxedTherionRunner.ScratchDirectoryName);
            var start = new SandboxedTherionRunner("/usr/bin/therion", bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true })
                .Wrap(Therion(), project, scratch, TimeSpan.FromMinutes(1), Epoch);

            start.Environment["SOURCE_DATE_EPOCH"].ShouldBe("1700000000");
            start.Environment.Keys.ShouldNotContain(setting);
            if (!OperatingSystem.IsWindows())
            {
                start.Environment.Keys.ShouldBe(["PATH", "LANG", "HOME", "TMPDIR", "TEXMFVAR", "SOURCE_DATE_EPOCH"], ignoreOrder: true);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(setting, null);
        }
    }

    [Fact]
    public void A_path_inside_the_project_is_given_relative_to_it_and_nothing_else_is_changed()
    {
        var sibling = project + "x";
        var outside = Path.Combine(root, "elsewhere", "a.th");
        var inside = Path.Combine(project, "sub", "a.thconfig");
        var log = Path.Combine(project, "therion.log");

        var given = SandboxedTherionRunner.RelativeArguments(
            ["-q", "-l", log, inside, project, sibling, Path.Combine(sibling, "b.th"), outside], project).ToList();

        given.ShouldBe(["-q", "-l", "therion.log", Path.Combine("sub", "a.thconfig"), project, sibling, Path.Combine(sibling, "b.th"), outside]);

        // And in the command the wrappers build: the configuration and the log, relative.
        var start = new SandboxedTherionRunner("/usr/bin/therion", "/usr/bin/bwrap", new SurveyCompilerOptions())
            .Wrap(Therion("-q", "-l", log, Path.Combine(project, Config)), project, Path.Combine(project, ".tmp"), TimeSpan.FromMinutes(1), Epoch);
        List<string> command = [.. start.ArgumentList];
        command[^4..].ShouldBe(["-q", "-l", "therion.log", Config]);

        // A file whose name starts with a dash is still named as a file, never read as an option.
        SandboxedTherionRunner.RelativeArguments([Path.Combine(project, "-d.thconfig")], project)
            .ShouldBe(["." + Path.DirectorySeparatorChar + "-d.thconfig"]);
    }

    [Fact]
    public async Task A_projects_therion_ini_reaches_the_compiler_with_only_its_safe_lines_and_says_how_many_went()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The stand-in compiler is a shell script.");
        }

        // The name Therion opens, and another spelling a file system that ignores case would open too.
        File.WriteAllText(
            Path.Combine(project, TherionIni.FileName),
            "encoding-default utf-8\nmpost-path \"/nowhere/invented-mpost\"\n# a comment\npdftex-path /nowhere/invented-pdftex\n");
        File.WriteAllText(Path.Combine(project, "THERION.INI"), "tmp-remove \"rm -rf /nowhere\"\n");
        var runner = new SandboxedTherionRunner(
            Program("cat therion.ini THERION.INI > \"$(dirname \"$1\")/ini-seen\""), bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true });

        var run = await runner.RunAsync(project, Config, TimeSpan.FromSeconds(60), Epoch, _ => { }, TestContext.Current.CancellationToken);

        run.ExitCode.ShouldBe(0);
        run.IniLinesDropped.ShouldBe(3);
        var seen = File.ReadAllText(Path.Combine(project, "ini-seen"));
        seen.ShouldContain("encoding-default utf-8");
        seen.ShouldContain("# a comment");
        seen.ShouldNotContain("nowhere");
    }

    [Fact]
    public void With_the_launcher_it_is_the_outermost_program_and_neither_prlimit_nor_timeout_is_started()
    {
        var report = CompileLauncher.NewReportPath();
        var scratch = Path.Combine(project, SandboxedTherionRunner.ScratchDirectoryName);
        var launcher = new FoundLauncher("/usr/local/bin/silexgis-compile-launch", new LauncherProbe(8));

        var confined = new SandboxedTherionRunner(
                "/usr/bin/therion", bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true }, launcher: new Lazy<FoundLauncher?>(launcher))
            .Wrap(Therion(), project, scratch, TimeSpan.FromSeconds(600), Epoch, reportPath: report);
        List<string> command = [confined.FileName, .. confined.ArgumentList];

        command[0].ShouldBe(launcher.Path);
        command.ShouldNotContain(c => c.EndsWith("/prlimit", StringComparison.Ordinal) || c.EndsWith("/timeout", StringComparison.Ordinal));
        command.ShouldNotContain(c => c.EndsWith("/setpriv", StringComparison.Ordinal));
        command[command.IndexOf("--confine") + 1].ShouldBe("landlock");
        command[command.IndexOf("--timeout") + 1].ShouldBe("600");
        command[command.IndexOf("--report") + 1].ShouldBe(report);
        report.ShouldNotStartWith(project);
        command[command.IndexOf("--") + 1].ShouldBe("/usr/bin/therion");
        confined.Environment["SOURCE_DATE_EPOCH"].ShouldBe("1700000000");

        // Under bubblewrap the launcher confines nothing itself and bubblewrap follows it.
        var sandboxed = new SandboxedTherionRunner(
                "/usr/bin/therion", "/usr/bin/bwrap", new SurveyCompilerOptions(), launcher: new Lazy<FoundLauncher?>(launcher))
            .Wrap(Therion(), project, scratch, TimeSpan.FromSeconds(600), Epoch, reportPath: report);
        List<string> wrapped = [sandboxed.FileName, .. sandboxed.ArgumentList];
        wrapped[0].ShouldBe(launcher.Path);
        wrapped[wrapped.IndexOf("--confine") + 1].ShouldBe("none");
        wrapped[wrapped.IndexOf("--") + 1].ShouldBe("/usr/bin/bwrap");
        wrapped.ShouldNotContain(c => c.EndsWith("/prlimit", StringComparison.Ordinal) || c.EndsWith("/timeout", StringComparison.Ordinal));
    }

    [Fact]
    public void With_a_launcher_that_finds_no_landlock_and_no_bubblewrap_nothing_is_said_to_confine_the_run()
    {
        var runner = new SandboxedTherionRunner(
            "/usr/bin/therion", bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true },
            new Lazy<string?>("/usr/bin/setpriv"), new Lazy<FoundLauncher?>(new FoundLauncher("/l", new LauncherProbe(0))));

        runner.Confinement.Mechanism.ShouldBe(ConfinementFacts.None);
        new SandboxedTherionRunner(
                "/usr/bin/therion", bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true },
                launcher: new Lazy<FoundLauncher?>(new FoundLauncher("/l", new LauncherProbe(6))))
            .Confinement.ShouldSatisfyAllConditions(
                c => c.Mechanism.ShouldBe(ConfinementFacts.Landlock),
                c => c.LandlockAbi.ShouldBe(6),
                c => c.Scopes.ShouldContain("signal"));
    }

    [Fact]
    public async Task With_the_launcher_a_stop_is_its_stop_file_and_the_compile_is_not_killed_from_here_while_it_ends_it_in_time()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("The stand-in launcher is a shell script and processes are looked for through /proc.");
        }

        var runner = new SandboxedTherionRunner(
            Program("touch started", "exec sleep 60"), bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true },
            launcher: StandInLauncher(StandIn.Obedient))
        {
            StopGrace = TimeSpan.FromSeconds(20),
        };
        using var stop = new CancellationTokenSource();
        var clock = Stopwatch.StartNew();
        var watcher = StopOnceStartedAsync(stop);

        var stopped = await StoppedAsync(
            runner.RunAsync(project, Config, TimeSpan.FromSeconds(60), CompileEpoch.Floor, _ => { }, stop.Token));
        await watcher;

        // The launcher wrote its report, which it could not have done had it been killed; and the
        // exit code here is its own (128 + SIGTERM), which the library sees only when it waited for
        // the launcher to end rather than being stopped itself.
        stopped.Run.Launched.ShouldBeTrue();
        stopped.Run.ExitCode.ShouldBe(143);
        var report = stopped.Run.Resources.ShouldNotBeNull();
        report.Source.ShouldBe(StepResourceSummary.SourceWait4);
        report.KilledBy.ShouldBe(StepResourceSummary.KilledByCancel);
        report.ExitCode.ShouldBe(stopped.Run.ExitCode);
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(15));
        SandboxedTherionRunner.ProcessesIn(project).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_launcher_that_ignores_its_stop_file_is_killed_after_the_grace_and_the_run_says_it_left_no_report()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("The stand-in launcher is a shell script and processes are looked for through /proc.");
        }

        var runner = new SandboxedTherionRunner(
            Program("touch started", "exec sleep 60"), bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true },
            launcher: StandInLauncher(StandIn.Deaf))
        {
            StopGrace = TimeSpan.FromSeconds(1),
        };
        using var stop = new CancellationTokenSource();
        var watcher = StopOnceStartedAsync(stop);
        var clock = Stopwatch.StartNew();

        var stopped = await StoppedAsync(
            runner.RunAsync(project, Config, TimeSpan.FromSeconds(60), CompileEpoch.Floor, _ => { }, stop.Token));
        await watcher;

        stopped.Run.Launched.ShouldBeTrue();
        stopped.Run.Resources!.Source.ShouldBe(StepResourceSummary.SourceRunner);
        stopped.Run.Resources.KilledBy.ShouldBe(StepResourceSummary.KilledByCancel);
        clock.Elapsed.ShouldBeGreaterThan(TimeSpan.FromSeconds(1));
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(30));
        SandboxedTherionRunner.ProcessesIn(project).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_launcher_deaf_to_its_stop_and_to_sigterm_is_ended_with_its_whole_tree_and_the_run_is_settled()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("The stand-in launcher is a shell script and processes are looked for through /proc.");
        }

        // The grandchild leaves the compile's session and its project, and ignores SIGTERM: only an
        // ending by ancestry, while the launcher still holds it as a descendant, can find it.
        var runner = new SandboxedTherionRunner(
            Program(
                "cd \"$(dirname \"$1\")\"",
                "setsid sh -c 'trap \"\" TERM; cd /; exec sleep 300' >/dev/null 2>&1 </dev/null &",
                "echo $! > grandchild",
                "touch started",
                "exec sleep 60"),
            bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true },
            launcher: StandInLauncher(StandIn.DeafToTerm))
        {
            StopGrace = TimeSpan.FromSeconds(1),
            LauncherTermWait = TimeSpan.FromSeconds(1),
        };
        using var stop = new CancellationTokenSource();
        var watcher = StopOnceStartedAsync(stop);
        var clock = Stopwatch.StartNew();

        var stopped = await StoppedAsync(
            runner.RunAsync(project, Config, TimeSpan.FromSeconds(60), CompileEpoch.Floor, _ => { }, stop.Token));
        await watcher;

        var grandchild = int.Parse(File.ReadAllText(Path.Combine(project, "grandchild")).Trim(), System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            Running(grandchild).ShouldBeFalse();
            stopped.Run.Unsettled.ShouldBeFalse();
            clock.Elapsed.ShouldBeGreaterThan(TimeSpan.FromSeconds(2));
            clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(30));
        }
        finally
        {
            ProcessSignals.Send(grandchild, ProcessSignals.SigKill);
        }
    }

    [Fact]
    public async Task A_launched_run_without_a_clean_report_that_left_a_process_beyond_reach_is_unsettled_and_refused_without_a_settling()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("The stand-in launcher is a shell script and processes are looked for through /proc.");
        }

        // The compile ends at once and leaves a process in a session of its own, outside its
        // project, handed to init: no report says nothing was left, and no look from here finds it.
        var program = Program(
            "cd \"$(dirname \"$1\")\"",
            "setsid sh -c 'cd /; exec sleep 300' >/dev/null 2>&1 </dev/null &",
            "echo $! >> escaped");
        var settledRun = (TherionRun?)null;
        var options = Microsoft.Extensions.Options.Options.Create(new SurveyCompilerOptions
        {
            Mode = SurveyCompilerOptions.ModeLocal,
            TherionPath = program,
            BwrapPath = Path.Combine(root, "no-bwrap-here"),
            AllowUnsandboxed = true,
            LauncherPath = StandInLauncherPath(StandIn.Deaf),
        });
        var compiler = new LocalSurveyCompiler(options, NullLogger<LocalSurveyCompiler>.Instance);
        var compilerWithSettling = new LocalSurveyCompiler(
            options,
            NullLogger<LocalSurveyCompiler>.Instance,
            (run, _) =>
            {
                settledRun = run;
                return Task.CompletedTask;
            });
        var runner = new SandboxedTherionRunner(
            program, bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true }, launcher: StandInLauncher(StandIn.Deaf));
        try
        {
            var run = await runner.RunAsync(project, Config, TimeSpan.FromSeconds(60), CompileEpoch.Floor, _ => { }, TestContext.Current.CancellationToken);

            run.Launched.ShouldBeTrue();
            run.Unsettled.ShouldBeTrue();

            // A compiler with no settling of its own refuses such a run; one with a settling hands
            // it over as unsettled, for the settling to end what is left or refuse it.
            await Should.ThrowAsync<SurveyCompileUnsettledException>(compiler.CompileAsync(
                new SurveyCompileRequest(project, Config, TimeSpan.FromSeconds(30), CompileEpoch.Floor),
                new Progress<SurveyCompileProgress>(),
                TestContext.Current.CancellationToken));
            await compilerWithSettling.CompileAsync(
                new SurveyCompileRequest(project, Config, TimeSpan.FromSeconds(30), CompileEpoch.Floor),
                new Progress<SurveyCompileProgress>(),
                TestContext.Current.CancellationToken);
            settledRun.ShouldNotBeNull().Unsettled.ShouldBeTrue();
        }
        finally
        {
            // Each compile left one, and nothing here ended it.
            var escaped = Path.Combine(project, "escaped");
            foreach (var line in File.Exists(escaped) ? File.ReadAllLines(escaped) : [])
            {
                ProcessSignals.Send(int.Parse(line.Trim(), System.Globalization.CultureInfo.InvariantCulture), ProcessSignals.SigKill);
            }
        }
    }

    /// <summary>Whether <paramref name="pid"/> is a process that is not a zombie.</summary>
    private static bool Running(int pid) => ProcessSignals.StateOf(pid) is { } state && state != 'Z' && state != 'X';

    [Fact]
    public async Task A_launcher_that_lets_its_deadline_pass_is_ended_by_the_runners_net_as_a_timeout()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("The stand-in launcher is a shell script and processes are looked for through /proc.");
        }

        var runner = new SandboxedTherionRunner(
            Program("exec sleep 60"), bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true },
            launcher: StandInLauncher(StandIn.Deaf))
        {
            LauncherNet = TimeSpan.FromSeconds(1),
        };
        var clock = Stopwatch.StartNew();

        var run = await runner.RunAsync(project, Config, TimeSpan.FromSeconds(1), CompileEpoch.Floor, _ => { }, TestContext.Current.CancellationToken);

        run.TimedOut.ShouldBeTrue();
        run.ExitCode.ShouldBe(StepExitCodes.TimedOut);
        run.LogPath.ShouldBeNull();
        run.Resources!.Source.ShouldBe(StepResourceSummary.SourceRunner);
        run.Resources.KilledBy.ShouldBe(StepResourceSummary.KilledByTimeout);
        clock.Elapsed.ShouldBeGreaterThan(TimeSpan.FromSeconds(2));
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(30));
        SandboxedTherionRunner.ProcessesIn(project).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_compile_the_launcher_saw_through_comes_back_with_its_report_and_the_exit_code_this_side_saw()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("The stand-in launcher is a shell script.");
        }

        var runner = new SandboxedTherionRunner(
            Program("exit 3"), bwrapPath: null, new SurveyCompilerOptions { AllowUnsandboxed = true },
            launcher: StandInLauncher(StandIn.Obedient));

        var run = await runner.RunAsync(project, Config, TimeSpan.FromSeconds(60), CompileEpoch.Floor, _ => { }, TestContext.Current.CancellationToken);

        run.ExitCode.ShouldBe(3);
        run.TimedOut.ShouldBeFalse();
        run.Confinement!.LandlockAbi.ShouldBe(8);
        var report = run.Resources.ShouldNotBeNull();
        report.Source.ShouldBe(StepResourceSummary.SourceWait4);
        report.ExitCode.ShouldBe(3);
        report.KilledBy.ShouldBeNull();
        report.LeftoversRemaining.ShouldBe(0);

        // Where the launcher was told to write its report: never in the project, where the compile
        // could have laid a link or a report of its own at that name beforehand.
        var given = Path.GetFullPath(File.ReadAllText(Path.Combine(root, "launcher-" + StandIn.Obedient, "given-report")));
        given.StartsWith(Path.GetFullPath(project) + Path.DirectorySeparatorChar, StringComparison.Ordinal).ShouldBeFalse();
        Path.GetDirectoryName(given).ShouldBe(CompileLauncher.ReportDirectory);
        File.Exists(given).ShouldBeFalse();
    }

    [Fact]
    public async Task The_launchers_deadline_reaches_the_caller_as_a_timeout_once_the_run_it_ended_is_settled()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("The stand-in launcher is a shell script.");
        }

        var launcher = StandInLauncherPath(StandIn.TimesOut);
        TherionRun? settled = null;
        var compiler = new LocalSurveyCompiler(
            Microsoft.Extensions.Options.Options.Create(new SurveyCompilerOptions
            {
                Mode = SurveyCompilerOptions.ModeLocal,
                TherionPath = Program("exec sleep 60"),
                BwrapPath = Path.Combine(root, "no-bwrap-here"),
                AllowUnsandboxed = true,
                LauncherPath = launcher,
            }),
            NullLogger<LocalSurveyCompiler>.Instance,
            (run, _) =>
            {
                settled = run;
                return Task.CompletedTask;
            });

        compiler.MeasuresResources.ShouldBeTrue();
        compiler.IsolatesCompiles.ShouldBeTrue();
        var stopped = await Should.ThrowAsync<SurveyCompileTimeoutException>(compiler.CompileAsync(
            new SurveyCompileRequest(project, Config, TimeSpan.FromSeconds(30), CompileEpoch.Floor),
            new Progress<SurveyCompileProgress>(),
            TestContext.Current.CancellationToken));

        settled.ShouldNotBeNull().TimedOut.ShouldBeTrue();
        settled.Resources!.Source.ShouldBe(StepResourceSummary.SourceWait4);

        // What the launcher measured goes with the timeout, rather than being lost with the run.
        stopped.Resources.ShouldBeSameAs(settled.Resources);
    }

    /// <summary>
    /// The stop a run answered with. Shouldly's own assertion cannot be used: a task ended by an
    /// <see cref="OperationCanceledException"/> is a cancelled task, and Shouldly hands back a
    /// <see cref="TaskCanceledException"/> of its own for it rather than the exception thrown.
    /// </summary>
    private static async Task<TherionRunStoppedException> StoppedAsync(Task<TherionRun> run)
    {
        try
        {
            await run;
        }
        catch (TherionRunStoppedException stopped)
        {
            return stopped;
        }

        throw new ShouldAssertException("The run was expected to answer that it was stopped, and ended ordinarily.");
    }

    private Task StopOnceStartedAsync(CancellationTokenSource stop) => Task.Run(async () =>
    {
        while (!File.Exists(Path.Combine(project, "started")))
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        await stop.CancelAsync();
    }, TestContext.Current.CancellationToken);

    private enum StandIn
    {
        /// <summary>Runs the program, watches its stop file, and reports.</summary>
        Obedient,

        /// <summary>Runs the program and heeds nothing: no stop file, no deadline, no report.</summary>
        Deaf,

        /// <summary>Reports at once that its deadline ended the program.</summary>
        TimesOut,

        /// <summary>Runs the program, ignoring SIGTERM, its stop file and its deadline; reports nothing.</summary>
        DeafToTerm,
    }

    private Lazy<FoundLauncher?> StandInLauncher(StandIn kind) =>
        new(new FoundLauncher(StandInLauncherPath(kind), new LauncherProbe(8)));

    /// <summary>
    /// A shell script in the launcher's place, answering its probe as a launcher on a kernel with
    /// Landlock 8 would and reading the arguments the runner gives it; it confines nothing.
    /// </summary>
    private string StandInLauncherPath(StandIn kind)
    {
        const string Report =
            "printf '{\"schema\":\"silexgis/step-resources@1\",\"source\":\"wait4\",\"started\":true,\"killedBy\":%s,"
            + "\"leftoverProcesses\":0,\"leftoversRemaining\":0,\"exitCode\":%s,"
            + "\"confinement\":{\"mechanism\":\"landlock\",\"abi\":8,\"scopes\":[\"signal\",\"abstract-unix-socket\",\"tcp\"]}}' \"$1\" \"$2\" > \"$report.part\" && mv \"$report.part\" \"$report\"";
        string[] body = kind switch
        {
            StandIn.Obedient =>
            [
                "\"$@\" &",
                "child=$!",
                "while kill -0 $child 2>/dev/null; do",
                "  if [ -e \"$stop\" ]; then kill -TERM $child; wait $child; report_ '\"cancelled\"' 143; exit 143; fi",
                "  sleep 0.1",
                "done",
                "wait $child; code=$?",
                "report_ null $code",
                "exit $code",
            ],
            StandIn.Deaf => ["\"$@\"", "exit $?"],
            StandIn.DeafToTerm => ["trap '' TERM", "\"$@\"", "exit $?"],
            _ => ["report_ '\"timeout\"' 124", "exit 124"],
        };
        var directory = Directory.CreateDirectory(Path.Combine(root, "launcher-" + kind)).FullName;
        var path = Path.Combine(directory, CompileLauncher.ProgramName);
        File.WriteAllText(path, string.Join('\n',
        [
            "#!/bin/sh",
            "if [ \"$1\" = probe ]; then echo '{\"launcher\":1,\"landlockAbi\":8}'; exit 0; fi",
            "report=; stop=",
            "while [ $# -gt 0 ]; do",
            "  case \"$1\" in",
            "    --report) report=$2; shift 2 ;;",
            "    --stop-file) stop=$2; shift 2 ;;",
            "    --) shift; break ;;",
            "    *) shift ;;",
            "  esac",
            "done",
            "printf '%s' \"$report\" > \"$(dirname \"$0\")/given-report\"",
            $"report_() {{ {Report}; }}",
            .. body,
            string.Empty,
        ]));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    private const long Epoch = 1_700_000_000;

    private static System.Diagnostics.ProcessStartInfo Therion(params string[] arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo("/usr/bin/therion");
        foreach (var argument in arguments.Length == 0 ? new[] { Config } : arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    private string Program(params string[] asCompile)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        var program = Path.Combine(directory, "therion");
        File.WriteAllText(program, string.Join('\n',
        [
            "#!/bin/sh",
            "if [ \"$1\" = \"--version\" ]; then echo \"therion 6.3.4 (2025-04-08)\"; exit 0; fi",
            "while [ $# -gt 1 ]; do shift; done",
            .. asCompile,
            "exit 0",
            string.Empty,
        ]));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return program;
    }
}
