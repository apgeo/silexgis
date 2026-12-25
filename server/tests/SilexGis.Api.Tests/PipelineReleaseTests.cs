// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Steps;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The release a build records: its manifest, matching the compile's files by their hash; the caves it
/// covers; what the definition asked that the compile did not make; the figures of its model; an
/// archive's release; and when the step that records it stands in for a later build and when not.
/// </summary>
/// <remarks>
/// Every repository is a Therion project the test generates, on disk, of invented surveys, read through
/// a <c>file://</c> address the test host allows and compiled by a stand-in compiler that writes
/// invented files and a log shaped as Therion's.
/// </remarks>
public sealed class PipelineReleaseTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    /// <summary>
    /// A made-up model of 35 m of passage 25 m deep, and what its depth must not count: a leg up the
    /// hillside, a shot at the roof and one into a pit. A passage surveyed twice reaches the bottom.
    /// </summary>
    private static readonly byte[] InventedModel = InventedSurveyFile.Lox(
        [
            new("1", 0, 0, 500, Entrance: true), new("2", 0, 0, 480), new("3", 15, 0, 480), new("4", 15, 0, 475),
            new("hill", 30, 0, 540), new("roof", 0, 0, 505), new("pit", 15, 0, 440),
        ],
        [
            new((0, 0, 500), (0, 0, 480)),
            new((0, 0, 480), (15, 0, 480)),
            new((15, 0, 480), (15, 0, 475), Duplicate: true),
            new((0, 0, 500), (30, 0, 540), Surface: true),
            new((0, 0, 500), (0, 0, 505), Splay: true),
            new((15, 0, 480), (15, 0, 440), Splay: true),
        ]);

    private const string InventedStatistics = """
        ##### cavern log file #####
          1> Survey contains 42 survey stations, joined by 57 shots.
          2> Total length of survey shots = 3312.40m ( 3311.95m adjusted)
          3> Vertical range = 61.20m (from 1.17@inventata at 1234.50m to 1.23@inventata at 1173.30m)
        ##### end of cavern log file #####
        """;

    private readonly string filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-release-{Guid.NewGuid():N}");
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly SwitchCompiler compiler = new(new FakeSurveyCompiler { StatisticsBlock = InventedStatistics, Model = InventedModel });
    private readonly SilexGisApiFactory factory;

    private HttpClient owner = null!;
    private Guid ownerId;
    private long caveTypeId;

    public PipelineReleaseTests(PostgresFixture postgres)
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
        ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"pipe-release-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"pipe-release-{suffix}@t.local");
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
    public async Task A_build_of_a_generated_project_records_a_release_whose_manifest_matches_its_files_by_hash()
    {
        var repository = TestGitRepository.Create(filesRoot);
        var commit = repository.Commit(GeneratedProject(surveys: 5));
        var caveId = await CreateCaveAsync();
        var projectId = await LinkAsync(caveId, repository.Url);

        var runId = await BuildAndRunAsync(projectId);

        var run = await WithDbAsync(db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId));
        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode);
        var releaseId = run.ReleaseId.ShouldNotBeNull();
        var release = await WithDbAsync(db => db.PipelineReleases.AsNoTracking().SingleAsync(r => r.Id == releaseId));
        (release.Number, release.RunId, release.CommitSha, release.ArchiveOnly, release.Origin)
            .ShouldBe((1, (Guid?)runId, commit, false, PipelineReleaseOrigin.Outside));
        release.CoveredCaves.ShouldBe([caveId]);
        release.DefinitionHash.ShouldBe(run.DefinitionHash);
        JsonDocument.Parse(release.Missing).RootElement.GetArrayLength().ShouldBe(0);
        JsonDocument.Parse(release.Tools).RootElement.GetProperty("main").GetProperty("toolVersion").GetString()
            .ShouldBe(FakeSurveyCompiler.FakeVersion);

        // Every file of the manifest is in the store under its hash, its bytes hashing to it, and is the
        // very file the compile wrote at that path.
        var manifest = await WithDbAsync(db => db.PipelineReleaseOutputs.AsNoTracking().Where(o => o.PipelineReleaseId == releaseId).ToListAsync());
        var written = await WithDbAsync(db => db.PipelineArtefacts.AsNoTracking()
            .Where(a => db.PipelineStepRuns.Any(s => s.Id == a.PipelineStepRunId && s.PipelineRunId == runId && s.StepId == "compile.main")
                && a.Port == "outputs")
            .ToListAsync());
        manifest.ShouldNotBeEmpty();
        manifest.Select(o => o.Path).Order(StringComparer.Ordinal).ShouldBe(written.Select(a => a.Path).Order(StringComparer.Ordinal));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>();
            foreach (var file in manifest)
            {
                await using var stream = store.OpenRead(file.Sha256);
                var bytes = await SHA256.HashDataAsync(stream);
                Convert.ToHexStringLower(bytes).ShouldBe(file.Sha256, file.Path);
                store.Holds(file.Sha256, file.SizeBytes).ShouldBeTrue(file.Path);
                var compiled = written.Single(a => a.Path == file.Path);
                (compiled.Sha256, compiled.SizeBytes, compiled.OutputId).ShouldBe((file.Sha256, file.SizeBytes, file.OutputId), file.Path);
                file.TargetId.ShouldBe("main");
            }
        }

        // The figures are the passages' of the model: not the log's, whose range runs from the
        // hillside to the bottom of the pit.
        var figures = JsonDocument.Parse(release.Figures).RootElement.GetProperty("main");
        figures.GetProperty("lengthM").GetDecimal().ShouldBe(35m);
        figures.GetProperty("depthM").GetDecimal().ShouldBe(25m);
        figures.GetProperty("georeferenced").GetBoolean().ShouldBeTrue();
        figures.GetProperty("caveRecord").GetProperty("length").GetString().ShouldBe("keep");

        // Read back through the route, with no corners anywhere: a sheet's place is not a release's.
        var answer = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/releases/1");
        var text = await answer.Content.ReadAsStringAsync();
        answer.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        text.ShouldNotContain("corners", Case.Insensitive);
        var dto = JsonDocument.Parse(text).RootElement;
        dto.GetProperty("summary").GetProperty("targets")[0].GetProperty("lengthM").GetDecimal().ShouldBe(35m);
        dto.GetProperty("outputs").GetArrayLength().ShouldBe(manifest.Select(o => (o.TargetId, o.OutputId)).Distinct().Count());
        var step = await WithDbAsync(db => db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.PipelineRunId == runId && s.StepId == "release"));
        step.ResultData.ShouldNotBeNull().ShouldNotContain("corners", Case.Insensitive);
        using (var data = JsonDocument.Parse(step.ResultData))
        {
            data.RootElement.GetProperty("releaseId").GetGuid().ShouldBe(releaseId);
            data.RootElement.GetProperty("releaseNumber").GetInt32().ShouldBe(1);
        }

        // A build writes nothing into the cave: no version, and no notice of one.
        (await WithDbAsync(db => db.SurveyUploads.CountAsync(u => u.CaveFeatureId == caveId))).ShouldBe(0);
        (await WithDbAsync(db => db.Notifications.CountAsync(n => n.RecipientUserId == ownerId
            && (n.TemplateKey == MessageTemplateCatalog.NotifySurveyUploadSucceeded || n.TemplateKey == MessageTemplateCatalog.NotifySurveyUploadFailed))))
            .ShouldBe(0);
    }

    [Fact]
    public async Task A_release_covers_the_links_cave_and_every_cave_a_target_is_bound_to()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(GeneratedProject(surveys: 2));
        var caveId = await CreateCaveAsync();
        var other = await CreateCaveAsync();
        var projectId = await LinkAsync(caveId, repository.Url);
        await WithDbAsync(db => PublishingTestData.BindAsync(db, projectId, "main", other, ownerId));

        var runId = await BuildAndRunAsync(projectId);

        var run = await WithDbAsync(db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId));
        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode);
        run.CoveredCaves.ShouldNotBeNull().Order().ShouldBe(new[] { caveId, other }.Order());
        var release = await WithDbAsync(db => db.PipelineReleases.AsNoTracking().SingleAsync(r => r.Id == run.ReleaseId));
        release.CoveredCaves.Order().ShouldBe(new[] { caveId, other }.Order());
    }

    [Fact]
    public async Task What_the_definition_asks_and_the_compile_did_not_make_is_named_missing_and_left_out_of_the_manifest()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(GeneratedProject(surveys: 3));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        var drawings = RepositoryScaffold.ExpectedOutputs(["plan-pdf"], 500).Select(o => o.RelativePath).ToArray();
        compiler.Now = new FakeSurveyCompiler(logSaysFailed: false, drawings) { StatisticsBlock = InventedStatistics };

        var runId = await BuildAndRunAsync(projectId);

        var run = await WithDbAsync(db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId));
        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode);
        var release = await WithDbAsync(db => db.PipelineReleases.AsNoTracking().SingleAsync(r => r.Id == run.ReleaseId));
        var missing = JsonDocument.Parse(release.Missing).RootElement.EnumerateArray()
            .Select(m => (m.GetProperty("target").GetString(), m.GetProperty("output").GetString())).ToList();
        missing.ShouldBe([("main", "plan-pdf")]);
        var exports = await WithDbAsync(db => db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == release.Id).Select(o => o.Export).ToListAsync());
        exports.ShouldNotContain("plan-pdf");
        exports.ShouldContain("lox");

        var dto = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{projectId}/releases/1");
        dto.GetProperty("summary").GetProperty("missing").EnumerateArray()
            .Select(m => (m.GetProperty("targetId").GetString(), m.GetProperty("outputId").GetString()))
            .ShouldBe([("main", "plan-pdf")]);
    }

    [Fact]
    public async Task A_release_whose_model_cannot_be_read_has_no_length_and_no_depth()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(GeneratedProject(surveys: 2));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        compiler.Now = new FakeSurveyCompiler { StatisticsBlock = InventedStatistics };

        var runId = await BuildAndRunAsync(projectId);

        // The log has a length and a range, of everything the project joined: neither is guessed from.
        var release = await WithDbAsync(db => db.PipelineReleases.AsNoTracking().SingleAsync(r => r.RunId == runId));
        var figures = JsonDocument.Parse(release.Figures).RootElement.GetProperty("main");
        figures.TryGetProperty("lengthM", out _).ShouldBeFalse();
        figures.TryGetProperty("depthM", out _).ShouldBeFalse();
        figures.GetProperty("georeferenced").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task A_release_measured_from_its_log_no_longer_stands_in_for_a_build_of_the_same_files()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(GeneratedProject(surveys: 2));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        var first = await BuildAndRunAsync(projectId);

        // As a version before the figures were the passages' recorded it.
        await WithDbAsync(db => db.PipelineReleases.Where(r => r.RunId == first)
            .ExecuteUpdateAsync(x => x.SetProperty(r => r.Figures, """{"main":{"lengthM":3312.4,"depthM":61.2,"georeferenced":true}}""")));
        repository.Commit(("README.txt", "Invented notes, read by no target.\n"));

        var second = await BuildAndRunAsync(projectId);

        var release = await WithDbAsync(db => db.PipelineReleases.AsNoTracking().SingleAsync(r => r.RunId == second));
        release.Number.ShouldBe(2);
        JsonDocument.Parse(release.Figures).RootElement.GetProperty("main").GetProperty("depthM").GetDecimal().ShouldBe(25m);
    }

    [Fact]
    public async Task Without_a_confined_compiler_the_commit_is_recorded_as_an_archives_release_with_no_files_and_nothing_missing()
    {
        var repository = TestGitRepository.Create(filesRoot);
        var commit = repository.Commit(GeneratedProject(surveys: 2));
        var caveId = await CreateCaveAsync();
        var projectId = await LinkAsync(caveId, repository.Url);
        compiler.Now = new FakeSurveyCompiler { Confined = false };

        var runId = await BuildAndRunAsync(projectId);

        var run = await WithDbAsync(db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId));
        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode);
        var release = await WithDbAsync(db => db.PipelineReleases.AsNoTracking().SingleAsync(r => r.Id == run.ReleaseId));
        (release.ArchiveOnly, release.CommitSha, release.Missing, release.Figures).ShouldBe((true, commit, "[]", "{}"));
        release.CoveredCaves.ShouldBe([caveId]);
        (await WithDbAsync(db => db.PipelineReleaseOutputs.CountAsync(o => o.PipelineReleaseId == release.Id))).ShouldBe(0);
        compiler.Calls.ShouldBe(0);
        var step = await WithDbAsync(db => db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.PipelineRunId == runId && s.StepId == "release"));
        JsonDocument.Parse(step.ResultData!).RootElement.GetProperty("mode").GetString().ShouldBe("archive");
    }

    [Fact]
    public async Task A_commit_that_changes_nothing_reuses_the_record_step_and_its_build_points_at_the_standing_release()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(GeneratedProject(surveys: 2));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url);
        var first = await BuildAndRunAsync(projectId);
        repository.Commit(("README.txt", "Invented notes, read by no target.\n"));

        var second = await BuildAndRunAsync(projectId);

        var runs = await WithDbAsync(db => db.PipelineRuns.AsNoTracking().Where(r => r.Id == first || r.Id == second).ToDictionaryAsync(r => r.Id));
        runs[second].Status.ShouldBe(PipelineStatus.Succeeded, runs[second].ErrorCode);
        runs[second].ReleaseId.ShouldBe(runs[first].ReleaseId);
        (await WithDbAsync(db => db.PipelineReleases.CountAsync(r => r.PipelineProjectId == projectId))).ShouldBe(1);
        var step = await WithDbAsync(db => db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.PipelineRunId == second && s.StepId == "release"));
        step.Reused.ShouldBeTrue();

        var dto = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{second}");
        dto.GetProperty("releaseNumber").GetInt32().ShouldBe(1);
        dto.GetProperty("releaseUnchanged").GetBoolean().ShouldBeTrue();
        var firstDto = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{first}");
        firstDto.GetProperty("releaseUnchanged").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task The_record_step_no_longer_stands_in_once_a_newer_release_exists()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(GeneratedProject(surveys: 2));
        var caveId = await CreateCaveAsync();
        var projectId = await LinkAsync(caveId, repository.Url);
        var runId = await BuildAndRunAsync(projectId);
        var result = await WithDbAsync(db => db.PipelineStepRuns.AsNoTracking()
            .Where(s => s.PipelineRunId == runId && s.StepId == "release").Select(s => s.ResultData).SingleAsync());
        using var data = JsonDocument.Parse(result!);

        await using var scope = factory.Services.CreateAsyncScope();
        var step = ActivatorUtilities.CreateInstance<ReleaseRecordStep>(scope.ServiceProvider);
        (await step.StillHoldsAsync(data.RootElement, CancellationToken.None)).ShouldBeTrue();

        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await PublishingTestData.ReleaseAsync(
            db, scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>(), projectId,
            [new MadeUpOutput("main", "lox", "model", Encoding.UTF8.GetBytes("a newer invented model"))], coveredCaves: [caveId]);

        (await step.StillHoldsAsync(data.RootElement, CancellationToken.None)).ShouldBeFalse();

        // A result naming a release that is gone, or naming none, never stands in.
        using var gone = JsonDocument.Parse($$"""{"releaseId":"{{Guid.NewGuid()}}","releaseNumber":1,"mode":"compiled"}""");
        (await step.StillHoldsAsync(gone.RootElement, CancellationToken.None)).ShouldBeFalse();
        using var none = JsonDocument.Parse("""{"mode":"compiled"}""");
        (await step.StillHoldsAsync(none.RootElement, CancellationToken.None)).ShouldBeFalse();
    }

    [Fact]
    public async Task A_build_in_flight_whose_plan_names_the_retired_import_step_ends_with_the_retired_type_sentence_and_records_nothing()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(GeneratedProject(surveys: 2));
        var caveId = await CreateCaveAsync();
        var projectId = await LinkAsync(caveId, repository.Url);
        var runId = await QueueAsync(projectId);

        // As a build planned by the version before this one left it: its last step the import into
        // the cave, which this version has only as a name.
        await DrainAsync(() => WithDbAsync(db => db.PipelineStepRuns
            .Where(s => s.PipelineRunId == runId && s.StepId == "release")
            .ExecuteUpdateAsync(x => x.SetProperty(s => s.StepType, "ingest.upload@3"))));

        var run = await WithDbAsync(db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId));
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.ErrorCode.ShouldBe(PipelineFailureSentences.StepTypeUnknown);
        run.ErrorMessage.ShouldBe(PipelineFailureSentences.For(PipelineFailureSentences.StepTypeUnknown));
        run.ReleaseId.ShouldBeNull();
        var step = await WithDbAsync(db => db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.PipelineRunId == runId && s.StepId == "release"));
        (step.StepType, step.Status, step.ErrorCode).ShouldBe(("ingest.upload@3", PipelineStatus.Failed, PipelineFailureSentences.StepTypeUnknown));
        (await WithDbAsync(db => db.PipelineReleases.CountAsync(r => r.PipelineProjectId == projectId))).ShouldBe(0);
        (await WithDbAsync(db => db.SurveyUploads.CountAsync(u => u.CaveFeatureId == caveId))).ShouldBe(0);
    }

    /// <summary>
    /// A Therion project of <paramref name="surveys"/> invented surveys, each in a file of its own that
    /// the configuration reads, of a few shots each whose lengths follow from the survey's number.
    /// </summary>
    private static (string Path, string Text)[] GeneratedProject(int surveys)
    {
        var files = new List<(string, string)>();
        var config = new StringBuilder("encoding utf-8\n");
        for (var i = 1; i <= surveys; i++)
        {
            var name = string.Create(CultureInfo.InvariantCulture, $"part{i}");
            config.Append(CultureInfo.InvariantCulture, $"source {name}.th\n");
            var survey = new StringBuilder("encoding utf-8\n")
                .Append(CultureInfo.InvariantCulture, $"survey {name}\n")
                .Append("  centreline\n    data normal from to length compass clino\n");
            for (var shot = 1; shot <= 3 + i; shot++)
            {
                survey.Append(CultureInfo.InvariantCulture, $"    {shot} {shot + 1} {(i * 1.5) + shot:0.0} {(shot * 37) % 360} {-(shot % 7)}\n");
            }

            survey.Append("  endcentreline\nendsurvey\n");
            files.Add(($"{name}.th", survey.ToString()));
        }

        files.Add(("thconfig", config.ToString()));
        return [.. files];
    }

    private async Task<T> WithDbAsync<T>(Func<SilexGisDbContext, Task<T>> read)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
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

    /// <summary>Turns the pipeline lane until no step is ready, making a put-back step due at once; <paramref name="beforeTurn"/> runs before each turn.</summary>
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
            definition = DefaultSettings.Document("thconfig"),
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

    /// <summary>A compiler whose stand-in a test can change; it says what the one it holds says.</summary>
    private sealed class SwitchCompiler(FakeSurveyCompiler first) : ISurveyCompiler
    {
        public FakeSurveyCompiler Now { get; set; } = first;

        public int Calls => Now.Calls;

        public bool IsAvailable => Now.IsAvailable;

        public bool Confined => Now.Confined;

        public string? Version => Now.Version;

        public Task<SurveyCompileResult> CompileAsync(SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct) =>
            Now.CompileAsync(request, progress, ct);
    }
}
