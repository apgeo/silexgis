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
using SilexGis.Domain.Json;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Planning;
using SilexGis.Infrastructure.Pipelines.Runners;
using SilexGis.Infrastructure.Pipelines.Steps;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// A repository's build on the step engine as the application wires it: what is reused when
/// nothing changed and what is not, the release a build records, the one notice a failed build
/// sends, the sweep of the work folder, and a version an earlier build made, which only a build runs again.
/// </summary>
/// <remarks>
/// Every repository is made by the test, on disk, of an invented Therion project, read through a
/// <c>file://</c> address the test host allows, and compiled by a stand-in compiler.
/// </remarks>
public sealed partial class PipelineTherionBuildTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string InventedConfig =
        "encoding utf-8\nsource cave.th\nlayout local\n  scale 1 500\nendlayout\nexport map -o cave.pdf -layout local\n";

    private const string InventedSurvey =
        "encoding utf-8\nsurvey invented_cave\n  centreline\n    data normal from to length compass clino\n"
        + "    1 2 10.0 0 0\n    2 3 8.5 90 -5\n  endcentreline\nendsurvey\n";

    private readonly PostgresFixture postgres;
    private readonly string filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-pipebuild-{Guid.NewGuid():N}");
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly StandInCompiler compiler = new(new FakeSurveyCompiler());
    private readonly TherionInputsHooks hooks = new();
    // A step taken over after a failure in passing is opened at once: some tests here fail a close in
    // passing on purpose, and the fence's own wait after a take-over is tens of seconds.
    private readonly PipelineStepObserver observer = new() { FenceSettle = TimeSpan.Zero, FencePoll = TimeSpan.FromMilliseconds(100) };
    private readonly SilexGisApiFactory factory;

    private HttpClient owner = null!;
    private Guid ownerId;
    private long caveTypeId;

    public PipelineTherionBuildTests(PostgresFixture postgres)
    {
        this.postgres = postgres;
        factory = Factory();
    }

    /// <summary>A host of the application on the test's database, files and compiler; <paramref name="services"/> changes it further.</summary>
    private SilexGisApiFactory Factory(Action<IServiceCollection>? services = null) => new(
        postgres.ConnectionString,
        new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
            ["Pipeline:Enabled"] = "true",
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
            s.AddSingleton(observer);
            s.AddSingleton(hooks);
            services?.Invoke(s);
        });

    public async ValueTask InitializeAsync()
    {
        ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"pipe-build-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"pipe-build-{suffix}@t.local");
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

    [Fact]
    public void The_application_plans_from_the_projects_settings_and_runs_its_steps_on_its_own_runners()
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IRunPlanSource>().ShouldBeOfType<PipelineDefinitionReader>();
        var engine = scope.ServiceProvider.GetRequiredService<PipelineEngine>();
        engine.RunnerFor(StepPlacements.Api).ShouldBeOfType<InProcessStepRunner>();
        engine.RunnerFor(StepPlacements.TherionWorker).ShouldBeOfType<TherionCompileStepRunner>();
        scope.ServiceProvider.GetServices<IApiStep>().Select(s => s.Type).Order(StringComparer.Ordinal)
            .ShouldBe(new[]
            {
                PipelineSteps.GitFetch, PipelineSteps.TherionInputs, PipelineSteps.ReleaseRecord, PipelineSteps.JoinApply,
                PipelineSteps.QualityCheck, PipelineSteps.FilesBundle, PipelineSteps.SurveyLoops, PipelineSteps.RunShell,
            }.Order(StringComparer.Ordinal));
        scope.ServiceProvider.GetServices<SilexGis.Infrastructure.Jobs.IProcessingJobHandler>()
            .ShouldNotContain(h => h.Kind == "pipeline-run");
    }

    [Fact]
    public async Task Building_an_unchanged_commit_again_reuses_the_compile_and_the_release_step_and_records_no_second_release()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);

        var first = await BuildAndRunAsync(projectId);
        var calls = compiler.Calls;
        var second = await BuildAndRunAsync(projectId);

        compiler.Calls.ShouldBe(calls);
        var runs = await RunsAsync(projectId);
        runs.ShouldAllBe(r => r.Status == PipelineStatus.Succeeded);
        runs.Select(r => r.ReleaseId).Distinct().ShouldHaveSingleItem().ShouldNotBeNull();
        var steps = await StepsAsync(second);
        steps["compile.main"].ReusedFromStepRunId.ShouldBe((await StepsAsync(first))["compile.main"].Id);
        steps["release"].ReusedFromStepRunId.ShouldNotBeNull();

        // The fetch named the stored snapshot rather than fetching the commit again.
        using var data = JsonDocument.Parse(steps["fetch"].ResultData!);
        data.RootElement.GetProperty("shortCut").GetBoolean().ShouldBeTrue();
        (await ReleasesAsync(projectId)).ShouldBe(1);
        (await VersionsAsync(runs[0].CaveId)).ShouldBe(0);
    }

    [Fact]
    public async Task Two_projects_on_one_repository_reuse_nothing_of_each_other()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var one = await LinkAsync(await CreateCaveAsync(), repository.Url);
        var other = await LinkAsync(await CreateCaveAsync(), repository.Url);

        await BuildAndRunAsync(one);
        var calls = compiler.Calls;
        var run = await BuildAndRunAsync(other);

        compiler.Calls.ShouldBe(calls + 1);
        (await StepsAsync(run)).Values.ShouldAllBe(s => s.ReusedFromStepRunId == null);
    }

    [Fact]
    public async Task A_release_step_whose_release_is_no_longer_the_newest_is_run_again_and_records_a_new_release()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        var first = await BuildAndRunAsync(projectId);
        var firstRelease = (await RunsAsync(projectId)).Single().ReleaseId!.Value;

        // A release of the link newer than the build's, as another build of other content leaves one.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await PublishingTestData.ReleaseAsync(
                scope.ServiceProvider.GetRequiredService<SilexGisDbContext>(),
                scope.ServiceProvider.GetRequiredService<SilexGis.Infrastructure.Pipelines.Store.PipelineArtefactStore>(),
                projectId,
                [new MadeUpOutput("main", "model", "model", "invented other model"u8.ToArray())]);
        }

        var second = await BuildAndRunAsync(projectId);

        var steps = await StepsAsync(second);
        steps["compile.main"].ReusedFromStepRunId.ShouldNotBeNull();
        steps["release"].ReusedFromStepRunId.ShouldBeNull();
        var runs = await RunsAsync(projectId);
        runs.Single(r => r.Id == second).ReleaseId.ShouldNotBe(firstRelease);
        runs.Single(r => r.Id == first).ReleaseId.ShouldBe(firstRelease);
        (await ReleasesAsync(projectId)).ShouldBe(3);
    }

    // What a build reads decides what is compiled again. Each case below is a commit, or a change of the
    // build, and whether the compiler is called for it, whether a new release is recorded, and the note the
    // build's card shows.

    private const string MentioningSurvey =
        "encoding utf-8\nsurvey invented_cave\n  input parts/a.th\n  centreline\n    data normal from to length compass clino\n"
        + "    1 2 10.0 0 0\n  endcentreline\nendsurvey\n";

    private async Task<Guid> ReadingProjectAsync(TestGitRepository repository)
    {
        repository.Commit(
            ("thconfig", InventedConfig),
            ("cave.th", MentioningSurvey),
            ("parts/a.th", "# invented part\ninput parts/deep/b.th\n# see sketches\n"),
            ("parts/deep/b.th", "# invented, reached from the root\n"),
            ("sketches/one.txt", "invented sketch notes\n"),
            ("README.md", "Nothing a build reads.\n"));
        return await LinkAsync(await CreateCaveAsync(), repository.Url);
    }

    /// <summary>How many releases the link's builds recorded.</summary>
    private Task<int> ReleasesAsync(Guid projectId) =>
        WithDbAsync(db => db.PipelineReleases.AsNoTracking().CountAsync(r => r.PipelineProjectId == projectId));

    /// <summary>How many survey versions the cave has: a build writes none.</summary>
    private Task<int> VersionsAsync(Guid caveId) =>
        WithDbAsync(db => db.SurveyUploads.AsNoTracking().CountAsync(u => u.CaveFeatureId == caveId));

    private async Task<List<string>> NotesAsync(Guid runId)
    {
        var dto = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{runId}");
        return [.. dto.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("code").GetString()!)];
    }

    [Fact]
    public async Task Reuse_1_a_commit_that_changes_only_an_unread_file_is_not_compiled_and_records_no_release()
    {
        var repository = TestGitRepository.Create(filesRoot);
        var projectId = await ReadingProjectAsync(repository);
        await BuildAndRunAsync(projectId);
        var calls = compiler.Calls;

        repository.Commit(("README.md", "Still nothing a build reads, said otherwise.\n"));
        var second = await BuildAndRunAsync(projectId);

        compiler.Calls.ShouldBe(calls);
        var steps = await StepsAsync(second);
        steps["inputs.main"].Status.ShouldBe(PipelineStatus.Succeeded);
        steps["inputs.main"].ReusedFromStepRunId.ShouldBeNull();
        steps["compile.main"].ReusedFromStepRunId.ShouldNotBeNull();
        steps["release"].ReusedFromStepRunId.ShouldNotBeNull();
        (await ReleasesAsync(projectId)).ShouldBe(1);
        (await NotesAsync(second)).ShouldBe([PipelineRunNotes.Unchanged]);
    }

    [Theory]
    [InlineData("cave.th")]
    [InlineData("parts/deep/b.th")]
    [InlineData("sketches/one.txt")]
    public async Task Reuse_2_3_4_a_commit_that_changes_a_read_file_is_compiled_and_records_a_release(string changed)
    {
        // cave.th is named by the configuration; parts/deep/b.th only from a nested file, by its path
        // from the root; sketches/one.txt only as a file under a directory a file names.
        var repository = TestGitRepository.Create(filesRoot);
        var projectId = await ReadingProjectAsync(repository);
        await BuildAndRunAsync(projectId);
        var calls = compiler.Calls;

        // The compile of the change writes other bytes, as Therion's of other sources would.
        repository.Commit((changed, "# an invented change\n" + (changed == "cave.th" ? MentioningSurvey : string.Empty)));
        compiler.WritesOtherBytes = true;
        var second = await BuildAndRunAsync(projectId);

        compiler.Calls.ShouldBe(calls + 1);
        var steps = await StepsAsync(second);
        steps["compile.main"].ReusedFromStepRunId.ShouldBeNull();
        steps["release"].ReusedFromStepRunId.ShouldBeNull();
        (await ReleasesAsync(projectId)).ShouldBe(2);
        (await NotesAsync(second)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Reuse_5_another_scale_is_compiled_again()
    {
        var repository = TestGitRepository.Create(filesRoot);
        var projectId = await ReadingProjectAsync(repository);
        await BuildAndRunAsync(projectId);
        var calls = compiler.Calls;

        var update = await owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{projectId}", new
        {
            name = "Invented repository", repositoryUrl = repository.Url, branch = "main", username = (string?)null, token = (string?)null,
            clearToken = false, watching = false, definition = DefaultSettings.Document(scale: 1000),
        });
        update.StatusCode.ShouldBe(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
        var second = await BuildAndRunAsync(projectId);

        compiler.Calls.ShouldBe(calls + 1);
        (await StepsAsync(second))["compile.main"].ReusedFromStepRunId.ShouldBeNull();
    }

    [Fact]
    public async Task Reuse_6_another_compiler_version_and_then_another_environment_are_each_compiled_again()
    {
        var repository = TestGitRepository.Create(filesRoot);
        var projectId = await ReadingProjectAsync(repository);
        await BuildAndRunAsync(projectId);
        var calls = compiler.Calls;

        compiler.VersionNow = "fake-compiler 2.0";
        await BuildAndRunAsync(projectId);
        compiler.Calls.ShouldBe(calls + 1);

        compiler.EnvironmentNow = "a1b2c3d4e5f6";
        var third = await BuildAndRunAsync(projectId);
        compiler.Calls.ShouldBe(calls + 2);
        var compiled = (await StepsAsync(third))["compile.main"];
        compiled.ReusedFromStepRunId.ShouldBeNull();
        compiled.ToolEnvironment.ShouldBe("a1b2c3d4e5f6");

        // The same environment again is the same key.
        var fourth = await BuildAndRunAsync(projectId);
        compiler.Calls.ShouldBe(calls + 2);
        (await StepsAsync(fourth))["compile.main"].ReusedFromStepRunId.ShouldBe(compiled.Id);
    }

    [Fact]
    public async Task Reuse_7_a_reading_that_could_not_tell_compiles_every_commit_and_says_so()
    {
        hooks.Budget = new MentionBudget(TextBytes: 8, Words: 5_000_000, Files: 20_000);
        var repository = TestGitRepository.Create(filesRoot);
        var projectId = await ReadingProjectAsync(repository);
        var first = await BuildAndRunAsync(projectId);
        var calls = compiler.Calls;
        (await NotesAsync(first)).ShouldContain(PipelineRunNotes.CacheWholeCommit);

        repository.Commit(("README.md", "Still nothing a build reads, said otherwise.\n"));
        var second = await BuildAndRunAsync(projectId);

        compiler.Calls.ShouldBe(calls + 1);
        (await StepsAsync(second))["compile.main"].ReusedFromStepRunId.ShouldBeNull();
        (await NotesAsync(second)).ShouldBe([PipelineRunNotes.CacheWholeCommit]);
    }

    [Fact]
    public async Task Reuse_8_without_a_compiler_a_second_commit_is_recorded_as_a_new_archive_release()
    {
        compiler.AvailableNow = false;
        var repository = TestGitRepository.Create(filesRoot);
        var projectId = await ReadingProjectAsync(repository);
        var first = await BuildAndRunAsync(projectId);
        (await StepsAsync(first)).Keys.Order(StringComparer.Ordinal).ShouldBe(["fetch", "release"]);

        repository.Commit(("README.md", "Still nothing a build reads, said otherwise.\n"));
        var second = await BuildAndRunAsync(projectId);

        var steps = await StepsAsync(second);
        steps["release"].Status.ShouldBe(PipelineStatus.Succeeded);
        steps["release"].ReusedFromStepRunId.ShouldBeNull();
        (await ReleasesAsync(projectId)).ShouldBe(2);
        (await WithDbAsync(db => db.PipelineReleases.AsNoTracking().Where(r => r.PipelineProjectId == projectId).AllAsync(r => r.ArchiveOnly)))
            .ShouldBeTrue();
        compiler.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Reuse_9_build_now_on_a_built_commit_reads_again_and_reuses_everything_else()
    {
        var repository = TestGitRepository.Create(filesRoot);
        var projectId = await ReadingProjectAsync(repository);
        var first = await BuildAndRunAsync(projectId);
        var calls = compiler.Calls;

        var second = await BuildAndRunAsync(projectId);

        compiler.Calls.ShouldBe(calls);
        var steps = await StepsAsync(second);
        var earlier = await StepsAsync(first);
        steps["inputs.main"].ReusedFromStepRunId.ShouldBeNull();
        steps["inputs.main"].Status.ShouldBe(PipelineStatus.Succeeded);
        steps["compile.main"].ReusedFromStepRunId.ShouldBe(earlier["compile.main"].Id);
        steps["release"].ReusedFromStepRunId.ShouldBe(earlier["release"].Id);
        (await ReleasesAsync(projectId)).ShouldBe(1);
        (await NotesAsync(second)).ShouldBe([PipelineRunNotes.Unchanged]);
    }

    [Fact]
    public async Task Reuse_10_going_back_to_earlier_content_reuses_its_compile_and_records_a_new_newest_release()
    {
        var repository = TestGitRepository.Create(filesRoot);
        var projectId = await ReadingProjectAsync(repository);
        var a = await BuildAndRunAsync(projectId);
        repository.Commit(("cave.th", "# an invented change\n" + MentioningSurvey));
        compiler.WritesOtherBytes = true;
        var b = await BuildAndRunAsync(projectId);
        compiler.WritesOtherBytes = false;
        var calls = compiler.Calls;

        repository.Commit(("cave.th", MentioningSurvey));
        var back = await BuildAndRunAsync(projectId);

        compiler.Calls.ShouldBe(calls);
        var steps = await StepsAsync(back);
        steps["compile.main"].ReusedFromStepRunId.ShouldBe((await StepsAsync(a))["compile.main"].Id);
        steps["release"].ReusedFromStepRunId.ShouldBeNull();
        steps["release"].Status.ShouldBe(PipelineStatus.Succeeded);
        (await ReleasesAsync(projectId)).ShouldBe(3);
        (await NotesAsync(back)).ShouldBeEmpty();

        var runs = await RunsAsync(projectId);
        var made = runs.Single(r => r.Id == back).ReleaseId.ShouldNotBeNull();
        var newest = await WithDbAsync(db => db.PipelineReleases.AsNoTracking()
            .Where(r => r.PipelineProjectId == projectId).OrderByDescending(r => r.Number).Select(r => r.Id).FirstAsync());
        newest.ShouldBe(made);
        var outputs = await WithDbAsync(db => db.PipelineArtefacts.AsNoTracking()
            .Where(x => x.Port == "outputs" && (x.PipelineRunId == a || x.PipelineRunId == back))
            .Select(x => new { x.PipelineRunId, x.Sha256 })
            .ToListAsync());
        outputs.Where(o => o.PipelineRunId == back).Select(o => o.Sha256).Order(StringComparer.Ordinal)
            .ShouldBe(outputs.Where(o => o.PipelineRunId == a).Select(o => o.Sha256).Order(StringComparer.Ordinal));
        b.ShouldNotBe(back);
    }

    [Fact]
    public async Task Reuse_11_another_upload_of_the_survey_between_two_builds_of_one_content_leaves_the_release_standing()
    {
        var repository = TestGitRepository.Create(filesRoot);
        var projectId = await ReadingProjectAsync(repository);
        var first = await BuildAndRunAsync(projectId);
        var built = (await RunsAsync(projectId)).Single().ReleaseId!.Value;
        var caveId = (await RunsAsync(projectId)).Single().CaveId;

        // A device's upload of the survey, made after the build: a survey version of the cave, which
        // is no release of the link and leaves the link's newest release the newest.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var survey = new CaveSurvey { CaveFeatureId = caveId, Title = "Invented survey", Source = SurveyOrigin.TopoDroid };
            db.CaveSurveys.Add(survey);
            var batch = new UploadBatch { StartedByUserId = ownerId, Source = UploadSource.Interactive, Label = "invented upload" };
            db.UploadBatches.Add(batch);
            db.SurveyUploads.Add(new SurveyUpload
            {
                CaveFeatureId = caveId,
                CaveSurveyId = survey.Id,
                UploadBatchId = batch.Id,
                Source = SurveyOrigin.TopoDroid,
                SurveyTitle = "Invented survey",
                VersionAt = DateTimeOffset.UtcNow.AddMinutes(1),
                RequestedBy = ownerId,
                ExpiresAt = DateTimeOffset.UtcNow.AddHours(24),
                Status = SurveyUploadStatus.Succeeded,
            });
            await db.SaveChangesAsync();
        }

        var second = await BuildAndRunAsync(projectId);

        var steps = await StepsAsync(second);
        steps["compile.main"].ReusedFromStepRunId.ShouldBe((await StepsAsync(first))["compile.main"].Id);
        steps["release"].ReusedFromStepRunId.ShouldBe((await StepsAsync(first))["release"].Id);
        (await RunsAsync(projectId)).Single(r => r.Id == second).ReleaseId.ShouldBe(built);
        (await NotesAsync(second)).ShouldBe([PipelineRunNotes.Unchanged]);
    }

    [Fact]
    public async Task Reuse_12_a_new_reader_reads_a_built_commit_again_and_compiles_it()
    {
        var repository = TestGitRepository.Create(filesRoot);
        var projectId = await ReadingProjectAsync(repository);
        await BuildAndRunAsync(projectId);
        var calls = compiler.Calls;

        hooks.ReaderVersion = TherionInputs.ReaderVersion + 1;
        var second = await BuildAndRunAsync(projectId);

        compiler.Calls.ShouldBe(calls + 1);
        (await StepsAsync(second))["compile.main"].ReusedFromStepRunId.ShouldBeNull();
    }

    [Fact]
    public async Task Running_the_compile_again_with_other_bytes_records_the_difference_and_the_build_still_succeeds()
    {
        var repository = TestGitRepository.Create(filesRoot);
        var projectId = await ReadingProjectAsync(repository);
        var first = await BuildAndRunAsync(projectId);

        compiler.WritesOtherBytes = true;
        var again = await RetryAsync(first, "compile.main");

        (await RunsAsync(projectId)).Single(r => r.Id == again).Status.ShouldBe(PipelineStatus.Succeeded);
        var compiled = (await StepsAsync(again))["compile.main"];
        compiled.ReusedFromStepRunId.ShouldBeNull();
        var determinism = Determinism(compiled).ShouldNotBeNull();
        determinism.GetProperty("comparedWith").GetGuid().ShouldBe((await StepsAsync(first))["compile.main"].Id);
        // The stand-in writes every output with other words, so every output compared differs.
        determinism.GetProperty("compared").GetInt32().ShouldBeGreaterThan(0);
        determinism.GetProperty("differing").GetInt32().ShouldBe(determinism.GetProperty("compared").GetInt32());
        (await NotesAsync(again)).ShouldContain(PipelineRunNotes.OutputsNotRepeatable);
    }

    [Fact]
    public async Task Running_the_compile_again_with_the_same_bytes_records_no_difference_and_no_note()
    {
        var repository = TestGitRepository.Create(filesRoot);
        var projectId = await ReadingProjectAsync(repository);
        var first = await BuildAndRunAsync(projectId);

        var again = await RetryAsync(first, "compile.main");

        var determinism = Determinism((await StepsAsync(again))["compile.main"]).ShouldNotBeNull();
        determinism.GetProperty("differing").GetInt32().ShouldBe(0);
        (await NotesAsync(again)).ShouldNotContain(PipelineRunNotes.OutputsNotRepeatable);
    }

    [Fact]
    public async Task A_compile_of_another_commit_time_is_not_compared()
    {
        var repository = TestGitRepository.Create(filesRoot);
        var projectId = await ReadingProjectAsync(repository);
        var first = await BuildAndRunAsync(projectId);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineRuns.Where(r => r.Id == first)
                .ExecuteUpdateAsync(x => x.SetProperty(r => r.CommitTime, new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        }

        compiler.WritesOtherBytes = true;
        var again = await RetryAsync(first, "compile.main");

        Determinism((await StepsAsync(again))["compile.main"]).ShouldBeNull();
        (await NotesAsync(again)).ShouldNotContain(PipelineRunNotes.OutputsNotRepeatable);
    }

    [Fact]
    public async Task A_reused_compile_is_not_compared_for_the_outputs_it_copied_from_a_compile_of_another_commit_time()
    {
        var repository = TestGitRepository.Create(filesRoot);
        var projectId = await ReadingProjectAsync(repository);
        var first = await BuildAndRunAsync(projectId);
        repository.Commit(("README.md", "Still nothing a build reads, said otherwise.\n"));
        var second = await BuildAndRunAsync(projectId);
        (await StepsAsync(second))["compile.main"].Reused.ShouldBeTrue();

        // The second build's compile holds copies of the first's outputs, made at the first commit's
        // time; compiling the second commit again may stamp other bytes, honestly.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineRuns.Where(r => r.Id == first)
                .ExecuteUpdateAsync(x => x.SetProperty(r => r.CommitTime, new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        }

        compiler.WritesOtherBytes = true;
        var again = await RetryAsync(second, "compile.main");

        (await StepsAsync(again))["compile.main"].ReusedFromStepRunId.ShouldBeNull();
        Determinism((await StepsAsync(again))["compile.main"]).ShouldBeNull();
        (await NotesAsync(again)).ShouldNotContain(PipelineRunNotes.OutputsNotRepeatable);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_compile_that_stopped_part_way_is_compiled_again_by_the_next_commit_unless_its_map_was_too_large(bool mapTooLarge)
    {
        var repository = TestGitRepository.Create(filesRoot);
        var projectId = await ReadingProjectAsync(repository);
        var drawings = RepositoryScaffold.ExpectedOutputs(["plan-pdf", "extended-pdf"], 500).Select(o => o.RelativePath).ToArray();
        var partial = new FakeSurveyCompiler(logSaysFailed: true, drawings)
        {
            StatisticsBlock = mapTooLarge
                ? "making map ... therion: error -- Map is too large for PDF format. Try smaller scale!"
                : "making map ... therion: error -- an invented failure part way through the drawings",
        };
        using var host = Factory(s => s.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(partial)));
        await QueueAsync(projectId, PipelineTrigger.Manual, ownerId);
        await DrainAsync(host);
        var calls = partial.Calls;

        repository.Commit(("README.md", "Still nothing a build reads, said otherwise.\n"));
        var second = await QueueAsync(projectId, PipelineTrigger.Manual, ownerId);
        await DrainAsync(host);

        var compile = (await StepsAsync(second))["compile.main"];
        compile.Status.ShouldBe(PipelineStatus.Succeeded);
        if (mapTooLarge)
        {
            // The same files at the same scale give the same map too large: nothing to compile again.
            partial.Calls.ShouldBe(calls);
            compile.ReusedFromStepRunId.ShouldNotBeNull();
        }
        else
        {
            partial.Calls.ShouldBe(calls + 1);
            compile.ReusedFromStepRunId.ShouldBeNull();
            compile.ReuseKey.ShouldBeNull();
        }
    }

    [Fact]
    public async Task An_administrator_can_have_every_commit_compiled_and_only_an_administrator()
    {
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"pipe-build-adm-{suffix}@t.local");
        using var admin = await AuthHelper.BearerClientAsync(factory, $"pipe-build-adm-{suffix}@t.local");
        (await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/settings"))
            .GetProperty("repositoryBuilds").GetProperty("compileEveryCommit").GetBoolean().ShouldBeFalse();
        (await owner.PutAsJsonAsync("/api/v1/admin/settings/repository-builds", new { compileEveryCommit = true }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using (var anonymous = factory.CreateClient())
        {
            (await anonymous.PutAsJsonAsync("/api/v1/admin/settings/repository-builds", new { compileEveryCommit = true }))
                .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        var repository = TestGitRepository.Create(filesRoot);
        var projectId = await ReadingProjectAsync(repository);
        await BuildAndRunAsync(projectId);
        var calls = compiler.Calls;

        var on = await admin.PutAsJsonAsync("/api/v1/admin/settings/repository-builds", new { compileEveryCommit = true });
        on.StatusCode.ShouldBe(HttpStatusCode.OK, await on.Content.ReadAsStringAsync());
        (await on.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("repositoryBuilds").GetProperty("compileEveryCommit").GetBoolean().ShouldBeTrue();
        try
        {
            repository.Commit(("README.md", "Still nothing a build reads, said otherwise.\n"));
            var compiled = await BuildAndRunAsync(projectId);

            compiler.Calls.ShouldBe(calls + 1);
            (await StepsAsync(compiled))["compile.main"].ReusedFromStepRunId.ShouldBeNull();

            // The compile ran again and made the same files with the same compiler: the release
            // that stands still describes them, and no second one is recorded.
            (await StepsAsync(compiled))["release"].ReusedFromStepRunId.ShouldNotBeNull();
            (await ReleasesAsync(projectId)).ShouldBe(1);
            (await NotesAsync(compiled)).ShouldBe([PipelineRunNotes.EveryCommit]);
        }
        finally
        {
            var settings = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/settings");
            using var off = new HttpRequestMessage(HttpMethod.Put, "/api/v1/admin/settings/repository-builds")
            {
                Content = JsonContent.Create(new { compileEveryCommit = false }),
            };
            off.Headers.TryAddWithoutValidation("If-Match", settings.GetProperty("versions").GetProperty("repositoryBuilds").GetString());
            (await admin.SendAsync(off)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // Switched off again, the next unread change reuses the first compile and the release that
        // stands: nothing it reads changed, and the release is still the newest. So does the one after.
        repository.Commit(("README.md", "Said a third way.\n"));
        var back = await BuildAndRunAsync(projectId);
        compiler.Calls.ShouldBe(calls + 1);
        (await StepsAsync(back))["compile.main"].ReusedFromStepRunId.ShouldNotBeNull();
        (await ReleasesAsync(projectId)).ShouldBe(1);
        (await NotesAsync(back)).ShouldBe([PipelineRunNotes.Unchanged]);

        repository.Commit(("README.md", "Said a fourth way.\n"));
        var reused = await BuildAndRunAsync(projectId);
        compiler.Calls.ShouldBe(calls + 1);
        (await ReleasesAsync(projectId)).ShouldBe(1);
        (await NotesAsync(reused)).ShouldBe([PipelineRunNotes.Unchanged]);
    }

    [Fact]
    public async Task A_link_can_ask_to_compile_every_commit_on_its_own()
    {
        var repository = TestGitRepository.Create(filesRoot);
        var projectId = await ReadingProjectAsync(repository);
        await BuildAndRunAsync(projectId);
        var calls = compiler.Calls;

        var update = await owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{projectId}", new
        {
            name = "Invented repository", repositoryUrl = repository.Url, branch = "main", username = (string?)null, token = (string?)null,
            clearToken = false, watching = false, definition = DefaultSettings.Document(everyCommit: true),
        });
        update.StatusCode.ShouldBe(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
        (await update.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("everyCommit").GetBoolean().ShouldBeTrue();

        repository.Commit(("README.md", "Still nothing a build reads, said otherwise.\n"));
        var compiled = await BuildAndRunAsync(projectId);
        compiler.Calls.ShouldBe(calls + 1);
        (await NotesAsync(compiled)).ShouldBe([PipelineRunNotes.EveryCommit]);
        using (var data = JsonDocument.Parse((await StepsAsync(compiled))["inputs.main"].ResultData!))
        {
            data.RootElement.GetProperty("reason").GetString().ShouldBe(TherionInputs.Policy);
        }

        // Asked no more, the setting leaves the stored definition as it was before it was asked.
        var back = await owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{projectId}", new
        {
            name = "Invented repository", repositoryUrl = repository.Url, branch = "main", username = (string?)null, token = (string?)null,
            clearToken = false, watching = false, definition = DefaultSettings.Document(),
        });
        back.StatusCode.ShouldBe(HttpStatusCode.OK, await back.Content.ReadAsStringAsync());
        (await back.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("everyCommit").GetBoolean().ShouldBeFalse();
        // The column is jsonb, which keeps the members and their values but not their order or spacing.
        var stored = await WithDbAsync(db => db.PipelineProjects.AsNoTracking().Where(p => p.Id == projectId).Select(p => p.Definition).SingleAsync());
        JsonNode.DeepEquals(JsonNode.Parse(stored), DefaultSettings.Document()).ShouldBeTrue(stored);
    }

    private static JsonElement? Determinism(PipelineStepRun step)
    {
        using var data = JsonDocument.Parse(step.ResultData!);
        return data.RootElement.TryGetProperty(PipelineRunNotes.EngineMember, out var engine) && engine.TryGetProperty("determinism", out var found)
            ? found.Clone()
            : null;
    }

    private async Task<Guid> RetryAsync(Guid runId, string fromStep)
    {
        var response = await owner.PostAsJsonAsync($"/api/v1/pipeline-runs/{runId}/retry", new { fromStep });
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var again = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await DrainAsync();
        return again;
    }

    [Fact]
    public async Task A_failed_build_tells_whoever_asked_for_it_once_and_a_build_the_watch_started_tells_the_projects_maker()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", "source cave.th\nsystem \"touch /tmp/x\"\n"), ("cave.th", InventedSurvey));
        var caveId = await CreateCaveAsync();
        var projectId = await LinkAsync(caveId, repository.Url);

        var asked = await BuildAndRunAsync(projectId);
        var watched = await QueueAsync(projectId, PipelineTrigger.Poll, requestedBy: null);
        await DrainAsync();

        (await RunsAsync(projectId)).ShouldAllBe(r => r.Status == PipelineStatus.Failed);
        var notices = await NoticesAsync(MessageTemplateCatalog.NotifyPipelineRunFailed);
        notices.Count.ShouldBe(2);
        notices.ShouldAllBe(n => n.RecipientUserId == ownerId && n.TargetId == caveId);
        notices.ShouldAllBe(n => n.Placeholders.Contains("compile.main") && !n.Placeholders.Contains("touch"));
        asked.ShouldNotBe(watched);
        (await NoticesAsync(MessageTemplateCatalog.NotifySurveyUploadFailed)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_failed_build_is_not_told_to_its_requester_once_they_may_no_longer_see_the_caves_survey()
    {
        // A reader of the cave whose exact position is withheld from them: the cave's name is theirs
        // to read, that it has builds of a named repository is not.
        var readerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"pipe-build-reader-{suffix}@t.local");
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", "source cave.th\nsystem \"touch /tmp/x\"\n"), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(locationProtected: true), repository.Url);

        await QueueAsync(projectId, PipelineTrigger.Manual, requestedBy: readerId);
        await DrainAsync();
        (await RunsAsync(projectId)).ShouldHaveSingleItem().Status.ShouldBe(PipelineStatus.Failed);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().Notifications.AsNoTracking()
                    .CountAsync(n => n.RecipientUserId == readerId && n.TemplateKey == MessageTemplateCatalog.NotifyPipelineRunFailed))
                .ShouldBe(0, "a requester who may not see the cave's survey was told of its repository's build");
        }

        // The same failure asked for by the cave's owner, who sees its survey, is told.
        await QueueAsync(projectId, PipelineTrigger.Manual, requestedBy: ownerId);
        await DrainAsync();
        (await NoticesAsync(MessageTemplateCatalog.NotifyPipelineRunFailed)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_cancelled_build_tells_nobody()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        var runId = await QueueAsync(projectId, PipelineTrigger.Manual, ownerId);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<PipelineEngine>().RequestCancelAsync(runId, ownerId, CancellationToken.None)).ShouldBeTrue();
        }

        await DrainAsync();
        (await RunsAsync(projectId)).Single().Status.ShouldBe(PipelineStatus.Cancelled);
        (await NoticesAsync(MessageTemplateCatalog.NotifyPipelineRunFailed)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_version_an_earlier_build_made_is_not_run_again_on_its_own_and_an_old_upload_run_of_one_ends_as_interrupted()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var caveId = await CreateCaveAsync();
        var projectId = await LinkAsync(caveId, repository.Url);
        await BuildAndRunAsync(projectId);
        var runId = (await RunsAsync(projectId)).Single().Id;

        // A survey version as builds made them before builds recorded releases: the build's options
        // on a Therion version of the cave, with the archive of the commit it was made of.
        Guid uploadId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var bytes = System.Text.Encoding.UTF8.GetBytes("an invented archive of a commit");
            string path;
            await using (var stream = new MemoryStream(bytes))
            {
                path = await scope.ServiceProvider.GetRequiredService<IFileStore>().SaveAsync(stream, ".zip");
            }

            var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
            var archive = scope.ServiceProvider.GetRequiredService<SilexGis.Infrastructure.Documents.DocumentWriteService>().Create(
                new SilexGis.Infrastructure.Documents.StoredContent(path, "commit.zip", "application/zip", bytes.Length, sha, FileKind.Survey),
                "Invented commit", ownerId, ownerId);
            var survey = new CaveSurvey { CaveFeatureId = caveId, Title = "Invented survey", Source = SurveyOrigin.Therion };
            db.CaveSurveys.Add(survey);
            var batch = new UploadBatch { StartedByUserId = ownerId, Source = UploadSource.Interactive, Label = "invented build" };
            db.UploadBatches.Add(batch);
            var upload = new SurveyUpload
            {
                CaveFeatureId = caveId,
                CaveSurveyId = survey.Id,
                UploadBatchId = batch.Id,
                Source = SurveyOrigin.Therion,
                SurveyTitle = "Invented survey",
                VersionAt = DateTimeOffset.UtcNow,
                RequestedBy = ownerId,
                ExpiresAt = DateTimeOffset.UtcNow.AddHours(24),
                Status = SurveyUploadStatus.Succeeded,
                Options = new RepositoryBuildOptions(true, ["lox"], 500, runId, new string('c', 40), "thconfig").ToJson(),
            };
            db.SurveyUploads.Add(upload);
            db.SurveyUploadFiles.Add(new SurveyUploadFile
            {
                SurveyUploadId = upload.Id,
                Name = "commit.zip",
                Role = SurveyUploadFileRole.Archive,
                Status = SurveyUploadFileStatus.Stored,
                DeclaredSize = bytes.Length,
                DocumentId = archive.Version.DocumentId,
                Sha256 = sha,
            });
            await db.SaveChangesAsync();
            uploadId = upload.Id;
        }

        var rerun = await owner.PostAsJsonAsync($"/api/v1/survey-uploads/{uploadId}/rerun", new { });
        rerun.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await rerun.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe("survey_upload.rerun_not_offered");

        // An upload run of a build's version queued before builds were run as steps has nothing to
        // carry on: it ends at once, saying the build was interrupted by the update.
        long jobId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.SurveyUploads.Where(u => u.Id == uploadId).ExecuteUpdateAsync(x => x.SetProperty(u => u.Status, SurveyUploadStatus.Queued));
            var job = new ProcessingJob
            {
                Kind = ProcessingJobKinds.SurveyUploadPipeline,
                Payload = JsonSerializer.Serialize(new SilexGis.Infrastructure.Jobs.SurveyUploadPipelinePayload(uploadId), JsonSerializerOptions.Web),
            };
            db.ProcessingJobs.Add(job);
            await db.SaveChangesAsync();
            jobId = job.Id;
        }

        await QueuedJob.RunAsync(factory.Services, jobId);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var upload = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().SurveyUploads.AsNoTracking().SingleAsync(u => u.Id == uploadId);
            upload.Status.ShouldBe(SurveyUploadStatus.Failed);
            upload.ErrorCode.ShouldBe(PipelineFailureSentences.InterruptedByUpgrade);
        }
    }

    [Fact]
    public async Task The_sweep_of_the_work_folder_keeps_a_running_attempts_folder_however_old()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        var runId = await QueueAsync(projectId, PipelineTrigger.Manual, ownerId);

        // Two attempts of the build's fetch, as the database holds them: one ended, one running.
        var ended = new PipelineStepAttempt { Attempt = 1, Status = PipelineAttemptStatus.Lost, StartedAt = DateTimeOffset.UtcNow.AddDays(-2) };
        var running = new PipelineStepAttempt { Attempt = 2, Status = PipelineAttemptStatus.Running, StartedAt = DateTimeOffset.UtcNow.AddDays(-2) };
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var fetch = await db.PipelineStepRuns.SingleAsync(s => s.PipelineRunId == runId);
            ended.PipelineStepRunId = running.PipelineStepRunId = fetch.Id;
            db.PipelineStepAttempts.AddRange(ended, running);
            await db.SaveChangesAsync();
        }

        var workRoot = Path.Combine(filesRoot, "sweep");
        Directory.CreateDirectory(workRoot);
        var old = DateTime.UtcNow.AddDays(-2);
        foreach (var name in new[] { running.Id.ToString("N"), ended.Id.ToString("N"), "git-leftover" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(workRoot, name));
            if (name == ended.Id.ToString("N") && !OperatingSystem.IsWindows())
            {
                // The ended attempt's step left a folder no one may read, and inside it another.
                var locked = Directory.CreateDirectory(Path.Combine(folder.FullName, "locked", "inner"));
                File.WriteAllText(Path.Combine(locked.FullName, "left.txt"), "x");
                File.SetUnixFileMode(locked.FullName, UnixFileMode.None);
                File.SetUnixFileMode(Path.Combine(folder.FullName, "locked"), UnixFileMode.None);
            }

            folder.LastWriteTimeUtc = old;
        }

        var fresh = Directory.CreateDirectory(Path.Combine(workRoot, "fresh"));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await PipelineWork.PrepareAsync(
                scope.ServiceProvider.GetRequiredService<SilexGisDbContext>(), workRoot, PipelineWork.StaleAfter(600), DateTimeOffset.UtcNow, CancellationToken.None);
        }

        Directory.EnumerateDirectories(workRoot).Select(Path.GetFileName).Order(StringComparer.Ordinal)
            .ShouldBe(new[] { running.Id.ToString("N"), fresh.Name }.Order(StringComparer.Ordinal));
        PipelineWork.StaleAfter(7200).ShouldBeGreaterThan(TimeSpan.FromSeconds(7200) + PipelinePlanner.CompileAllowance);
    }

    [Fact]
    public async Task A_new_compiler_version_compiles_the_unchanged_commit_again()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        var first = await BuildAndRunAsync(projectId);
        var calls = compiler.Calls;

        compiler.VersionNow = "fake-compiler 2.0";
        var second = await BuildAndRunAsync(projectId);

        compiler.Calls.ShouldBe(calls + 1);
        var compiled = (await StepsAsync(second))["compile.main"];
        compiled.Status.ShouldBe(PipelineStatus.Succeeded);
        compiled.ReusedFromStepRunId.ShouldBeNull();
        compiled.ToolVersion.ShouldBe("fake-compiler 2.0");
        (await StepsAsync(first))["compile.main"].ToolVersion.ShouldBe(FakeSurveyCompiler.FakeVersion);

        // The new compiler wrote the same files and the same log, so only the compiler's version
        // tells the release step apart: the new release records the compiler that made it.
        var recorded = (await StepsAsync(second))["release"];
        recorded.Status.ShouldBe(PipelineStatus.Succeeded);
        recorded.ReusedFromStepRunId.ShouldBeNull();
        var runs = await RunsAsync(projectId);
        var made = runs.Single(r => r.Id == second).ReleaseId.ShouldNotBeNull();
        made.ShouldNotBe(runs.Single(r => r.Id == first).ReleaseId!.Value);
        var tools = await WithDbAsync(db => db.PipelineReleases.AsNoTracking().Where(r => r.Id == made).Select(r => r.Tools).SingleAsync());
        JsonDocument.Parse(tools).RootElement.GetProperty("main").GetProperty("toolVersion").GetString().ShouldBe("fake-compiler 2.0");
    }

    [Fact]
    public async Task A_compile_that_left_lines_of_the_repositorys_therion_ini_out_ends_with_a_warning_that_says_how_many()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        using var host = Factory(s => s.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(new FakeSurveyCompiler { IniLinesDropped = 2 })));

        var runId = await QueueAsync(projectId, PipelineTrigger.Manual, ownerId);
        await DrainAsync(host);

        (await RunsAsync(projectId)).Single().Status.ShouldBe(PipelineStatus.Succeeded);
        var dto = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{runId}");
        var warning = dto.GetProperty("warnings").EnumerateArray().ShouldHaveSingleItem();
        warning.GetProperty("code").GetString().ShouldBe(PipelinePlanner.TherionIniLinesDroppedWarning);
        warning.GetProperty("message").GetString().ShouldNotBeNull().ShouldStartWith("2 line(s) of the repository's therion.ini");
    }

    [Fact]
    public async Task What_the_compiler_measured_of_a_compile_reaches_the_steps_figures_with_the_engines_own_bytes_and_exit_code()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        var measured = StepResourceSummary.Empty(StepResourceSummary.SourceWait4) with
        {
            WallMs = 4100,
            UserMs = 3200,
            SysMs = 300,
            MaxRssKiB = 2048,
            ExitCode = 77,
            OutputBytes = 1,
            Confinement = new StepConfinement(StepConfinement.Landlock, 6, [StepConfinement.ScopeSignal]),
        };
        using var host = Factory(s => s.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(new FakeSurveyCompiler { Resources = measured })));

        var runId = await QueueAsync(projectId, PipelineTrigger.Manual, ownerId);
        await DrainAsync(host);

        (await RunsAsync(projectId)).Single().Status.ShouldBe(PipelineStatus.Succeeded);
        var compile = (await StepsAsync(runId))["compile.main"];
        var stored = StepContract.ParseResources(compile.Resources.ShouldNotBeNull()).ShouldNotBeNull();
        stored.Source.ShouldBe(StepResourceSummary.SourceWait4);
        stored.UserMs.ShouldBe(3200);
        stored.WallMs.ShouldBe(4100);
        stored.ExitCode.ShouldBe(StepExitCodes.Ok, "the exit code is the one the engine saw, not the compiler's word");
        var storedBytes = await WithDbAsync(db => db.PipelineArtefacts.AsNoTracking()
            .Where(a => a.PipelineStepRunId == compile.Id).SumAsync(a => a.SizeBytes));
        stored.OutputBytes.ShouldBe(storedBytes);
        stored.OutputBytes.ShouldNotBe(1);

        var dto = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{runId}");
        var figures = dto.GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("stepId").GetString() == "compile.main").GetProperty("resources");
        figures.GetProperty("source").GetString().ShouldBe(StepResourceSummary.SourceWait4);
        figures.GetProperty("cpuMs").GetInt64().ShouldBe(3500);
        figures.GetProperty("maxRssBytes").GetInt64().ShouldBe(2048L * 1024);
        figures.GetProperty("confinement").GetString().ShouldBe(StepConfinement.Landlock);
    }

    [Fact]
    public async Task A_compile_that_could_not_be_confirmed_ended_fails_with_its_own_code_and_its_folder_is_left_as_it_is()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        var unsettled = new FakeSurveyCompiler
        {
            Settle = (_, _) => throw new SurveyCompileUnsettledException("An invented compile left something running."),
        };
        using var host = Factory(s => s.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(unsettled)));

        var runId = await QueueAsync(projectId, PipelineTrigger.Manual, ownerId);
        await DrainAsync(host);

        (await RunsAsync(projectId)).Single().Status.ShouldBe(PipelineStatus.Failed);
        var compile = (await StepsAsync(runId))["compile.main"];
        compile.Status.ShouldBe(PipelineStatus.Failed);
        compile.ErrorCode.ShouldBe(PipelineFailureSentences.CompileUnsettled);
        var attempt = await WithDbAsync(db => db.PipelineStepAttempts.AsNoTracking()
            .Where(a => a.PipelineStepRunId == compile.Id).Select(a => a.Id).SingleAsync());
        var workRoot = host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<PipelineOptions>>().Value.WorkRoot(filesRoot);
        var folder = StepFolders.For(workRoot, attempt);
        Directory.Exists(Path.Combine(folder.Root, StepContract.WorkFolder, "project")).ShouldBeTrue(
            "the folder of a compile that may still be running was deleted under it");
        File.Exists(Path.Combine(folder.Root, StepContract.WorkFolder, "project", "therion.log")).ShouldBeTrue(
            "what the compile wrote was taken away with its folder");

        // A compile that ended settled leaves nothing behind.
        repository.Commit(("cave.th", InventedSurvey + "\n"));
        var next = await QueueAsync(projectId, PipelineTrigger.Manual, ownerId);
        await DrainAsync();
        var nextCompile = (await StepsAsync(next))["compile.main"];
        nextCompile.Status.ShouldBe(PipelineStatus.Succeeded);
        var settled = await WithDbAsync(db => db.PipelineStepAttempts.AsNoTracking()
            .Where(a => a.PipelineStepRunId == nextCompile.Id).Select(a => a.Id).SingleAsync());
        Directory.Exists(StepFolders.For(workRoot, settled).Root).ShouldBeFalse();
    }

    [Fact]
    public async Task A_compile_that_failed_after_writing_the_model_records_it_lists_the_drawings_missing_and_ends_with_a_warning()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        var drawings = RepositoryScaffold.ExpectedOutputs(["plan-pdf", "extended-pdf"], 500).Select(o => o.RelativePath).ToArray();
        var partial = new FakeSurveyCompiler(logSaysFailed: true, drawings)
        {
            StatisticsBlock = "making map ... therion: error -- Map is too large for PDF format. Try smaller scale!",
        };
        using var host = Factory(s => s.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(partial)));

        var runId = await QueueAsync(projectId, PipelineTrigger.Manual, ownerId);
        await DrainAsync(host);

        var run = (await RunsAsync(projectId)).Single();
        run.Status.ShouldBe(PipelineStatus.Succeeded);
        var steps = await StepsAsync(runId);
        steps["compile.main"].Status.ShouldBe(PipelineStatus.Succeeded);
        steps["compile.main"].ErrorCode.ShouldBeNull();
        steps["release"].Status.ShouldBe(PipelineStatus.Succeeded);

        // The release holds the model the compile wrote and names the drawings it did not.
        var releaseId = run.ReleaseId.ShouldNotBeNull();
        var release = await WithDbAsync(db => db.PipelineReleases.AsNoTracking().SingleAsync(r => r.Id == releaseId));
        var outputs = await WithDbAsync(db => db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == releaseId).Select(o => o.Export).ToListAsync());
        outputs.ShouldContain("lox");
        outputs.ShouldNotContain("plan-pdf");
        outputs.ShouldNotContain("extended-pdf");
        var missing = JsonDocument.Parse(release.Missing).RootElement.EnumerateArray()
            .Select(m => m.GetProperty("output").GetString()).ToList();
        missing.ShouldContain("plan-pdf");
        missing.ShouldContain("extended-pdf");
        (await VersionsAsync(run.CaveId)).ShouldBe(0);

        // The build's card carries the warning by its code, once.
        var dto = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{runId}");
        dto.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("code").GetString())
            .ShouldBe([PipelinePlanner.OutputsMissingWarning]);
    }

    [Fact]
    public async Task Other_output_ids_for_the_same_files_record_a_new_release_rather_than_reuse_the_release_step()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        IReadOnlyDictionary<string, string>? renamed = null;
        using var renaming = Factory(s => s.Replace(ServiceDescriptor.Scoped<IRunPlanSource>(
            sp => new RenamingPlanSource(ActivatorUtilities.CreateInstance<PipelineDefinitionReader>(sp), () => renamed))));

        var first = await QueueAsync(projectId, PipelineTrigger.Manual, ownerId);
        await DrainAsync(renaming);
        renamed = new Dictionary<string, string> { ["plan-pdf"] = "plan-sheet" };
        var second = await QueueAsync(projectId, PipelineTrigger.Manual, ownerId);
        await DrainAsync(renaming);

        var runs = await RunsAsync(projectId);
        runs.ShouldAllBe(r => r.Status == PipelineStatus.Succeeded);
        var steps = await StepsAsync(second);
        steps["compile.main"].ReusedFromStepRunId.ShouldBeNull();
        steps["release"].ReusedFromStepRunId.ShouldBeNull();

        // The compile wrote the same files under the new ids: the release step's key told them apart.
        var outputs = await WithDbAsync(db => db.PipelineArtefacts.AsNoTracking()
            .Where(a => a.Port == "outputs" && (a.PipelineRunId == first || a.PipelineRunId == second))
            .Select(a => new { a.PipelineRunId, a.Sha256, a.OutputId })
            .ToListAsync());
        outputs.Where(o => o.PipelineRunId == first).Select(o => o.Sha256).Order(StringComparer.Ordinal)
            .ShouldBe(outputs.Where(o => o.PipelineRunId == second).Select(o => o.Sha256).Order(StringComparer.Ordinal));
        outputs.ShouldContain(o => o.PipelineRunId == second && o.OutputId == "plan-sheet");

        var made = runs.Single(r => r.Id == second).ReleaseId.ShouldNotBeNull();
        made.ShouldNotBe(runs.Single(r => r.Id == first).ReleaseId!.Value);
        (await WithDbAsync(db => db.PipelineReleaseOutputs.AsNoTracking().Where(o => o.PipelineReleaseId == made).Select(o => o.OutputId).ToListAsync()))
            .ShouldContain("plan-sheet");
    }

    [Fact]
    public async Task A_release_attempt_ended_by_a_failure_in_passing_after_the_release_was_recorded_records_it_once()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        await FailFirstCloseOfReleaseAsync(null);

        var runId = await BuildAndRunAsync(projectId);

        await ShouldHaveRecordedOnceAsync(projectId, runId);
    }

    [Fact]
    public async Task A_release_attempt_lost_before_its_release_was_committed_is_recorded_by_the_next()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);

        // As if the first attempt had stopped before its transaction committed: the release it made
        // is taken away and the run names none.
        await FailFirstCloseOfReleaseAsync(async db =>
        {
            var run = await db.PipelineRuns.Where(r => r.PipelineProjectId == projectId).Select(r => new { r.Id, r.ReleaseId }).SingleAsync();
            await db.PipelineRuns.Where(r => r.Id == run.Id).ExecuteUpdateAsync(x => x.SetProperty(r => r.ReleaseId, (Guid?)null));
            await db.PipelineReleases.Where(r => r.Id == run.ReleaseId).ExecuteDeleteAsync();
        });

        var runId = await BuildAndRunAsync(projectId);

        await ShouldHaveRecordedOnceAsync(projectId, runId);
    }

    [Fact]
    public async Task A_release_step_that_finds_nothing_of_a_good_compile_records_nothing_and_fails_the_build()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);

        // The compile's rows vanish from under the release step once it has been handed them.
        observer.AfterRead = async stepRunId =>
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var step = await db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.Id == stepRunId);
            if (step.StepId != PipelineEngine.ReleaseStepId)
            {
                return;
            }

            var compile = await db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.PipelineRunId == step.PipelineRunId && s.StepId == "compile.main");
            await db.PipelineArtefacts.Where(a => a.PipelineStepRunId == compile.Id).ExecuteDeleteAsync();
        };

        var runId = await BuildAndRunAsync(projectId);

        var run = (await RunsAsync(projectId)).Single();
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.ReleaseId.ShouldBeNull();
        var steps = await StepsAsync(runId);
        steps["compile.main"].Status.ShouldBe(PipelineStatus.Succeeded);
        steps["release"].Status.ShouldBe(PipelineStatus.Failed);
        steps["release"].ErrorCode.ShouldBe(PipelineFailureSentences.StepRefusedInput);
        (await ReleasesAsync(projectId)).ShouldBe(0);
        (await NoticesAsync(MessageTemplateCatalog.NotifyPipelineRunFailed)).ShouldHaveSingleItem().Placeholders.ShouldContain("release");
        (await NoticesAsync(MessageTemplateCatalog.NotifySurveyUploadSucceeded)).ShouldBeEmpty();
        (await NoticesAsync(MessageTemplateCatalog.NotifySurveyUploadFailed)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_release_step_handed_an_output_outside_the_compiles_outputs_is_refused_and_records_nothing()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);

        // The compile's outputs are handed to the release step under a path a compile never writes.
        observer.AfterRead = async stepRunId =>
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var step = await db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.Id == stepRunId);
            if (step.StepId != PipelineEngine.ReleaseStepId)
            {
                return;
            }

            var compile = await db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.PipelineRunId == step.PipelineRunId && s.StepId == "compile.main");
            await db.PipelineArtefacts.Where(a => a.PipelineStepRunId == compile.Id && a.Port == "outputs")
                .ExecuteUpdateAsync(x => x.SetProperty(a => a.Path, a => "elsewhere/" + a.Path));
        };

        var runId = await BuildAndRunAsync(projectId);

        var run = (await RunsAsync(projectId)).Single();
        run.Status.ShouldBe(PipelineStatus.Failed);
        var release = (await StepsAsync(runId))["release"];
        release.Status.ShouldBe(PipelineStatus.Failed);
        release.ErrorCode.ShouldBe(PipelineFailureSentences.InputRefused);
        (await ReleasesAsync(projectId)).ShouldBe(0);
    }

    [Fact]
    public async Task A_cancel_while_the_compile_is_running_stops_the_compiler_and_cancels_the_build()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        compiler.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var runId = await QueueAsync(projectId, PipelineTrigger.Manual, ownerId);
            var draining = DrainAsync();
            await compiler.Started.Task.WaitAsync(TimeSpan.FromSeconds(60));

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                (await scope.ServiceProvider.GetRequiredService<PipelineEngine>().RequestCancelAsync(runId, ownerId, CancellationToken.None)).ShouldBeTrue();
            }

            await draining.WaitAsync(TimeSpan.FromSeconds(60));
            compiler.SawCancel.ShouldBeTrue();
            var run = (await RunsAsync(projectId)).Single();
            run.Status.ShouldBe(PipelineStatus.Cancelled);
            run.ReleaseId.ShouldBeNull();
            var steps = await StepsAsync(runId);
            steps["compile.main"].Status.ShouldBe(PipelineStatus.Cancelled);
            steps["compile.main"].ErrorCode.ShouldBeNull();
            steps["release"].Status.ShouldBe(PipelineStatus.Cancelled);
            (await WithDbAsync(db => db.PipelineStepAttempts.AsNoTracking().Where(a => a.PipelineStepRunId == steps["compile.main"].Id).Select(a => a.Status).ToListAsync()))
                .ShouldBe([PipelineAttemptStatus.Cancelled]);
            (await NoticesAsync(MessageTemplateCatalog.NotifyPipelineRunFailed)).ShouldBeEmpty();
        }
        finally
        {
            compiler.Gate.TrySetResult();
        }
    }

    [Fact]
    public async Task A_stop_that_ends_unsettled_says_so_on_the_build_and_no_compile_after_it_is_taken_as_running_alone()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        compiler.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        compiler.StopsUnsettled = true;
        Guid runId;
        try
        {
            runId = await QueueAsync(projectId, PipelineTrigger.Manual, ownerId);
            var draining = DrainAsync();
            await compiler.Started.Task.WaitAsync(TimeSpan.FromSeconds(60));
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                (await scope.ServiceProvider.GetRequiredService<PipelineEngine>().RequestCancelAsync(runId, ownerId, CancellationToken.None)).ShouldBeTrue();
            }

            await draining.WaitAsync(TimeSpan.FromSeconds(60));
        }
        finally
        {
            compiler.Gate.TrySetResult();
            compiler.Gate = null;
            compiler.StopsUnsettled = false;
        }

        (await RunsAsync(projectId)).Single().Status.ShouldBe(PipelineStatus.Cancelled);
        var compile = (await StepsAsync(runId))["compile.main"];
        compile.Status.ShouldBe(PipelineStatus.Cancelled);
        compile.ErrorCode.ShouldBe(PipelineFailureSentences.CompileUnsettled, "the stop's unsettled end was recorded as an ordinary cancel");

        // What the build page reads: the step's code, with its sentence.
        var page = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{runId}");
        page.GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("stepId").GetString() == "compile.main")
            .GetProperty("errorCode").GetString().ShouldBe(PipelineFailureSentences.CompileUnsettled);

        // The folder is left as it is, and what it left may still run beside the next compile.
        var attempt = await WithDbAsync(db => db.PipelineStepAttempts.AsNoTracking()
            .Where(a => a.PipelineStepRunId == compile.Id).Select(a => a.Id).SingleAsync());
        var workRoot = factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<PipelineOptions>>().Value.WorkRoot(filesRoot);
        Directory.Exists(StepFolders.For(workRoot, attempt).Root).ShouldBeTrue("the folder of an unsettled stop was deleted");

        await BuildAndRunAsync(projectId);
        compiler.LastRequest.ShouldNotBeNull().RunsAlone.ShouldBeFalse("a compile after an unsettled one was taken as running alone");
        factory.Services.GetRequiredService<CompileTurns>().OneAtATime.ShouldBeTrue();
    }

    /// <summary>The release step's first close fails in passing, after <paramref name="before"/> has run on the database.</summary>
    private Task FailFirstCloseOfReleaseAsync(Func<SilexGisDbContext, Task>? before)
    {
        var failed = 0;
        observer.BeforeClose = async stepRunId =>
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var stepId = await db.PipelineStepRuns.AsNoTracking().Where(s => s.Id == stepRunId).Select(s => s.StepId).SingleAsync();
            if (stepId == PipelineEngine.ReleaseStepId && Interlocked.Increment(ref failed) == 1)
            {
                if (before is not null)
                {
                    await before(db);
                }

                throw new TimeoutException("The database did not answer the close in time.");
            }
        };
        return Task.CompletedTask;
    }

    /// <summary>The build succeeded on the release step's second attempt, with one release, which the run names, and no survey version.</summary>
    private async Task ShouldHaveRecordedOnceAsync(Guid projectId, Guid runId)
    {
        var run = (await RunsAsync(projectId)).Single();
        run.Status.ShouldBe(PipelineStatus.Succeeded);
        var release = (await StepsAsync(runId))["release"];
        (await WithDbAsync(db => db.PipelineStepAttempts.AsNoTracking().Where(a => a.PipelineStepRunId == release.Id).OrderBy(a => a.Attempt).Select(a => a.Status).ToListAsync()))
            .ShouldBe([PipelineAttemptStatus.Lost, PipelineAttemptStatus.Succeeded]);
        var releases = await WithDbAsync(db => db.PipelineReleases.AsNoTracking().Where(r => r.PipelineProjectId == projectId).ToListAsync());
        releases.ShouldHaveSingleItem().Id.ShouldBe(run.ReleaseId!.Value);
        releases[0].Number.ShouldBe(1);
        (await VersionsAsync(run.CaveId)).ShouldBe(0);
        (await NoticesAsync(MessageTemplateCatalog.NotifySurveyUploadSucceeded)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Two_step_workers_compile_two_repositories_of_one_cave_at_the_same_moment_and_each_build_records_one_release()
    {
        var caveId = await CreateCaveAsync();
        var one = TestGitRepository.Create(filesRoot);
        one.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var other = TestGitRepository.Create(filesRoot);
        other.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey.Replace("10.0", "12.0", StringComparison.Ordinal)));
        var first = await LinkAsync(caveId, one.Url);
        var second = await LinkAsync(caveId, other.Url);

        // A second application on the same database whose only worker is the pipeline's, as many as
        // the setting asks, compiling with a compiler that holds every compile at a gate.
        var gated = new GatedCompiler(new FakeSurveyCompiler());
        using var workers = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>
            {
                ["Files:Root"] = filesRoot,
                ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
                ["Pipeline:Enabled"] = "true",
                ["Pipeline:AllowLocalRepositories"] = "true",
                ["Pipeline:StoreMinFreeBytes"] = "1048576",
                ["Pipeline:StepWorkers"] = "2",
                ["SurveyCompiler:MaxConcurrentCompiles"] = "2",
                ["Jobs:PollSeconds"] = "1",
            },
            s =>
            {
                JobWorkers.RemoveFrom(s, keep: typeof(PipelineStepWorker));
                foreach (var scheduler in s.Where(d => d.ImplementationType == typeof(PipelineScheduler)).ToList())
                {
                    s.Remove(scheduler);
                }

                s.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(gated));
            });
        workers.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<PipelineStepWorker>().Count().ShouldBe(2);
        workers.Services.GetRequiredService<CompileTurns>().Capacity.ShouldBe(2);

        foreach (var project in new[] { first, second })
        {
            var response = await owner.PostAsync($"/api/v1/pipeline-projects/{project}/builds", null);
            response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        }

        await gated.BothInside.Task.WaitAsync(TimeSpan.FromSeconds(90));
        gated.Gate.SetResult();

        var until = DateTime.UtcNow.AddSeconds(90);
        List<RunRow> runs;
        while (true)
        {
            runs = [.. await RunsAsync(first), .. await RunsAsync(second)];
            if (runs.Count == 2 && runs.All(r => PipelineStates.IsTerminal(r.Status)))
            {
                break;
            }

            DateTime.UtcNow.ShouldBeLessThan(until, "the two builds never ended");
            await Task.Delay(200);
        }

        gated.MostAtOnce.ShouldBe(2);
        runs.ShouldAllBe(r => r.Status == PipelineStatus.Succeeded);
        runs.Select(r => r.ReleaseId).ShouldAllBe(id => id != null);
        runs.Select(r => r.ReleaseId).Distinct().Count().ShouldBe(2);
        (await ReleasesAsync(first)).ShouldBe(1);
        (await ReleasesAsync(second)).ShouldBe(1);
    }

    /// <summary>A compiler that honours two compiles at once and holds each at a gate, counting how many it holds.</summary>
    private sealed class GatedCompiler(FakeSurveyCompiler inner) : ISurveyCompiler
    {
        private int inside;
        private int most;

        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource BothInside { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int MostAtOnce => Volatile.Read(ref most);

        public bool IsAvailable => true;

        public string? Version => FakeSurveyCompiler.FakeVersion;

        public bool Confined => true;

        public int Slots => 2;

        public async Task<SurveyCompileResult> CompileAsync(SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
        {
            var now = Interlocked.Increment(ref inside);
            InterlockedMax(ref most, now);
            if (now >= 2)
            {
                BothInside.TrySetResult();
            }

            try
            {
                await Gate.Task.WaitAsync(ct);
                return await inner.CompileAsync(request, progress, ct);
            }
            finally
            {
                Interlocked.Decrement(ref inside);
            }
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int seen;
            while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
            {
            }
        }
    }

    private async Task<T> WithDbAsync<T>(Func<SilexGisDbContext, Task<T>> read)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    private sealed record RunRow(Guid Id, PipelineStatus Status, Guid? ReleaseId, Guid CaveId);

    /// <summary>
    /// The stand-in compiler, with a version that can change between builds and a gate a compile
    /// can be held at, as a compile that takes minutes is, until its token is cancelled.
    /// </summary>
    private sealed class StandInCompiler(FakeSurveyCompiler inner) : ISurveyCompiler
    {
        private readonly FakeSurveyCompiler other = new() { Word = "other" };

        public string? VersionNow { get; set; } = FakeSurveyCompiler.FakeVersion;

        public string? EnvironmentNow { get; set; }

        public bool AvailableNow { get; set; } = true;

        /// <summary>Whether its outputs are written with other bytes than before.</summary>
        public bool WritesOtherBytes { get; set; }

        public TaskCompletionSource? Gate { get; set; }

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool SawCancel { get; private set; }

        /// <summary>Whether a stop while it is held at <see cref="Gate"/> ends as a compile whose processes could not be confirmed ended.</summary>
        public bool StopsUnsettled { get; set; }

        /// <summary>The last request it compiled.</summary>
        public SurveyCompileRequest? LastRequest => inner.LastRequest;

        public int Calls => inner.Calls + other.Calls;

        public bool IsAvailable => AvailableNow;

        public bool Confined => true;

        public string? Version => VersionNow;

        public string? Environment => EnvironmentNow;

        public async Task<SurveyCompileResult> CompileAsync(SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
        {
            if (WritesOtherBytes)
            {
                return await other.CompileAsync(request, progress, ct);
            }

            if (Gate is { } gate)
            {
                Started.TrySetResult();
                try
                {
                    await gate.Task.WaitAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    SawCancel = true;
                    if (StopsUnsettled)
                    {
                        throw new SurveyCompileUnsettledException("An invented compile left something running when it was stopped.");
                    }

                    throw;
                }
            }

            return await inner.CompileAsync(request, progress, ct);
        }
    }

    /// <summary>The application's plan with the outputs under other ids, when the test gives some.</summary>
    private sealed class RenamingPlanSource(PipelineDefinitionReader reader, Func<IReadOnlyDictionary<string, string>?> ids) : IRunPlanSource
    {
        public async Task<PlannerResult> PlanAsync(PipelineRun run, PipelineProject project, PipelineStepRun fetch, CancellationToken ct)
        {
            var planned = await reader.PlanAsync(run, project, fetch, ct);
            if (planned.Plan is not { } plan || ids() is not { } renamed)
            {
                return planned;
            }

            // The compile's ids and the release step's, as the planner gives both from one list.
            var steps = plan.Steps.Select(step =>
            {
                if (JsonNode.Parse(step.Parameters.GetRawText()) is not JsonObject parameters)
                {
                    return step;
                }

                if (parameters["outputIds"] is JsonObject named)
                {
                    foreach (var (output, id) in renamed)
                    {
                        named[output] = id;
                    }
                }
                else if (parameters["targets"] is JsonArray targets)
                {
                    foreach (var output in targets.OfType<JsonObject>().SelectMany(t => t["outputs"]?.AsArray().OfType<JsonObject>() ?? []))
                    {
                        if (output["export"]?.GetValue<string>() is { } export && renamed.TryGetValue(export, out var id))
                        {
                            output["id"] = id;
                        }
                    }
                }
                else
                {
                    return step;
                }

                var element = JsonSerializer.SerializeToElement(parameters);
                return step with { Parameters = element, ParamsHash = CanonicalJson.Hash(element) };
            }).ToList();
            return planned with { Plan = plan with { Steps = steps } };
        }
    }

    private sealed record NoticeRow(Guid RecipientUserId, Guid? TargetId, string Placeholders);

    private async Task<Guid> BuildAndRunAsync(Guid projectId)
    {
        var response = await owner.PostAsync($"/api/v1/pipeline-projects/{projectId}/builds", null);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var runId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await DrainAsync();
        return runId;
    }

    private async Task<Guid> QueueAsync(Guid projectId, PipelineTrigger trigger, Guid? requestedBy)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var project = await db.PipelineProjects.SingleAsync(p => p.Id == projectId);
        var run = PipelineBuilds.Queue(db, project, trigger, null, requestedBy, TimeProvider.System);
        await db.SaveChangesAsync();
        return run.Id;
    }

    /// <summary>Turns the pipeline lane until no step is ready, making a put-back step due at once.</summary>
    private async Task DrainAsync(SilexGisApiFactory? on = null)
    {
        var host = on ?? factory;
        var lane = new QueuePipeline.LaneWorker(
            host.Services.GetRequiredService<IServiceScopeFactory>(), host.Services.GetRequiredService<IConfiguration>());
        for (var turn = 0; turn < 40; turn++)
        {
            await using (var scope = host.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs
                    .Where(j => j.Kind == ProcessingJobKinds.PipelineStep && j.Status == ProcessingJobStatus.Queued && j.NotBefore != null)
                    .ExecuteUpdateAsync(x => x.SetProperty(j => j.NotBefore, (DateTimeOffset?)null));
            }

            if (!await lane.TurnAsync(CancellationToken.None))
            {
                return;
            }
        }
    }

    private async Task<List<RunRow>> RunsAsync(Guid projectId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await (
            from run in db.PipelineRuns.AsNoTracking()
            join project in db.PipelineProjects.AsNoTracking() on run.PipelineProjectId equals project.Id
            where project.Id == projectId
            orderby run.CreatedAt
            select new RunRow(run.Id, run.Status, run.ReleaseId, project.CaveFeatureId))
            .ToListAsync();
    }

    private async Task<Dictionary<string, PipelineStepRun>> StepsAsync(Guid runId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineStepRuns.AsNoTracking()
            .Where(s => s.PipelineRunId == runId)
            .ToDictionaryAsync(s => s.StepId, StringComparer.Ordinal);
    }

    private async Task<List<NoticeRow>> NoticesAsync(string templateKey)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().Notifications.AsNoTracking()
            .Where(n => n.TemplateKey == templateKey && n.RecipientUserId == ownerId)
            .ToListAsync();
        return [.. rows.Select(n => new NoticeRow(n.RecipientUserId, n.TargetId, n.Placeholders))];
    }

    private async Task<Guid> LinkAsync(Guid caveId, string url)
    {
        var response = await owner.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", new
        {
            name = "Invented repository",
            repositoryUrl = url,
            branch = "main",
            username = (string?)null,
            token = (string?)null,
            clearToken = false,
            definition = DefaultSettings.Document(),
            watching = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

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
}
