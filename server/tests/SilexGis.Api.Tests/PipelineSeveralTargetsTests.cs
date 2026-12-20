// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// A repository whose pipeline file names several targets: each is read and compiled on its own,
/// a build succeeds only when every target compiles, and a commit that changes the files of one
/// target compiles that one again and reuses the others.
/// </summary>
/// <remarks>
/// Every repository is made by the test, on disk, of an invented Therion project in two parts and an
/// invented pipeline file, read through a <c>file://</c> address the test host allows, and compiled
/// by a stand-in compiler.
/// </remarks>
public sealed class PipelineSeveralTargetsTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string InventedConfig = "encoding utf-8\nsource cave.th\n";

    private const string TwoTargets = """
        version: 1
        kind: therion-project
        targets:
          - id: north
            thconfig: north/main.thconfig
            outputs: [lox]
          - id: south
            thconfig: south/main.thconfig
            outputs: [lox, plan-pdf]

        """;

    private readonly string filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-severaltargets-{Guid.NewGuid():N}");
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly FakeSurveyCompiler compiler = new();
    private readonly SilexGisApiFactory factory;

    private HttpClient owner = null!;
    private long caveTypeId;

    public PipelineSeveralTargetsTests(PostgresFixture postgres)
    {
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>
            {
                ["Files:Root"] = filesRoot,
                ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
                ["Pipeline:Enabled"] = "true",
                ["Pipeline:AllowLocalRepositories"] = "true",
                ["Pipeline:StoreMinFreeBytes"] = "1048576",
                ["Pipeline:MaxTargets"] = "2",
            },
            s =>
            {
                JobWorkers.RemoveFrom(s);
                foreach (var scheduler in s.Where(d => d.ImplementationType == typeof(PipelineScheduler)).ToList())
                {
                    s.Remove(scheduler);
                }

                s.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(compiler));
            });
    }

    public async ValueTask InitializeAsync()
    {
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"pipe-several-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"pipe-several-{suffix}@t.local");
        await using var scope = factory.Services.CreateAsyncScope();
        caveTypeId = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().CaveTypes.Select(t => t.Id).FirstAsync();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        factory.Dispose();
        UntrustedFiles.DeleteTree(filesRoot);
    }

    private static string Survey(string name, double length) =>
        FormattableString.Invariant(
            $"encoding utf-8\nsurvey {name}\n  centreline\n    data normal from to length compass clino\n    1 2 {length:0.0} 0 0\n  endcentreline\nendsurvey\n");

    [Fact]
    public async Task Each_target_is_read_and_compiled_on_its_own_and_one_release_names_both_when_every_one_does()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(
            ("north/main.thconfig", InventedConfig), ("north/cave.th", Survey("north", 10)),
            ("south/main.thconfig", InventedConfig), ("south/cave.th", Survey("south", 12)),
            (PipelineDefinition.FileName, TwoTargets));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url, "north/main.thconfig");

        var runId = await BuildAndRunAsync(projectId);

        var run = await RunAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode);
        var plan = RunPlan.Parse(run.Plan!).ShouldNotBeNull();
        plan.Steps.Where(s => s.Target is not null).Select(s => s.Id)
            .ShouldBe(["inputs.north", "compile.north", "inputs.south", "compile.south"]);
        var steps = await StepsAsync(runId);
        foreach (var id in new[] { "compile.north", "compile.south" })
        {
            steps[id].Status.ShouldBe(PipelineStatus.Succeeded, id);
        }

        plan.Steps.Single(s => s.Id == "compile.south").Parameters.GetProperty("thconfig").GetString().ShouldBe("south/main.thconfig");
        plan.Steps.Single(s => s.Id == "compile.south").Parameters.GetProperty("exports").EnumerateArray()
            .Select(e => e.GetString()).ShouldBe(["lox", "plan-pdf"]);
        compiler.Calls.ShouldBe(2);

        // One release, after both compiles, holding each target's files under its own name.
        plan.Steps[^1].Id.ShouldBe("release");
        steps["release"].Status.ShouldBe(PipelineStatus.Succeeded);
        var release = await WithDbAsync(db => db.PipelineReleases.AsNoTracking().SingleAsync(r => r.PipelineProjectId == projectId));
        run.ReleaseId.ShouldBe(release.Id);
        var manifest = await WithDbAsync(db => db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == release.Id).Select(o => new { o.TargetId, o.Export, o.Path }).ToListAsync());
        manifest.Select(o => (o.TargetId, o.Export)).Distinct().OrderBy(o => o.TargetId, StringComparer.Ordinal).ThenBy(o => o.Export, StringComparer.Ordinal)
            .ShouldBe([("north", (string?)"lox"), ("south", "lox"), ("south", "plan-pdf")]);
        JsonDocument.Parse(release.Figures).RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ShouldBe(["north", "south"]);
        JsonDocument.Parse(release.Tools).RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ShouldBe(["north", "south"]);
        JsonDocument.Parse(release.Missing).RootElement.GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task One_target_that_cannot_be_built_fails_the_build_and_records_no_release()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(
            ("north/main.thconfig", InventedConfig), ("north/cave.th", Survey("north", 10)),
            (PipelineDefinition.FileName, TwoTargets));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url, "north/main.thconfig");

        var runId = await BuildAndRunAsync(projectId);

        var run = await RunAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        var steps = await StepsAsync(runId);
        steps["inputs.south"].Status.ShouldBe(PipelineStatus.Failed);
        steps["inputs.south"].ErrorCode.ShouldBe(SurveyPipelineFailures.SourceMissing);
        steps.ContainsKey("compile.south").ShouldBeTrue();
        steps["compile.south"].Status.ShouldNotBe(PipelineStatus.Succeeded);
        steps["release"].Status.ShouldNotBe(PipelineStatus.Succeeded);
        run.ReleaseId.ShouldBeNull();
        (await WithDbAsync(db => db.PipelineReleases.CountAsync(r => r.PipelineProjectId == projectId))).ShouldBe(0);
    }

    [Fact]
    public async Task A_commit_that_changes_one_targets_files_compiles_that_target_again_and_reuses_the_other()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(
            ("north/main.thconfig", InventedConfig), ("north/cave.th", Survey("north", 10)),
            ("south/main.thconfig", InventedConfig), ("south/cave.th", Survey("south", 12)),
            (PipelineDefinition.FileName, TwoTargets));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url, "north/main.thconfig");
        var first = await BuildAndRunAsync(projectId);
        (await RunAsync(first)).Status.ShouldBe(PipelineStatus.Succeeded);

        repository.Commit(("south/cave.th", Survey("south", 14)));
        var second = await BuildAndRunAsync(projectId);

        (await RunAsync(second)).Status.ShouldBe(PipelineStatus.Succeeded);
        var before = await StepsAsync(first);
        var steps = await StepsAsync(second);
        steps["compile.north"].ReusedFromStepRunId.ShouldBe(before["compile.north"].Id);
        steps["compile.south"].ReusedFromStepRunId.ShouldBeNull();
        compiler.Calls.ShouldBe(3);

        // The stand-in compiler writes the south files again byte for byte, so the release step finds
        // the same files of both targets and the release the first build recorded is the second's too.
        steps["release"].ReusedFromStepRunId.ShouldBe(before["release"].Id);
        var runs = await WithDbAsync(db => db.PipelineRuns.AsNoTracking()
            .Where(r => r.Id == first || r.Id == second).Select(r => r.ReleaseId).Distinct().ToListAsync());
        runs.ShouldHaveSingleItem().ShouldNotBeNull();
        (await WithDbAsync(db => db.PipelineReleases.CountAsync(r => r.PipelineProjectId == projectId))).ShouldBe(1);
    }

    [Fact]
    public async Task A_file_naming_more_targets_than_the_server_builds_fails_after_the_fetch_with_its_code()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(
            ("north/main.thconfig", InventedConfig), ("north/cave.th", Survey("north", 10)),
            (PipelineDefinition.FileName, TwoTargets + "  - id: west\n    thconfig: north/main.thconfig\n"));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url, "north/main.thconfig");

        var run = await RunAsync(await BuildAndRunAsync(projectId));

        run.Status.ShouldBe(PipelineStatus.Failed);
        run.ErrorCode.ShouldBe(PipelineFile.TargetsTooMany);
        compiler.Calls.ShouldBe(0);
    }

    private async Task<T> WithDbAsync<T>(Func<SilexGisDbContext, Task<T>> read)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    private async Task<PipelineRun> RunAsync(Guid runId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId);
    }

    private async Task<Dictionary<string, PipelineStepRun>> StepsAsync(Guid runId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineStepRuns.AsNoTracking()
            .Where(s => s.PipelineRunId == runId)
            .ToDictionaryAsync(s => s.StepId, StringComparer.Ordinal);
    }

    private async Task<Guid> QueueAsync(Guid projectId)
    {
        var response = await owner.PostAsync($"/api/v1/pipeline-projects/{projectId}/builds", null);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<Guid> BuildAndRunAsync(Guid projectId)
    {
        var runId = await QueueAsync(projectId);
        await DrainAsync();
        return runId;
    }

    private async Task<bool> TurnOnceAsync()
    {
        var lane = new QueuePipeline.LaneWorker(
            factory.Services.GetRequiredService<IServiceScopeFactory>(), factory.Services.GetRequiredService<IConfiguration>());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs
                .Where(j => j.Kind == ProcessingJobKinds.PipelineStep && j.Status == ProcessingJobStatus.Queued && j.NotBefore != null)
                .ExecuteUpdateAsync(x => x.SetProperty(j => j.NotBefore, (DateTimeOffset?)null));
        }

        return await lane.TurnAsync(CancellationToken.None);
    }

    /// <summary>Turns the pipeline lane until no step is ready, making a put-back step due at once.</summary>
    private async Task DrainAsync()
    {
        for (var turn = 0; turn < 40; turn++)
        {
            if (!await TurnOnceAsync())
            {
                return;
            }
        }
    }

    private async Task<Guid> LinkAsync(Guid caveId, string url, string thconfig)
    {
        var response = await owner.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", new
        {
            name = "Invented repository",
            repositoryUrl = url,
            branch = "main",
            username = (string?)null,
            token = (string?)null,
            clearToken = false,
            definition = DefaultSettings.Document(thconfig),
            watching = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<Guid> CreateCaveAsync()
    {
        var response = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Pipeline Cave {Guid.NewGuid():N}"[..30],
            caveTypeId,
            visibility = "authenticated",
            locationProtected = false,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
