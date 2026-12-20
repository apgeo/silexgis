// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Headers;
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
using SilexGis.Infrastructure.Pipelines.Steps;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// A repository's build through the routes that read and steer it: the build with its steps, a
/// step's log read piece by piece, stopping it, running it again, and the pipeline file's schema —
/// and who may do each, what a caller who may not place the cave is told, and what never reaches
/// an answer.
/// </summary>
/// <remarks>
/// Every repository is made by the test, on disk, of an invented Therion project, read through a
/// <c>file://</c> address the test host allows, and compiled by a stand-in compiler that writes a
/// marker into its log. Nothing here is a real cave.
/// </remarks>
public sealed class PipelineRunTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string InventedConfig =
        "encoding utf-8\nsource cave.th\nlayout local\n  scale 1 500\nendlayout\nexport map -o cave.pdf -layout local\n";

    private const string InventedSurvey =
        "encoding utf-8\nsurvey invented_cave\n  centreline\n    data normal from to length compass clino\n"
        + "    1 2 10.0 0 0\n    2 3 8.5 90 -5\n  endcentreline\nendsurvey\n";

    /// <summary>A line the stand-in compiler prints, which no answer but a step's log may carry.</summary>
    private const string Marker = "zq-tool-output-marker-7731";

    private readonly PostgresFixture postgres;
    private readonly string filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-piperun-{Guid.NewGuid():N}");
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly StandInCompiler compiler = new();
    private readonly ReleaseCut cut = new();
    private readonly SilexGisApiFactory factory;
    private readonly List<string> answers = [];

    private HttpClient owner = null!;
    private HttpClient viewer = null!;
    private long caveTypeId;

    public PipelineRunTests(PostgresFixture postgres)
    {
        this.postgres = postgres;
        factory = Host(enabled: true);
    }

    private SilexGisApiFactory Host(bool enabled, Action<IServiceCollection>? more = null) => new(
        postgres.ConnectionString,
        new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
            ["Pipeline:Enabled"] = enabled ? "true" : "false",
            ["Pipeline:AllowLocalRepositories"] = "true",
            ["Pipeline:StoreMinFreeBytes"] = "1048576",
        },
        s =>
        {
            JobWorkers.RemoveFrom(s);
            foreach (var scheduler in s.Where(d => d.ImplementationType == typeof(PipelineScheduler)).ToList())
            {
                s.Remove(scheduler);
            }

            s.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(compiler));

            // Ahead of the real release step, which the engine and the runner take as the first of its type.
            s.AddSingleton(cut);
            s.Insert(0, ServiceDescriptor.Scoped<IApiStep, CutShortRelease>());

            // A step taken over after a failure in passing is opened at once: the release step fails in
            // passing on purpose here, and the fence's own wait after a take-over is tens of seconds.
            s.AddSingleton(new PipelineStepObserver { FenceSettle = TimeSpan.Zero, FencePoll = TimeSpan.FromMilliseconds(100) });
            more?.Invoke(s);
        });

    public async ValueTask InitializeAsync()
    {
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"pipe-run-own-{suffix}@t.local");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"pipe-run-read-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"pipe-run-own-{suffix}@t.local");
        viewer = await AuthHelper.BearerClientAsync(factory, $"pipe-run-read-{suffix}@t.local");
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
        compiler.Release();
        factory.Dispose();
        UntrustedFiles.DeleteTree(filesRoot);
    }

    [Fact]
    public async Task A_build_is_answered_with_its_steps_and_what_its_owner_may_do_and_no_tool_output()
    {
        var (projectId, _) = await LinkedRepositoryAsync();

        var runId = await BuildAndRunAsync(projectId);
        var run = await GetRunAsync(owner, runId);

        run.GetProperty("status").GetString().ShouldBe("succeeded");
        run.GetProperty("definitionSource").GetString().ShouldBe("project");
        run.GetProperty("template").GetString().ShouldBe(PipelineDefinition.DefaultTemplate);
        run.GetProperty("surveyUploadId").ValueKind.ShouldBe(JsonValueKind.Null);
        run.GetProperty("releaseNumber").GetInt32().ShouldBe(1);
        run.GetProperty("releaseUnchanged").GetBoolean().ShouldBeFalse();
        run.GetProperty("canCancel").GetBoolean().ShouldBeFalse();
        run.GetProperty("canRetry").GetBoolean().ShouldBeTrue();
        run.GetProperty("cancelRequested").GetBoolean().ShouldBeFalse();
        run.GetProperty("problems").GetArrayLength().ShouldBe(0);
        run.GetProperty("warnings").GetArrayLength().ShouldBe(0);
        run.TryGetProperty("plan", out _).ShouldBeFalse();

        var steps = run.GetProperty("steps").EnumerateArray().ToList();
        steps.Select(s => s.GetProperty("stepId").GetString()).ShouldBe(["fetch", "inputs.main", "compile.main", "release"]);
        steps.ShouldAllBe(s => s.GetProperty("status").GetString() == "succeeded");
        steps.ShouldAllBe(s => s.GetProperty("attempt").GetInt32() == 1);
        steps.ShouldAllBe(s => !s.GetProperty("reused").GetBoolean());
        steps[0].GetProperty("logBytes").GetInt64().ShouldBeGreaterThan(0);
        steps[2].GetProperty("logBytes").GetInt64().ShouldBeGreaterThan(0);
        steps[1].GetProperty("dependsOn").EnumerateArray().Select(d => d.GetString()).ShouldBe(["fetch"]);
        steps[2].GetProperty("dependsOn").EnumerateArray().Select(d => d.GetString()).ShouldBe(["fetch", "inputs.main"]);
        steps[2].GetProperty("targetId").GetString().ShouldBe("main");
        steps[2].GetProperty("toolVersion").GetString().ShouldNotBeNull();

        // The list answers the same build the same way.
        var listed = (await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{projectId}/runs")).EnumerateArray().Single();
        listed.GetProperty("canRetry").GetBoolean().ShouldBeTrue();
        listed.GetProperty("steps").GetArrayLength().ShouldBe(4);

        // It recorded a release of the link and wrote nothing to the cave: no survey version.
        var caveId = await WithDbAsync(db => db.PipelineProjects.Where(p => p.Id == projectId).Select(p => p.CaveFeatureId).SingleAsync());
        (await WithDbAsync(db => db.SurveyUploads.CountAsync(u => u.CaveFeatureId == caveId))).ShouldBe(0);
        (await WithDbAsync(db => db.PipelineRuns.Where(r => r.Id == runId).Select(r => r.ReleaseId).SingleAsync())).ShouldNotBeNull();

        // The compiler's words are in the compile's log, and nowhere else.
        (await WholeLogAsync(runId, "compile.main")).ShouldContain(Marker);
        answers.ShouldNotContain(a => a.Contains(Marker, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_step_s_stored_figures_are_answered_with_only_the_sources_reasons_and_confinements_the_lists_know()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        var runId = await BuildAndRunAsync(projectId);
        const string Schema = StepContract.ResourcesSchema;
        await SetResourcesAsync(runId, "fetch",
            $$$"""{"schema":"{{{Schema}}}","source":"wait4","wallMs":1200,"killedBy":"<b>gone</b>","confinement":{"mechanism":"chroot"}}""");
        await SetResourcesAsync(runId, "inputs.main",
            $$$"""{"schema":"{{{Schema}}}","source":"wait4","wallMs":900,"killedBy":"oom","confinement":{"mechanism":"landlock"}}""");
        await SetResourcesAsync(runId, "compile.main",
            $$$"""{"schema":"{{{Schema}}}","source":"somewhere-else","wallMs":5}""");

        var steps = (await GetRunAsync(owner, runId)).GetProperty("steps").EnumerateArray()
            .ToDictionary(s => s.GetProperty("stepId").GetString()!, s => s.GetProperty("resources"));

        // A reason or a mechanism no list holds is dropped, and the figures beside it are kept.
        steps["fetch"].GetProperty("source").GetString().ShouldBe("wait4");
        steps["fetch"].GetProperty("wallMs").GetInt64().ShouldBe(1200);
        steps["fetch"].GetProperty("killedBy").ValueKind.ShouldBe(JsonValueKind.Null);
        steps["fetch"].GetProperty("confinement").ValueKind.ShouldBe(JsonValueKind.Null);

        // The control: known words are answered as stored.
        steps["inputs.main"].GetProperty("killedBy").GetString().ShouldBe("oom");
        steps["inputs.main"].GetProperty("confinement").GetString().ShouldBe("landlock");

        // A source no list holds makes the whole summary unknown.
        steps["compile.main"].ValueKind.ShouldBe(JsonValueKind.Null);
    }

    private async Task SetResourcesAsync(Guid runId, string stepId, string resources)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineStepRuns
            .Where(s => s.PipelineRunId == runId && s.StepId == stepId)
            .ExecuteUpdateAsync(x => x.SetProperty(s => s.Resources, resources))).ShouldBe(1);
    }

    [Fact]
    public async Task A_log_is_read_piece_by_piece_by_offset_until_it_is_complete()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        compiler.LongLog = true;
        var runId = await BuildAndRunAsync(projectId);
        var step = (await GetRunAsync(owner, runId)).GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("stepId").GetString() == "compile.main");
        var length = step.GetProperty("logBytes").GetInt64();

        // A limit of one byte answers one whole chunk at a time; the pieces join into the whole log.
        var text = new System.Text.StringBuilder();
        long offset = 0;
        var pieces = 0;
        while (true)
        {
            var piece = await LogAsync(owner, runId, "compile.main", offset, limit: 1);
            piece.GetProperty("offset").GetInt64().ShouldBe(offset);
            var next = piece.GetProperty("nextOffset").GetInt64();
            next.ShouldBeGreaterThanOrEqualTo(offset);
            text.Append(piece.GetProperty("text").GetString());
            pieces++;
            if (piece.GetProperty("complete").GetBoolean())
            {
                next.ShouldBe(length);
                break;
            }

            next.ShouldBeGreaterThan(offset);
            offset = next;
            pieces.ShouldBeLessThan(1000);
        }

        pieces.ShouldBeGreaterThan(2);
        text.ToString().ShouldBe(await WholeLogAsync(runId, "compile.main"));
        text.ToString().ShouldContain(Marker);

        // An offset inside a chunk answers from that chunk's start; one past the end, nothing more.
        var inside = await LogAsync(owner, runId, "compile.main", offset: 1, limit: 65_536);
        inside.GetProperty("offset").GetInt64().ShouldBe(0);
        inside.GetProperty("complete").GetBoolean().ShouldBeTrue();
        var past = await LogAsync(owner, runId, "compile.main", offset: length, limit: 65_536);
        past.GetProperty("text").GetString().ShouldBeEmpty();
        past.GetProperty("nextOffset").GetInt64().ShouldBe(length);
        past.GetProperty("complete").GetBoolean().ShouldBeTrue();
        past.GetProperty("truncated").GetBoolean().ShouldBeFalse();
    }

    [Theory]
    [InlineData("?limit=0")]
    [InlineData("?limit=262145")]
    [InlineData("?offset=-1")]
    public async Task A_log_asked_for_outside_its_bounds_is_refused(string query)
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        var runId = await BuildAndRunAsync(projectId);

        var response = await owner.GetAsync($"/api/v1/pipeline-runs/{runId}/steps/fetch/log{query}");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await CodeAsync(response)).ShouldBe("validation.failed");
        (await owner.GetAsync($"/api/v1/pipeline-runs/{runId}/steps/fetch/log?limit=262144")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_step_or_a_run_that_is_not_there_is_not_found()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        var runId = await BuildAndRunAsync(projectId);

        var step = await owner.GetAsync($"/api/v1/pipeline-runs/{runId}/steps/compile.other/log");
        step.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CodeAsync(step)).ShouldBe("pipeline_step.not_found");

        var missing = Guid.NewGuid();
        foreach (var response in new[]
        {
            await owner.GetAsync($"/api/v1/pipeline-runs/{missing}"),
            await owner.GetAsync($"/api/v1/pipeline-runs/{missing}/steps/fetch/log"),
            await owner.PostAsync($"/api/v1/pipeline-runs/{missing}/cancel", null),
            await owner.PostAsJsonAsync($"/api/v1/pipeline-runs/{missing}/retry", new { fromStep = (string?)null }),
        })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await CodeAsync(response)).ShouldBe("pipeline_run.not_found");
        }
    }

    [Fact]
    public async Task Every_new_route_wants_a_session()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        var runId = await BuildAndRunAsync(projectId);
        var anonymous = factory.CreateClient();

        (await anonymous.GetAsync($"/api/v1/pipeline-runs/{runId}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync($"/api/v1/pipeline-runs/{runId}/steps/fetch/log")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsync($"/api/v1/pipeline-runs/{runId}/cancel", null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsJsonAsync($"/api/v1/pipeline-runs/{runId}/retry", new { fromStep = "fetch" })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync("/api/v1/pipelines/schema/therion-1.json")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_reader_of_the_cave_sees_a_build_but_may_not_read_its_logs_stop_it_or_run_it_again()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        var runId = await BuildAndRunAsync(projectId);

        var run = await GetRunAsync(viewer, runId);
        run.GetProperty("canRetry").GetBoolean().ShouldBeFalse();
        run.GetProperty("canCancel").GetBoolean().ShouldBeFalse();
        (await viewer.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{projectId}/runs"))
            .EnumerateArray().Single().GetProperty("canRetry").GetBoolean().ShouldBeFalse();

        // The log is the one that matters: it holds the tool's own output.
        foreach (var response in new[]
        {
            await viewer.GetAsync($"/api/v1/pipeline-runs/{runId}/steps/compile.main/log"),
            await viewer.PostAsJsonAsync($"/api/v1/pipeline-runs/{runId}/retry", new { fromStep = "release" }),
            await viewer.PostAsync($"/api/v1/pipeline-runs/{runId}/cancel", null),
        })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await CodeAsync(response)).ShouldBe("acl.forbidden");
        }

        (await RunIdsAsync(projectId)).ShouldBe([runId]);
    }

    [Fact]
    public async Task A_reader_who_may_not_place_the_cave_is_told_there_is_no_such_build()
    {
        var (projectId, _) = await LinkedRepositoryAsync(locationProtected: true);
        var runId = await BuildAndRunAsync(projectId);

        foreach (var response in new[]
        {
            await viewer.GetAsync($"/api/v1/pipeline-runs/{runId}"),
            await viewer.GetAsync($"/api/v1/pipeline-runs/{runId}/steps/fetch/log"),
            await viewer.PostAsync($"/api/v1/pipeline-runs/{runId}/cancel", null),
            await viewer.PostAsJsonAsync($"/api/v1/pipeline-runs/{runId}/retry", new { fromStep = (string?)null }),
        })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await CodeAsync(response)).ShouldBe("pipeline_run.not_found");
        }

        var runs = await viewer.GetAsync($"/api/v1/pipeline-projects/{projectId}/runs");
        runs.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CodeAsync(runs)).ShouldBe("pipeline_project.not_found");
        (await owner.GetAsync($"/api/v1/pipeline-runs/{runId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_refusal_naming_a_repository_file_answers_the_fixed_sentence_and_keeps_the_name_for_the_log()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(false), repository.Url, thconfig: "zq-path-marker/thconfig");

        var runId = await BuildAndRunAsync(projectId);
        var run = await GetRunAsync(owner, runId);

        run.GetProperty("status").GetString().ShouldBe("failed");
        // The reading opens the configuration before the compile does, so it is the step refused.
        var reading = run.GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("stepId").GetString() == "inputs.main");
        var code = reading.GetProperty("errorCode").GetString()!;
        code.ShouldBe(SurveyPipelineFailures.SourceMissing);
        reading.GetProperty("errorMessage").GetString().ShouldBe(PipelineFailureSentences.For(code));
        run.GetProperty("errorMessage").GetString().ShouldBe(PipelineFailureSentences.For(code));
        (await WholeLogAsync(runId, "inputs.main")).ShouldContain("zq-path-marker");
        answers.ShouldNotContain(a => a.Contains("zq-path-marker", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_refused_pipeline_file_is_answered_with_its_problems_where_they_are_and_cannot_be_run_again()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey), (PipelineDefinition.FileName, "version: 1\nkind: therion-project\nversion: 1\n"));
        var projectId = await LinkAsync(await CreateCaveAsync(false), repository.Url);

        var runId = await BuildAndRunAsync(projectId);
        var run = await GetRunAsync(owner, runId);

        run.GetProperty("errorCode").GetString().ShouldBe(PipelineFile.DuplicateKey);
        var problem = run.GetProperty("problems").EnumerateArray().First();
        problem.GetProperty("code").GetString().ShouldBe(PipelineFile.DuplicateKey);
        (problem.GetProperty("line").GetInt32(), problem.GetProperty("column").GetInt32()).ShouldBe((3, 1));
        problem.GetProperty("message").GetString().ShouldNotBeNullOrEmpty();
        problem.TryGetProperty("pointer", out _).ShouldBeFalse();
        run.GetProperty("canRetry").GetBoolean().ShouldBeFalse();

        var retry = await owner.PostAsJsonAsync($"/api/v1/pipeline-runs/{runId}/retry", new { fromStep = (string?)null });
        retry.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(retry)).ShouldBe("pipeline_run.not_retryable");
    }

    [Fact]
    public async Task A_compile_that_fails_is_run_again_on_the_same_commit_reusing_the_fetch()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        compiler.Fails = true;
        var failedId = await BuildAndRunAsync(projectId);
        var failed = await GetRunAsync(owner, failedId);
        failed.GetProperty("status").GetString().ShouldBe("failed");
        failed.GetProperty("errorCode").GetString().ShouldBe(SurveyPipelineFailures.CompileFailed);
        failed.GetProperty("surveyUploadId").ValueKind.ShouldBe(JsonValueKind.Null);
        (await WholeLogAsync(failedId, "compile.main")).ShouldContain(Marker);

        compiler.Fails = false;
        var calls = compiler.Calls;
        var retryId = await RetryAsync(failedId, fromStep: null);
        await DrainAsync();

        var retried = await GetRunAsync(owner, retryId);
        retried.GetProperty("status").GetString().ShouldBe("succeeded");
        retried.GetProperty("trigger").GetString().ShouldBe("retry");
        retried.GetProperty("retryOfRunId").GetGuid().ShouldBe(failedId);
        retried.GetProperty("retryFromStep").GetString().ShouldBe("compile.main");
        retried.GetProperty("commitSha").GetString().ShouldBe(failed.GetProperty("commitSha").GetString());
        compiler.Calls.ShouldBe(calls + 1);
        await ShortCutAsync(retryId, expected: true);
    }

    [Fact]
    public async Task A_compile_that_runs_out_of_time_fails_its_step_as_timed_out()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        compiler.TimesOut = true;

        var runId = await BuildAndRunAsync(projectId);

        var run = await GetRunAsync(owner, runId);
        run.GetProperty("status").GetString().ShouldBe("failed");
        run.GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("stepId").GetString() == "compile.main")
            .GetProperty("errorCode").GetString().ShouldBe(PipelineFailureSentences.StepTimeout);
    }

    [Fact]
    public async Task Running_again_from_a_named_step_reuses_what_comes_before_it()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        var firstId = await BuildAndRunAsync(projectId);
        var calls = compiler.Calls;

        var retryId = await RetryAsync(firstId, "release");
        await DrainAsync();

        var run = await GetRunAsync(owner, retryId);
        run.GetProperty("status").GetString().ShouldBe("succeeded");
        var steps = run.GetProperty("steps").EnumerateArray().ToDictionary(s => s.GetProperty("stepId").GetString()!);
        steps["compile.main"].GetProperty("reused").GetBoolean().ShouldBeTrue();
        steps["release"].GetProperty("reused").GetBoolean().ShouldBeFalse();
        compiler.Calls.ShouldBe(calls);
    }

    [Fact]
    public async Task A_reused_step_still_reads_as_reused_once_retention_took_the_build_it_was_reused_from()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        var firstId = await BuildAndRunAsync(projectId);
        var retryId = await RetryAsync(firstId, "release");
        await DrainAsync();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.PipelineRuns.Where(r => r.Id == firstId).ExecuteDeleteAsync()).ShouldBe(1);
            (await db.PipelineStepRuns.AsNoTracking().Where(s => s.PipelineRunId == retryId)
                .AllAsync(s => s.ReusedFromStepRunId == null)).ShouldBeTrue();
        }

        var steps = (await GetRunAsync(owner, retryId)).GetProperty("steps").EnumerateArray()
            .ToDictionary(s => s.GetProperty("stepId").GetString()!);
        steps["compile.main"].GetProperty("reused").GetBoolean().ShouldBeTrue();
        steps["release"].GetProperty("reused").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Each_refusal_of_a_run_again_has_its_code()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        var builtId = await BuildAndRunAsync(projectId);

        // Nothing failed, and no step is named.
        var nothing = await owner.PostAsJsonAsync($"/api/v1/pipeline-runs/{builtId}/retry", new { fromStep = (string?)null });
        nothing.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(nothing)).ShouldBe("pipeline_run.nothing_to_retry");
        var empty = await owner.PostAsync($"/api/v1/pipeline-runs/{builtId}/retry", null);
        empty.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(empty)).ShouldBe("pipeline_run.nothing_to_retry");

        // A step the build does not have, and one no build could have.
        var unknown = await owner.PostAsJsonAsync($"/api/v1/pipeline-runs/{builtId}/retry", new { fromStep = "compile.other" });
        unknown.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await CodeAsync(unknown)).ShouldBe("pipeline_run.step_unknown");
        var malformed = await owner.PostAsJsonAsync($"/api/v1/pipeline-runs/{builtId}/retry", new { fromStep = "Not A Step!" });
        malformed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await CodeAsync(malformed)).ShouldBe("validation.failed");
        (await owner.PostAsJsonAsync($"/api/v1/pipeline-runs/{builtId}/retry", new { fromStep = new string('a', 101) }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // A build that has not ended; and an ended one after which another build was made.
        var queuedId = await BuildAsync(projectId);
        var unfinished = await owner.PostAsJsonAsync($"/api/v1/pipeline-runs/{queuedId}/retry", new { fromStep = "fetch" });
        unfinished.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(unfinished)).ShouldBe("pipeline_run.not_finished");
        var superseded = await owner.PostAsJsonAsync($"/api/v1/pipeline-runs/{builtId}/retry", new { fromStep = "release" });
        superseded.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(superseded)).ShouldBe("pipeline_run.superseded");
        await DrainAsync();
        (await GetRunAsync(owner, builtId)).GetProperty("canRetry").GetBoolean().ShouldBeFalse();
        (await GetRunAsync(owner, queuedId)).GetProperty("canRetry").GetBoolean().ShouldBeTrue();

        // A build of the first plan format is listed, never run again.
        await WithDbAsync(db => db.PipelineRuns.Where(r => r.Id == queuedId)
            .ExecuteUpdateAsync(x => x.SetProperty(r => r.PlanSchema, RunPlan.SchemaV1)));
        var old = await owner.PostAsJsonAsync($"/api/v1/pipeline-runs/{queuedId}/retry", new { fromStep = "release" });
        old.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(old)).ShouldBe("pipeline_run.not_retryable");
        (await GetRunAsync(owner, queuedId)).GetProperty("canRetry").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Only_the_latest_build_is_run_again_and_an_older_one_says_a_later_one_superseded_it()
    {
        var (projectId, repository) = await LinkedRepositoryAsync();
        compiler.Fails = true;
        var olderId = await BuildAndRunAsync(projectId);
        var older = await GetRunAsync(owner, olderId);
        older.GetProperty("superseded").GetBoolean().ShouldBeFalse();
        older.GetProperty("canRetry").GetBoolean().ShouldBeTrue();

        repository.Commit(("cave.th", InventedSurvey + "# a later commit\n"));
        var newerId = await BuildAndRunAsync(projectId);

        older = await GetRunAsync(owner, olderId);
        older.GetProperty("status").GetString().ShouldBe("failed");
        older.GetProperty("superseded").GetBoolean().ShouldBeTrue();
        older.GetProperty("canRetry").GetBoolean().ShouldBeFalse();
        var newer = await GetRunAsync(owner, newerId);
        newer.GetProperty("superseded").GetBoolean().ShouldBeFalse();
        newer.GetProperty("canRetry").GetBoolean().ShouldBeTrue();

        // The list answers the same.
        var listed = (await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{projectId}/runs")).EnumerateArray()
            .ToDictionary(r => r.GetProperty("id").GetGuid(), r => (r.GetProperty("superseded").GetBoolean(), r.GetProperty("canRetry").GetBoolean()));
        listed[olderId].ShouldBe((true, false));
        listed[newerId].ShouldBe((false, true));

        var refused = await owner.PostAsJsonAsync($"/api/v1/pipeline-runs/{olderId}/retry", new { fromStep = (string?)null });
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(refused)).ShouldBe("pipeline_run.superseded");
        (await RunIdsAsync(projectId)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task Running_the_latest_build_again_on_its_own_commit_never_moves_the_head_seen_back()
    {
        var (projectId, repository) = await LinkedRepositoryAsync();
        compiler.Fails = true;
        var failedId = await BuildAndRunAsync(projectId);
        var built = (await GetRunAsync(owner, failedId)).GetProperty("commitSha").GetString()!;

        // The branch moved on and a look saw its new head before anything built it.
        var later = repository.Commit(("cave.th", InventedSurvey + "# a later commit\n"));
        await WithDbAsync(db => db.PipelineProjects.Where(p => p.Id == projectId)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.LastSeenCommit, later)));

        compiler.Fails = false;
        var retryId = await RetryAsync(failedId, fromStep: null);
        await DrainAsync();

        var retried = await GetRunAsync(owner, retryId);
        retried.GetProperty("status").GetString().ShouldBe("succeeded");
        retried.GetProperty("commitSha").GetString().ShouldBe(built);
        (await WithDbAsync(db => db.PipelineProjects.AsNoTracking().Where(p => p.Id == projectId).Select(p => p.LastSeenCommit).SingleAsync()))
            .ShouldBe(later);
    }

    [Fact]
    public async Task A_build_made_before_the_links_address_changed_is_not_run_again_and_a_rename_changes_nothing()
    {
        var (projectId, repository) = await LinkedRepositoryAsync();
        compiler.Fails = true;
        var runId = await BuildAndRunAsync(projectId);
        (await GetRunAsync(owner, runId)).GetProperty("canRetry").GetBoolean().ShouldBeTrue();

        await EditLinkAsync(projectId, repository.Url, "main", "Renamed invented repository");
        (await GetRunAsync(owner, runId)).GetProperty("canRetry").GetBoolean().ShouldBeTrue();

        // Another repository on the same branch name: a run again would build the old one's snapshot.
        var other = TestGitRepository.Create(filesRoot);
        other.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey + "# another repository\n"));
        await EditLinkAsync(projectId, other.Url, "main");

        var run = await GetRunAsync(owner, runId);
        run.GetProperty("canRetry").GetBoolean().ShouldBeFalse();
        run.GetProperty("superseded").GetBoolean().ShouldBeFalse();
        var refused = await owner.PostAsJsonAsync($"/api/v1/pipeline-runs/{runId}/retry", new { fromStep = (string?)null });
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(refused)).ShouldBe("pipeline_run.not_retryable");
    }

    [Fact]
    public async Task A_build_of_another_branch_than_the_link_builds_now_is_not_run_again_even_once_the_branch_is_back()
    {
        var (projectId, repository) = await LinkedRepositoryAsync();
        compiler.Fails = true;
        var runId = await BuildAndRunAsync(projectId);

        await EditLinkAsync(projectId, repository.Url, "elsewhere");
        (await GetRunAsync(owner, runId)).GetProperty("canRetry").GetBoolean().ShouldBeFalse();
        var refused = await owner.PostAsJsonAsync($"/api/v1/pipeline-runs/{runId}/retry", new { fromStep = (string?)null });
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(refused)).ShouldBe("pipeline_run.not_retryable");

        // The branch's name is the same again, but what it held may not be.
        await EditLinkAsync(projectId, repository.Url, "main");
        (await GetRunAsync(owner, runId)).GetProperty("canRetry").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task A_run_again_of_a_build_pruned_between_its_read_and_its_save_is_answered_not_found()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        compiler.Fails = true;
        var runId = await BuildAndRunAsync(projectId);

        // Retention deletes the build in the instant between the route's checks and its save.
        var meanwhile = new BeforeFirstSave<PipelineRun>(
            r => r.RetryOfRunId == runId,
            () => WithDbAsync(db => db.PipelineRuns.Where(r => r.Id == runId).ExecuteDeleteAsync()));
        using var host = Host(enabled: true, s => s.ConfigureDbContext<SilexGisDbContext>(o => o.AddInterceptors(meanwhile)));
        var client = await AuthHelper.BearerClientAsync(host, $"pipe-run-own-{suffix}@t.local");

        var response = await client.PostAsJsonAsync($"/api/v1/pipeline-runs/{runId}/retry", new { fromStep = (string?)null });

        meanwhile.Fired.ShouldBeTrue("the build has to go between the route's look and its save");
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound, await response.Content.ReadAsStringAsync());
        (await CodeAsync(response)).ShouldBe("pipeline_run.not_found");
        (await RunIdsAsync(projectId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Two_runs_again_at_once_queue_one_build()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        var builtId = await BuildAndRunAsync(projectId);

        var answered = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            owner.PostAsJsonAsync($"/api/v1/pipeline-runs/{builtId}/retry", new { fromStep = "release" })));

        answered.Count(r => r.StatusCode == HttpStatusCode.Accepted).ShouldBe(1);
        foreach (var refused in answered.Where(r => r.StatusCode != HttpStatusCode.Accepted))
        {
            // Refused as busy when it got as far as the one-build-at-a-time guard, or as superseded
            // when the build the first one queued was already there to read.
            refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await CodeAsync(refused)).ShouldBeOneOf("pipeline_project.busy", "pipeline_run.superseded");
        }

        (await RunIdsAsync(projectId)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_run_again_builds_the_stored_commit_after_the_branch_moved_and_the_head_once_the_snapshot_is_gone()
    {
        var (projectId, repository) = await LinkedRepositoryAsync();
        var firstId = await BuildAndRunAsync(projectId);
        var first = (await GetRunAsync(owner, firstId)).GetProperty("commitSha").GetString()!;
        var moved = repository.Commit(("cave.th", InventedSurvey + "# a later commit\n"));

        var sameId = await RetryAsync(firstId, "compile.main");
        await DrainAsync();
        (await GetRunAsync(owner, sameId)).GetProperty("commitSha").GetString().ShouldBe(first);
        await ShortCutAsync(sameId, expected: true);

        // The snapshot is gone from every build that stored it: the fetch builds the branch's head.
        await WithDbAsync(db => db.PipelineArtefacts.Where(a => a.Port == "source" && db.PipelineRuns.Any(r => r.Id == a.PipelineRunId && r.PipelineProjectId == projectId))
            .ExecuteDeleteAsync());
        var headId = await RetryAsync(sameId, "compile.main");
        await DrainAsync();
        var head = await GetRunAsync(owner, headId);
        head.GetProperty("commitSha").GetString().ShouldBe(moved);
        head.GetProperty("status").GetString().ShouldBe("succeeded");
        await ShortCutAsync(headId, expected: false);
    }

    [Fact]
    public async Task A_build_stopped_during_its_compile_ends_cancelled_and_a_second_stop_or_a_stop_of_an_ended_build_is_answered()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        compiler.Hold();
        var runId = await BuildAsync(projectId);
        var draining = DrainAsync();
        await compiler.Started.Task.WaitAsync(TimeSpan.FromSeconds(60));

        var running = await GetRunAsync(owner, runId);
        running.GetProperty("canCancel").GetBoolean().ShouldBeTrue();
        running.GetProperty("canRetry").GetBoolean().ShouldBeFalse();
        var progress = running.GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("stepId").GetString() == "compile.main");
        progress.GetProperty("status").GetString().ShouldBe("running");

        var first = await owner.PostAsync($"/api/v1/pipeline-runs/{runId}/cancel", null);
        first.StatusCode.ShouldBe(HttpStatusCode.Accepted, await first.Content.ReadAsStringAsync());
        var asked = await first.Content.ReadFromJsonAsync<JsonElement>();
        asked.GetProperty("cancelRequested").GetBoolean().ShouldBeTrue();
        asked.GetProperty("canCancel").GetBoolean().ShouldBeFalse();
        var second = await owner.PostAsync($"/api/v1/pipeline-runs/{runId}/cancel", null);
        second.StatusCode.ShouldBe(HttpStatusCode.Accepted);

        await draining.WaitAsync(TimeSpan.FromSeconds(120));
        var run = await GetRunAsync(owner, runId);
        run.GetProperty("status").GetString().ShouldBe("cancelled");
        run.GetProperty("surveyUploadId").ValueKind.ShouldBe(JsonValueKind.Null);
        run.GetProperty("canRetry").GetBoolean().ShouldBeTrue();
        run.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("status").GetString())
            .ShouldBe(["succeeded", "succeeded", "cancelled", "cancelled"]);
        compiler.SawCancel.ShouldBeTrue();

        var ended = await owner.PostAsync($"/api/v1/pipeline-runs/{runId}/cancel", null);
        ended.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(ended)).ShouldBe("pipeline_run.not_active");

        // Run again from where it stopped: the compile.
        compiler.Release();
        var retryId = await RetryAsync(runId, fromStep: null);
        await DrainAsync();
        var retried = await GetRunAsync(owner, retryId);
        retried.GetProperty("retryFromStep").GetString().ShouldBe("compile.main");
        retried.GetProperty("status").GetString().ShouldBe("succeeded");
    }

    [Fact]
    public async Task A_queued_build_is_stopped_at_once_and_a_repository_with_a_build_under_way_is_not_unlinked()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        var runId = await BuildAsync(projectId);

        var unlink = await owner.DeleteAsync($"/api/v1/pipeline-projects/{projectId}");
        unlink.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(unlink)).ShouldBe("pipeline_project.busy");

        var cancel = await owner.PostAsync($"/api/v1/pipeline-runs/{runId}/cancel", null);
        cancel.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await cancel.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString().ShouldBe("cancelled");

        (await owner.DeleteAsync($"/api/v1/pipeline-projects/{projectId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_build_stopped_before_its_fetch_ran_is_run_again_from_its_fetch()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        var runId = await BuildAsync(projectId);
        (await owner.PostAsync($"/api/v1/pipeline-runs/{runId}/cancel", null)).StatusCode.ShouldBe(HttpStatusCode.Accepted);

        var stopped = await GetRunAsync(owner, runId);
        stopped.GetProperty("status").GetString().ShouldBe("cancelled");
        stopped.GetProperty("steps").EnumerateArray().Single().GetProperty("status").GetString().ShouldBe("cancelled");
        stopped.GetProperty("canRetry").GetBoolean().ShouldBeTrue();

        var retryId = await RetryAsync(runId, fromStep: null);
        await DrainAsync();
        var retried = await GetRunAsync(owner, retryId);
        retried.GetProperty("retryFromStep").GetString().ShouldBe("fetch");
        retried.GetProperty("status").GetString().ShouldBe("succeeded");
    }

    [Fact]
    public async Task The_pipeline_files_schema_is_served_with_its_tag_and_asked_again_answers_not_modified()
    {
        var status = await owner.GetFromJsonAsync<JsonElement>("/api/v1/pipelines/status");
        var name = status.GetProperty("fileSchema").GetString();
        name.ShouldBe("therion-1.json");

        var response = await owner.GetAsync($"/api/v1/pipelines/schema/{name}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/schema+json");
        (await response.Content.ReadAsStringAsync()).ShouldBe(PipelineSchemas.TherionProjectV1);
        var tag = response.Headers.ETag.ShouldNotBeNull();
        response.Headers.CacheControl!.Private.ShouldBeTrue();
        response.Headers.CacheControl.MaxAge.ShouldBe(TimeSpan.FromHours(1));

        using var again = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/pipelines/schema/{name}");
        again.Headers.IfNoneMatch.Add(tag);
        (await owner.SendAsync(again)).StatusCode.ShouldBe(HttpStatusCode.NotModified);
        using var other = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/pipelines/schema/{name}");
        other.Headers.IfNoneMatch.Add(new EntityTagHeaderValue("\"another\""));
        (await owner.SendAsync(other)).StatusCode.ShouldBe(HttpStatusCode.OK);

        foreach (var missing in new[] { "run-plan-2.json", "therion-2.json", "THERION-1.JSON" })
        {
            var refused = await owner.GetAsync($"/api/v1/pipelines/schema/{missing}");
            refused.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await CodeAsync(refused)).ShouldBe("pipeline.schema_not_found");
        }
    }

    [Fact]
    public async Task Switched_off_every_new_route_answers_that_builds_are_not_offered()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        var runId = await BuildAndRunAsync(projectId);

        using var off = Host(enabled: false);
        var client = await AuthHelper.BearerClientAsync(off, $"pipe-run-own-{suffix}@t.local");
        foreach (var response in new[]
        {
            await client.GetAsync($"/api/v1/pipeline-runs/{runId}"),
            await client.GetAsync($"/api/v1/pipeline-runs/{runId}/steps/fetch/log"),
            await client.PostAsync($"/api/v1/pipeline-runs/{runId}/cancel", null),
            await client.PostAsJsonAsync($"/api/v1/pipeline-runs/{runId}/retry", new { fromStep = "release" }),
            await client.GetAsync("/api/v1/pipelines/schema/therion-1.json"),
            await client.DeleteAsync($"/api/v1/pipeline-projects/{projectId}"),
        })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await CodeAsync(response)).ShouldBe("pipeline.disabled");
        }
    }

    [Fact]
    public async Task A_failed_build_whose_account_to_tell_is_gone_still_ends_and_leaves_its_repository_free()
    {
        // The account that linked the repository owns nothing else, so nothing stops its deletion.
        var (projectId, _) = await LinkedRepositoryAsync();
        var goneId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"pipe-run-gone-{suffix}@t.local");
        await WithDbAsync(db => db.PipelineProjects.Where(p => p.Id == projectId).ExecuteUpdateAsync(x => x.SetProperty(p => p.CreatedBy, goneId)));
        (await WithDbAsync(db => db.Users.Where(u => u.Id == goneId).ExecuteDeleteAsync())).ShouldBe(1);

        // A build the watch started acts for the project's maker, the account that is gone.
        compiler.Fails = true;
        var runId = await WithDbAsync(async db =>
        {
            var project = await db.PipelineProjects.SingleAsync(p => p.Id == projectId);
            var queued = PipelineBuilds.Queue(db, project, PipelineTrigger.Poll, commit: null, requestedBy: null, factory.Services.GetRequiredService<TimeProvider>());
            await db.SaveChangesAsync();
            return queued.Id;
        });
        await DrainAsync();

        var run = await GetRunAsync(owner, runId);
        run.GetProperty("status").GetString().ShouldBe("failed");
        run.GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("stepId").GetString() == "compile.main")
            .GetProperty("status").GetString().ShouldBe("failed");
        (await WithDbAsync(db => db.Notifications.CountAsync(n => n.RecipientUserId == goneId))).ShouldBe(0);

        // Nothing of it holds the repository: it is built again at once.
        compiler.Fails = false;
        var again = await GetRunAsync(owner, await BuildAndRunAsync(projectId));
        again.GetProperty("status").GetString().ShouldBe("succeeded");
    }

    [Fact]
    public async Task A_release_step_cut_short_by_its_timeout_records_no_release_and_fails_with_the_steps_code()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        cut.Mode = ReleaseCutMode.Hang;
        Guid runId;
        try
        {
            runId = await BuildAsync(projectId);

            // The step's timeout is made short once it is planned, before its job is claimed.
            await DrainAsync(() => WithDbAsync(db => db.PipelineStepRuns
                .Where(s => s.PipelineRunId == runId && s.StepId == "release")
                .ExecuteUpdateAsync(x => x.SetProperty(s => s.TimeoutSeconds, 2))));
        }
        finally
        {
            cut.Mode = ReleaseCutMode.None;
        }

        await NoReleaseAndTheRunFailedAsync(projectId, runId, PipelineFailureSentences.StepTimeout);
    }

    [Fact]
    public async Task A_release_step_cut_short_by_a_failure_in_passing_on_its_last_attempt_records_no_release()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        cut.Mode = ReleaseCutMode.Passing;
        Guid runId;
        try
        {
            runId = await BuildAndRunAsync(projectId);
        }
        finally
        {
            cut.Mode = ReleaseCutMode.None;
        }

        await NoReleaseAndTheRunFailedAsync(projectId, runId, PipelineFailureSentences.Unexpected);
    }

    [Fact]
    public async Task A_release_step_given_up_as_lost_records_no_release()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        cut.Mode = ReleaseCutMode.Passing;
        Guid runId;
        try
        {
            runId = await BuildAsync(projectId);

            // The step's job, put back after its first attempt, is gone before it runs again: the
            // step is left open with nothing that will close it but the sweep.
            await DrainAsync(() => WithDbAsync(db => db.ProcessingJobs
                .Where(j => j.Kind == ProcessingJobKinds.PipelineStep && j.Status == ProcessingJobStatus.Queued && j.Attempts >= 1)
                .ExecuteDeleteAsync()));
        }
        finally
        {
            cut.Mode = ReleaseCutMode.None;
        }

        (await GetRunAsync(owner, runId)).GetProperty("status").GetString().ShouldBe("running");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<PipelineEngine>().SweepOrphansAsync(CancellationToken.None)).ShouldBe(1);
        }

        await NoReleaseAndTheRunFailedAsync(projectId, runId, PipelineFailureSentences.StepLost);
    }

    [Fact]
    public async Task A_release_step_that_recorded_its_release_and_then_failed_in_passing_answers_the_same_release_on_its_next_attempt()
    {
        var (projectId, _) = await LinkedRepositoryAsync();
        cut.Mode = ReleaseCutMode.RecordedThenPassing;
        Guid runId;
        try
        {
            runId = await BuildAndRunAsync(projectId);
        }
        finally
        {
            cut.Mode = ReleaseCutMode.None;
        }

        var run = await GetRunAsync(owner, runId);
        run.GetProperty("status").GetString().ShouldBe("succeeded");
        run.GetProperty("releaseNumber").GetInt32().ShouldBe(1);
        run.GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("stepId").GetString() == "release")
            .GetProperty("attempt").GetInt32().ShouldBe(2);
        (await WithDbAsync(db => db.PipelineReleases.CountAsync(r => r.PipelineProjectId == projectId))).ShouldBe(1);
    }

    /// <summary>
    /// The run failed at its release step with <paramref name="code"/> and the link has no release;
    /// running the build again then records the link's first.
    /// </summary>
    private async Task NoReleaseAndTheRunFailedAsync(Guid projectId, Guid runId, string code)
    {
        var run = await GetRunAsync(owner, runId);
        run.GetProperty("status").GetString().ShouldBe("failed");
        var release = run.GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("stepId").GetString() == "release");
        release.GetProperty("status").GetString().ShouldBe("failed");
        release.GetProperty("errorCode").GetString().ShouldBe(code);
        run.GetProperty("releaseNumber").ValueKind.ShouldBe(JsonValueKind.Null);
        (await WithDbAsync(db => db.PipelineReleases.CountAsync(r => r.PipelineProjectId == projectId))).ShouldBe(0);

        var retried = await GetRunAsync(owner, await RetryAsync(runId, fromStep: null));
        await DrainAsync();
        retried = await GetRunAsync(owner, retried.GetProperty("id").GetGuid());
        retried.GetProperty("status").GetString().ShouldBe("succeeded");
        retried.GetProperty("releaseNumber").GetInt32().ShouldBe(1);
    }

    private async Task<(Guid ProjectId, TestGitRepository Repository)> LinkedRepositoryAsync(bool locationProtected = false)
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        return (await LinkAsync(await CreateCaveAsync(locationProtected), repository.Url), repository);
    }

    private async Task<JsonElement> GetRunAsync(HttpClient client, Guid runId)
    {
        var response = await client.GetAsync($"/api/v1/pipeline-runs/{runId}");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        answers.Add(body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private async Task<JsonElement> LogAsync(HttpClient client, Guid runId, string stepId, long offset, int limit)
    {
        var response = await client.GetAsync($"/api/v1/pipeline-runs/{runId}/steps/{stepId}/log?offset={offset}&limit={limit}");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>The whole of a step's log, as the route answers it.</summary>
    private async Task<string> WholeLogAsync(Guid runId, string stepId)
    {
        var piece = await LogAsync(owner, runId, stepId, 0, 262_144);
        piece.GetProperty("complete").GetBoolean().ShouldBeTrue();
        return piece.GetProperty("text").GetString()!;
    }

    private async Task<Guid> RetryAsync(Guid runId, string? fromStep)
    {
        var response = await owner.PostAsJsonAsync($"/api/v1/pipeline-runs/{runId}/retry", new { fromStep });
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, body);
        answers.Add(body);
        var run = JsonDocument.Parse(body).RootElement;
        run.GetProperty("status").GetString().ShouldBe("queued");
        return run.GetProperty("id").GetGuid();
    }

    /// <summary>Whether the run's fetch named a stored snapshot rather than fetching the commit again.</summary>
    private async Task ShortCutAsync(Guid runId, bool expected)
    {
        var data = await WithDbAsync(db => db.PipelineStepRuns.AsNoTracking()
            .Where(s => s.PipelineRunId == runId && s.StepId == "fetch").Select(s => s.ResultData).SingleAsync());
        using var json = JsonDocument.Parse(data!);
        json.RootElement.GetProperty("shortCut").GetBoolean().ShouldBe(expected);
    }

    private Task<List<Guid>> RunIdsAsync(Guid projectId) =>
        WithDbAsync(db => db.PipelineRuns.AsNoTracking().Where(r => r.PipelineProjectId == projectId).Select(r => r.Id).ToListAsync());

    private async Task<T> WithDbAsync<T>(Func<SilexGisDbContext, Task<T>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    private async Task<Guid> BuildAsync(Guid projectId)
    {
        var response = await owner.PostAsync($"/api/v1/pipeline-projects/{projectId}/builds", null);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, body);
        answers.Add(body);
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid();
    }

    private async Task<Guid> BuildAndRunAsync(Guid projectId)
    {
        var runId = await BuildAsync(projectId);
        await DrainAsync();
        return runId;
    }

    /// <summary>
    /// Turns the pipeline lane until no step is ready, making a put-back step due at once; runs
    /// <paramref name="beforeTurn"/>, when given, before every turn.
    /// </summary>
    private async Task DrainAsync(Func<Task>? beforeTurn = null)
    {
        var lane = new QueuePipeline.LaneWorker(
            factory.Services.GetRequiredService<IServiceScopeFactory>(), factory.Services.GetRequiredService<IConfiguration>());
        for (var turn = 0; turn < 40; turn++)
        {
            if (beforeTurn is not null)
            {
                await beforeTurn();
            }

            await WithDbAsync(db => db.ProcessingJobs
                .Where(j => j.Kind == ProcessingJobKinds.PipelineStep && j.Status == ProcessingJobStatus.Queued && j.NotBefore != null)
                .ExecuteUpdateAsync(x => x.SetProperty(j => j.NotBefore, (DateTimeOffset?)null)));
            if (!await lane.TurnAsync(CancellationToken.None))
            {
                return;
            }
        }
    }

    private async Task<Guid> LinkAsync(Guid caveId, string url, string thconfig = "thconfig")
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

    private async Task EditLinkAsync(Guid projectId, string url, string branch, string name = "Invented repository")
    {
        var response = await owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{projectId}", new
        {
            name,
            repositoryUrl = url,
            branch,
            username = (string?)null,
            token = (string?)null,
            clearToken = false,
            definition = DefaultSettings.Document(),
            watching = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private async Task<Guid> CreateCaveAsync(bool locationProtected)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Pipeline Cave {Guid.NewGuid():N}"[..30],
            caveTypeId,
            visibility = "authenticated",
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var code) ? code.GetString() : null;

    /// <summary>How the release step's stand-in cuts the real step short; none lets it run as it is.</summary>
    private enum ReleaseCutMode
    {
        None,

        /// <summary>Waits, before anything is recorded, until the step's own timeout stops it.</summary>
        Hang,

        /// <summary>Fails in passing, before anything is recorded, on every attempt.</summary>
        Passing,

        /// <summary>The first attempt records the release and then fails in passing; later attempts run as they are.</summary>
        RecordedThenPassing,
    }

    private sealed class ReleaseCut
    {
        public volatile ReleaseCutMode Mode;
    }

    /// <summary>
    /// The release step, cut short as <see cref="ReleaseCut.Mode"/> says: before the real step
    /// records anything, or — once — just after it recorded the release and before its attempt ended.
    /// </summary>
    private sealed class CutShortRelease(IServiceProvider services, ReleaseCut cut, SilexGisDbContext db) : IApiStep
    {
        public string Type => PipelineSteps.ReleaseRecord;

        public Task<bool> StillHoldsAsync(JsonElement resultData, CancellationToken ct) => Real().StillHoldsAsync(resultData, ct);

        public async Task<StepResult> ExecuteAsync(ApiStepContext context, CancellationToken ct)
        {
            switch (cut.Mode)
            {
                case ReleaseCutMode.Hang:
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    break;
                case ReleaseCutMode.Passing:
                    throw new TimeoutException("An invented failure in passing.");
                case ReleaseCutMode.RecordedThenPassing when await ReleaseOfAsync(context.Request.RunId) is null:
                    await Real().ExecuteAsync(context, CancellationToken.None);
                    (await ReleaseOfAsync(context.Request.RunId)).ShouldNotBeNull();
                    throw new TimeoutException("An invented failure in passing.");
            }

            return await Real().ExecuteAsync(context, ct);
        }

        private ReleaseRecordStep Real() => ActivatorUtilities.CreateInstance<ReleaseRecordStep>(services);

        private Task<Guid?> ReleaseOfAsync(Guid runId) =>
            db.PipelineRuns.AsNoTracking().Where(r => r.Id == runId).Select(r => r.ReleaseId).SingleAsync(CancellationToken.None);
    }

    /// <summary>
    /// The stand-in compiler with a marker line in every log it writes, and three ways to go
    /// wrong: a failed compile, one that runs out of time, and one held until its token is cancelled.
    /// </summary>
    private sealed class StandInCompiler : ISurveyCompiler
    {
        private readonly FakeSurveyCompiler good = new();
        // A failure before the model is written: one after it keeps the model and is no failure.
        private readonly FakeSurveyCompiler bad = new(
            logSaysFailed: true, [.. RepositoryScaffold.ExpectedOutputs(["lox", "3d"], 500).Select(o => o.RelativePath)]);
        private TaskCompletionSource? gate;

        public bool Fails { get; set; }

        public bool TimesOut { get; set; }

        /// <summary>Whether the log is long enough to be written in several chunks.</summary>
        public bool LongLog { get; set; }

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool SawCancel { get; private set; }

        public int Calls => good.Calls + bad.Calls;

        public bool IsAvailable => true;

        public bool Confined => true;

        public string? Version => FakeSurveyCompiler.FakeVersion;

        public void Hold() => gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => gate?.TrySetResult();

        public async Task<SurveyCompileResult> CompileAsync(SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
        {
            if (TimesOut)
            {
                throw new TimeoutException("The invented compile did not finish in time.");
            }

            if (gate is { } held)
            {
                Started.TrySetResult();
                try
                {
                    await held.Task.WaitAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    SawCancel = true;
                    throw;
                }
            }

            var result = await (Fails ? bad : good).CompileAsync(request, progress, ct);
            var padding = LongLog
                ? string.Concat(Enumerable.Range(0, 1200).Select(i => $"invented line {i:D4} of a long compile\n"))
                : "";
            return result with { LogText = Marker + "\n" + padding + result.LogText, OutputTail = Marker };
        }
    }
}
