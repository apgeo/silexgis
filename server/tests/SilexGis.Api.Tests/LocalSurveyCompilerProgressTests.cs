// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// What a compile on this machine says while it runs: Therion's own words turned into stages that
/// only go forward, under each way a compile is confined, and none of those words among the lines
/// kept for what the compile complained about. The surveys and the stand-in compiler are invented.
/// </summary>
public sealed class LocalSurveyCompilerProgressTests : IDisposable
{
    private const string Config = "proba.thconfig";

    private const long Epoch = 1_700_000_000;

    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-compileprogress-{Guid.NewGuid():N}");
    private readonly string project;

    public LocalSurveyCompilerProgressTests()
    {
        project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        Directory.CreateDirectory(Path.Combine(project, "out"));
        File.WriteAllText(
            Path.Combine(project, Config),
            "source proba.th\nexport model -o out/proba.lox\nexport model -o out/proba.3d\n");
        File.WriteAllText(
            Path.Combine(project, "proba.th"),
            "survey proba\ncentreline\ndata normal from to length compass clino\n1 2 10 90 0\n2 3 5 0 -45\nendcentreline\nendsurvey\n");
    }

    public void Dispose() => UntrustedFiles.DeleteTree(root);

    [Fact]
    public async Task The_stages_only_go_forward_and_the_lines_kept_are_those_the_compile_complained_in()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The stand-in compiler is a shell script.");
        }

        // The order Therion prints in: it works out a projection between two outputs, so the words
        // of an earlier stage come back after a later one's.
        string[] printed =
        [
            "therion 6.3.4 (2025-04-08)",
            "initialization file: /etc/therion.ini",
            "reading ... done",
            "checking optional fonts csr10 csti10 ... NOT INSTALLED",
            "configuration file: proba.thconfig",
            "reading ... done",
            "reading source files ... done",
            "preprocessing database ... done",
            "calculating station coordinates ... done",
            "proba.th [3]: warning -- an invented complaint",
            "selecting export objects ... done",
            "writing out/proba.lox ...",
            "processing projection plan ... done",
            "average distortion: 0.07%",
            ". done",
            "writing out/proba.pdf ...",
            "! An invented complaint of MetaPost.",
            "converting scraps ... done",
            "making map ... done",
            "done",
            "compilation time: 1 sec",
        ];
        var compiler = RunSizeWatchTests.Compiler(
            string.Join('\n', printed.Select(l => $"echo '{l}'")), runCap: 1024 * 1024, timeoutSeconds: 60, scratch: root);
        var reported = new Recording();

        var result = await compiler.CompileAsync(
            new SurveyCompileRequest(project, Config, TimeSpan.FromSeconds(60), Epoch), reported, TestContext.Current.CancellationToken);

        reported.Percents.ShouldBe([10, 40, 75]);
        reported.Codes.ShouldBe([StepProgressCodes.CompileReading, StepProgressCodes.CompileCalculating, StepProgressCodes.CompileWriting]);
        result.OutputTail.Split('\n').ShouldBe(
            ["proba.th [3]: warning -- an invented complaint", "! An invented complaint of MetaPost."]);
    }

    [TherionFact]
    public Task The_real_compiler_says_every_stage_under_bubblewrap() => SaysEveryStageAsync(sandboxed: true, launcher: null);

    [TherionFact]
    public async Task The_real_compiler_says_every_stage_through_the_launcher()
    {
        if (NativeLauncher.Path is not { Length: > 0 } launcher)
        {
            Assert.Skip("The launcher could not be built here.");
            return;
        }

        await SaysEveryStageAsync(sandboxed: false, launcher);
    }

    [TherionFact]
    public Task The_real_compiler_says_every_stage_with_neither() => SaysEveryStageAsync(sandboxed: false, launcher: null);

    private async Task SaysEveryStageAsync(bool sandboxed, string? launcher)
    {
        var compiler = new LocalSurveyCompiler(
            Options.Create(new SurveyCompilerOptions
            {
                Mode = SurveyCompilerOptions.ModeLocal,
                BwrapPath = sandboxed ? "" : Path.Combine(root, "nowhere", "bwrap"),
                AllowUnsandboxed = !sandboxed,
                LauncherPath = launcher ?? "",
            }),
            NullLogger<LocalSurveyCompiler>.Instance);
        var reported = new Recording();

        var result = await compiler.CompileAsync(
            new SurveyCompileRequest(project, Config, TimeSpan.FromSeconds(60), Epoch), reported, TestContext.Current.CancellationToken);

        result.Succeeded.ShouldBeTrue($"exit {result.ExitCode}");
        reported.Percents.ShouldBe([10, 40, 75]);
        // Nothing went wrong, so no word of Therion's own is left among the lines kept.
        result.OutputTail.ShouldNotContain("...");
        result.LogText.ShouldContain("writing out/proba.lox");
    }

    private sealed class Recording : IProgress<SurveyCompileProgress>
    {
        private readonly List<SurveyCompileProgress> reported = [];

        public List<int> Percents
        {
            get
            {
                lock (reported)
                {
                    return [.. reported.Select(p => p.Percent)];
                }
            }
        }

        public List<string?> Codes
        {
            get
            {
                lock (reported)
                {
                    return [.. reported.Select(p => p.Code)];
                }
            }
        }

        public void Report(SurveyCompileProgress value)
        {
            lock (reported)
            {
                reported.Add(value);
            }
        }
    }
}
