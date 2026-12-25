// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Runners;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The compile step's runner without a database: what it copies out of the compiler's folder and
/// what it refuses there — a link at any depth, the outputs folder itself a link, a FIFO, more than
/// a step may write — how each way a compile ends becomes an exit code, and the tool version it
/// reports. The compiler is a stand-in that writes invented outputs, or, for the compiler's log, the
/// installation's local compiler over an invented program in Therion's place.
/// </summary>
public sealed partial class TherionCompileStepRunnerTests : IDisposable
{
    private const string Config = "source cave.th\n";

    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-compilerunner-{Guid.NewGuid():N}");

    public TherionCompileStepRunnerTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_compile_copies_the_configuration_its_outputs_and_its_log_out_and_reports_the_compilers_version()
    {
        var compiler = new StandInCompiler();
        var runner = Runner(compiler);

        var (outcome, folders) = await RunAsync(runner, ["lox", "plan-pdf"], new Dictionary<string, string> { ["lox"] = "model" });

        outcome.ExitCode.ShouldBe(StepExitCodes.Ok);
        outcome.TimedOut.ShouldBeFalse();
        var result = outcome.Result.ShouldNotBeNull();
        result.Status.ShouldBe(StepContract.StatusOk);

        // The version is reported exactly as the runner's capabilities give it, so a reuse key made
        // before the compile matches the one stored after it.
        result.Tool.ShouldNotBeNull().Version.ShouldBe(StandInCompiler.Version1);
        runner.Capabilities.ToolVersion.ShouldBe(StandInCompiler.Version1);
        result.Tool.Name.ShouldBe(TherionCompileStepRunner.ToolName);

        result.Outputs.Select(o => (o.Port, o.Path)).ShouldBe(
        [
            ("config", "config/" + RepositoryScaffold.ConfigFileName),
            .. RepositoryScaffold.ExpectedOutputs(["lox", "plan-pdf"], 500).Select(e => ("outputs", "files/" + e.RelativePath[(RepositoryScaffold.OutputDirectory.Length + 1)..])),
            ("log", TherionCompileStepRunner.LogFile),
        ]);
        result.Outputs.Where(o => o.Port == "outputs").Select(o => o.OutputId).ShouldBe(["model", "plan-pdf"]);
        foreach (var output in result.Outputs)
        {
            var bytes = File.ReadAllBytes(Path.Combine([folders.Output, .. output.Path.Split('/')]));
            output.SizeBytes.ShouldBe(bytes.LongLength);
            output.Sha256.ShouldBe(Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }

        // What the engine checks the result against is what the runner wrote.
        var checkedOut = await StepFolders.CheckAndStoreAsync(
            folders.Output, result, PipelineSteps.Find(PipelineSteps.TherionCompile)!.Outputs, Limits(), new(Path.Combine(root, "store")), CancellationToken.None);
        checkedOut.Check.Problem.ShouldBeNull();
        using var data = JsonDocument.Parse(result.Data!.Value.GetRawText());
        data.RootElement.GetProperty("asked").GetInt32().ShouldBe(2);
        data.RootElement.GetProperty("produced").GetArrayLength().ShouldBe(2);
    }

    [Fact]
    public async Task The_compiles_time_and_its_environment_pass_through_and_lines_left_out_of_a_therion_ini_are_counted_and_said()
    {
        var compiler = new StandInCompiler { SaysEnvironment = "0123456789ab", IniLinesDropped = 2 };
        var runner = Runner(compiler);
        var lines = new Lines();

        var (outcome, _) = await RunAsync(runner, ["lox"], lines: lines, sourceDateEpoch: 1_700_000_000);

        compiler.LastRequest.ShouldNotBeNull().SourceDateEpoch.ShouldBe(1_700_000_000);
        var result = outcome.Result.ShouldNotBeNull();
        result.Tool.ShouldNotBeNull().Environment.ShouldBe("0123456789ab");
        runner.Capabilities.ToolEnvironment.ShouldBe("0123456789ab");
        using var data = JsonDocument.Parse(result.Data!.Value.GetRawText());
        data.RootElement.GetProperty("sourceDateEpoch").GetInt64().ShouldBe(1_700_000_000);
        data.RootElement.GetProperty(TherionCompileStepRunner.IniLinesDroppedMember).GetInt32().ShouldBe(2);
        lines.Text.ShouldContain("2 line(s) of the repository's therion.ini were left out");

        // A request written without a time is given the floor, never a clock's.
        var (again, _) = await RunAsync(Runner(compiler), ["lox"]);
        compiler.LastRequest.SourceDateEpoch.ShouldBe(CompileEpoch.Floor);
        using var againData = JsonDocument.Parse(again.Result.ShouldNotBeNull().Data!.Value.GetRawText());
        againData.RootElement.GetProperty(TherionCompileStepRunner.IniLinesDroppedMember).GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task A_link_deep_inside_an_output_is_refused_and_nothing_is_kept()
    {
        // The link's target is a file of the test's own, readable and writable by this account, so
        // only the link check stands between it and the outputs.
        var secret = Secret();
        var compiler = new StandInCompiler
        {
            AfterWriting = project =>
            {
                // The model is written as a folder whose third level holds a link out of the build.
                var model = Expected(project, "lox");
                File.Delete(model);
                Directory.CreateDirectory(Path.Combine(model, "a", "b"));
                MakeLink(Path.Combine(model, "a", "b", "secret.txt"), secret);
            },
        };

        var (outcome, folders) = await RunAsync(Runner(compiler), ["lox"]);

        Refused(outcome, PipelineFailureSentences.OutputRefused);
        NothingUnder(folders.Output).ShouldNotContain(SecretText);
    }

    [Fact]
    public async Task An_output_that_is_itself_a_link_is_refused_and_nothing_is_kept()
    {
        var secret = Secret();
        var compiler = new StandInCompiler
        {
            AfterWriting = project =>
            {
                var model = Expected(project, "lox");
                File.Delete(model);
                MakeLink(model, secret);
            },
        };

        var (outcome, folders) = await RunAsync(Runner(compiler), ["lox"]);

        Refused(outcome, PipelineFailureSentences.OutputRefused);
        NothingUnder(folders.Output).ShouldNotContain(SecretText);
    }

    [Fact]
    public async Task The_configuration_kept_is_the_one_written_before_the_compile_whatever_the_compile_left_in_its_place()
    {
        var secret = Secret();
        foreach (var replace in new Action<string>[]
        {
            // An export of an inputted file written over it, as Therion would.
            path => File.WriteAllText(path, "invented export over the configuration\n" + SecretText),

            // A link in its place.
            path =>
            {
                File.Delete(path);
                MakeLink(path, secret);
            },
        })
        {
            string? written = null;
            var compiler = new StandInCompiler
            {
                BeforeCompiling = project => written = File.ReadAllText(Path.Combine(project, RepositoryScaffold.ConfigFileName)),
                AfterWriting = project => replace(Path.Combine(project, RepositoryScaffold.ConfigFileName)),
            };

            var (outcome, folders) = await RunAsync(Runner(compiler), ["lox"]);

            outcome.ExitCode.ShouldBe(StepExitCodes.Ok);
            var config = outcome.Result!.Outputs.Single(o => o.Port == "config");
            File.ReadAllText(Path.Combine([folders.Output, .. config.Path.Split('/')])).ShouldBe(written.ShouldNotBeNull());
            config.Sha256.ShouldBe(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(written))));
            NothingUnder(folders.Output).ShouldNotContain(SecretText);
        }
    }

    [Fact(Timeout = 120_000)]
    public async Task A_log_the_compile_left_as_a_link_is_not_read_and_the_build_fails_as_having_no_log()
    {
        var secret = Secret();
        var lines = new Lines();

        var (outcome, folders) = await RunAsync(Runner(LocalCompiler($"ln -s '{secret}' \"$log\"")), ["lox"], lines: lines)
            .WaitAsync(TimeSpan.FromSeconds(90), TestContext.Current.CancellationToken);

        outcome.ExitCode.ShouldBe(1);
        outcome.Result!.ErrorCode.ShouldBe(SurveyPipelineFailures.CompileFailed);
        lines.Text.ShouldNotContain(SecretText);
        lines.Text.ShouldContain("Therion stopped without writing its log.");
        NothingUnder(folders.Output).ShouldNotContain(SecretText);
        File.ReadAllText(secret).ShouldBe(SecretText);
    }

    [Fact(Timeout = 120_000)]
    public async Task A_log_the_compile_left_as_a_fifo_is_not_read_and_does_not_block()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows has no FIFOs among files.");
        }

        var lines = new Lines();

        var (outcome, _) = await RunAsync(Runner(LocalCompiler("mkfifo \"$log\"")), ["lox"], lines: lines)
            .WaitAsync(TimeSpan.FromSeconds(90), TestContext.Current.CancellationToken);

        outcome.ExitCode.ShouldBe(1);
        outcome.Result!.ErrorCode.ShouldBe(SurveyPipelineFailures.CompileFailed);
        lines.Text.ShouldContain("Therion stopped without writing its log.");
    }

    [Fact]
    public async Task A_log_the_repository_committed_is_gone_before_the_compile_and_a_file_where_the_outputs_go_is_refused()
    {
        bool? logThere = null;
        var compiler = new StandInCompiler
        {
            BeforeCompiling = project => logThere = File.Exists(Path.Combine(project, SandboxedTherionRunner.LogFileName)),
        };

        var (outcome, _) = await RunAsync(
            Runner(compiler), ["lox"], extra: [(SandboxedTherionRunner.LogFileName, "therion 6.3.4 (2025-04-08)\nan invented old log\n")]);

        outcome.ExitCode.ShouldBe(StepExitCodes.Ok);
        logThere.ShouldBe(false);

        var refusing = new StandInCompiler();
        var (refused, _) = await RunAsync(Runner(refusing), ["lox"], extra: [(RepositoryScaffold.OutputDirectory, "not a folder")]);

        refused.ExitCode.ShouldBe(StepExitCodes.RefusedInput);
        refused.Result!.ErrorCode.ShouldBe(SurveyPipelineFailures.SourceInvalid);
        refusing.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task A_scratch_folder_the_repository_brought_is_not_unpacked_whatever_its_case_and_is_counted()
    {
        string[]? unpacked = null;
        var compiler = new StandInCompiler
        {
            BeforeCompiling = project => unpacked = Directory
                .EnumerateFileSystemEntries(project, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
                .Select(p => Path.GetRelativePath(project, p).Replace('\\', '/'))
                .ToArray(),
        };

        var (outcome, _) = await RunAsync(
            Runner(compiler),
            ["lox"],
            extra:
            [
                (SandboxedTherionRunner.ScratchDirectoryName + "/.therion/therion.ini", "mpost-path \"/nowhere/mpost\"\n"),
                (SandboxedTherionRunner.ScratchDirectoryName.ToUpperInvariant() + "/notes.txt", "invented"),
                ("kept/" + SandboxedTherionRunner.ScratchDirectoryName + "/notes.txt", "invented, and not at the top"),
            ]);

        outcome.ExitCode.ShouldBe(StepExitCodes.Ok);
        unpacked.ShouldNotBeNull();
        unpacked.ShouldNotContain(p => p.Split('/')[0].Equals(SandboxedTherionRunner.ScratchDirectoryName, StringComparison.OrdinalIgnoreCase));
        unpacked.ShouldContain("kept/" + SandboxedTherionRunner.ScratchDirectoryName + "/notes.txt");
        using var data = JsonDocument.Parse(outcome.Result!.Data!.Value.GetRawText());
        data.RootElement.GetProperty("scratchSkipped").GetInt32().ShouldBe(2);
    }

    /// <summary>
    /// The sandbox makes the scratch folder the compiler's home, and Therion reads an
    /// initialisation file from its home that names the programs it runs. A repository's own
    /// scratch folder naming a MetaPost that is not there would break the map, and print its
    /// invented path, if it were read.
    /// </summary>
    [TherionFact]
    public async Task The_real_compiler_never_reads_settings_from_a_scratch_folder_the_repository_brought()
    {
        var marker = "/marker-" + Guid.NewGuid().ToString("N")[..12];
        var settings = string.Join('\n', ["mpost-path \"" + marker + "/mpost\"", "pdftex-path \"" + marker + "/pdftex\"", string.Empty]);
        var lines = new Lines();
        var local = new LocalSurveyCompiler(
            Options.Create(new SurveyCompilerOptions { Mode = SurveyCompilerOptions.ModeLocal, TimeoutSeconds = 120 }),
            NullLogger<LocalSurveyCompiler>.Instance);

        var (outcome, _) = await RunAsync(
            Runner(local),
            ["plan-pdf"],
            extra: [(SandboxedTherionRunner.ScratchDirectoryName + "/.therion/therion.ini", settings)],
            lines: lines,
            survey: """
                encoding utf-8
                survey invented_cave
                  centreline
                    data normal from to length compass clino
                    1 2 10.0 0 0
                    2 3 8.5 90 -5
                  endcentreline
                endsurvey

                """);

        outcome.ExitCode.ShouldBe(StepExitCodes.Ok, lines.Text);
        outcome.Result!.Outputs.ShouldContain(o => o.Port == "outputs");
        lines.Text.ShouldNotContain(marker);
        lines.Text.ShouldNotContain(".therion/therion.ini");
    }

    [Fact]
    public async Task An_outputs_folder_that_is_itself_a_link_is_refused()
    {
        var elsewhere = Path.Combine(root, "elsewhere");
        var compiler = new StandInCompiler
        {
            AfterWriting = project =>
            {
                var outputs = Path.Combine(project, RepositoryScaffold.OutputDirectory);
                Directory.Move(outputs, elsewhere);
                MakeLink(outputs, elsewhere, directory: true);
            },
        };

        var (outcome, _) = await RunAsync(Runner(compiler), ["lox"]);

        Refused(outcome, PipelineFailureSentences.OutputRefused);
    }

    [Fact]
    public async Task A_fifo_in_the_compilers_output_folder_is_refused_without_blocking()
    {
        var compiler = new StandInCompiler
        {
            AfterWriting = project =>
            {
                var model = Expected(project, "lox");
                File.Delete(model);
                MakeFifo(model);
            },
        };

        var (outcome, _) = await RunAsync(Runner(compiler), ["lox"]).WaitAsync(TimeSpan.FromSeconds(30));

        Refused(outcome, PipelineFailureSentences.OutputRefused);
    }

    [Fact]
    public async Task Outputs_larger_than_a_step_may_write_are_refused_as_too_large()
    {
        var compiler = new StandInCompiler { Filler = new string('x', 4096) };

        var (outcome, _) = await RunAsync(Runner(compiler), ["lox"], limits: new StepLimits(1024, 1024, StepContract.MaxOutputFiles));

        Refused(outcome, PipelineFailureSentences.OutputTooLarge);
    }

    [Fact]
    public async Task Outputs_each_within_a_files_limit_but_together_above_the_steps_are_refused_as_too_large()
    {
        var compiler = new StandInCompiler { Filler = new string('x', 4096) };

        // The configuration and one output fit; the second output takes the total past the limit.
        var fits = await RunAsync(Runner(compiler), ["lox", "plan-pdf"], limits: new StepLimits(64 * 1024, 64 * 1024, StepContract.MaxOutputFiles));
        fits.Outcome.ExitCode.ShouldBe(StepExitCodes.Ok);
        var configuration = fits.Outcome.Result!.Outputs.Single(o => o.Port == "config").SizeBytes;
        var oneOutput = fits.Outcome.Result.Outputs.First(o => o.Port == "outputs").SizeBytes;

        var (outcome, _) = await RunAsync(
            Runner(compiler), ["lox", "plan-pdf"], limits: new StepLimits(configuration + oneOutput + (oneOutput / 2), 64 * 1024, StepContract.MaxOutputFiles));

        Refused(outcome, PipelineFailureSentences.OutputTooLarge);
    }

    [Fact]
    public async Task More_files_than_a_step_may_write_are_refused_as_too_large_and_a_folders_entries_count_folders_too()
    {
        // The configuration and two outputs are three files.
        var (files, _) = await RunAsync(Runner(new StandInCompiler()), ["lox", "plan-pdf"], limits: new StepLimits(64 * 1024, 64 * 1024, 2));
        Refused(files, PipelineFailureSentences.OutputTooLarge);

        // One file in a folder of empty folders: two files to copy, but more entries than the limit.
        var compiler = new StandInCompiler
        {
            AfterWriting = project =>
            {
                var model = Expected(project, "lox");
                File.Delete(model);
                Directory.CreateDirectory(model);
                File.WriteAllText(Path.Combine(model, "model.lox"), "invented");
                for (var i = 0; i < 10; i++)
                {
                    Directory.CreateDirectory(Path.Combine(model, $"empty-{i}"));
                }
            },
        };

        var (walked, _) = await RunAsync(Runner(compiler), ["lox"], limits: new StepLimits(64 * 1024, 64 * 1024, 5));

        Refused(walked, PipelineFailureSentences.OutputTooLarge);
    }

    [Fact]
    public async Task A_compile_Therion_failed_and_one_that_wrote_nothing_asked_for_fail_with_codes_of_their_own()
    {
        // A drawing written and no model: nothing a build imports a survey from.
        var failed = await RunAsync(Runner(new StandInCompiler { LogSaysFailed = true }), ["plan-pdf"]);
        failed.Outcome.ExitCode.ShouldBe(1);
        failed.Outcome.Result!.Status.ShouldBe(StepContract.StatusFailed);
        failed.Outcome.Result.ErrorCode.ShouldBe(SurveyPipelineFailures.CompileFailed);
        failed.Outcome.Result.Outputs.ShouldBeEmpty();

        var nothing = await RunAsync(Runner(new StandInCompiler { WritesNothing = true }), ["lox"]);
        nothing.Outcome.ExitCode.ShouldBe(1);
        nothing.Outcome.Result!.ErrorCode.ShouldBe(SurveyPipelineFailures.OutputMissing);
    }

    [Fact]
    public async Task A_compile_that_failed_after_writing_the_model_keeps_what_it_wrote_and_says_what_is_missing()
    {
        var compiler = new StandInCompiler
        {
            LogSaysFailed = true,
            LeaveOut = ["plan-pdf"],
            LogLine = "making map ... therion: error -- Map is too large for PDF format. Try smaller scale!",
        };
        var lines = new Lines();

        var (outcome, _) = await RunAsync(Runner(compiler), ["lox", "3d", "plan-pdf"], lines: lines);

        outcome.ExitCode.ShouldBe(StepExitCodes.Ok);
        var result = outcome.Result.ShouldNotBeNull();
        result.Status.ShouldBe(StepContract.StatusOk);
        result.ErrorCode.ShouldBeNull();
        result.Outputs.Where(o => o.Port == "outputs").Select(o => o.OutputId).ShouldBe(["lox", "3d"]);
        result.Outputs.ShouldContain(o => o.Port == "log");
        using var data = JsonDocument.Parse(result.Data!.Value.GetRawText());
        data.RootElement.GetProperty("warning").GetString().ShouldBe(PipelinePlanner.OutputsMissingWarning);
        data.RootElement.GetProperty("mapTooLarge").GetBoolean().ShouldBeTrue();
        data.RootElement.GetProperty("missing").GetArrayLength().ShouldBe(1);
        lines.Text.ShouldContain("too large for a PDF page");

        // Another error after the model is a warning too, without the map's reason.
        var other = await RunAsync(Runner(new StandInCompiler { LogSaysFailed = true, LeaveOut = ["plan-pdf"] }), ["lox", "plan-pdf"]);
        other.Outcome.ExitCode.ShouldBe(StepExitCodes.Ok);
        using var otherData = JsonDocument.Parse(other.Outcome.Result!.Data!.Value.GetRawText());
        otherData.RootElement.GetProperty("warning").GetString().ShouldBe(PipelinePlanner.OutputsMissingWarning);
        otherData.RootElement.GetProperty("mapTooLarge").GetBoolean().ShouldBeFalse();
    }

    [Theory]
    [InlineData("plan-pdf", true)]
    [InlineData("kml", false)]
    public async Task A_length_metapost_cannot_hold_is_a_map_too_large_only_when_a_drawing_asked_for_is_missing(string missing, bool tooLarge)
    {
        var compiler = new StandInCompiler { LogSaysFailed = true, LeaveOut = [missing], LogLine = "! Value is too large (4128.31)." };

        var (outcome, _) = await RunAsync(Runner(compiler), ["lox", missing]);

        outcome.ExitCode.ShouldBe(StepExitCodes.Ok);
        using var data = JsonDocument.Parse(outcome.Result!.Data!.Value.GetRawText());
        data.RootElement.GetProperty("mapTooLarge").GetBoolean().ShouldBe(tooLarge);
    }

    [Fact]
    public async Task A_compile_that_finished_without_writing_everything_asked_for_says_so()
    {
        var lines = new Lines();

        var (outcome, _) = await RunAsync(Runner(new StandInCompiler { LeaveOut = ["kml"] }), ["lox", "kml"], lines: lines);

        outcome.ExitCode.ShouldBe(StepExitCodes.Ok);
        using var data = JsonDocument.Parse(outcome.Result!.Data!.Value.GetRawText());
        data.RootElement.GetProperty("warning").GetString().ShouldBe(PipelinePlanner.OutputsSkippedWarning);
        data.RootElement.GetProperty("missing").GetArrayLength().ShouldBe(1);
        data.RootElement.TryGetProperty("mapTooLarge", out _).ShouldBeFalse();
        lines.Text.ShouldContain("did not write 1 of the outputs asked for");
    }

    /// <summary>The real compiler over an invented survey fixed to no position, which has no KML: Therion warns and ends well.</summary>
    [TherionFact]
    public async Task The_real_compiler_that_passes_over_a_kml_of_a_survey_without_a_position_leaves_a_note()
    {
        const string survey = "encoding utf-8\nsurvey invented\n  centreline\n    data normal from to length compass clino\n    0 1 10 90 0\n  endcentreline\nendsurvey\n";
        var lines = new Lines();

        var (outcome, _) = await RunAsync(
            RealRunner(), ["lox", "kml"], config: "encoding utf-8\nsource cave.th\nexport model -o cave.lox\n", survey: survey, scaleGiven: false, lines: lines);

        outcome.ExitCode.ShouldBe(StepExitCodes.Ok, lines.Text);
        outcome.Result!.Outputs.Where(o => o.Port == "outputs").Select(o => o.OutputId).ShouldBe(["lox"], lines.Text);
        using var data = JsonDocument.Parse(outcome.Result.Data!.Value.GetRawText());
        data.RootElement.GetProperty("therionExitCode").GetInt32().ShouldBe(0);
        data.RootElement.GetProperty("warning").GetString().ShouldBe(PipelinePlanner.OutputsSkippedWarning);
    }

    [Fact]
    public async Task Without_a_scale_given_the_compile_draws_at_the_projects_own_layouts_scale()
    {
        const string config = "source cave.th\nlayout big\n  scale 1 5000\nendlayout\nexport map -o plan.pdf -layout big\n";

        var (own, ownFolders) = await RunAsync(Runner(new StandInCompiler()), ["plan-pdf"], config: config, scaleGiven: false);
        own.ExitCode.ShouldBe(StepExitCodes.Ok);
        File.ReadAllText(Path.Combine(ownFolders.Output, "config", RepositoryScaffold.ConfigFileName)).ShouldContain("scale 1 5000");
        using (var data = JsonDocument.Parse(own.Result!.Data!.Value.GetRawText()))
        {
            data.RootElement.GetProperty("scale").GetInt32().ShouldBe(5000);
        }

        var (given, givenFolders) = await RunAsync(Runner(new StandInCompiler()), ["plan-pdf"], config: config, scaleGiven: true);
        given.ExitCode.ShouldBe(StepExitCodes.Ok);
        File.ReadAllText(Path.Combine(givenFolders.Output, "config", RepositoryScaffold.ConfigFileName)).ShouldContain("scale 1 500\n");
    }

    /// <summary>
    /// The real compiler over an invented straight passage 3 km long whose project draws it at
    /// 1:5000: at the installation's 1:500 the plan is too large for a PDF page.
    /// </summary>
    [TherionFact]
    public async Task The_real_compiler_draws_a_long_cave_at_its_own_layouts_scale_and_keeps_its_model_at_a_scale_too_large()
    {
        const string config = "encoding utf-8\nsource cave.th\nlayout big\n  scale 1 5000\nendlayout\n"
            + "export map -o plan.pdf -layout big\nexport model -o cave.lox\n";
        var survey = new StringBuilder("encoding utf-8\nsurvey invented_long\n  centreline\n    data normal from to length compass clino\n");
        for (var i = 0; i < 30; i++)
        {
            survey.Append(System.Globalization.CultureInfo.InvariantCulture, $"    {i} {i + 1} 100.0 90 0\n");
        }

        survey.Append("  endcentreline\nendsurvey\n");

        var lines = new Lines();
        var (own, _) = await RunAsync(RealRunner(), ["lox", "3d", "plan-pdf"], config: config, survey: survey.ToString(), scaleGiven: false, lines: lines);
        own.ExitCode.ShouldBe(StepExitCodes.Ok, lines.Text);
        own.Result!.Outputs.Where(o => o.Port == "outputs").Select(o => o.OutputId).ShouldBe(["lox", "3d", "plan-pdf"], lines.Text);
        using (var data = JsonDocument.Parse(own.Result.Data!.Value.GetRawText()))
        {
            data.RootElement.TryGetProperty("warning", out _).ShouldBeFalse();
        }

        lines = new Lines();
        var (tooLarge, _) = await RunAsync(RealRunner(), ["lox", "3d", "plan-pdf"], config: config, survey: survey.ToString(), scaleGiven: true, lines: lines);
        tooLarge.ExitCode.ShouldBe(StepExitCodes.Ok, lines.Text);
        tooLarge.Result!.Outputs.Where(o => o.Port == "outputs").Select(o => o.OutputId).ShouldBe(["lox", "3d"], lines.Text);
        using (var data = JsonDocument.Parse(tooLarge.Result.Data!.Value.GetRawText()))
        {
            data.RootElement.GetProperty("warning").GetString().ShouldBe(PipelinePlanner.OutputsMissingWarning);
            data.RootElement.GetProperty("mapTooLarge").GetBoolean().ShouldBeTrue();
        }
    }

    /// <summary>
    /// The real compiler over an invented survey drawn in plan only, with no centreline: its
    /// extended elevation is empty, which pdfTeX cannot typeset, and the model and the plan are kept.
    /// </summary>
    [TherionFact]
    public async Task The_real_compiler_keeps_the_model_and_the_plan_of_a_survey_with_an_empty_extended_elevation()
    {
        const string config = "encoding utf-8\nsource cave.th\nexport map -proj plan -o plan.pdf\n";
        const string survey = """
            encoding utf-8
            survey invented_plan
              scrap s1 -projection plan -scale [0 0 1 0 0.0 0.0 1.0 0.0 m]
                line wall
                  -1 0
                  -1 11
                endline
                point 0 5 label -text "invented"
              endscrap
            endsurvey

            """;

        var lines = new Lines();
        var (outcome, _) = await RunAsync(RealRunner(), ["lox", "plan-pdf", "extended-pdf"], config: config, survey: survey, scaleGiven: false, lines: lines);

        outcome.ExitCode.ShouldBe(StepExitCodes.Ok, lines.Text);
        outcome.Result!.Outputs.Where(o => o.Port == "outputs").Select(o => o.OutputId).ShouldBe(["lox", "plan-pdf"], lines.Text);
        using var data = JsonDocument.Parse(outcome.Result.Data!.Value.GetRawText());
        data.RootElement.GetProperty("warning").GetString().ShouldBe(PipelinePlanner.OutputsMissingWarning);
        data.RootElement.GetProperty("mapTooLarge").GetBoolean().ShouldBeFalse();
        data.RootElement.GetProperty("missing").EnumerateArray().Single().GetString()
            .ShouldBe(RepositoryScaffold.ExpectedOutputs(["extended-pdf"], 500).Single().RelativePath);
    }

    [Fact]
    public async Task A_configuration_the_build_refuses_is_refused_input_and_the_compiler_is_not_called()
    {
        var compiler = new StandInCompiler();

        var (outcome, _) = await RunAsync(Runner(compiler), ["lox"], config: "source cave.th\nsystem \"touch /tmp/x\"\n");

        outcome.ExitCode.ShouldBe(StepExitCodes.RefusedInput);
        outcome.Result!.Status.ShouldBe(StepContract.StatusRefused);
        outcome.Result.ErrorCode.ShouldBe(SurveyPipelineFailures.ConfigRefused);
        compiler.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task A_compile_past_the_compilers_deadline_times_out_and_an_unreachable_compiler_is_a_not_now()
    {
        var (timedOut, _) = await RunAsync(Runner(new StandInCompiler { Throws = new TimeoutException() }), ["lox"]);
        timedOut.ExitCode.ShouldBe(StepExitCodes.TimedOut);
        timedOut.TimedOut.ShouldBeTrue();
        timedOut.Resources.ShouldBeNull();

        var unreachable = Runner(new StandInCompiler { Throws = new SurveyCompilerUnavailableException("invented outage") });
        (await Should.ThrowAsync<StepTransientException>(RunAsync(unreachable, ["lox"])))
            .Code.ShouldBe(SurveyPipelineFailures.CompilerUnavailable);
    }

    [Fact]
    public async Task A_compile_stopped_for_its_time_keeps_what_the_launcher_measured_and_says_the_time_ended_it()
    {
        // The launcher's report of a compile the runner's net ended names the stop it was sent, not
        // the time: the step's own record says what ended it.
        var measured = StepResourceSummary.Empty(StepResourceSummary.SourceWait4) with
        {
            WallMs = 61_000,
            UserMs = 58_000,
            SysMs = 900,
            MaxRssKiB = 812_000,
            KilledBy = StepResourceSummary.KilledByCancel,
            LeftoversRemaining = 0,
        };

        var (outcome, _) = await RunAsync(
            Runner(new StandInCompiler { Throws = new SurveyCompileTimeoutException("invented: out of time", measured) }), ["lox"]);

        outcome.ExitCode.ShouldBe(StepExitCodes.TimedOut);
        outcome.TimedOut.ShouldBeTrue();
        var kept = outcome.Resources.ShouldNotBeNull();
        kept.Source.ShouldBe(StepResourceSummary.SourceWait4);
        kept.UserMs.ShouldBe(58_000);
        kept.SysMs.ShouldBe(900);
        kept.MaxRssKiB.ShouldBe(812_000);
        kept.WallMs.ShouldBe(61_000);
        kept.KilledBy.ShouldBe(StepResourceSummary.KilledByTimeout);
    }

    [Fact]
    public void Without_a_compiler_the_runner_serves_nothing_and_without_a_sandbox_it_holds_no_confinement()
    {
        Runner(new StandInCompiler { Available = false }).Serves(StepPlacements.TherionWorker).ShouldBeFalse();
        Runner(new StandInCompiler()).Serves(StepPlacements.TherionWorker).ShouldBeTrue();
        Runner(new StandInCompiler()).Serves(StepPlacements.Api).ShouldBeFalse();

        var unconfined = Runner(new StandInCompiler { IsConfined = false }).Capabilities;
        SandboxRequirements.Unmet(PipelineSteps.Find(PipelineSteps.TherionCompile)!.Sandbox, unconfined).ShouldNotBeEmpty();
        SandboxRequirements.Unmet(PipelineSteps.Find(PipelineSteps.TherionCompile)!.Sandbox, Runner(new StandInCompiler()).Capabilities).ShouldBeEmpty();
    }

    [Fact]
    public void Each_job_is_kept_from_the_others_only_when_the_compiler_says_its_compiles_cannot_reach_each_other()
    {
        Runner(new StandInCompiler()).Capabilities.PerJobIsolation.ShouldBeFalse();
        Runner(new StandInCompiler { IsolatesCompiles = true }).Capabilities.PerJobIsolation.ShouldBeTrue();
        Runner(new StandInCompiler { IsolatesCompiles = true, IsConfined = false }).Capabilities.PerJobIsolation.ShouldBeFalse();
    }

    private const string SecretText = "invented secret the build must never keep";

    /// <summary>A file of the test's own outside the build, which this account can read and write.</summary>
    private string Secret()
    {
        var path = Path.Combine(root, $"secret-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, SecretText);
        return path;
    }

    /// <summary>Everything the files under <paramref name="directory"/> hold, links not followed.</summary>
    private static string NothingUnder(string directory)
    {
        var all = new StringBuilder();
        foreach (var file in Directory.EnumerateFiles(directory, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
        {
            if (new FileInfo(file).LinkTarget is null)
            {
                all.Append(File.ReadAllText(file));
            }
        }

        return all.ToString();
    }

    /// <summary>
    /// The installation's local compiler, sandboxed where bubblewrap is installed, over a program in
    /// Therion's place that answers its version and, as a compile, runs <paramref name="asCompile"/>
    /// with <c>$log</c> naming the log it was told to write.
    /// </summary>
    private LocalSurveyCompiler LocalCompiler(string asCompile)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The invented compiler is a shell script.");
        }

        var directory = Directory.CreateDirectory(Path.Combine(root, "bin-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        var program = Path.Combine(directory, "therion");
        File.WriteAllText(program, string.Join('\n',
        [
            "#!/bin/sh",
            "if [ \"$1\" = \"--version\" ]; then echo \"therion 6.3.4 (2025-04-08)\"; exit 0; fi",
            "log=\"\"",
            "while [ $# -gt 1 ]; do",
            "  if [ \"$1\" = \"-l\" ]; then log=\"$2\"; fi",
            "  shift",
            "done",
            asCompile,
            "exit 0",
            string.Empty,
        ]));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var sandboxed = ExecutableSearch.OnPath("bwrap") is not null;
        var compiler = new LocalSurveyCompiler(
            Options.Create(new SurveyCompilerOptions
            {
                Mode = SurveyCompilerOptions.ModeLocal,
                TherionPath = program,
                AllowUnsandboxed = !sandboxed,
                TimeoutSeconds = 60,
            }),
            NullLogger<LocalSurveyCompiler>.Instance);
        compiler.IsAvailable.ShouldBeTrue();
        return compiler;
    }

    [Fact]
    public async Task A_compile_is_told_it_runs_alone_only_when_one_compile_at_a_time_is_let_in()
    {
        var alone = new StandInCompiler();
        await RunAsync(Runner(alone), ["lox"]);
        alone.LastRequest.ShouldNotBeNull().RunsAlone.ShouldBeTrue();

        var two = new StandInCompiler { IsolatesCompiles = true, Slots = 2 };
        var turns = new CompileTurns(Options.Create(new SurveyCompilerOptions { MaxConcurrentCompiles = 2 }), two);
        await RunAsync(Runner(two, turns), ["lox"]);
        two.LastRequest.ShouldNotBeNull().RunsAlone.ShouldBeFalse(
            "another compile may hold the second turn beside it, and a kill the container counted could be that one's");
    }

    [Fact]
    public async Task After_a_compile_ends_unsettled_none_is_told_it_runs_alone_until_what_it_left_can_no_longer_run()
    {
        var unsettled = new StandInCompiler { Throws = new SurveyCompileUnsettledException("An invented compile left something running.") };
        var compiler = new StandInCompiler();
        var clock = new TestTimeProvider(DateTimeOffset.UtcNow);
        var options = new SurveyCompilerOptions();
        var turns = new CompileTurns(Options.Create(options), compiler, clock);
        turns.RunsAlone.ShouldBeTrue();

        var (outcome, _) = await RunAsync(Runner(unsettled, turns), ["lox"]);
        outcome.Unsettled.ShouldBeTrue();
        turns.InUse.ShouldBe(0, "the turn of an unsettled compile was kept for good");
        turns.RunsAlone.ShouldBeFalse("a compile after an unsettled one would be taken as running alone");

        await RunAsync(Runner(compiler, turns), ["lox"]);
        compiler.LastRequest.ShouldNotBeNull().RunsAlone.ShouldBeFalse();

        // Once anything a compile started can no longer be running, a compile runs alone again.
        clock.Now += PipelineWork.StaleAfter((int)options.Timeout.TotalSeconds);
        turns.RunsAlone.ShouldBeTrue();
        await RunAsync(Runner(compiler, turns), ["lox"]);
        compiler.LastRequest.ShouldNotBeNull().RunsAlone.ShouldBeTrue();
    }

    [Fact]
    public async Task A_compile_begins_only_once_it_has_a_turn_and_says_it_waits_meanwhile()
    {
        var compiler = new StandInCompiler();
        var turns = new CompileTurns(Options.Create(new SurveyCompilerOptions()), compiler);
        var held = turns.TryTake().ShouldNotBeNull();
        var stages = new StageRecorder();
        var invocation = await InvocationAsync(["lox"], progress: stages);

        var execution = await Runner(compiler, turns).DispatchAsync(invocation, CancellationToken.None);
        await WaitUntilAsync(() => turns.Waiting == 1, "the compile never asked for a turn");
        await Task.Delay(300);

        execution.Started.IsCompleted.ShouldBeFalse("the step said it had begun while it still waited for a turn");
        compiler.Calls.ShouldBe(0);
        stages.Codes.ShouldContain(StepProgressCodes.CompileWaiting);

        held.Dispose();
        await execution.Started.WaitAsync(TimeSpan.FromSeconds(10));
        var outcome = await execution.Completion.WaitAsync(TimeSpan.FromSeconds(30));
        outcome.ExitCode.ShouldBe(StepExitCodes.Ok);
        compiler.Calls.ShouldBe(1);
        turns.InUse.ShouldBe(0);
        stages.Codes[0].ShouldBe(StepProgressCodes.CompileWaiting);
    }

    [Fact]
    public async Task The_share_of_a_compile_that_is_done_never_falls()
    {
        // A compile service says first that the project is with it, and then what its compiler
        // says, which starts from nothing again.
        var compiler = new StandInCompiler
        {
            Reports =
            [
                new SurveyCompileProgress("handed over", 5, StepProgressCodes.CompileHandedOver),
                new SurveyCompileProgress("handed over", 0, StepProgressCodes.CompileHandedOver),
                new SurveyCompileProgress("calculating", 40, StepProgressCodes.CompileCalculating),
                new SurveyCompileProgress("reading", 10, StepProgressCodes.CompileReading),
                new SurveyCompileProgress("writing", 75, StepProgressCodes.CompileWriting),
            ],
        };
        var stages = new StageRecorder();

        var execution = await Runner(compiler).DispatchAsync(await InvocationAsync(["lox"], progress: stages), CancellationToken.None);
        (await execution.Completion.WaitAsync(TimeSpan.FromSeconds(30))).ExitCode.ShouldBe(StepExitCodes.Ok);

        stages.Fractions.ShouldBeInOrder();
        stages.Fractions.ShouldContain(f => Math.Abs(f - 0.7) < 0.001, "the furthest stage reported was not passed on");
        stages.Codes.ShouldContain(StepProgressCodes.CompileWriting);
    }

    [Fact]
    public async Task A_compile_stopped_while_it_waits_for_a_turn_ends_cancelled_and_takes_no_turn()
    {
        var compiler = new StandInCompiler();
        var turns = new CompileTurns(Options.Create(new SurveyCompilerOptions()), compiler);
        using var held = turns.TryTake().ShouldNotBeNull();
        var runner = Runner(compiler, turns);
        var execution = await runner.DispatchAsync(await InvocationAsync(["lox"]), CancellationToken.None);
        await WaitUntilAsync(() => turns.Waiting == 1, "the compile never asked for a turn");

        await runner.CancelAsync(execution, CancellationToken.None);

        var outcome = await execution.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        outcome.Result.ShouldNotBeNull().Status.ShouldBe(StepContract.StatusCancelled);
        execution.Started.IsCompleted.ShouldBeFalse();
        compiler.Calls.ShouldBe(0);
        turns.Waiting.ShouldBe(0);
        turns.InUse.ShouldBe(1);
    }

    [Fact]
    public async Task A_compile_that_waits_longer_than_allowed_for_a_turn_is_the_compiler_being_busy_for_now()
    {
        var compiler = new StandInCompiler();
        var turns = new CompileTurns(Options.Create(new SurveyCompilerOptions()), compiler);
        using var held = turns.TryTake().ShouldNotBeNull();
        var runner = Runner(compiler, turns, new PipelineOptions { CompileQueueWait = TimeSpan.FromMilliseconds(300) });

        var execution = await runner.DispatchAsync(await InvocationAsync(["lox"]), CancellationToken.None);

        var busy = await Should.ThrowAsync<StepTransientException>(() => execution.Completion.WaitAsync(TimeSpan.FromSeconds(10)));
        busy.Code.ShouldBe(PipelineFailureSentences.CompilerBusy);
        execution.Started.IsCompleted.ShouldBeFalse();
        compiler.Calls.ShouldBe(0);
        turns.Waiting.ShouldBe(0);
        turns.InUse.ShouldBe(1);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(until, what);
            await Task.Delay(20);
        }
    }

    /// <summary>The stages a step reported, in order, recorded as they are reported.</summary>
    private sealed class StageRecorder : IProgress<StepProgress>
    {
        private readonly List<string> codes = [];
        private readonly List<double> fractions = [];

        /// <summary>The shares done, in the order they were reported.</summary>
        public List<double> Fractions
        {
            get
            {
                lock (codes)
                {
                    return [.. fractions];
                }
            }
        }

        public List<string> Codes
        {
            get
            {
                lock (codes)
                {
                    return [.. codes];
                }
            }
        }

        public void Report(StepProgress value)
        {
            lock (codes)
            {
                if (value.Code is { } code)
                {
                    codes.Add(code);
                }

                if (value.Fraction is { } fraction)
                {
                    fractions.Add(fraction);
                }
            }
        }
    }

    private static void Refused(StepLaunchOutcome outcome, string code)
    {
        outcome.ExitCode.ShouldBe(1);
        var result = outcome.Result.ShouldNotBeNull();
        result.Status.ShouldBe(StepContract.StatusFailed);
        result.ErrorCode.ShouldBe(code);
        result.Outputs.ShouldBeEmpty();
    }

    private TherionCompileStepRunner RealRunner() =>
        Runner(new LocalSurveyCompiler(
            Options.Create(new SurveyCompilerOptions { Mode = SurveyCompilerOptions.ModeLocal, TimeoutSeconds = 120 }),
            NullLogger<LocalSurveyCompiler>.Instance));

    private TherionCompileStepRunner Runner(ISurveyCompiler compiler, CompileTurns? turns = null, PipelineOptions? pipeline = null) =>
        new(
            compiler,
            turns ?? new CompileTurns(Options.Create(new SurveyCompilerOptions()), compiler),
            Options.Create(pipeline ?? new PipelineOptions()),
            Options.Create(new SurveyCompilerOptions { TimeoutSeconds = 60 }),
            TimeProvider.System,
            NullLogger<TherionCompileStepRunner>.Instance);

    private static StepLimits Limits() => new(64L * 1024 * 1024, 64L * 1024 * 1024, StepContract.MaxOutputFiles);

    private async Task<(StepLaunchOutcome Outcome, StepFolderPaths Folders)> RunAsync(
        TherionCompileStepRunner runner,
        IReadOnlyList<string> exports,
        IReadOnlyDictionary<string, string>? outputIds = null,
        StepLimits? limits = null,
        string config = Config,
        IReadOnlyList<(string Name, string Text)>? extra = null,
        IStepLogSink? lines = null,
        string survey = "survey invented\nendsurvey\n",
        bool? scaleGiven = null,
        long? sourceDateEpoch = null)
    {
        var invocation = await InvocationAsync(exports, outputIds, limits, config, extra, lines, survey, scaleGiven, sourceDateEpoch: sourceDateEpoch);
        var execution = await runner.DispatchAsync(invocation, CancellationToken.None);
        return (await execution.Completion, invocation.Folders);
    }

    /// <summary>An attempt of a compile over an invented snapshot, as the engine hands one to its runner.</summary>
    private async Task<StepInvocation> InvocationAsync(
        IReadOnlyList<string> exports,
        IReadOnlyDictionary<string, string>? outputIds = null,
        StepLimits? limits = null,
        string config = Config,
        IReadOnlyList<(string Name, string Text)>? extra = null,
        IStepLogSink? lines = null,
        string survey = "survey invented\nendsurvey\n",
        bool? scaleGiven = null,
        IProgress<StepProgress>? progress = null,
        long? sourceDateEpoch = null)
    {
        var attempt = Guid.NewGuid();
        var folders = StepFolders.Create(Path.Combine(root, "work"), attempt);
        var snapshot = Path.Combine(folders.Input, "source", "source.tar");
        Directory.CreateDirectory(Path.GetDirectoryName(snapshot)!);
        await using (var file = File.Create(snapshot))
        await using (var writer = new TarWriter(file, TarEntryFormat.Pax))
        {
            foreach (var (name, text) in new[] { ("thconfig", config), ("cave.th", survey) }.Concat(extra ?? []))
            {
                await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });
            }
        }

        var named = new Dictionary<string, object>
        {
            ["target"] = "main",
            ["thconfig"] = "thconfig",
            ["scale"] = 500,
            ["exports"] = exports,
            ["outputIds"] = outputIds ?? new Dictionary<string, string>(),
        };
        if (scaleGiven is { } given)
        {
            named["scaleGiven"] = given;
        }

        var parameters = JsonSerializer.SerializeToElement(named);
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
            limits ?? Limits(),
            sourceDateEpoch);
        return new StepInvocation(request, folders, lines ?? new Lines(), progress ?? new Progress<StepProgress>());
    }

    private static string Expected(string project, string output) =>
        Path.Combine([project, .. RepositoryScaffold.ExpectedOutputs([output], 500).Single().RelativePath.Split('/')]);

    private static void MakeLink(string path, string target, bool directory = false)
    {
        try
        {
            if (directory)
            {
                Directory.CreateSymbolicLink(path, target);
            }
            else
            {
                File.CreateSymbolicLink(path, target);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"Links were not exercised: this host refuses to create a symbolic link. ({e.GetType().Name})");
        }
    }

    private static void MakeFifo(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows has no FIFOs among files.");
        }

        using var mkfifo = Process.Start(new ProcessStartInfo("mkfifo", [path]) { UseShellExecute = false })
            ?? throw new InvalidOperationException("mkfifo did not start.");
        mkfifo.WaitForExit(10_000).ShouldBeTrue();
        mkfifo.ExitCode.ShouldBe(0);
    }

    [GeneratedRegex("""-o\s+"(?<path>[^"]+)"|-o\s+(?<path>\S+)""")]
    private static partial Regex OutputOption();

    private sealed class Lines : IStepLogSink
    {
        private readonly StringBuilder written = new();

        public string Text
        {
            get
            {
                lock (written)
                {
                    return written.ToString();
                }
            }
        }

        public void Write(int stream, string text)
        {
            lock (written)
            {
                written.Append(text);
            }
        }
    }

    /// <summary>A compiler that writes, for each output the configuration asks for, an invented file, and a log that says so.</summary>
    private sealed class StandInCompiler : ISurveyCompiler
    {
        public const string Version1 = "therion 6.3.4-invented";

        public bool Available { get; init; } = true;

        public bool IsConfined { get; init; } = true;

        public bool IsolatesCompiles { get; init; }

        public int Slots { get; init; } = 1;

        public bool LogSaysFailed { get; init; }

        public bool WritesNothing { get; init; }

        /// <summary>The outputs, by catalogue name, it does not write.</summary>
        public IReadOnlyList<string> LeaveOut { get; init; } = [];

        /// <summary>A line written into its log after the outputs, as Therion says why it stopped.</summary>
        public string? LogLine { get; init; }

        public string Filler { get; init; } = "invented";

        public Exception? Throws { get; init; }

        /// <summary>What it reports while it compiles, in order.</summary>
        public IReadOnlyList<SurveyCompileProgress> Reports { get; init; } = [];

        public Action<string>? AfterWriting { get; init; }

        public Action<string>? BeforeCompiling { get; init; }

        public int Calls { get; private set; }

        /// <summary>The fingerprint of the environment it says it compiles in.</summary>
        public string? SaysEnvironment { get; init; }

        /// <summary>How many lines of a therion.ini it says it left out.</summary>
        public int IniLinesDropped { get; init; }

        /// <summary>The last request it was given.</summary>
        public SurveyCompileRequest? LastRequest { get; private set; }

        string? ISurveyCompiler.Environment => SaysEnvironment;

        public bool IsAvailable => Available;

        public bool Confined => IsConfined;

        string? ISurveyCompiler.Version => Available ? Version1 : null;

        public async Task<SurveyCompileResult> CompileAsync(SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
        {
            Calls++;
            LastRequest = request;
            if (Throws is not null)
            {
                throw Throws;
            }

            BeforeCompiling?.Invoke(request.ProjectDirectory);
            foreach (var said in Reports)
            {
                progress.Report(said);
            }

            var config = await File.ReadAllTextAsync(Path.Combine(request.ProjectDirectory, request.ConfigFileName), ct);
            var log = new StringBuilder("therion 6.3.4 (2025-04-08)\nreading source files ... done\n");
            var written = new List<string>();
            foreach (Match output in OutputOption().Matches(config))
            {
                if (WritesNothing)
                {
                    break;
                }

                var relative = output.Groups["path"].Value;
                if (LeaveOut.Any(o => RepositoryScaffold.ExpectedOutputs([o], 500).Single().RelativePath == relative))
                {
                    continue;
                }

                var path = Path.Combine([request.ProjectDirectory, .. relative.Split('/')]);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, $"{Filler} {relative}", ct);
                log.Append("writing ").Append(relative).Append(" ... done\n");
                written.Add(relative);
            }

            if (LogLine is not null)
            {
                log.Append(LogLine).Append('\n');
            }

            if (LogSaysFailed)
            {
                log.Append("error: invented failure -- an invented reason\n");
            }

            log.Append("compilation time: 1 sec\n");
            AfterWriting?.Invoke(request.ProjectDirectory);
            return new SurveyCompileResult(!LogSaysFailed, LogSaysFailed ? 1 : 0, log.ToString(), written, "invented tail", IniLinesDropped);
        }
    }
}
