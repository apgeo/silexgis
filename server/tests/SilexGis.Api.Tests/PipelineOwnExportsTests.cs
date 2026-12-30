// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Runners;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// A compile that keeps the configuration's own exports and takes files they write: the copy built
/// keeps the export lines, a taken file becomes an output under its id, a path that leaves the
/// project or a file that is a link is refused, and a file not written is a missing output.
/// </summary>
/// <remarks>
/// But for one test, the compiler is the tests' stand-in, which writes a configuration's exports as Therion does —
/// relative to the folder of the configuration that gives them — and the project is invented.
/// </remarks>
public sealed class PipelineOwnExportsTests : IDisposable
{
    private const string Thconfig = "cave/main.thconfig";

    // The project's own exports: a KML outline and a PDF atlas, each written beside the configuration.
    private const string Config = """
        source cave.th
        export map -proj plan -fmt kml -o outline.kml
        export map -proj plan -o atlas/atlas.pdf
        """;

    private readonly string root = Directory.CreateDirectory(Path.Combine(TestScratch.Root, $"silexgis-test-ownexports-{Guid.NewGuid():N}")).FullName;

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_compile_that_keeps_its_own_exports_builds_them_and_a_taken_file_becomes_an_output_under_its_id()
    {
        var compiler = new FakeSurveyCompiler();

        var (outcome, folders) = await RunAsync(compiler, ownExports: true, take: [("outline", "cave/outline.kml"), ("atlas", "cave/atlas/atlas.pdf")]);

        var result = outcome.Result.ShouldNotBeNull();
        result.Status.ShouldBe(StepContract.StatusOk);
        compiler.LastProject["cave/" + RepositoryScaffold.CopyFileName].ShouldBe(Config);
        var taken = result.Outputs.Where(o => o.OutputId is "outline" or "atlas").Select(o => (o.Port, o.Path, o.OutputId)).ToList();
        taken.ShouldBe([("outputs", "files/outline/outline.kml", "outline"), ("outputs", "files/atlas/atlas.pdf", "atlas")]);
        File.ReadAllText(Path.Combine(folders.Output, "files", "outline", "outline.kml")).ShouldBe("invented cave/outline.kml");
        using var data = JsonDocument.Parse(result.Data!.Value.GetRawText());
        data.RootElement.GetProperty("taken").EnumerateArray().Select(e => e.GetString()).ShouldBe(["outline", "atlas"]);
        data.RootElement.GetProperty("takenMissing").GetArrayLength().ShouldBe(0);
        data.RootElement.TryGetProperty("warning", out _).ShouldBeFalse();

        // What the engine checks the result against is what the runner wrote.
        var stored = await StepFolders.CheckAndStoreAsync(
            folders.Output, result, PipelineSteps.Find(PipelineSteps.TherionCompile)!.Outputs, Limits(), new(Path.Combine(root, "store")), CancellationToken.None);
        stored.Check.Problem.ShouldBeNull();
    }

    [Fact]
    public async Task A_compile_that_does_not_keep_them_turns_them_into_comments_and_what_they_would_write_is_missing()
    {
        var compiler = new FakeSurveyCompiler();

        var (outcome, _) = await RunAsync(compiler, ownExports: false, take: [("outline", "cave/outline.kml")]);

        var result = outcome.Result.ShouldNotBeNull();
        result.Status.ShouldBe(StepContract.StatusOk);
        compiler.LastProject["cave/" + RepositoryScaffold.CopyFileName].ShouldNotContain("\nexport map -proj plan -fmt kml");
        result.Outputs.ShouldNotContain(o => o.OutputId == "outline");
        Missing(result).ShouldBe(["outline"]);
    }

    [Fact]
    public async Task A_taken_file_that_the_compile_did_not_write_is_missing_even_when_the_repository_holds_one()
    {
        var (outcome, _) = await RunAsync(
            new FakeSurveyCompiler(),
            ownExports: true,
            take: [("old", "cave/old.kml")],
            extra: [("cave/old.kml", "a file committed to the repository")]);

        var result = outcome.Result.ShouldNotBeNull();
        result.Status.ShouldBe(StepContract.StatusOk);
        result.Outputs.ShouldNotContain(o => o.OutputId == "old");
        Missing(result).ShouldBe(["old"]);
    }

    /// <summary>
    /// With the real compiler: beside an export of the configuration's own, Therion ends the line
    /// that says it wrote the model with a progress dot more, and the model must still be found.
    /// </summary>
    [TherionFact]
    public async Task A_model_asked_for_is_kept_when_the_configuration_has_an_export_of_its_own()
    {
        var project = InventedCave("encoding utf-8\nsource spike.th\nexport database -fmt sql -o own.sql\n");

        var (outcome, folders) = await RunAsync(CompileTwice.Compiler(), ownExports: true, take: [("own", "cave/own.sql")], project: project);

        var result = outcome.Result.ShouldNotBeNull();
        result.Status.ShouldBe(StepContract.StatusOk, result.ErrorCode);
        result.Data!.Value.TryGetProperty("warning", out _).ShouldBeFalse();
        result.Outputs.ShouldContain(o => o.OutputId == "own");
        var model = result.Outputs.Where(o => o.Path.EndsWith(".lox", StringComparison.Ordinal)).ShouldHaveSingleItem();
        new FileInfo(Path.Combine(folders.Output, model.Path)).Length.ShouldBeGreaterThan(0);
    }

    /// <summary>
    /// With the real compiler: Therion makes no folder for a file it writes, and a repository keeps
    /// no empty one, so an export into a folder of its own would stop the compile.
    /// </summary>
    [TherionFact]
    public async Task An_export_of_the_configurations_own_into_a_folder_the_repository_lacks_is_written_and_taken()
    {
        var (outcome, folders) = await RunAsync(
            CompileTwice.Compiler(),
            ownExports: true,
            take: [("sheet", "cave/maps/a4/plan.pdf")],
            project: InventedCave("encoding utf-8\nsource spike.th\nexport map -proj plan -o maps/a4/plan.pdf\n"));

        var result = outcome.Result.ShouldNotBeNull();
        result.Status.ShouldBe(StepContract.StatusOk, result.ErrorCode);
        result.Data!.Value.TryGetProperty("warning", out _).ShouldBeFalse();
        result.Outputs.Where(o => o.Port == "outputs").Select(o => o.OutputId).ShouldBe(["lox", "sheet"]);
        new FileInfo(Path.Combine(folders.Output, "files", "sheet", "plan.pdf")).Length.ShouldBeGreaterThan(0);
    }

    [TherionFact]
    public async Task An_export_of_the_configurations_own_that_fails_does_not_cost_the_model_asked_for()
    {
        // A folder outside the project is never made, so this drawing cannot be written.
        var (outcome, _) = await RunAsync(
            CompileTwice.Compiler(),
            ownExports: true,
            take: [("later", "cave/later.sql")],
            project: InventedCave("encoding utf-8\nsource spike.th\nexport map -proj plan -o /invented-folder/plan.pdf\nexport database -fmt sql -o later.sql\n"));

        var result = outcome.Result.ShouldNotBeNull();
        result.Status.ShouldBe(StepContract.StatusOk, result.ErrorCode);
        result.Outputs.Where(o => o.Port == "outputs").Select(o => o.OutputId).ShouldBe(["lox"]);
        Missing(result, PipelinePlanner.OutputsMissingWarning).ShouldBe(["later"]);
    }

    /// <summary>
    /// An export into a shapefile is a folder of files; one archive of them is the output, the same
    /// bytes each time, so a survey that did not change is not taken for one that did.
    /// </summary>
    [Fact]
    public async Task A_shapefile_the_projects_own_exports_write_is_taken_as_one_archive_that_is_the_same_each_time()
    {
        var project = Project("export map -proj plan -o gis/plan.shp\n");
        var (first, folders) = await RunAsync(new FakeSurveyCompiler(), ownExports: true, take: [("plan", "cave/gis/plan.shp")], project: project);
        var (second, _) = await RunAsync(new FakeSurveyCompiler(), ownExports: true, take: [("plan", "cave/gis/plan.shp")], project: project);

        var output = first.Result.ShouldNotBeNull().Outputs.Where(o => o.OutputId == "plan").ShouldHaveSingleItem();
        output.Path.ShouldBe("files/plan/plan.shp.zip");
        Entries(folders, output.Path).ShouldBe(["outline2d.dbf", "outline2d.prj", "outline2d.shp", "outline2d.shx"]);
        second.Result!.Outputs.Single(o => o.OutputId == "plan").Sha256.ShouldBe(output.Sha256);

        var stored = await StepFolders.CheckAndStoreAsync(
            folders.Output, first.Result, PipelineSteps.Find(PipelineSteps.TherionCompile)!.Outputs, Limits(), new(Path.Combine(root, "store")), CancellationToken.None);
        stored.Check.Problem.ShouldBeNull();
    }

    [Fact]
    public async Task The_catalogues_shapefile_is_one_archive_too()
    {
        var (outcome, folders) = await RunAsync(new FakeSurveyCompiler(), ownExports: false, take: [], exports: ["lox", "shp"]);

        var output = outcome.Result.ShouldNotBeNull().Outputs.Where(o => o.OutputId == "shp").ShouldHaveSingleItem();
        output.Path.ShouldEndWith("-shp.zip");
        Entries(folders, output.Path).Count.ShouldBe(4);
    }

    /// <summary>Therion leaves what lies in the folder it writes into: a committed shapefile would pass for this build's.</summary>
    [Fact]
    public async Task Shapefiles_committed_in_the_exports_folder_are_not_taken_for_this_builds_and_other_files_are_left_out()
    {
        var project = Project("export map -proj plan -o gis/plan.shp\n");
        (string, string)[] committed = [("cave/gis/plan.shp/old.shp", "old"), ("cave/gis/plan.shp/old.dbf", "old"), ("cave/gis/plan.shp/readme.md", "a note")];

        var (outcome, folders) = await RunAsync(new FakeSurveyCompiler(), ownExports: true, take: [("plan", "cave/gis/plan.shp")], extra: committed, project: project);
        Entries(folders, outcome.Result!.Outputs.Single(o => o.OutputId == "plan").Path)
            .ShouldBe(["outline2d.dbf", "outline2d.prj", "outline2d.shp", "outline2d.shx"]);

        // Nothing written: what was committed is no output either.
        var (missing, _) = await RunAsync(
            new FakeSurveyCompiler { Shapefiles = new Dictionary<string, byte[]>() }, ownExports: true, take: [("plan", "cave/gis/plan.shp")], extra: committed, project: project);
        missing.Result!.Outputs.ShouldNotContain(o => o.OutputId == "plan");
    }

    [Theory]
    [InlineData("a:b.shp", PipelineFailureSentences.OutputRefused)]
    [InlineData("many", PipelineFailureSentences.OutputTooLarge)]
    public async Task A_shapefile_with_a_name_no_build_writes_or_too_many_files_is_refused(string name, string code)
    {
        var files = name == "many"
            ? Enumerable.Range(0, SilexGis.Domain.Geo.ShapefileSet.MaxFiles + 1).ToDictionary(i => $"n{i}.dbf", _ => new byte[] { 1 })
            : new Dictionary<string, byte[]> { [name] = [1] };

        var (outcome, _) = await RunAsync(
            new FakeSurveyCompiler { Shapefiles = files }, ownExports: true, take: [("plan", "cave/gis/plan.shp")], project: Project("export map -proj plan -o gis/plan.shp\n"));

        outcome.Result!.ErrorCode.ShouldBe(code);
    }

    /// <summary>With the real compiler: the drawn plan's shapefiles, in the export's coordinate system, are a layer as they come.</summary>
    [TherionFact]
    public async Task The_real_plan_as_shapefiles_can_be_put_on_the_map_and_one_without_a_coordinate_system_cannot()
    {
        var archives = new ShapefileArchive(Options.Create(new UploadedGeodataOptions()));
        var (outcome, folders) = await RunAsync(
            CompileTwice.Compiler(), ownExports: true, take: [("plan", "cave/gis/plan.shp")],
            project: InventedCave("encoding utf-8\nsource spike.th\ncs UTM35N\nselect m-plan@spike\nexport map -proj plan -o gis/plan.shp\n"));

        var result = outcome.Result.ShouldNotBeNull();
        result.Status.ShouldBe(StepContract.StatusOk, result.ErrorCode);
        var output = result.Outputs.Where(o => o.OutputId == "plan").ShouldHaveSingleItem();
        Entries(folders, output.Path).ShouldContain(e => e.EndsWith(".prj", StringComparison.Ordinal));
        archives.Check(Path.Combine(folders.Output, output.Path)).ShouldBeNull();

        var unplaced = InventedCave("encoding utf-8\nsource spike.th\nselect m-plan@spike\nexport map -proj plan -o gis/plan.shp\n")
            .Select(f => (f.Name, f.Text.Replace("    cs UTM35N\n", "", StringComparison.Ordinal).Replace("    fix 0 400000.0 5000000.0 1000.0\n", "", StringComparison.Ordinal))).ToList();
        var (local, localFolders) = await RunAsync(CompileTwice.Compiler(), ownExports: true, take: [("plan", "cave/gis/plan.shp")], project: unplaced);
        var localOutput = local.Result.ShouldNotBeNull().Outputs.Where(o => o.OutputId == "plan").ShouldHaveSingleItem();
        archives.Check(Path.Combine(localFolders.Output, localOutput.Path)).ShouldBe(SilexGis.Domain.Geo.ShapefileProblem.NoCoordinateSystem);
    }

    private static List<(string Name, string Text)> Project(string exports) =>
        [(Thconfig, "source cave.th\n" + exports), ("cave/cave.th", "survey invented\nendsurvey\n")];

    private static List<string> Entries(StepFolderPaths folders, string path)
    {
        using var archive = ZipFile.OpenRead(Path.Combine(folders.Output, path));
        return [.. archive.Entries.Select(e => e.FullName)];
    }

    private static List<(string Name, string Text)> InventedCave(string thconfig)
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "therion-inputs", "basic");
        return [.. Directory.EnumerateFiles(fixture, "*.th*")
            .Where(f => Path.GetExtension(f) is ".th" or ".th2")
            .Select(f => ("cave/" + Path.GetFileName(f), File.ReadAllText(f))), (Thconfig, thconfig)];
    }

    [Theory]
    [InlineData("../outside.kml")]
    [InlineData("/etc/hostname")]
    [InlineData("cave/../../outside.kml")]
    public async Task A_path_to_take_that_leaves_the_project_is_refused_before_anything_is_compiled(string path)
    {
        var compiler = new FakeSurveyCompiler();

        var (outcome, _) = await RunAsync(compiler, ownExports: true, take: [("outline", path)]);

        var result = outcome.Result.ShouldNotBeNull();
        result.Status.ShouldNotBe(StepContract.StatusOk);
        result.ErrorCode.ShouldBe(PipelineFailureSentences.StepRefusedInput);
        compiler.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task A_taken_file_that_is_a_link_is_refused_and_nothing_is_kept()
    {
        var secret = Path.Combine(root, "secret.txt");
        File.WriteAllText(secret, "an invented secret of this host");
        var compiler = new FakeSurveyCompiler();
        compiler.Settle = (_, _) =>
        {
            // After the compile wrote it, the file is swapped for a link out of the project.
            var written = Directory.EnumerateFiles(Path.Combine(root, "work"), "outline.kml", SearchOption.AllDirectories)
                .Single(f => f.Contains($"{Path.DirectorySeparatorChar}cave{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
            File.Delete(written);
            try
            {
                File.CreateSymbolicLink(written, secret);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Assert.Skip($"Links were not exercised: this host refuses to create a symbolic link. ({e.GetType().Name})");
            }

            return Task.CompletedTask;
        };

        var (outcome, folders) = await RunAsync(compiler, ownExports: true, take: [("outline", "cave/outline.kml")]);

        var result = outcome.Result.ShouldNotBeNull();
        result.Status.ShouldNotBe(StepContract.StatusOk);
        result.ErrorCode.ShouldBe(PipelineFailureSentences.OutputRefused);
        Directory.EnumerateFiles(folders.Output, "*", SearchOption.AllDirectories)
            .ShouldAllBe(f => !File.ReadAllText(f).Contains("invented secret", StringComparison.Ordinal));
    }

    /// <summary>The ids of the files to take that are not there, on a build that carries <paramref name="warning"/>.</summary>
    private static List<string?> Missing(StepResult result, string warning = PipelinePlanner.OutputsSkippedWarning)
    {
        using var data = JsonDocument.Parse(result.Data!.Value.GetRawText());
        data.RootElement.GetProperty("warning").GetString().ShouldBe(warning);
        return [.. data.RootElement.GetProperty("takenMissing").EnumerateArray().Select(e => e.GetString())];
    }

    private static StepLimits Limits() => new(64L * 1024 * 1024, 64L * 1024 * 1024, StepContract.MaxOutputFiles);

    private async Task<(StepLaunchOutcome Outcome, StepFolderPaths Folders)> RunAsync(
        ISurveyCompiler compiler,
        bool ownExports,
        IReadOnlyList<(string Id, string Path)> take,
        IReadOnlyList<(string Name, string Text)>? extra = null,
        IReadOnlyList<(string Name, string Text)>? project = null,
        string[]? exports = null)
    {
        var attempt = Guid.NewGuid();
        var folders = StepFolders.Create(Path.Combine(root, "work"), attempt);
        var snapshot = Path.Combine(folders.Input, "source", "source.tar");
        Directory.CreateDirectory(Path.GetDirectoryName(snapshot)!);
        await using (var file = File.Create(snapshot))
        await using (var writer = new TarWriter(file, TarEntryFormat.Pax))
        {
            foreach (var (name, text) in (project ?? [(Thconfig, Config), ("cave/cave.th", "survey invented\nendsurvey\n")]).Concat(extra ?? []))
            {
                await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });
            }
        }

        var parameters = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["target"] = "main",
            ["thconfig"] = Thconfig,
            ["scale"] = 500,
            ["scaleGiven"] = true,
            ["exports"] = exports ?? ["lox"],
            ["outputIds"] = new Dictionary<string, string>(),
            ["ownExports"] = ownExports,
            ["take"] = take.Select(t => new Dictionary<string, string> { ["id"] = t.Id, ["path"] = t.Path }).ToList(),
        });
        var request = new StepRequest(
            StepContract.RequestSchema,
            attempt,
            Guid.NewGuid(),
            "compile.main",
            PipelineSteps.TherionCompile,
            1,
            parameters,
            [new StepRequestInput("source", ArtefactKinds.GitSnapshot, "source.tar", "0", new FileInfo(snapshot).Length)],
            [],
            600,
            null,
            Limits(),
            null);
        var runner = new TherionCompileStepRunner(
            compiler,
            new CompileTurns(Options.Create(new SurveyCompilerOptions()), compiler),
            Options.Create(new PipelineOptions()),
            Options.Create(new SurveyCompilerOptions { TimeoutSeconds = 60 }),
            TimeProvider.System,
            NullLogger<TherionCompileStepRunner>.Instance);
        var execution = await runner.DispatchAsync(
            new StepInvocation(request, folders, new Discarded(), new Progress<StepProgress>()), CancellationToken.None);
        return (await execution.Completion, folders);
    }

    private sealed class Discarded : IStepLogSink
    {
        public void Write(int stream, string text)
        {
        }
    }
}
