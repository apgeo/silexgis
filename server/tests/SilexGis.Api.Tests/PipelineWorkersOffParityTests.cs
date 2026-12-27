// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Auth;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// An installation that has not switched build workers on, and one that has and keeps none, builds as
/// it did before there were any: the same steps on the same runners, the same files, the same reuse,
/// the same queue page. Switched off, no statement so much as names a worker's table, though a
/// worker fit for every build is kept.
/// </summary>
/// <remarks>
/// Each repository is made by the test, on disk, of an invented Therion project, and compiled by a
/// stand-in compiler.
/// </remarks>
public sealed class PipelineWorkersOffParityTests(PostgresFixture postgres) : IDisposable, IClassFixture<PostgresFixture>
{
    private const string WorkerTables = "pipeline_worker";

    private const string Survey =
        "encoding utf-8\nsurvey proba\n  centreline\n    data normal from to length compass clino\n    1 2 10.0 0 0\n  endcentreline\nendsurvey\n";

    private readonly string filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-workersoff-{Guid.NewGuid():N}");
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private SilexGisApiFactory? factory;

    private SilexGisApiFactory Factory => factory!;

    public void Dispose()
    {
        factory?.Dispose();
        UntrustedFiles.DeleteTree(filesRoot);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_build_its_reuse_and_the_pages_are_what_they_are_without_workers(bool switchedOn)
    {
        var (admin, projectId) = await InstallationAsync(new FakeSurveyCompiler { Environment = "9f2c61d0a7b34e58" }, switchedOn);
        await KeepWorkersAsync(one: !switchedOn);

        using var statements = new StatementLog(postgres.ConnectionString);
        var first = await BuildAsync(admin, projectId);
        var second = await BuildAsync(admin, projectId);
        var queue = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/pipelines/queue");
        var status = await admin.GetFromJsonAsync<JsonElement>("/api/v1/pipelines/status");
        await SweepAsync();
        var named = statements.Naming(WorkerTables);

        var (run, steps, attempts, artefacts) = await ReadAsync(first);
        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode);
        RunPlan.Parse(run.Plan!).ShouldNotBeNull().Warnings.ShouldBeNull();
        steps.Select(s => (s.StepId, s.Status, s.Worker, s.Attempt)).ShouldBe(
        [
            ("fetch", PipelineStatus.Succeeded, "in-process", 1),
            ("inputs.main", PipelineStatus.Succeeded, "in-process", 1),
            ("compile.main", PipelineStatus.Succeeded, "therion-local", 1),
            ("release", PipelineStatus.Succeeded, "in-process", 1),
        ]);
        attempts.Select(a => (a.Status, a.Worker, a.ErrorCode)).ShouldBe(
        [
            (PipelineAttemptStatus.Succeeded, "in-process", null),
            (PipelineAttemptStatus.Succeeded, "in-process", null),
            (PipelineAttemptStatus.Succeeded, "therion-local", null),
            (PipelineAttemptStatus.Succeeded, "in-process", null),
        ]);
        var compile = steps.Single(s => s.StepId == "compile.main");
        compile.ToolVersion.ShouldBe(FakeSurveyCompiler.FakeVersion);
        artefacts.Where(a => a.PipelineStepRunId == compile.Id).Select(a => a.Path).ShouldContain("therion.log");

        // The same commit again: the compile is answered from the first build's, by the same tool.
        var again = await ReadAsync(second);
        again.Run.Status.ShouldBe(PipelineStatus.Succeeded, again.Run.ErrorCode);
        var reused = again.Steps.Single(s => s.StepId == "compile.main");
        reused.ReusedFromStepRunId.ShouldBe(compile.Id);
        reused.ReuseKey.ShouldNotBeNull().ShouldBe(compile.ReuseKey);
        reused.Worker.ShouldBeNull();

        queue.GetProperty("runners").EnumerateArray().Select(r => r.GetProperty("name").GetString())
            .ShouldBe(["in-process", "therion-local"]);
        queue.GetProperty("stepsElsewhere").ValueKind.ShouldBe(switchedOn ? JsonValueKind.Number : JsonValueKind.Null);
        status.GetProperty("compilerAvailable").GetBoolean().ShouldBeTrue();

        statements.Naming("pipeline_step_runs").ShouldNotBeEmpty("the statements of the builds were heard");
        if (!switchedOn)
        {
            named.ShouldBeEmpty();
            await HearsAsync(statements);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_a_compiler_a_commit_is_archived_with_the_warning_it_always_had(bool switchedOn)
    {
        var (admin, projectId) = await InstallationAsync(new NoSurveyCompiler(), switchedOn);
        await KeepWorkersAsync(one: !switchedOn);

        using var statements = new StatementLog(postgres.ConnectionString);
        var runId = await BuildAsync(admin, projectId);
        var status = await admin.GetFromJsonAsync<JsonElement>("/api/v1/pipelines/status");
        var named = statements.Naming(WorkerTables);

        var (run, steps, _, _) = await ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode);
        steps.ShouldNotContain(s => s.StepType == PipelineSteps.TherionCompile);
        steps.ShouldAllBe(s => s.Status == PipelineStatus.Succeeded && s.Worker == "in-process");
        RunPlan.Parse(run.Plan!).ShouldNotBeNull().Warnings.ShouldNotBeNull().Select(w => w.Code)
            .ShouldBe([PipelinePlanner.CompilerUnavailableWarning]);
        status.GetProperty("compilerAvailable").GetBoolean().ShouldBeFalse();
        if (!switchedOn)
        {
            named.ShouldBeEmpty();
        }
    }

    /// <summary>
    /// With builds switched off, the card asks nothing of the compiler: the question may try this
    /// machine's confinement, which starts a program, for an answer nobody uses.
    /// </summary>
    [Fact]
    public async Task With_builds_switched_off_the_card_does_not_ask_the_compiler()
    {
        factory = Host(new Unasked(), switchedOn: false, builds: false);
        await AuthHelper.CreateUserAsync(Factory, GlobalRoles.Editor, $"pipe-off-{suffix}@t.local");
        using var client = await AuthHelper.BearerClientAsync(Factory, $"pipe-off-{suffix}@t.local");

        var status = await client.GetFromJsonAsync<JsonElement>("/api/v1/pipelines/status");

        status.GetProperty("compilerAvailable").GetBoolean().ShouldBeFalse();
    }

    /// <summary>The log hears a read made through the framework, and one made on the connection beside it.</summary>
    private async Task HearsAsync(StatementLog statements)
    {
        await WithDbAsync(db => db.PipelineWorkers.AsNoTracking().CountAsync());
        statements.Naming(WorkerTables).Count.ShouldBe(1);
        await WithDbAsync(async db =>
        {
            await db.Database.OpenConnectionAsync();
            await using var command = ((NpgsqlConnection)db.Database.GetDbConnection()).CreateCommand();
            command.CommandText = "SELECT count(*) FROM pipeline_worker_tasks";
            return await command.ExecuteScalarAsync();
        });
        statements.Naming(WorkerTables).Count.ShouldBe(2);
    }

    private SilexGisApiFactory Host(ISurveyCompiler compiler, bool switchedOn, bool builds = true) => new(
        postgres.ConnectionString,
        new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
            ["Pipeline:Enabled"] = builds ? "true" : "false",
            ["Pipeline:AllowLocalRepositories"] = "true",
            ["Pipeline:StoreMinFreeBytes"] = "1048576",
            ["Pipeline:Workers:Enabled"] = switchedOn ? "true" : "false",
        },
        s =>
        {
            JobWorkers.RemoveFrom(s);
            foreach (var scheduler in s.Where(d => d.ImplementationType == typeof(PipelineScheduler)).ToList())
            {
                s.Remove(scheduler);
            }

            s.Replace(ServiceDescriptor.Singleton(compiler));
        });

    /// <summary>An installation with one linked repository of one commit, and its administrator.</summary>
    private async Task<(HttpClient Admin, Guid ProjectId)> InstallationAsync(ISurveyCompiler compiler, bool switchedOn)
    {
        factory = Host(compiler, switchedOn);
        await AuthHelper.CreateUserAsync(Factory, GlobalRoles.Admin, $"pipe-off-{suffix}@t.local");
        var admin = await AuthHelper.BearerClientAsync(Factory, $"pipe-off-{suffix}@t.local");
        var caveTypeId = await WithDbAsync(db => db.CaveTypes.Select(t => t.Id).FirstAsync());
        var cave = await PostAsync(admin, "/api/v1/caves", new
        {
            name = $"Invented cave {suffix}",
            caveTypeId,
            visibility = "authenticated",
            locationProtected = false,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", "encoding utf-8\nsource cave.th\n"), ("cave.th", Survey));
        var projectId = await PostAsync(admin, $"/api/v1/caves/{cave}/pipeline-projects", new
        {
            name = "Invented repository",
            repositoryUrl = repository.Url,
            branch = "main",
            username = (string?)null,
            token = (string?)null,
            clearToken = false,
            definition = DefaultSettings.Document("thconfig"),
            watching = false,
        });
        return (admin, projectId);
    }

    /// <summary>A worker that would be offered every build, were workers switched on: vouched for, calling, let have every cave.</summary>
    /// <param name="one">Whether there is that one; otherwise there is none, whatever another test of this class kept.</param>
    private Task KeepWorkersAsync(bool one) => WithDbAsync(async db =>
    {
        await db.PipelineWorkers.ExecuteDeleteAsync();
        if (!one)
        {
            return 0;
        }

        var admin = await db.Users.Where(u => u.Email == $"pipe-off-{suffix}@t.local").Select(u => u.Id).SingleAsync();
        var (_, hash, prefix) = WorkerTokens.Mint();
        var now = DateTimeOffset.UtcNow;
        db.PipelineWorkers.Add(new PipelineWorker
        {
            Name = "invented box",
            TokenHash = hash,
            TokenPrefix = prefix,
            Capabilities = ["therion"],
            OperatorUserId = admin,
            ExactLocations = true,
            SandboxAttested = true,
            OnDemand = true,
            TokenSetBy = admin,
            TokenSetAt = now,
            CreatedBy = admin,
            CreatedAt = now,
            LastSeenAt = now,
            Announcement = WorkerWorld.Announcement().ToJsonString(),
        });
        return await db.SaveChangesAsync();
    });

    /// <summary>Asks for a build of the branch's head and turns the pipeline's lane until no step is ready.</summary>
    private async Task<Guid> BuildAsync(HttpClient admin, Guid projectId)
    {
        var response = await admin.PostAsync($"/api/v1/pipeline-projects/{projectId}/builds", null);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var runId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var lane = Lane();
        for (var turn = 0; turn < 20 && await lane.TurnAsync(CancellationToken.None); turn++)
        {
        }

        return runId;
    }

    /// <summary>The lane's sweep and the one for steps whose job is gone, as the worker of the lane runs them.</summary>
    private async Task SweepAsync()
    {
        await Lane().SweepStaleAsync(CancellationToken.None);
        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PipelineEngine>().SweepOrphansAsync(CancellationToken.None);
    }

    private QueuePipeline.LaneWorker Lane() => new(
        Factory.Services.GetRequiredService<IServiceScopeFactory>(), Factory.Services.GetRequiredService<IConfiguration>());

    private Task<(PipelineRun Run, List<PipelineStepRun> Steps, List<PipelineStepAttempt> Attempts, List<PipelineArtefact> Artefacts)> ReadAsync(Guid runId) =>
        WithDbAsync(async db =>
        {
            var steps = await db.PipelineStepRuns.AsNoTracking().Where(s => s.PipelineRunId == runId).OrderBy(s => s.Position).ToListAsync();
            var ids = steps.Select(s => s.Id).ToList();
            var attempts = await db.PipelineStepAttempts.AsNoTracking().Where(a => ids.Contains(a.PipelineStepRunId)).ToListAsync();
            return (
                await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId),
                steps,
                attempts.OrderBy(a => ids.IndexOf(a.PipelineStepRunId)).ThenBy(a => a.Attempt).ToList(),
                await db.PipelineArtefacts.AsNoTracking().Where(a => a.PipelineRunId == runId).ToListAsync());
        });

    private async Task<T> WithDbAsync<T>(Func<SilexGisDbContext, Task<T>> ask)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await ask(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    private static async Task<Guid> PostAsync(HttpClient client, string route, object body)
    {
        var response = await client.PostAsJsonAsync(route, body);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>A compiler nobody may ask whether it confines its compiles.</summary>
    private sealed class Unasked : ISurveyCompiler
    {
        public bool IsAvailable => true;

        public bool Confined => throw new InvalidOperationException("Nobody needs to know.");

        public string? Version => null;

        public Task<SurveyCompileResult> CompileAsync(
            SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct) =>
            throw new NotSupportedException("Nothing is compiled here.");
    }
}
