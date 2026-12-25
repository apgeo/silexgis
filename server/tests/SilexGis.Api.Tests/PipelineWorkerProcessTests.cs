// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Surveys;
using SilexGis.TherionService;
using SilexGis.TherionService.Worker;

namespace SilexGis.Api.Tests;

/// <summary>
/// The build worker as a program: started as a process of its own, given its settings and its token
/// file as a machine's owner gives them, it calls the application over a socket and hands each
/// project to a compile service over another. What the worker does with a step is tested without a
/// process; this is what a process adds.
/// </summary>
/// <remarks>
/// The compile service is the real one with a stand-in for its compiler, which waits where a test
/// says. Nothing here waits for a time to pass: each wait is for something to have happened, with a
/// deadline far beyond what a loaded machine takes.
/// </remarks>
public sealed class PipelineWorkerProcessTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private static readonly TimeSpan Deadline = TimeSpan.FromMinutes(4);

    private readonly string scratch = WorkerStage.NewWork();
    private readonly ConcurrentBag<WorkerProgram> programs = [];
    private readonly List<string> tokens = [];
    // What a program that serves the web would listen at when its environment says so, and taken: one
    // that listened could not start.
    private readonly TcpListener taken = new(IPAddress.Loopback, 0);
    private Action<SurveyCompileRequest>? whileCompiling;
    private PipelineRightsWorld world = null!;
    private TherionServiceHarness compiler = null!;

    private string WorkDir => Path.Combine(scratch, "tasks");

    public async ValueTask InitializeAsync()
    {
        taken.Start();
        compiler = await TherionServiceHarness.StartAsync(
            new FakeSurveyCompiler
            {
                Environment = "invented-environment",
                // Without it the program says its compiles are not confined, and is offered nothing.
                Confinement = new ConfinementFacts(ConfinementFacts.Landlock, 6, []),
                WhileCompiling = request => whileCompiling?.Invoke(request),
            },
            onSocket: true);
        world = await PipelineRightsWorld.CreateAsync(
            postgres.ConnectionString,
            // The installation has no compiler of its own: what is compiled is compiled by the program.
            configure: services => services.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(
                new SwitchedCompiler(new FakeSurveyCompiler()) { IsAvailable = false })),
            settings: WorkerWorld.On,
            onSocket: true);
        await world.ForgetWorkersAsync();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var program in programs)
        {
            await program.DisposeAsync();
        }

        await world.DisposeAsync();
        await compiler.DisposeAsync();
        taken.Stop();
        Directory.Delete(scratch, recursive: true);
        foreach (var said in programs.Select(p => p.Said))
        {
            // Whatever a test did, no program wrote its token down.
            tokens.ShouldAllBe(t => !said.Contains(t));
        }
    }

    [Fact]
    public async Task A_build_is_compiled_by_the_program_which_ends_well_listens_nowhere_and_leaves_nothing()
    {
        var worker = await ReadyAsync("the invented machine");
        var building = await BuildingAsync();
        string[] during = [];
        whileCompiling = _ => during = Directory.GetDirectories(WorkDir, "p-*").SelectMany(Directory.GetDirectories).ToArray();

        // Work is waiting: what a launcher asks before it starts a machine.
        (await StartWorker(worker, "waiting").EndAsync()).ShouldBe(WorkerExitCodes.Ok);
        var program = StartWorker(worker, "--once", "--wait", "60");
        (await program.EndAsync()).ShouldBe(WorkerExitCodes.Ok, program.Said);

        (await building.Done).ShouldNotBeNull("the build is recorded as a version");
        var compile = await CompileAsync(building.RunId);
        compile.Status.ShouldBe(PipelineStatus.Succeeded);
        compile.Worker.ShouldBe(WorkerStepName.Of("the invented machine", worker.Id));
        compile.ToolVersion.ShouldBe(FakeSurveyCompiler.FakeVersion);
        during.Length.ShouldBe(1, "the task had a folder of the program's while it was compiled");
        Directory.EnumerateFileSystemEntries(WorkDir).ShouldBeEmpty();
    }

    [Fact]
    public async Task With_nothing_to_do_a_one_shot_program_asks_once_and_ends_well()
    {
        var worker = await ReadyAsync();

        var program = StartWorker(worker, "--once", "--wait", "1");
        (await program.EndAsync()).ShouldBe(WorkerExitCodes.Ok, program.Said);

        program.Said.ShouldContain("There is nothing to do");
        Directory.EnumerateFileSystemEntries(WorkDir).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_program_whose_token_was_withdrawn_says_so_and_ends()
    {
        var worker = await ReadyAsync();
        (await world["admin"].Client.DeleteAsync($"{WorkerWorld.Admin}/{worker.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var program = StartWorker(worker, "run");
        (await program.EndAsync()).ShouldBe(WorkerExitCodes.Unauthorized, program.Said);
    }

    [Fact]
    public async Task A_program_killed_in_the_middle_costs_an_attempt_and_the_next_one_builds_and_clears_up_after_it()
    {
        var worker = await ReadyAsync();
        using var compiling = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        whileCompiling = _ =>
        {
            compiling.Set();
            release.Wait(Deadline);
        };
        var building = await BuildingAsync();
        try
        {
            var first = StartWorker(worker, "--once", "--wait", "60");
            await UntilAsync(() => Task.FromResult(compiling.IsSet || first.HasEnded));
            compiling.IsSet.ShouldBeTrue(first.Said);
            await first.KillAsync();
        }
        finally
        {
            whileCompiling = null;
            release.Set();
        }

        Directory.GetDirectories(WorkDir, "p-*").SelectMany(Directory.GetDirectories).Count().ShouldBe(1, "what the killed program left");

        // Nothing renews its lease any more; the lease's time is moved, not waited for.
        await UntilAsync(async () =>
        {
            await world.DbAsync(db => db.PipelineWorkerTasks
                .Where(t => t.RunId == building.RunId && t.State == PipelineWorkerTaskState.Claimed)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.LeaseExpiresAt, t => t.CreatedAt.AddHours(-1))));
            return (await TasksAsync(building.RunId))[0].State == PipelineWorkerTaskState.Closed;
        });

        await UntilAsync(async () => building.Done.IsCompleted || await TasksAsync(building.RunId) is [_, { State: PipelineWorkerTaskState.Offered }]);
        var second = StartWorker(worker, "--once", "--wait", "60");
        (await second.EndAsync()).ShouldBe(WorkerExitCodes.Ok, second.Said);

        (await building.Done).ShouldNotBeNull("the build is recorded as a version");
        (await TasksAsync(building.RunId)).Select(t => t.ClosedAs).ShouldBe([WorkerTaskClosings.Expired, WorkerTaskClosings.Completed]);
        var compile = await CompileAsync(building.RunId);
        compile.Worker.ShouldEndWith(WorkerStepName.Suffix(worker.Id));
        (await world.DbAsync(db => db.PipelineStepAttempts.Where(a => a.PipelineStepRunId == compile.Id)
            .OrderBy(a => a.Attempt).Select(a => a.Status).ToListAsync()))
            .ShouldBe([PipelineAttemptStatus.Lost, PipelineAttemptStatus.Succeeded]);
        Directory.EnumerateFileSystemEntries(WorkDir).ShouldBeEmpty();
    }

    // ---- what the tests share ----------------------------------------------------------------

    private sealed record Worker(Guid Id, string TokenFile);

    private sealed record Building(Guid RunId, Task<Guid?> Done);

    /// <summary>
    /// A worker started when there is work, its token in a file, which has checked in once: a build is
    /// planned for the workers there are, by what they last said.
    /// </summary>
    private async Task<Worker> ReadyAsync(string? name = null)
    {
        var issued = await world.IssueAsync(name: name, onDemand: true);
        tokens.Add(issued.Token);
        var file = Path.Combine(scratch, "token");
        await File.WriteAllTextAsync(file, issued.Token + "\n");
        var worker = new Worker(issued.Id, file);
        var asks = StartWorker(worker, "waiting");
        (await asks.EndAsync()).ShouldBe(WorkerExitCodes.NothingWaits, asks.Said);
        return worker;
    }

    /// <summary>A build whose compile is on offer, going on beside the test.</summary>
    private async Task<Building> BuildingAsync()
    {
        var link = (await world.LinkAsync(await world.CreateCaveAsync(), world.Repository().Url)).GetProperty("id").GetGuid();
        var runId = await world.BuildAsync(link);
        var done = Task.Run(() => world.RunBuildAsync(runId));
        await UntilAsync(async () => done.IsCompleted || (await TasksAsync(runId)).Count > 0);
        done.IsCompleted.ShouldBeFalse("the build ended without a step on offer");
        return new Building(runId, done.WaitAsync(Deadline));
    }

    private Task<List<PipelineWorkerTask>> TasksAsync(Guid runId) => world.DbAsync(db =>
        db.PipelineWorkerTasks.AsNoTracking().Where(t => t.RunId == runId).OrderBy(t => t.Id).ToListAsync());

    private Task<PipelineStepRun> CompileAsync(Guid runId) => world.DbAsync(db => db.PipelineStepRuns.AsNoTracking()
        .SingleAsync(s => s.PipelineRunId == runId && s.StepType == PipelineSteps.TherionCompile));

    private static async Task UntilAsync(Func<Task<bool>> happened)
    {
        var clock = Stopwatch.StartNew();
        while (!await happened())
        {
            clock.Elapsed.ShouldBeLessThan(Deadline);
            await Task.Delay(50);
        }
    }

    private WorkerProgram StartWorker(Worker worker, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { typeof(TherionServiceHost).Assembly.Location, "worker" }.Concat(args))
        {
            start.ArgumentList.Add(arg);
        }

        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("SILEXGIS__", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            start.Environment.Remove(name);
        }

        var port = ((IPEndPoint)taken.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
        foreach (var (name, value) in new Dictionary<string, string>
        {
            ["ASPNETCORE_URLS"] = "http://127.0.0.1:" + port,
            ["SILEXGIS__Worker__Server"] = world.Address,
            ["SILEXGIS__Worker__TokenFile"] = worker.TokenFile,
            ["SILEXGIS__Worker__WorkDir"] = WorkDir,
            ["SILEXGIS__Worker__AliveFile"] = Path.Combine(scratch, "alive"),
            ["SILEXGIS__SurveyCompiler__Mode"] = SurveyCompilerOptions.ModeService,
            ["SILEXGIS__SurveyCompiler__Url"] = compiler.Address,
            ["SILEXGIS__SurveyCompiler__ServiceSecret"] = TherionServiceHarness.Secret,
        })
        {
            start.Environment[name] = value;
        }

        var program = new WorkerProgram(Process.Start(start)!);
        programs.Add(program);
        return program;
    }

    /// <summary>One run of the worker's program.</summary>
    private sealed class WorkerProgram : IAsyncDisposable
    {
        private readonly Process process;
        private readonly StringBuilder said = new();

        public WorkerProgram(Process process)
        {
            this.process = process;
            process.OutputDataReceived += Keep;
            process.ErrorDataReceived += Keep;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }

        /// <summary>Everything it has written so far.</summary>
        public string Said
        {
            get
            {
                lock (said)
                {
                    return said.ToString();
                }
            }
        }

        public bool HasEnded => process.HasExited;

        /// <summary>What it ended with, once it has.</summary>
        public async Task<int> EndAsync()
        {
            try
            {
                await process.WaitForExitAsync().WaitAsync(Deadline);
            }
            catch (TimeoutException)
            {
                throw new TimeoutException("The worker's program did not end:\n" + Said);
            }

            return process.ExitCode;
        }

        /// <summary>Ends it with no chance to say anything, as a machine that loses its power.</summary>
        public async Task KillAsync()
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(Deadline);
        }

        public async ValueTask DisposeAsync()
        {
            if (!process.HasExited)
            {
                await KillAsync();
            }

            process.Dispose();
        }

        private void Keep(object sender, DataReceivedEventArgs line)
        {
            lock (said)
            {
                said.AppendLine(line.Data);
            }
        }
    }
}
