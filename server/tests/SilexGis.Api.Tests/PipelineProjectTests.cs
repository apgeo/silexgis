// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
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
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// A git repository linked to a cave and built into a version of a survey of it: linking it, who
/// may, a build from the head of its branch through the fetch, the compile and the store, what a
/// build refuses, the watch over the branch, and the whole feature switched off.
/// </summary>
/// <remarks>
/// Every repository is made by the test, on disk, of an invented Therion project, and read through
/// a <c>file://</c> address the test host allows. Nothing here is a real cave.
/// </remarks>
public sealed class PipelineProjectTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string InventedConfig =
        "encoding utf-8\n"
        + "source cave.th\n"
        + "layout local\n  scale 1 500\nendlayout\n"
        + "export map -o cave.pdf -layout local\n";

    private const string InventedSurvey =
        "encoding utf-8\n"
        + "survey invented_cave\n"
        + "  centreline\n"
        + "    data normal from to length compass clino\n"
        + "    1 2 10.0 0 0\n"
        + "    2 3 8.5 90 -5\n"
        + "  endcentreline\n"
        + "endsurvey\n";

    private readonly PostgresFixture postgres;
    private readonly string filesRoot;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly FakeSurveyCompiler compiler = new();
    private readonly SilexGisApiFactory factory;

    private HttpClient owner = null!;
    private HttpClient viewer = null!;
    private long caveTypeId;

    public PipelineProjectTests(PostgresFixture postgres)
    {
        this.postgres = postgres;
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-pipeline-{Guid.NewGuid():N}");
        factory = Host(enabled: true);
    }

    private SilexGisApiFactory Host(bool enabled, ISurveyCompiler? compilerOverride = null) => new(
        postgres.ConnectionString,
        new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
            ["Pipeline:Enabled"] = enabled ? "true" : "false",
            ["Pipeline:AllowLocalRepositories"] = "true",
            ["Pipeline:StoreMinFreeBytes"] = "1048576",
        },
        services =>
        {
            // The tests run every job themselves, and queue every watch themselves.
            JobWorkers.RemoveFrom(services);
            foreach (var scheduler in services.Where(s => s.ImplementationType == typeof(PipelineScheduler)).ToList())
            {
                services.Remove(scheduler);
            }

            services.Replace(ServiceDescriptor.Singleton(compilerOverride ?? compiler));
        });

    public async ValueTask InitializeAsync()
    {
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"pipe-own-{suffix}@t.local");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"pipe-read-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"pipe-own-{suffix}@t.local");
        viewer = await AuthHelper.BearerClientAsync(factory, $"pipe-read-{suffix}@t.local");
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
        if (Directory.Exists(filesRoot))
        {
            Directory.Delete(filesRoot, recursive: true);
        }
    }

    [Fact]
    public async Task A_build_fetches_the_branch_head_compiles_it_around_the_repositorys_configuration_and_stores_a_survey_version()
    {
        var repository = TestGitRepository.Create(filesRoot);
        var commit = repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var caveId = await CreateCaveAsync();
        var project = await LinkAsync(caveId, repository.Url, token: "an-invented-token");

        // The token is never answered, only that there is one; and it is stored protected.
        project.GetProperty("hasToken").GetBoolean().ShouldBeTrue();
        project.TryGetProperty("token", out _).ShouldBeFalse();
        project.GetProperty("can").GetProperty("edit").GetBoolean().ShouldBeTrue();
        var projectId = project.GetProperty("id").GetGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineProjects.AsNoTracking()
                .SingleAsync(p => p.Id == projectId);
            stored.ProtectedToken.ShouldNotBeNull();
            stored.ProtectedToken.ShouldNotContain("an-invented-token");
            JsonNode.Parse(stored.Definition)!["inputs"]!["thconfig"]!.GetValue<string>().ShouldBe("thconfig");
        }

        var started = await owner.PostAsync($"/api/v1/pipeline-projects/{projectId}/builds", null);
        started.StatusCode.ShouldBe(HttpStatusCode.Accepted, await started.Content.ReadAsStringAsync());
        var runId = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // One build at a time.
        var again = await owner.PostAsync($"/api/v1/pipeline-projects/{projectId}/builds", null);
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Code(again)).ShouldBe("pipeline_project.busy");

        var releaseId = (await RunBuildAsync(runId)).ShouldNotBeNull();

        var run = (await RunsAsync(owner, projectId)).ShouldHaveSingleItem();
        run.GetProperty("status").GetString().ShouldBe("succeeded", run.ToString());
        run.GetProperty("commitSha").GetString().ShouldBe(commit);
        run.GetProperty("ref").GetString().ShouldBe("refs/heads/main");
        run.GetProperty("trigger").GetString().ShouldBe("manual");
        run.GetProperty("planSchema").GetString().ShouldBe(RunPlan.CurrentSchema);
        run.GetProperty("surveyUploadId").ValueKind.ShouldBe(JsonValueKind.Null);
        run.GetProperty("releaseNumber").GetInt32().ShouldBe(1);
        var steps = run.GetProperty("steps").EnumerateArray().ToList();
        steps.Select(s => s.GetProperty("stepId").GetString()).ShouldBe(["fetch", "inputs.main", "compile.main", "release"]);
        steps.ShouldAllBe(s => s.GetProperty("status").GetString() == "succeeded");
        steps[2].GetProperty("toolVersion").GetString().ShouldBe(FakeSurveyCompiler.FakeVersion);

        // The compiler was handed the build's own configuration, which inputs the copy of the
        // repository's; the copy keeps the repository's sources and silences its exports.
        compiler.LastProject[RepositoryScaffold.ConfigFileName].ShouldContain($"input \"{RepositoryScaffold.CopyFileName}\"");
        var copy = compiler.LastProject[RepositoryScaffold.CopyFileName];
        copy.ShouldContain("source cave.th");
        copy.ShouldContain("# export map -o cave.pdf");
        compiler.LastProject["cave.th"].ShouldBe(InventedSurvey);

        // The build recorded the link's first release and wrote nothing to the cave.
        var release = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{projectId}/releases/1");
        release.GetProperty("summary").GetProperty("commitSha").GetString().ShouldBe(commit);
        release.GetProperty("summary").GetProperty("filesAvailable").GetBoolean().ShouldBeTrue();
        release.GetProperty("outputs").GetArrayLength().ShouldBeGreaterThan(0);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.PipelineReleases.AsNoTracking().SingleAsync(r => r.Id == releaseId)).CoveredCaves.ShouldBe([caveId]);
            (await db.SurveyUploads.AsNoTracking().CountAsync(u => u.CaveFeatureId == caveId)).ShouldBe(0);
            var linked = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == projectId);
            linked.LastSeenCommit.ShouldBe(commit);

            var plan = RunPlan.Parse((await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId)).Plan!);
            plan!.Run.Commit.ShouldBe(commit);
            plan.Steps.Select(s => s.Type).ShouldBe(["git.fetch@2", "therion.inputs@1", "therion.compile@4", "release.record@1"]);
        }

        // A second build of a change of the branch compiles again; the stand-in compiler writes the
        // same bytes, so the release that stands is the build's too, and no second one is recorded.
        repository.Commit(("cave.th", InventedSurvey + "# an invented change\n"));
        var second = await owner.PostAsync($"/api/v1/pipeline-projects/{projectId}/builds", null);
        second.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var secondRun = (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var secondRelease = (await RunBuildAsync(secondRun)).ShouldNotBeNull();
        secondRelease.ShouldBe(releaseId);
        var secondDto = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{secondRun}");
        (secondDto.GetProperty("releaseNumber").GetInt32(), secondDto.GetProperty("releaseUnchanged").GetBoolean()).ShouldBe((1, true));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.PipelineReleases.AsNoTracking().CountAsync(r => r.PipelineProjectId == projectId)).ShouldBe(1);
            (await db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.PipelineRunId == secondRun && s.StepId == "compile.main")).Reused.ShouldBeFalse();
        }

        (await RunsAsync(owner, projectId)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_configuration_that_runs_a_program_is_refused_before_anything_is_compiled()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", "source cave.th\ninput more.thconfig\n"), ("more.thconfig", "system \"touch /tmp/x\"\n"), ("cave.th", InventedSurvey));
        var caveId = await CreateCaveAsync();
        var projectId = (await LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        var calls = compiler.Calls;

        var runId = await BuildAsync(projectId);
        (await RunBuildAsync(runId)).ShouldBeNull();

        compiler.Calls.ShouldBe(calls);
        var run = (await RunsAsync(owner, projectId)).ShouldHaveSingleItem();
        run.GetProperty("status").GetString().ShouldBe("failed");
        run.GetProperty("errorCode").GetString().ShouldBe(SurveyPipelineFailures.ConfigRefused);
        run.GetProperty("errorMessage").GetString().ShouldBe(PipelineFailureSentences.For(SurveyPipelineFailures.ConfigRefused));

        // Where the configuration was refused is in the step's log, which only the cave's writers read.
        (await StepLogAsync(runId, "compile.main")).ShouldContain("more.thconfig, line 1");
        var steps = run.GetProperty("steps").EnumerateArray().ToList();
        steps[0].GetProperty("status").GetString().ShouldBe("succeeded");
        steps[1].GetProperty("status").GetString().ShouldBe("succeeded");
        steps[2].GetProperty("status").GetString().ShouldBe("failed");
        steps[3].GetProperty("status").GetString().ShouldBe("skipped");
    }

    [Fact]
    public async Task A_branch_that_is_not_there_fails_the_fetch_and_makes_no_upload()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var caveId = await CreateCaveAsync();
        var projectId = (await LinkAsync(caveId, repository.Url, branch: "no-such-branch")).GetProperty("id").GetGuid();

        var runId = await BuildAsync(projectId);
        (await RunBuildAsync(runId)).ShouldBeNull();

        var run = (await RunsAsync(owner, projectId)).ShouldHaveSingleItem();
        run.GetProperty("status").GetString().ShouldBe("failed");
        run.GetProperty("errorCode").GetString().ShouldBe(GitRemote.BranchMissingCode);
        run.GetProperty("surveyUploadId").ValueKind.ShouldBe(JsonValueKind.Null);

        // Failed is ended: the next build may start.
        (await owner.PostAsync($"/api/v1/pipeline-projects/{projectId}/builds", null)).StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task The_watch_queues_one_build_per_new_head_and_none_while_the_head_stands_still()
    {
        var repository = TestGitRepository.Create(filesRoot);
        var first = repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var caveId = await CreateCaveAsync();
        var projectId = (await LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        var unwatched = (await LinkAsync(caveId, repository.Url, watching: false)).GetProperty("id").GetGuid();

        await PollAsync();
        var runs = await RunsAsync(owner, projectId);
        runs.ShouldHaveSingleItem().GetProperty("commitSha").GetString().ShouldBe(first);
        runs[0].GetProperty("trigger").GetString().ShouldBe("poll");
        (await RunsAsync(owner, unwatched)).ShouldBeEmpty();

        // While that build has not ended, the project is passed over.
        var moved = repository.Commit(("cave.th", InventedSurvey + "# moved\n"));
        await ForgetLastPollAsync(projectId);
        await PollAsync();
        (await RunsAsync(owner, projectId)).Count.ShouldBe(1);

        // A build fetches the head as it is when it starts, so the queued build takes the moved
        // head with it, says so, and the next look finds nothing new.
        var firstRun = runs[0].GetProperty("id").GetGuid();
        await RunBuildAsync(firstRun);
        (await RunsAsync(owner, projectId)).ShouldHaveSingleItem().GetProperty("commitSha").GetString().ShouldBe(moved);
        await ForgetLastPollAsync(projectId);
        await PollAsync();
        (await RunsAsync(owner, projectId)).Count.ShouldBe(1);

        // A head that moves after a build has ended is built once, and one that stands still is not.
        var later = repository.Commit(("cave.th", InventedSurvey + "# moved again\n"));
        await ForgetLastPollAsync(projectId);
        await PollAsync();
        var latest = await RunsAsync(owner, projectId);
        latest.Count.ShouldBe(2);
        latest[0].GetProperty("commitSha").GetString().ShouldBe(later);
        await RunBuildAsync(latest[0].GetProperty("id").GetGuid());
        await ForgetLastPollAsync(projectId);
        await PollAsync();
        (await RunsAsync(owner, projectId)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_repository_that_cannot_be_reached_is_recorded_on_the_project_and_builds_nothing()
    {
        var caveId = await CreateCaveAsync();
        var missing = new Uri(Path.Combine(filesRoot, "no-such-repository") + Path.DirectorySeparatorChar).AbsoluteUri.TrimEnd('/');
        var projectId = (await LinkAsync(caveId, missing)).GetProperty("id").GetGuid();

        await PollAsync();

        (await RunsAsync(owner, projectId)).ShouldBeEmpty();
        var listed = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/pipeline-projects");
        listed.EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == projectId)
            .GetProperty("pollErrorCode").GetString().ShouldStartWith("pipeline.");
    }

    [Theory]
    [InlineData("http://example.invalid/repo.git", "main", "RepositoryUrl")]
    [InlineData("https://user:secret@example.invalid/repo.git", "main", "RepositoryUrl")]
    [InlineData("/srv/git/cave.git", "main", "RepositoryUrl")]
    [InlineData("https://example.invalid/repo.git", "-upload-pack=x", "Branch")]
    [InlineData("https://example.invalid/repo.git", "a..b", "Branch")]
    public async Task A_link_with_an_address_or_branch_git_would_misread_is_refused(string url, string branch, string field)
    {
        var caveId = await CreateCaveAsync();
        var response = await owner.PostAsJsonAsync(
            $"/api/v1/caves/{caveId}/pipeline-projects",
            new { name = "Invented", repositoryUrl = url, branch, watching = true, clearToken = false, definition = DefaultSettings.Document() });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        errors.EnumerateObject().Select(e => e.Name).ShouldBe([field], ignoreOrder: true, errors.ToString());
    }

    [Theory]
    [InlineData("../thconfig")]
    [InlineData("/etc/thconfig")]
    public async Task A_link_whose_settings_name_a_configuration_outside_the_repository_is_refused(string thconfig)
    {
        var caveId = await CreateCaveAsync();
        var response = await owner.PostAsJsonAsync(
            $"/api/v1/caves/{caveId}/pipeline-projects",
            new { name = "Invented", repositoryUrl = "https://example.invalid/repo.git", branch = "main", watching = true, clearToken = false, definition = DefaultSettings.Document(thconfig) });

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe(PipelineDefinition.InvalidCode);
    }

    [Fact]
    public async Task A_reader_of_the_cave_sees_its_repositories_but_may_not_link_change_or_build_them()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var caveId = await CreateCaveAsync();
        var projectId = (await LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();

        var listed = await viewer.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/pipeline-projects");
        listed.EnumerateArray().ShouldHaveSingleItem().GetProperty("can").GetProperty("edit").GetBoolean().ShouldBeFalse();
        (await viewer.GetAsync($"/api/v1/pipeline-projects/{projectId}/runs")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await viewer.PostAsync($"/api/v1/pipeline-projects/{projectId}/builds", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", Request(repository.Url)))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.PutAsJsonAsync($"/api/v1/pipeline-projects/{projectId}", Request(repository.Url)))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.DeleteAsync($"/api/v1/pipeline-projects/{projectId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var anonymous = factory.CreateClient();
        (await anonymous.GetAsync($"/api/v1/caves/{caveId}/pipeline-projects")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsync($"/api/v1/pipeline-projects/{projectId}/builds", null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync("/api/v1/pipelines/status")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_reader_who_may_not_place_the_cave_is_told_there_is_no_such_cave_or_repository()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var caveId = await CreateCaveAsync(locationProtected: true);
        var projectId = (await LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();

        // The reader may read the cave itself, but not where it is.
        (await viewer.GetAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var list = await viewer.GetAsync($"/api/v1/caves/{caveId}/pipeline-projects");
        list.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Code(list)).ShouldBe("cave.not_found");
        var runs = await viewer.GetAsync($"/api/v1/pipeline-projects/{projectId}/runs");
        runs.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Code(runs)).ShouldBe("pipeline_project.not_found");
        var build = await viewer.PostAsync($"/api/v1/pipeline-projects/{projectId}/builds", null);
        build.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Code(build)).ShouldBe("pipeline_project.not_found");

        // The cave's owner still sees and builds it.
        (await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/runs")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Changing_the_branch_forgets_the_head_seen_and_an_empty_token_keeps_the_stored_one()
    {
        var caveId = await CreateCaveAsync();
        var project = await LinkAsync(caveId, "https://example.invalid/repo.git", token: "first-invented-token");
        var projectId = project.GetProperty("id").GetGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.PipelineProjects.Where(p => p.Id == projectId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.LastSeenCommit, new string('a', 40)));
        }

        var kept = await owner.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{projectId}", Request("https://example.invalid/repo.git", branch: "main", scale: 1000));
        kept.StatusCode.ShouldBe(HttpStatusCode.OK, await kept.Content.ReadAsStringAsync());
        var body = await kept.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("hasToken").GetBoolean().ShouldBeTrue();
        body.GetProperty("lastSeenCommit").GetString().ShouldBe(new string('a', 40));
        body.GetProperty("definition").GetProperty("inputs").GetProperty("scale").GetInt32().ShouldBe(1000);

        var moved = await owner.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{projectId}", Request("https://example.invalid/repo.git", branch: "survey/2026") with { ClearToken = true });
        var after = await moved.Content.ReadFromJsonAsync<JsonElement>();
        after.GetProperty("hasToken").GetBoolean().ShouldBeFalse();
        after.GetProperty("lastSeenCommit").ValueKind.ShouldBe(JsonValueKind.Null);
        after.GetProperty("branch").GetString().ShouldBe("survey/2026");

        (await owner.DeleteAsync($"/api/v1/pipeline-projects/{projectId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await owner.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/pipeline-projects")).GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Switched_off_every_route_but_the_status_answers_not_found()
    {
        var caveId = await CreateCaveAsync();
        var projectId = (await LinkAsync(caveId, "https://example.invalid/repo.git")).GetProperty("id").GetGuid();

        var on = await owner.GetFromJsonAsync<JsonElement>("/api/v1/pipelines/status");
        on.GetProperty("enabled").GetBoolean().ShouldBeTrue();
        on.GetProperty("compilerAvailable").GetBoolean().ShouldBeTrue();
        on.GetProperty("localRepositories").GetBoolean().ShouldBeTrue();

        using var off = Host(enabled: false);
        var client = await AuthHelper.BearerClientAsync(off, $"pipe-own-{suffix}@t.local");
        var status = await client.GetFromJsonAsync<JsonElement>("/api/v1/pipelines/status");
        status.GetProperty("enabled").GetBoolean().ShouldBeFalse();
        status.GetProperty("compilerAvailable").GetBoolean().ShouldBeFalse();
        status.GetProperty("pollMinutes").GetInt32().ShouldBe(0);
        status.GetProperty("joinsOffered").GetBoolean().ShouldBeFalse();

        foreach (var response in new[]
        {
            await client.GetAsync($"/api/v1/caves/{caveId}/pipeline-projects"),
            await client.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", Request("https://example.invalid/repo.git")),
            await client.PostAsync($"/api/v1/pipeline-projects/{projectId}/builds", null),
            await client.GetAsync($"/api/v1/pipeline-projects/{projectId}/runs"),
        })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await Code(response)).ShouldBe("pipeline.disabled");
        }
    }

    [Fact]
    public async Task Moving_the_address_forgets_the_token_unless_a_new_one_comes_with_it()
    {
        var caveId = await CreateCaveAsync();
        var projectId = (await LinkAsync(caveId, "https://git.example.invalid/club/cave.git", token: "kept-invented-token")).GetProperty("id").GetGuid();

        var elsewhere = await owner.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{projectId}", Request("https://other.example.invalid/club/cave.git"));
        (await elsewhere.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("hasToken").GetBoolean().ShouldBeFalse();

        var withToken = await owner.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{projectId}", Request("https://git.example.invalid/club/cave.git", token: "a-new-invented-token"));
        (await withToken.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("hasToken").GetBoolean().ShouldBeTrue();

        // Saving the same address keeps it.
        var unchanged = await owner.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{projectId}", Request("https://git.example.invalid/club/cave.git"));
        (await unchanged.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("hasToken").GetBoolean().ShouldBeTrue();

        // Another repository on the same server forgets it: the token may read repositories there
        // that whoever changed the address may not.
        var samePlace = await owner.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{projectId}", Request("https://git.example.invalid/club/other-cave.git"));
        (await samePlace.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("hasToken").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task A_compiler_without_a_sandbox_archives_a_repository_and_compiles_none_of_it()
    {
        var unconfined = new FakeSurveyCompiler { Confined = false };
        using var host = Host(enabled: true, unconfined);
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var caveId = await CreateCaveAsync();
        var projectId = (await LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        var client = await AuthHelper.BearerClientAsync(host, $"pipe-own-{suffix}@t.local");

        (await client.GetFromJsonAsync<JsonElement>("/api/v1/pipelines/status")).GetProperty("compilerAvailable").GetBoolean().ShouldBeFalse();
        var runId = await BuildAsync(projectId);
        (await RunBuildAsync(runId, host)).ShouldNotBeNull();

        unconfined.Calls.ShouldBe(0);
        var run = (await RunsAsync(owner, projectId)).ShouldHaveSingleItem();
        run.GetProperty("status").GetString().ShouldBe("succeeded");
        run.GetProperty("steps").EnumerateArray().Select(st => st.GetProperty("status").GetString()).ShouldBe(["succeeded", "succeeded"]);
        run.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("code").GetString())
            .ShouldContain(PipelinePlanner.CompilerUnconfinedWarning);
        var release = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{projectId}/releases/1");
        release.GetProperty("summary").GetProperty("archiveOnly").GetBoolean().ShouldBeTrue();
        release.GetProperty("outputs").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task The_database_holds_a_project_to_one_build_at_a_time()
    {
        var caveId = await CreateCaveAsync();
        var projectId = (await LinkAsync(caveId, "https://git.example.invalid/club/cave.git")).GetProperty("id").GetGuid();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var project = await db.PipelineProjects.SingleAsync(p => p.Id == projectId);

        PipelineBuilds.Queue(db, project, PipelineTrigger.Manual, null, null, TimeProvider.System);
        await db.SaveChangesAsync();
        PipelineBuilds.Queue(db, project, PipelineTrigger.Poll, new string('c', 40), null, TimeProvider.System);
        var refused = await Should.ThrowAsync<DbUpdateException>(db.SaveChangesAsync());
        PipelineBuilds.IsAlreadyBuilding(refused).ShouldBeTrue();
    }

    [Fact]
    public async Task A_build_the_server_stopped_during_its_fetch_starts_over_when_its_job_comes_back()
    {
        var repository = TestGitRepository.Create(filesRoot);
        var commit = repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var caveId = await CreateCaveAsync();
        var projectId = (await LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        var runId = await BuildAsync(projectId);
        var started = DateTimeOffset.UtcNow.AddMinutes(-3);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineRuns.Where(r => r.Id == runId)
                .ExecuteUpdateAsync(x => x.SetProperty(r => r.Status, PipelineStatus.Running).SetProperty(r => r.StartedAt, started));
        }

        (await RunBuildAsync(runId)).ShouldNotBeNull();

        var run = (await RunsAsync(owner, projectId)).ShouldHaveSingleItem();
        run.GetProperty("status").GetString().ShouldBe("succeeded");
        run.GetProperty("commitSha").GetString().ShouldBe(commit);
        run.GetProperty("startedAt").GetDateTimeOffset().ShouldBe(started, TimeSpan.FromSeconds(1));
    }

    private sealed record LinkRequest(
        string Name, string RepositoryUrl, string Branch, string? Username, string? Token, bool ClearToken, bool Watching, JsonObject Definition);

    private static LinkRequest Request(string url, string branch = "main", string? token = null, bool watching = true, int? scale = null) =>
        new("Invented repository", url, branch, null, token, false, watching, DefaultSettings.Document(scale: scale));

    private async Task<JsonElement> LinkAsync(Guid caveId, string url, string branch = "main", string? token = null, bool watching = true)
    {
        var response = await owner.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", Request(url, branch, token, watching));
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<Guid> BuildAsync(Guid projectId)
    {
        var response = await owner.PostAsync($"/api/v1/pipeline-projects/{projectId}/builds", null);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<List<JsonElement>> RunsAsync(HttpClient client, Guid projectId) =>
        [.. (await client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{projectId}/runs")).EnumerateArray()];

    private async Task<Guid> CreateCaveAsync(bool locationProtected = false)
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

    /// <summary>
    /// Turns the pipeline lane until no step is ready — the fetch, the plan, the compile and the
    /// release, each a job of its own — and answers the release the build ended with, if any.
    /// </summary>
    private async Task<Guid?> RunBuildAsync(Guid runId, SilexGisApiFactory? host = null)
    {
        host ??= factory;
        var lane = new QueuePipeline.LaneWorker(
            host.Services.GetRequiredService<IServiceScopeFactory>(), host.Services.GetRequiredService<IConfiguration>());
        for (var turn = 0; turn < 20; turn++)
        {
            await using (var scope = host.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs
                    .Where(j => j.Kind == ProcessingJobKinds.PipelineStep && j.Status == ProcessingJobStatus.Queued && j.NotBefore != null)
                    .ExecuteUpdateAsync(x => x.SetProperty(j => j.NotBefore, (DateTimeOffset?)null));
            }

            if (!await lane.TurnAsync(CancellationToken.None))
            {
                break;
            }
        }

        await using var read = host.Services.CreateAsyncScope();
        return (await read.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineRuns.AsNoTracking()
            .SingleAsync(r => r.Id == runId)).ReleaseId;
    }

    /// <summary>The whole log of a step of a run, as text.</summary>
    private async Task<string> StepLogAsync(Guid runId, string stepId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var step = await db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.PipelineRunId == runId && s.StepId == stepId);
        var chunks = await db.PipelineStepLogs.AsNoTracking()
            .Where(l => l.PipelineStepRunId == step.Id).OrderBy(l => l.ByteOffset).Select(l => l.Content).ToListAsync();
        return string.Concat(chunks);
    }

    private async Task PollAsync()
    {
        long jobId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var job = new ProcessingJob { Kind = ProcessingJobKinds.PipelinePoll };
            db.ProcessingJobs.Add(job);
            await db.SaveChangesAsync();
            jobId = job.Id;
        }

        await QueuedJob.RunAsync(factory.Services, jobId);
    }

    /// <summary>Makes the project due a look again, as the passing of the interval would.</summary>
    private async Task ForgetLastPollAsync(Guid projectId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineProjects
            .Where(p => p.Id == projectId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.LastPolledAt, (DateTimeOffset?)null));
    }

    private static async Task<string?> Code(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var code) ? code.GetString() : null;
}
