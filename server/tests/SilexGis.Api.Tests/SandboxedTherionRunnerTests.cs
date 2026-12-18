// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using Shouldly;
using SilexGis.Api.Tests.Support;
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
            runner.RunAsync(project, Config, TimeSpan.FromSeconds(60), _ => { }, stop.Token));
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
            runner.RunAsync(project, Config, TimeSpan.FromSeconds(60), _ => { }, TestContext.Current.CancellationToken));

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

        var run = await runner.RunAsync(project, Config, TimeSpan.FromSeconds(60), _ => { }, TestContext.Current.CancellationToken);

        run.ExitCode.ShouldBe(0);
        File.Exists(Path.Combine(project, "ran")).ShouldBeTrue();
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
