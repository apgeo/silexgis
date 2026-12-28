// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Runners;
using SilexGis.Infrastructure.Pipelines.Workers;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The choice between this server and a build worker: for each preference, each state of this
/// server's compiler and each thing that keeps a worker from a step, where the step goes, or the code
/// it ends with and whether it is worth another try. And what follows from the same choice before
/// there is an attempt: the tool a result is looked up by, and whether a build is compiled at all.
/// </summary>
/// <remarks>Every cave, repository and machine is invented.</remarks>
public sealed class StepRouterWorkerTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private static readonly IStepType Compile = PipelineSteps.Find(PipelineSteps.TherionCompile)!;

    private readonly SwitchedCompiler own = new(new FakeSurveyCompiler { Environment = "invented-here" });

    private PipelineRightsWorld world = null!;
    private Guid openLink;
    private Guid openRun;

    private StepRouter Router => world.Factory.Services.GetRequiredService<StepRouter>();

    private PipelineWorkerOptions Settings => world.Factory.Services.GetRequiredService<IOptions<PipelineWorkerOptions>>().Value;

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(
            postgres.ConnectionString,
            configure: services => services.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(own)),
            settings: WorkerWorld.On);
        await world.ForgetWorkersAsync();
        (openLink, openRun) = await QueuedAsync(await world.CreateCaveAsync());
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Theory]
    [InlineData("ready", null)]
    [InlineData("started on demand, and silent for a day", null)]
    [InlineData("silent for a day", PipelineFailureSentences.WorkerUnavailable)]
    [InlineData("not to be let have the caves", PipelineFailureSentences.WorkerNotTrusted)]
    [InlineData("answered for by one who may not", PipelineFailureSentences.WorkerNotTrusted)]
    [InlineData("vouched for by nobody", PipelineFailureSentences.RequirementRefused)]
    [InlineData("short of what the step needs", PipelineFailureSentences.RequirementRefused)]
    [InlineData("allowed less time than the step has", PipelineFailureSentences.NoWorkerLeft)]
    [InlineData("switched off", PipelineFailureSentences.NoWorkerLeft)]
    [InlineData("withdrawn", PipelineFailureSentences.NoWorkerLeft)]
    [InlineData("none", PipelineFailureSentences.CapabilityMissing)]
    public async Task A_step_goes_to_the_preferred_side_and_the_other_stands_in(string worker, string? without)
    {
        var run = openRun;
        switch (worker)
        {
            case "ready":
                await WorkerAsync();
                break;
            case "started on demand, and silent for a day":
                await SetAsync(await WorkerAsync(), w =>
                {
                    w.OnDemand = true;
                    w.LastSeenAt = DateTimeOffset.UtcNow.AddDays(-1);
                });
                break;
            case "silent for a day":
                await SetAsync(await WorkerAsync(), w => w.LastSeenAt = DateTimeOffset.UtcNow.AddDays(-1));
                break;
            case "not to be let have the caves":
                await WorkerAsync();
                (_, run) = await QueuedAsync(await world.CreateCaveAsync(locationProtected: true));
                break;
            case "answered for by one who may not":
                var other = await world.AddAsync("other", GlobalRoles.Viewer);
                await WorkerAsync(operatorId: other.Id);
                break;
            case "vouched for by nobody":
                await WorkerAsync(attested: false);
                break;
            case "short of what the step needs":
                await WorkerAsync(says: a => a["runner"]!["networkIsolation"] = false);
                break;
            case "allowed less time than the step has":
                await WorkerAsync(says: a => a["steps"]![0]!["timeoutSeconds"] = 60);
                break;
            case "switched off":
                await SetAsync(await WorkerAsync(), w => w.Enabled = false);
                break;
            case "withdrawn":
                await SetAsync(await WorkerAsync(), w => w.RevokedAt = DateTimeOffset.UtcNow);
                break;
        }

        foreach (var prefer in new[] { WorkerPreference.Local, WorkerPreference.Workers })
        {
            Settings.Prefer = prefer;
            own.IsAvailable = true;
            var both = await RouteAsync(run);
            if (prefer == WorkerPreference.Workers && without is null)
            {
                IsRemote<OfferedStepRunner>(both);
            }
            else
            {
                both.Runner.ShouldBeOfType<TherionCompileStepRunner>($"{prefer}");
                (both.TransferAllowance, both.Elsewhere).ShouldBe((TimeSpan.Zero, false));
            }

            // What this server has just been handed back by a worker it runs itself, when it can.
            foreach (var code in new[] { PipelineFailureSentences.WorkerLost, PipelineFailureSentences.WorkerUnavailable })
            {
                (await RouteAsync(run, code)).Runner.ShouldBeOfType<TherionCompileStepRunner>($"{prefer}, {code}");
            }

            (await RouteAsync(run, PipelineFailureSentences.StepLost)).Runner.ShouldNotBeNull()
                .ShouldBeOfType(both.Runner!.GetType(), "any other failure says nothing of a worker");

            own.IsAvailable = false;
            foreach (var code in new[] { null, PipelineFailureSentences.WorkerLost })
            {
                var alone = await RouteAsync(run, code);
                if (without is null or PipelineFailureSentences.WorkerUnavailable)
                {
                    // One that is away may be back at any moment, and finds the step waiting for it.
                    IsRemote<RemoteWorkerStepRunner>(alone);
                    continue;
                }

                (alone.Runner, alone.Capabilities, alone.FailureCode).ShouldBe((null, null, without), $"{prefer}");
                alone.Passing.ShouldBeFalse();
            }

            // Offered for as long as a step is and taken by nobody: again only to one that is there.
            var again = await RouteAsync(run, PipelineFailureSentences.WorkerUnavailable);
            if (without is null)
            {
                IsRemote<RemoteWorkerStepRunner>(again);
            }
            else
            {
                (again.Runner, again.FailureCode, again.Passing).ShouldBe((null, without, without == PipelineFailureSentences.WorkerUnavailable));
            }
        }

        // With workers switched off none of it is asked.
        Settings.Enabled = false;
        Router.RemoteHold.ShouldBe((TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero));
        (await RouteAsync(run)).FailureCode.ShouldBe(PipelineFailureSentences.CapabilityMissing);
        own.IsAvailable = true;
        (await RouteAsync(run)).Runner.ShouldBeOfType<TherionCompileStepRunner>();
        world.Factory.Services.GetRequiredService<RemoteWorkerStepRunner>().Serves(Compile.Placement).ShouldBeFalse();
    }

    [Fact]
    public async Task A_step_is_held_to_what_every_worker_that_may_take_it_offers()
    {
        Settings.Prefer = WorkerPreference.Workers;
        await WorkerAsync();
        (await RouteAsync(openRun)).Capabilities.ShouldNotBeNull().ResourceMetrics.ShouldBeTrue();
        await WorkerAsync(says: a =>
        {
            a["runner"]!["resourceMetrics"] = false;
            a["runner"]!["maxOutputBytes"] = 1 << 24;
        });
        var route = await RouteAsync(openRun);
        route.Capabilities.ShouldNotBeNull().ResourceMetrics.ShouldBeFalse();
        route.Capabilities.MaxOutputBytes.ShouldBe(1 << 24);
        route.Capabilities.Confined.ShouldBeTrue();
        SandboxRequirements.Unmet(Compile.Sandbox, route.Capabilities).ShouldBeEmpty();

        // And the holder of a step elsewhere is waited for: its wait and its lease, its stop, its transfers.
        Router.RemoteHold.ShouldBe((
            Settings.OfferWait + TimeSpan.FromSeconds(Settings.LeaseSeconds),
            world.Factory.Services.GetRequiredService<RemoteWorkerStepRunner>().StopAllowance,
            Settings.TransferAllowance));
    }

    /// <summary>A server that builds for itself, and counts on workers only where it cannot, asks nothing about them.</summary>
    [Fact]
    public async Task A_step_this_server_runs_first_is_routed_without_a_question_about_the_workers()
    {
        await WorkerAsync();
        using var statements = new StatementLog(postgres.ConnectionString);
        Settings.Prefer = WorkerPreference.Local;
        (await RouteAsync(openRun)).Runner.ShouldBeOfType<TherionCompileStepRunner>();
        (Settings.Prefer, Settings.Enabled) = (WorkerPreference.Workers, false);
        (await RouteAsync(openRun)).Runner.ShouldBeOfType<TherionCompileStepRunner>();
        statements.Naming("pipeline_worker").ShouldBeEmpty();
        Settings.Enabled = true;
        (await RouteAsync(openRun)).Runner.ShouldBeOfType<OfferedStepRunner>();
        statements.Naming("pipeline_worker").ShouldNotBeEmpty("the log hears them");
    }

    /// <summary>A compiler that is not confined refuses a repository's compile, so it stands in for no worker.</summary>
    [Fact]
    public async Task A_step_this_servers_compiler_may_not_run_waits_for_a_worker_with_its_hands_full()
    {
        await world.RunBuildAsync(openRun);
        Settings.Prefer = WorkerPreference.Workers;
        own.Confined = false;
        var worker = await WorkerAsync();
        await world.HoldAsync(openRun, worker);
        IsRemote<RemoteWorkerStepRunner>(await RouteAsync(openRun));
        IsRemote<RemoteWorkerStepRunner>(await RouteAsync(openRun, PipelineFailureSentences.WorkerLost));
        own.Confined = true;
        (await RouteAsync(openRun)).Runner.ShouldBeOfType<TherionCompileStepRunner>("it may run it, and the worker cannot now");
    }

    [Fact]
    public async Task A_step_of_the_application_is_no_workers_whatever_is_preferred()
    {
        Settings.Prefer = WorkerPreference.Workers;
        await WorkerAsync();
        var fetch = PipelineSteps.Find(PipelineSteps.GitFetch)!;
        var route = await Router.RouteAsync(
            new StepRouteQuestion(StepRouter.FactsOf(fetch, openRun, fetch.Placement, null, 60), fetch.Placement, 1, null), CancellationToken.None);
        route.Runner.ShouldBeOfType<InProcessStepRunner>();
        (await Router.RouteAsync(
            new StepRouteQuestion(StepRouter.FactsOf(Compile, openRun, "worker:blender", null, 60), "worker:blender", 1, null), CancellationToken.None))
            .FailureCode.ShouldBe(PipelineFailureSentences.CapabilityMissing);
        Router.LocalRunner(Compile.Placement).ShouldBeOfType<TherionCompileStepRunner>("a worker's runner is not one of this server's");
    }

    [Fact]
    public async Task A_result_is_looked_up_by_the_tool_that_would_make_it_and_by_none_while_two_could()
    {
        await WorkerAsync();
        var here = (await ToolAsync()).ShouldNotBeNull();
        here.ShouldBe(StepReuse.ToolEntry(own.Version, own.Environment));
        Settings.Prefer = WorkerPreference.Workers;
        var there = (await ToolAsync()).ShouldNotBeNull();
        there.ShouldBe(StepReuse.ToolEntry("6.3.4", "9f2c61d0a7b34e58"));
        there.ShouldNotBe(here);
        await WorkerAsync();
        (await ToolAsync()).ShouldBe(there, "two of the same tool are one");
        await WorkerAsync(says: a => a["steps"]![0]!["toolVersion"] = "6.3.5");
        (await ToolAsync()).ShouldBeNull();

        // One that does not say with what is not one of the same tool either.
        own.IsAvailable = false;
        Settings.Prefer = WorkerPreference.Local;
        (await ToolAsync()).ShouldBeNull();
        Settings.Enabled = false;
        (await ToolAsync()).ShouldBeNull("no runner, no tool");
    }

    [Fact]
    public async Task A_build_is_compiled_when_either_side_can_and_a_plan_says_when_no_worker_may_have_the_repository()
    {
        // Only the builds of this test are run: the open one would be offered to its worker, who never asks.
        await world.DbAsync(db => db.ProcessingJobs.Where(j => j.Kind == ProcessingJobKinds.PipelineStep).ExecuteDeleteAsync());
        var (guardedLink, guardedRun) = await QueuedAsync(await world.CreateCaveAsync(locationProtected: true));
        own.IsAvailable = false;
        (await StateAsync(openLink)).ShouldBe((false, false, null), "no worker, the usual warning");
        (await StateAsync(null)).ShouldBe((false, false, null));
        (await CompilesAsync()).ShouldBeFalse();
        var worker = await WorkerAsync();
        foreach (var prefer in new[] { WorkerPreference.Local, WorkerPreference.Workers })
        {
            Settings.Prefer = prefer;
            own.IsAvailable = false;
            (await StateAsync(openLink)).ShouldBe((true, true, null));
            (await StateAsync(guardedLink)).ShouldBe((false, false, PipelinePlanner.WorkersMayNotReceiveWarning));
            (await StateAsync(null)).ShouldBe((true, true, null), "with no link, whether builds are compiled here at all");
            (await CompilesAsync()).ShouldBeTrue("what a cave's page says of builds");
            (await StateAsync(Guid.NewGuid())).ShouldBe((false, false, null));
            own.IsAvailable = true;
            (await StateAsync(guardedLink)).ShouldBe((true, true, null));
        }

        // The build itself: archived, and its page says why.
        own.IsAvailable = false;
        await world.RunBuildAsync(guardedRun);
        var plan = await world.DbAsync(db => db.PipelineRuns.Where(r => r.Id == guardedRun).Select(r => r.Plan).SingleAsync());
        var read = RunPlan.Parse(plan!).ShouldNotBeNull();
        read.Warnings.ShouldNotBeNull().ShouldHaveSingleItem().Code.ShouldBe(PipelinePlanner.WorkersMayNotReceiveWarning);
        read.Steps.ShouldNotContain(s => s.Type == PipelineSteps.TherionCompile);

        // A trial of it makes nothing to look at, so it is refused.
        var trial = await world.BuildAsync(guardedLink);
        await world.DbAsync(db => db.PipelineRuns.Where(r => r.Id == trial).ExecuteUpdateAsync(s => s.SetProperty(r => r.TrialScale, 1000)));
        await world.RunBuildAsync(trial);
        (await world.DbAsync(db => db.PipelineRuns.Where(r => r.Id == trial).Select(r => r.ErrorCode).SingleAsync()))
            .ShouldBe(PipelinePlanner.TrialNeedsCompilerCode);

        // Let have protected caves, it may, and is counted on also while it is away; a server that has
        // a compiler of its own, confined or not, compiles with that.
        await SetAsync(worker, w => w.ExactLocations = true);
        (await StateAsync(guardedLink)).ShouldBe((true, true, null));
        await SetAsync(worker, w => w.LastSeenAt = DateTimeOffset.UtcNow.AddDays(-1));
        (await StateAsync(guardedLink)).ShouldBe((true, true, null));
        (await StateAsync(null)).ShouldBe((true, true, null));
        (own.IsAvailable, own.Confined) = (true, false);
        (await StateAsync(guardedLink)).ShouldBe((true, false, null));
        (own.IsAvailable, own.Confined) = (false, true);

        // Its program too old for the step, it is not one that may have it: waiting would not help.
        await SetAsync(worker, w => w.Announcement = w.Announcement!.Replace(PipelineSteps.TherionCompile, "invented.step@1", StringComparison.Ordinal));
        (await StateAsync(guardedLink)).ShouldBe((false, false, null));
        (await StateAsync(null)).ShouldBe((false, false, null));
        Settings.Enabled = false;
        (await StateAsync(openLink)).ShouldBe((false, false, null));
    }

    [Fact]
    public async Task A_commit_found_while_the_only_worker_is_away_is_compiled_when_it_is_asked_for_again()
    {
        await world.DbAsync(db => db.ProcessingJobs.Where(j => j.Kind == ProcessingJobKinds.PipelineStep).ExecuteDeleteAsync());
        own.IsAvailable = false;
        await SetAsync(await WorkerAsync(), w => w.LastSeenAt = DateTimeOffset.UtcNow.AddDays(-1));
        var link = (await world.LinkAsync(await world.CreateCaveAsync(), world.Repository().Url)).GetProperty("id").GetGuid();
        var run = await world.BuildAsync(link);

        // It is offered once, for the worker to find when it is back; it is not, for as long as a step is offered.
        Settings.OfferWait = TimeSpan.FromSeconds(1);
        await world.RunBuildAsync(run);

        var (state, code, plan) = await world.DbAsync(async db =>
        {
            var row = await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == run);
            return (row.Status, row.ErrorCode, row.Plan);
        });
        var read = RunPlan.Parse(plan!).ShouldNotBeNull();
        read.Steps.ShouldContain(s => s.Type == PipelineSteps.TherionCompile);
        (state, code).ShouldBe((PipelineStatus.Failed, PipelineFailureSentences.WorkerUnavailable));
        (await world.DbAsync(db => db.PipelineWorkerTasks.CountAsync(t => t.RunId == run))).ShouldBe(1, "one that nobody took is not offered again while no worker is there");

        // Started again by hand, the same commit is compiled by what is there now.
        own.IsAvailable = true;
        var response = await world["admin"].Client.PostAsync($"/api/v1/pipeline-runs/{run}/retry", null);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var again = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await world.RunBuildAsync(again);
        (await world.DbAsync(db => db.PipelineRuns.Where(r => r.Id == again).Select(r => new { r.Status, r.ErrorCode }).SingleAsync()))
            .ShouldBe(new { Status = PipelineStatus.Succeeded, ErrorCode = (string?)null });
    }

    [Fact]
    public async Task A_step_no_machine_is_there_for_says_that_it_waits_for_one_until_it_is_tried_again()
    {
        await world.DbAsync(db => db.ProcessingJobs.Where(j => j.Kind == ProcessingJobKinds.PipelineStep).ExecuteDeleteAsync());
        own.IsAvailable = false;
        await SetAsync(await WorkerAsync(), w => w.LastSeenAt = DateTimeOffset.UtcNow.AddDays(-1));
        var link = (await world.LinkAsync(await world.CreateCaveAsync(), world.Repository().Url)).GetProperty("id").GetGuid();
        var run = await world.BuildAsync(link);
        Settings.OfferWait = TimeSpan.FromSeconds(1);
        var lane = new QueuePipeline.LaneWorker(
            world.Factory.Services.GetRequiredService<IServiceScopeFactory>(), world.Factory.Services.GetRequiredService<IConfiguration>());

        // Every step that is due, and none that waits for its next try.
        for (var turn = 0; turn < 20 && await lane.TurnAsync(CancellationToken.None); turn++)
        {
        }

        (await world.DbAsync(db => db.PipelineStepRuns
                .Where(s => s.PipelineRunId == run && s.StepType == PipelineSteps.TherionCompile)
                .Select(s => new { s.Status, s.Attempt, s.ProgressCode }).SingleAsync()))
            .ShouldBe(new { Status = PipelineStatus.Running, Attempt = 1, ProgressCode = (string?)StepProgressCodes.WorkerWaiting });
    }

    // ---- what the tests share ----------------------------------------------------------------

    private static void IsRemote<TRunner>(StepRoute route)
    {
        route.Runner.ShouldBeOfType<TRunner>();
        route.Elsewhere.ShouldBeTrue();
        route.Capabilities.ShouldNotBeNull().Confined.ShouldBeTrue();
        route.TransferAllowance.ShouldBe(TimeSpan.FromMinutes(5));
        route.FailureCode.ShouldBeNull();
    }

    private static WorkerTaskFacts Facts(Guid runId) => StepRouter.FactsOf(Compile, runId, Compile.Placement, null, 1080, 2048, 4096);

    private Task<StepRoute> RouteAsync(Guid runId, string? previous = null) =>
        Router.RouteAsync(new StepRouteQuestion(Facts(runId), Compile.Placement, previous is null ? 1 : 2, previous), CancellationToken.None);

    private Task<string?> ToolAsync() => Router.ToolEntryAsync(Facts(openRun), Compile.Placement, CancellationToken.None);

    private Task<(bool Available, bool Confined, string? Warning)> StateAsync(Guid? linkId) => Router.CompileStateAsync(linkId, CancellationToken.None);

    /// <summary>Whether the application tells its accounts that builds are compiled.</summary>
    private async Task<bool> CompilesAsync() =>
        (await world["admin"].Client.GetFromJsonAsync<JsonElement>("/api/v1/pipelines/status")).GetProperty("compilerAvailable").GetBoolean();

    /// <summary>A link of the cave's and a build of it nobody has begun.</summary>
    private async Task<(Guid Link, Guid Run)> QueuedAsync(Guid caveId)
    {
        var linkId = (await world.LinkAsync(caveId, world.Repository().Url)).GetProperty("id").GetGuid();
        return (linkId, await world.BuildAsync(linkId));
    }

    /// <summary>A worker that has called, announcing an ordinary machine but for what <paramref name="says"/> changes.</summary>
    private async Task<Guid> WorkerAsync(bool attested = true, Guid? operatorId = null, Action<System.Text.Json.Nodes.JsonObject>? says = null)
    {
        var issued = await world.IssueAsync(attested: attested, operatorId: operatorId);
        var announcement = WorkerWorld.Announcement();
        says?.Invoke(announcement);
        (await world.HelloAsync(issued.Token, announcement)).StatusCode.ShouldBe(HttpStatusCode.OK);
        return issued.Id;
    }

    private Task SetAsync(Guid workerId, Action<PipelineWorker> change) => world.DbAsync(async db =>
    {
        change(await db.PipelineWorkers.SingleAsync(w => w.Id == workerId));
        await db.SaveChangesAsync();
    });
}
