// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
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
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Steps;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// A repository built by the pipeline file its commit carries: the file's configuration, scale and
/// outputs are what is compiled, the project's own settings are not used, and a file that is
/// refused fails the build after the fetch with its code and where in the file the problem is.
/// </summary>
/// <remarks>
/// Every repository is made by the test, on disk, of an invented Therion project and invented
/// pipeline files, read through a <c>file://</c> address the test host allows, and compiled by a
/// stand-in compiler.
/// </remarks>
public sealed class PipelineFileBuildTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string InventedConfig =
        "encoding utf-8\nsource cave.th\nlayout local\n  scale 1 500\nendlayout\nexport map -o cave.pdf -layout local\n";

    private const string InventedSurvey =
        "encoding utf-8\nsurvey invented_cave\n  centreline\n    data normal from to length compass clino\n"
        + "    1 2 10.0 0 0\n    2 3 8.5 90 -5\n  endcentreline\nendsurvey\n";

    private const string ValidFile = """
        # An invented pipeline file.
        version: 1
        kind: therion-project
        targets:
          - id: survey
            thconfig: therion/main.thconfig
            scale: 250
            outputs:
              - 3d
              - id: plan
                export: { type: map, format: pdf, projection: plan }

        """;

    private readonly PostgresFixture postgres;
    private readonly string filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-pipefile-{Guid.NewGuid():N}");
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly FakeSurveyCompiler compiler = new();
    private readonly SilexGisApiFactory factory;

    private HttpClient owner = null!;
    private long caveTypeId;

    public PipelineFileBuildTests(PostgresFixture postgres)
    {
        this.postgres = postgres;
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
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"pipe-file-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"pipe-file-{suffix}@t.local");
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
    public async Task A_commit_with_a_pipeline_file_is_built_by_the_file_and_not_by_the_projects_settings()
    {
        // The project's own settings name a configuration the commit does not have: a build by them
        // would fail. The file names the one that is there.
        var repository = TestGitRepository.Create(filesRoot);
        var commit = repository.Commit(
            ("therion/main.thconfig", InventedConfig), ("therion/cave.th", InventedSurvey), (PipelineDefinition.FileName, ValidFile));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url, "not/there.thconfig");

        var runId = await BuildAndRunAsync(projectId);

        var run = await RunAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode);
        run.CommitSha.ShouldBe(commit);
        run.DefinitionSource.ShouldBe(PipelineDefinitionSource.Repository);
        run.Problems.ShouldBeNull();
        var plan = RunPlan.Parse(run.Plan!).ShouldNotBeNull();
        plan.Run.DefinitionSource.ShouldBe("repository");
        plan.Run.Template.ShouldBeNull();
        plan.Steps.Select(s => s.Id).ShouldBe(["fetch", "inputs.survey", "compile.survey", "release"]);

        // What the compiler was asked for is what the file says.
        var compile = plan.Steps.Single(s => s.Id == "compile.survey").Parameters;
        compile.GetProperty("thconfig").GetString().ShouldBe("therion/main.thconfig");
        compile.GetProperty("scale").GetInt32().ShouldBe(250);
        compile.GetProperty("exports").EnumerateArray().Select(e => e.GetString()).ShouldBe(["3d", "plan-pdf"]);
        compiler.LastProject.Keys.ShouldContain("therion/cave.th");

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        // The release records the file's definition and holds each output under the id the file gave it.
        var release = await db.PipelineReleases.AsNoTracking().SingleAsync(r => r.Id == run.ReleaseId);
        release.DefinitionHash.ShouldBe(run.DefinitionHash);
        release.DefinitionSource.ShouldBe(PipelineDefinitionSource.Repository);
        release.CommitSha.ShouldBe(commit);
        var manifest = await db.PipelineReleaseOutputs.AsNoTracking().Where(o => o.PipelineReleaseId == release.Id)
            .Select(o => new { o.TargetId, o.OutputId, o.Export }).ToListAsync();
        manifest.ShouldAllBe(o => o.TargetId == "survey");
        manifest.Single(o => o.Export == "plan-pdf").OutputId.ShouldBe("plan");
        manifest.Single(o => o.Export == "3d").OutputId.ShouldBe("3d");
        (await db.SurveyUploads.AsNoTracking().CountAsync(u => u.CaveFeatureId == release.CoveredCaves[0])).ShouldBe(0);

        // The compile's outputs are stored under the ids the file gave them.
        var compileStep = await db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.PipelineRunId == runId && s.StepId == "compile.survey");
        var outputIds = await db.PipelineArtefacts.AsNoTracking()
            .Where(a => a.PipelineStepRunId == compileStep.Id && a.Port == "outputs")
            .Select(a => a.OutputId).Distinct().ToListAsync();
        outputIds.ShouldBe(["3d", "plan"], ignoreOrder: true);

        // The fetch kept the file it read as its own output, from the pinned commit.
        var fetchStep = await db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.PipelineRunId == runId && s.StepId == "fetch");
        (await db.PipelineArtefacts.AsNoTracking().CountAsync(a => a.PipelineStepRunId == fetchStep.Id && a.Port == "definition")).ShouldBe(1);
    }

    [Fact]
    public async Task A_file_giving_only_inputs_is_built_through_the_default_template()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(
            ("cave/main.thconfig", InventedConfig), ("cave/cave.th", InventedSurvey),
            (PipelineDefinition.FileName, "version: 1\nkind: therion-project\ninputs:\n  thconfig: cave/main.thconfig\n  scale: 750\n"));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url, "thconfig");

        var run = await RunAsync(await BuildAndRunAsync(projectId));

        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode);
        var plan = RunPlan.Parse(run.Plan!).ShouldNotBeNull();
        plan.Run.Template.ShouldBe(PipelineDefinition.DefaultTemplate);
        plan.Run.DefinitionSource.ShouldBe("repository");
        var compile = plan.Steps.Single(s => s.Id == "compile.main").Parameters;
        compile.GetProperty("thconfig").GetString().ShouldBe("cave/main.thconfig");
        compile.GetProperty("scale").GetInt32().ShouldBe(750);
    }

    [Fact]
    public async Task Without_a_file_the_projects_settings_go_through_the_same_template()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url, "thconfig");

        var run = await RunAsync(await BuildAndRunAsync(projectId));

        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode);
        run.DefinitionSource.ShouldBe(PipelineDefinitionSource.Project);
        var plan = RunPlan.Parse(run.Plan!).ShouldNotBeNull();
        plan.Run.Template.ShouldBe(PipelineDefinition.DefaultTemplate);
        run.DefinitionHash.ShouldBe(new PipelineFileDefinition(1, "therion-project", PipelineDefinition.DefaultTemplate, [new PipelineTarget("main", "thconfig", null, null)]).Hash());
    }

    public static TheoryData<string, string, string, int, int> RefusedFiles() => new()
    {
        { "not YAML", "version: 1\nkind: [therion-project\n", PipelineFile.Syntax, 3, 1 },
        { "an alias", "version: 1\nkind: therion-project\ninputs: *settings\n", PipelineFile.Alias, 3, 9 },
        { "a duplicate key", "version: 1\nkind: therion-project\nversion: 1\n", PipelineFile.DuplicateKey, 3, 1 },
        { "an unknown key", "version: 1\nkind: therion-project\ninputs: { thconfig: thconfig }\nbuild: fast\n", PipelineFile.Schema, 4, 1 },
        { "a key of a later version", "version: 1\nkind: therion-project\ntargets:\n  - id: survey\n    thconfig: thconfig\n    needs: []\n", PipelineFile.FeatureUnsupported, 6, 5 },
        { "a directive", "%YAML 1.2\n---\nversion: 1\n", PipelineFile.Directive, 1, 1 },
        { "a later version", "version: 2\nkind: therion-project\n", PipelineFile.VersionUnsupported, 1, 10 },
        { "a path that leaves the repository", "version: 1\nkind: therion-project\ninputs: { thconfig: ../thconfig }\n", PipelineFile.PathRefused, 3, 21 },
        { "a target id that ends in a line feed", "version: 1\nkind: therion-project\ntargets:\n  - id: \"survey\\n\"\n    thconfig: thconfig\n", PipelineFile.Schema, 4, 9 },
        { "a target id written as a block scalar", "version: 1\nkind: therion-project\ntargets:\n  - id: |\n      survey\n    thconfig: thconfig\n", PipelineFile.Schema, 4, 9 },
        { "a 40-letter target id and a line feed", $"version: 1\nkind: therion-project\ntargets:\n  - id: \"{new string('t', 40)}\\n\"\n    thconfig: thconfig\n", PipelineFile.Schema, 4, 9 },
        { "a 40-letter output id and a line feed", $"version: 1\nkind: therion-project\ntargets:\n  - id: survey\n    thconfig: thconfig\n    outputs:\n      - id: \"{new string('o', 40)}\\n\"\n        export: {{ type: model, format: loch }}\n", PipelineFile.Schema, 7, 13 },
        { "a target id that starts with a digit", "version: 1\nkind: therion-project\ntargets:\n  - id: 2024-survey\n    thconfig: thconfig\n", PipelineFile.Schema, 4, 9 },
        { "a list longer than any the file has", "version: 1\nkind: therion-project\ninputs: { thconfig: thconfig, outputs: [" + string.Join(", ", Enumerable.Repeat("lox", 65)) + "] }\n", PipelineFile.TooLarge, 3, 41 + (64 * 5) },
    };

    [Theory]
    [MemberData(nameof(RefusedFiles))]
    public async Task A_refused_file_fails_the_build_after_the_fetch_with_its_code_and_place(string name, string file, string code, int line, int column)
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey), (PipelineDefinition.FileName, file));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url, "thconfig");
        var calls = compiler.Calls;

        var runId = await BuildAndRunAsync(projectId);

        var run = await RunAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed, name);
        run.ErrorCode.ShouldBe(code, name);
        run.ErrorMessage.ShouldBe(PipelineFailureSentences.For(code));
        run.ReleaseId.ShouldBeNull();
        run.Plan.ShouldBeNull();
        compiler.Calls.ShouldBe(calls);

        using var problems = JsonDocument.Parse(run.Problems.ShouldNotBeNull());
        var first = problems.RootElement[0];
        first.GetProperty("code").GetString().ShouldBe(code, name);
        (first.GetProperty("line").GetInt32(), first.GetProperty("column").GetInt32()).ShouldBe((line, column), name);

        // Only the fetch ran, and succeeded: the file was read from what it stored.
        var steps = await StepsAsync(runId);
        steps.Keys.ShouldBe(["fetch"]);
        steps["fetch"].Status.ShouldBe(PipelineStatus.Succeeded);
    }

    [Fact]
    public async Task A_commit_that_fixes_a_refused_file_builds()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(
            ("therion/main.thconfig", InventedConfig), ("therion/cave.th", InventedSurvey),
            (PipelineDefinition.FileName, ValidFile.Replace("    scale: 250\n", "    scale: 250\n    scale: 500\n", StringComparison.Ordinal)));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url, "thconfig");

        var refused = await RunAsync(await BuildAndRunAsync(projectId));
        refused.ErrorCode.ShouldBe(PipelineFile.DuplicateKey);

        repository.Commit((PipelineDefinition.FileName, ValidFile));
        var built = await RunAsync(await BuildAndRunAsync(projectId));

        built.Status.ShouldBe(PipelineStatus.Succeeded, built.ErrorCode);
        built.ReleaseId.ShouldNotBeNull();
        built.DefinitionSource.ShouldBe(PipelineDefinitionSource.Repository);
    }

    [Fact]
    public async Task A_stored_file_that_is_gone_or_changed_is_a_store_failure_and_not_a_file_problem()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(
            ("therion/main.thconfig", InventedConfig), ("therion/cave.th", InventedSurvey), (PipelineDefinition.FileName, ValidFile));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url, "thconfig");
        var runId = await BuildAndRunAsync(projectId);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var reader = scope.ServiceProvider.GetRequiredService<IRunPlanSource>();
        var store = scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>();
        var run = await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId);
        var project = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == projectId);
        var fetch = await db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.PipelineRunId == runId && s.StepId == "fetch");
        var stored = await db.PipelineArtefacts.AsNoTracking().SingleAsync(a => a.PipelineStepRunId == fetch.Id && a.Port == "definition");
        (await reader.PlanAsync(run, project, fetch, CancellationToken.None)).Plan.ShouldNotBeNull();

        // Changed on disk: same length, other content.
        var blob = store.BlobPath(stored.Sha256);
        var bytes = await File.ReadAllBytesAsync(blob);
        bytes[^2] ^= 0x01;
        File.SetAttributes(blob, FileAttributes.Normal);
        await File.WriteAllBytesAsync(blob, bytes);
        var changed = await reader.PlanAsync(run, project, fetch, CancellationToken.None);
        changed.Plan.ShouldBeNull();
        changed.Problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineFailureSentences.ArtefactMismatch);

        File.Delete(blob);
        var gone = await reader.PlanAsync(run, project, fetch, CancellationToken.None);
        gone.Plan.ShouldBeNull();
        gone.Problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineFailureSentences.InputMissing);
    }

    // The row's size is checked before a buffer of that size is made: a row naming the largest size
    // there is would otherwise ask for a buffer no process can have.
    [Fact]
    public async Task A_stored_files_row_naming_a_size_no_pipeline_file_has_is_a_store_failure_before_anything_is_allocated()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(
            ("therion/main.thconfig", InventedConfig), ("therion/cave.th", InventedSurvey), (PipelineDefinition.FileName, ValidFile));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url, "thconfig");
        var runId = await BuildAndRunAsync(projectId);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var reader = scope.ServiceProvider.GetRequiredService<IRunPlanSource>();
        var run = await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId);
        var project = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == projectId);
        var fetch = await db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.PipelineRunId == runId && s.StepId == "fetch");

        foreach (var size in new[] { long.MaxValue, PipelineFile.MaxBytes + 1L, -1L })
        {
            await db.PipelineArtefacts.Where(a => a.PipelineStepRunId == fetch.Id && a.Port == "definition")
                .ExecuteUpdateAsync(x => x.SetProperty(a => a.SizeBytes, size));

            var planned = await reader.PlanAsync(run, project, fetch, CancellationToken.None);

            planned.Plan.ShouldBeNull();
            planned.Problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineFailureSentences.ArtefactMismatch, $"size {size}");
        }
    }

    // Settings are not a file, so whatever is wrong with them is told first as settings that could
    // not be read; the file's own codes follow, within the run's limit of problems.
    [Fact]
    public async Task Stored_settings_that_fail_are_answered_as_settings_that_could_not_be_read_then_the_details()
    {
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", InventedConfig), ("cave.th", InventedSurvey));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url, "thconfig");
        var runId = await BuildAndRunAsync(projectId);

        var unknown = string.Concat(Enumerable.Range(0, 60).Select(i => $",\"unknown{i}\":1"));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await db.PipelineProjects.Where(p => p.Id == projectId).ExecuteUpdateAsync(x => x.SetProperty(
            p => p.Definition,
            "{\"version\":1,\"kind\":\"therion-project\",\"extends\":\"silexgis/default@1\",\"inputs\":{\"thconfig\":\"thconfig\"}" + unknown + "}"));
        var reader = scope.ServiceProvider.GetRequiredService<IRunPlanSource>();
        var run = await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId);
        var project = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == projectId);
        var fetch = await db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.PipelineRunId == runId && s.StepId == "fetch");

        var planned = await reader.PlanAsync(run, project, fetch, CancellationToken.None);

        planned.Plan.ShouldBeNull();
        planned.Problems.Count.ShouldBe(PipelineFile.MaxProblems);
        planned.Problems[0].Code.ShouldBe(PipelineDefinition.InvalidCode);
        planned.Problems.Skip(1).ShouldAllBe(p => p.Code == PipelineFile.Schema);
    }

    private const string Checked = """
        version: 1
        kind: therion-project
        targets:
          - id: survey
            thconfig: therion/main.thconfig
            outputs: [lox, 3d]
        checks:
          - uses: quality.therion-log
            with: { fail-on: { errors: 0, loop-closure: LIMIT } }
          - uses: quality.survey-model
            with: { warn-on: { zero-length: 0 } }

        """;

    // The stand-in compiler's log names one loop closed 4 percent badly, and its models are words
    // no reader takes for one: one check passes or fails by its limit, the other is not made.
    [Theory]
    [InlineData("5", "passed")]
    [InlineData("3", "failed")]
    public async Task Checks_are_made_on_what_was_compiled_and_told_on_the_build_and_its_release(string limit, string outcome)
    {
        compiler.StatisticsBlock = "##### loop errors #####\nREL-ERR ABS-ERR TOTAL-L STS X-ERROR Y-ERROR Z-ERROR STATIONS\n"
            + "  4.00%     0.5m    33.3m   5     0.3m     0.3m     0.2m [1@a - 2@a - 1@a]\n##### end of loop errors #####\n";
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(
            ("therion/main.thconfig", InventedConfig), ("therion/cave.th", InventedSurvey),
            (PipelineDefinition.FileName, Checked.Replace("LIMIT", limit, StringComparison.Ordinal)));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url, "thconfig");

        var runId = await BuildAndRunAsync(projectId);

        // A failed check is a finding: the build succeeds and its release stands.
        var run = await RunAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode);
        run.ReleaseId.ShouldNotBeNull();
        var answer = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{runId}");
        var checks = answer.GetProperty("checks").EnumerateArray().ToList();
        checks.Select(c => (c.GetProperty("check").GetString(), c.GetProperty("targetId").GetString(), c.GetProperty("outcome").GetString(), c.GetProperty("holdsBack").GetBoolean()))
            .ShouldBe([("quality.therion-log", "survey", outcome, outcome == "failed"), ("quality.survey-model", "survey", "not-made", false)]);
        checks[1].GetProperty("reason").GetString().ShouldBe("unreadable");
        var warnings = answer.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("code").GetString()).ToList();
        warnings.ShouldContain(PipelineRunNotes.CheckNotMade);
        warnings.Contains(PipelineRunNotes.CheckFailed).ShouldBe(outcome == "failed");

        var release = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{projectId}/releases/1");
        release.GetProperty("summary").GetProperty("checks").GetRawText().ShouldBe(answer.GetProperty("checks").GetRawText());

        // The same commit again: the same findings, and no second release.
        var again = await RunAsync(await BuildAndRunAsync(projectId));
        again.Status.ShouldBe(PipelineStatus.Succeeded, again.ErrorCode);
        again.ReleaseId.ShouldBe(run.ReleaseId);
    }

    private const string WithSteps = """
        version: 1
        kind: therion-project
        targets:
          - id: survey
            thconfig: therion/main.thconfig
            outputs: [lox, 3d]
        steps:
          - { id: everything, uses: files.bundle, with: { outputs: [lox], steps: [loops] } }
          - { id: loops, uses: survey.loops }
        stages:
          - { id: reviewed, title: Reviewed }

        """;

    [Fact]
    public async Task Added_steps_make_their_files_after_the_compile_and_the_release_offers_them_as_downloads_only()
    {
        compiler.StatisticsBlock = "##### loop errors #####\nREL-ERR ABS-ERR TOTAL-L STS X-ERROR Y-ERROR Z-ERROR STATIONS\n"
            + "  4.00%     0.5m    33.3m   5     0.3m     0.3m     0.2m [1@a - 2@a - 1@a]\n##### end of loop errors #####\n";
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(
            ("therion/main.thconfig", InventedConfig), ("therion/cave.th", InventedSurvey), (PipelineDefinition.FileName, WithSteps));
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url, "thconfig");

        var run = await RunAsync(await BuildAndRunAsync(projectId));

        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode);
        (await StepsAsync(run.Id)).Keys.Order(StringComparer.Ordinal)
            .ShouldBe(["compile.survey", "fetch", "inputs.survey", "release", "step.everything", "step.loops"]);

        var release = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{projectId}/releases/1");
        var outputs = release.GetProperty("outputs").EnumerateArray().ToDictionary(o => o.GetProperty("outputId").GetString()!);
        outputs.Keys.Order(StringComparer.Ordinal).ShouldBe(["3d", "everything", "loops", "lox"]);
        (outputs["loops"].GetProperty("fileName").GetString(), outputs["loops"].GetProperty("publishTo").GetString()).ShouldBe(("loops.csv", "none"));
        release.GetProperty("summary").GetProperty("stages")[0].GetProperty("title").GetString().ShouldBe("Reviewed");

        var table = await owner.GetStringAsync($"/api/v1/pipeline-projects/{projectId}/releases/1/outputs/loops");
        table.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).ShouldBe([SurveyLoopsStep.Header, "\"survey\",4,0.5,33.3,5,0.3,0.3,0.2,\"1@a - 2@a - 1@a\""]);

        await using var bundle = new MemoryStream(await owner.GetByteArrayAsync($"/api/v1/pipeline-projects/{projectId}/releases/1/outputs/everything"));
        await using var zip = new ZipArchive(bundle);
        zip.Entries.Select(e => e.FullName.EndsWith(".lox", StringComparison.Ordinal) ? "*.lox" : e.FullName).Order(StringComparer.Ordinal)
            .ShouldBe(["*.lox", "steps/loops.csv"]);

        // The same commit again gives the same files, and no second release.
        var again = await RunAsync(await BuildAndRunAsync(projectId));
        again.Status.ShouldBe(PipelineStatus.Succeeded, again.ErrorCode);
        again.ReleaseId.ShouldBe(run.ReleaseId);
    }

    [Fact]
    public async Task A_step_that_cannot_make_its_file_fails_the_build_and_leaves_no_release()
    {
        // The stand-in compiler leaves the output the bundle is asked for out.
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(
            ("therion/main.thconfig", InventedConfig), ("therion/cave.th", InventedSurvey),
            (PipelineDefinition.FileName, WithSteps.Replace("outputs: [lox, 3d]", "outputs: [lox, plan-pdf]", StringComparison.Ordinal)
                .Replace("with: { outputs: [lox], steps: [loops] }", "with: { outputs: [plan-pdf] }", StringComparison.Ordinal)));
        compiler.LeavesOut = path => path.EndsWith(".pdf", StringComparison.Ordinal);
        var projectId = await LinkAsync(await CreateCaveAsync(), repository.Url, "thconfig");

        var run = await RunAsync(await BuildAndRunAsync(projectId));

        run.Status.ShouldBe(PipelineStatus.Failed);
        run.ErrorCode.ShouldBe(PipelineFailureSentences.InputMissing);
        run.ReleaseId.ShouldBeNull();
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
