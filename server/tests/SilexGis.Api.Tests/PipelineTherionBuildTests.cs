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
/// nothing changed and what is not, the one notice a failed build sends, the sweep of the work
/// folder, and a version a build made, which only a build runs again.
/// </summary>
/// <remarks>
/// Every repository is made by the test, on disk, of an invented Therion project, read through a
/// <c>file://</c> address the test host allows, and compiled by a stand-in compiler.
/// </remarks>
public sealed class PipelineTherionBuildTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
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
    private readonly PipelineStepObserver observer = new();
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
            .ShouldBe([PipelineSteps.GitFetch, PipelineSteps.IngestUpload]);
        scope.ServiceProvider.GetServices<SilexGis.Infrastructure.Jobs.IProcessingJobHandler>()
            .ShouldNotContain(h => h.Kind == "pipeline-run");
    }

    [Fact]
    public async Task Building_an_unchanged_commit_again_reuses_the_compile_and_the_import_and_makes_no_second_version()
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
        runs.Select(r => r.SurveyUploadId).Distinct().ShouldHaveSingleItem().ShouldNotBeNull();
        var steps = await StepsAsync(second);
        steps["compile.main"].ReusedFromStepRunId.ShouldBe((await StepsAsync(first))["compile.main"].Id);
        steps["ingest"].ReusedFromStepRunId.ShouldNotBeNull();

        // The fetch named the stored snapshot rather than fetching the commit again.
        using var data = JsonDocument.Parse(steps["fetch"].ResultData!);
        data.RootElement.GetProperty("shortCut").GetBoolean().ShouldBeTrue();
        await using var scope = factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().SurveyUploads.AsNoTracking()
            .CountAsync(u => u.CaveFeatureId == runs[0].CaveId)).ShouldBe(1);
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
    public async Task An_import_whose_version_no_longer_stands_is_run_again_and_makes_a_new_version()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        var first = await BuildAndRunAsync(projectId);
        var firstUpload = (await RunsAsync(projectId)).Single().SurveyUploadId!.Value;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().SurveyUploads.Where(u => u.Id == firstUpload)
                .ExecuteUpdateAsync(x => x.SetProperty(u => u.Status, SurveyUploadStatus.Failed));
        }

        var second = await BuildAndRunAsync(projectId);

        var steps = await StepsAsync(second);
        steps["compile.main"].ReusedFromStepRunId.ShouldNotBeNull();
        steps["ingest"].ReusedFromStepRunId.ShouldBeNull();
        var runs = await RunsAsync(projectId);
        runs.Single(r => r.Id == second).SurveyUploadId.ShouldNotBe(firstUpload);
        runs.Single(r => r.Id == first).SurveyUploadId.ShouldBe(firstUpload);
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
    public async Task A_version_a_build_made_is_not_run_again_on_its_own_and_an_old_upload_run_of_one_ends_as_interrupted()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        await BuildAndRunAsync(projectId);
        var uploadId = (await RunsAsync(projectId)).Single().SurveyUploadId!.Value;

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
        // tells the import apart: the new version records the compiler that made it.
        var imported = (await StepsAsync(second))["ingest"];
        imported.Status.ShouldBe(PipelineStatus.Succeeded);
        imported.ReusedFromStepRunId.ShouldBeNull();
        var runs = await RunsAsync(projectId);
        var made = runs.Single(r => r.Id == second).SurveyUploadId.ShouldNotBeNull();
        made.ShouldNotBe(runs.Single(r => r.Id == first).SurveyUploadId!.Value);
        (await WithDbAsync(db => db.SurveyUploads.AsNoTracking().Where(u => u.Id == made).Select(u => u.CompilerVersion).SingleAsync()))
            .ShouldBe("fake-compiler 2.0");
    }

    [Fact]
    public async Task A_compile_that_failed_after_writing_the_model_imports_it_lists_the_drawings_missing_and_ends_with_a_warning()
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
        steps["ingest"].Status.ShouldBe(PipelineStatus.Succeeded);

        var uploadId = run.SurveyUploadId.ShouldNotBeNull();
        var upload = await WithDbAsync(db => db.SurveyUploads.AsNoTracking().SingleAsync(u => u.Id == uploadId));
        upload.Status.ShouldBe(SurveyUploadStatus.Succeeded);
        var files = await WithDbAsync(db => db.SurveyUploadFiles.AsNoTracking()
            .Where(f => f.SurveyUploadId == uploadId && f.Role == SurveyUploadFileRole.Output)
            .Select(f => new { f.Output, f.Status, f.RefusalCode })
            .ToListAsync());
        files.ShouldContain(f => f.Output == "lox" && f.Status == SurveyUploadFileStatus.Stored);
        files.Where(f => f.Output == "plan-pdf" || f.Output == "extended-pdf").ShouldNotBeEmpty();
        files.Where(f => f.Output == "plan-pdf" || f.Output == "extended-pdf")
            .ShouldAllBe(f => f.Status == SurveyUploadFileStatus.Refused && f.RefusalCode == SurveyPipelineFailures.MapTooLarge);
        (await WithDbAsync(db => db.SurveyModels.AsNoTracking().CountAsync(m => m.SurveyUploadId == uploadId))).ShouldBeGreaterThan(0);

        // The build's card carries the warning by its code, once.
        var dto = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{runId}");
        dto.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("code").GetString())
            .ShouldBe([PipelinePlanner.OutputsMissingWarning]);
    }

    [Fact]
    public async Task Other_output_ids_for_the_same_files_make_a_new_version_rather_than_reuse_the_import()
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
        steps["ingest"].ReusedFromStepRunId.ShouldBeNull();

        // The compile wrote the same files under the new ids, so only the import's own key told them apart.
        var outputs = await WithDbAsync(db => db.PipelineArtefacts.AsNoTracking()
            .Where(a => a.Port == "outputs" && (a.PipelineRunId == first || a.PipelineRunId == second))
            .Select(a => new { a.PipelineRunId, a.Sha256, a.OutputId })
            .ToListAsync());
        outputs.Where(o => o.PipelineRunId == first).Select(o => o.Sha256).Order(StringComparer.Ordinal)
            .ShouldBe(outputs.Where(o => o.PipelineRunId == second).Select(o => o.Sha256).Order(StringComparer.Ordinal));
        outputs.ShouldContain(o => o.PipelineRunId == second && o.OutputId == "plan-sheet");

        var made = runs.Single(r => r.Id == second).SurveyUploadId.ShouldNotBeNull();
        made.ShouldNotBe(runs.Single(r => r.Id == first).SurveyUploadId!.Value);
        var options = await WithDbAsync(db => db.SurveyUploads.AsNoTracking().Where(u => u.Id == made).Select(u => u.Options).SingleAsync());
        options.ShouldContain("plan-sheet");
    }

    [Fact]
    public async Task An_import_attempt_ended_by_a_failure_in_passing_after_the_version_succeeded_is_not_imported_or_told_twice()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        await FailFirstCloseOfIngestAsync(null);

        var runId = await BuildAndRunAsync(projectId);

        await ShouldHaveImportedOnceAsync(projectId, runId);
    }

    [Fact]
    public async Task An_import_attempt_lost_after_the_version_was_started_is_imported_again_by_the_next()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);

        // As if the first attempt had stopped after it started the version and before it ended it:
        // the version is put back to running and the notice of its end, never sent, taken away.
        await FailFirstCloseOfIngestAsync(async db =>
        {
            var uploadId = await db.PipelineRuns.Where(r => r.PipelineProjectId == projectId).Select(r => r.SurveyUploadId!.Value).SingleAsync();
            await db.SurveyUploads.Where(u => u.Id == uploadId)
                .ExecuteUpdateAsync(x => x.SetProperty(u => u.Status, SurveyUploadStatus.Running).SetProperty(u => u.FinishedAt, (DateTimeOffset?)null));
            await db.Notifications.Where(n => n.TemplateKey == MessageTemplateCatalog.NotifySurveyUploadSucceeded && n.RecipientUserId == ownerId)
                .ExecuteDeleteAsync();
        });

        var runId = await BuildAndRunAsync(projectId);

        await ShouldHaveImportedOnceAsync(projectId, runId);
    }

    [Fact]
    public async Task An_import_that_fails_after_a_good_compile_leaves_its_version_failed_and_fails_the_build()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);

        // The compile's outputs vanish from under the import once they have been handed to it.
        observer.AfterInputs = (stepId, folders) =>
        {
            if (stepId == PipelineEngine.IngestStepId)
            {
                Directory.Delete(Path.Combine(folders.Input, "outputs"), recursive: true);
            }
        };

        var runId = await BuildAndRunAsync(projectId);

        var run = (await RunsAsync(projectId)).Single();
        run.Status.ShouldBe(PipelineStatus.Failed);
        var steps = await StepsAsync(runId);
        steps["compile.main"].Status.ShouldBe(PipelineStatus.Succeeded);
        steps["ingest"].Status.ShouldBe(PipelineStatus.Failed);
        var upload = await WithDbAsync(db => db.SurveyUploads.AsNoTracking().SingleAsync(u => u.Id == run.SurveyUploadId));
        upload.Status.ShouldBe(SurveyUploadStatus.Failed);
        upload.ErrorCode.ShouldBe(steps["ingest"].ErrorCode);
        (await NoticesAsync(MessageTemplateCatalog.NotifyPipelineRunFailed)).ShouldHaveSingleItem().Placeholders.ShouldContain("ingest");
        (await NoticesAsync(MessageTemplateCatalog.NotifySurveyUploadSucceeded)).ShouldBeEmpty();
        (await NoticesAsync(MessageTemplateCatalog.NotifySurveyUploadFailed)).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_import_refused_after_its_version_was_started_leaves_the_version_failed_with_the_steps_code()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);

        // The compile's outputs are handed to the import under a path a compile never writes, which
        // the import refuses once it has started the version.
        observer.AfterRead = async stepRunId =>
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var step = await db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.Id == stepRunId);
            if (step.StepId != PipelineEngine.IngestStepId)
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
        var ingest = (await StepsAsync(runId))["ingest"];
        ingest.Status.ShouldBe(PipelineStatus.Failed);
        ingest.ErrorCode.ShouldBe(PipelineFailureSentences.InputRefused);
        var upload = await WithDbAsync(db => db.SurveyUploads.AsNoTracking().SingleAsync(u => u.CaveFeatureId == run.CaveId));
        upload.Status.ShouldBe(SurveyUploadStatus.Failed);
        upload.ErrorCode.ShouldBe(PipelineFailureSentences.InputRefused);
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
            run.SurveyUploadId.ShouldBeNull();
            var steps = await StepsAsync(runId);
            steps["compile.main"].Status.ShouldBe(PipelineStatus.Cancelled);
            steps["compile.main"].ErrorCode.ShouldBeNull();
            steps["ingest"].Status.ShouldBe(PipelineStatus.Cancelled);
            (await WithDbAsync(db => db.PipelineStepAttempts.AsNoTracking().Where(a => a.PipelineStepRunId == steps["compile.main"].Id).Select(a => a.Status).ToListAsync()))
                .ShouldBe([PipelineAttemptStatus.Cancelled]);
            (await NoticesAsync(MessageTemplateCatalog.NotifyPipelineRunFailed)).ShouldBeEmpty();
        }
        finally
        {
            compiler.Gate.TrySetResult();
        }
    }

    /// <summary>The ingest's first close fails in passing, after <paramref name="before"/> has run on the database.</summary>
    private Task FailFirstCloseOfIngestAsync(Func<SilexGisDbContext, Task>? before)
    {
        var failed = 0;
        observer.BeforeClose = async stepRunId =>
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var stepId = await db.PipelineStepRuns.AsNoTracking().Where(s => s.Id == stepRunId).Select(s => s.StepId).SingleAsync();
            if (stepId == PipelineEngine.IngestStepId && Interlocked.Increment(ref failed) == 1)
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

    /// <summary>The build succeeded on the import's second attempt, with one version, ended once and told once.</summary>
    private async Task ShouldHaveImportedOnceAsync(Guid projectId, Guid runId)
    {
        var run = (await RunsAsync(projectId)).Single();
        run.Status.ShouldBe(PipelineStatus.Succeeded);
        var ingest = (await StepsAsync(runId))["ingest"];
        (await WithDbAsync(db => db.PipelineStepAttempts.AsNoTracking().Where(a => a.PipelineStepRunId == ingest.Id).OrderBy(a => a.Attempt).Select(a => a.Status).ToListAsync()))
            .ShouldBe([PipelineAttemptStatus.Lost, PipelineAttemptStatus.Succeeded]);
        var uploads = await WithDbAsync(db => db.SurveyUploads.AsNoTracking().Where(u => u.CaveFeatureId == run.CaveId).ToListAsync());
        uploads.ShouldHaveSingleItem().Id.ShouldBe(run.SurveyUploadId!.Value);
        uploads[0].Status.ShouldBe(SurveyUploadStatus.Succeeded);
        (await NoticesAsync(MessageTemplateCatalog.NotifySurveyUploadSucceeded)).ShouldHaveSingleItem();
    }

    private async Task<T> WithDbAsync<T>(Func<SilexGisDbContext, Task<T>> read)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    private sealed record RunRow(Guid Id, PipelineStatus Status, Guid? SurveyUploadId, Guid CaveId);

    /// <summary>
    /// The stand-in compiler, with a version that can change between builds and a gate a compile
    /// can be held at, as a compile that takes minutes is, until its token is cancelled.
    /// </summary>
    private sealed class StandInCompiler(FakeSurveyCompiler inner) : ISurveyCompiler
    {
        public string? VersionNow { get; set; } = FakeSurveyCompiler.FakeVersion;

        public TaskCompletionSource? Gate { get; set; }

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool SawCancel { get; private set; }

        public int Calls => inner.Calls;

        public bool IsAvailable => true;

        public bool Confined => true;

        public string? Version => VersionNow;

        public async Task<SurveyCompileResult> CompileAsync(SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
        {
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

            var steps = plan.Steps.Select(step =>
            {
                if (JsonNode.Parse(step.Parameters.GetRawText()) is not JsonObject parameters || parameters["outputIds"] is not JsonObject named)
                {
                    return step;
                }

                foreach (var (output, id) in renamed)
                {
                    named[output] = id;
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
            select new RunRow(run.Id, run.Status, run.SurveyUploadId, project.CaveFeatureId))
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
            thconfig = "thconfig",
            scale = (int?)null,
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
