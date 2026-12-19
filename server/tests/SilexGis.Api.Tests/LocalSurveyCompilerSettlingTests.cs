// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The local compiler's settling: what a compile left running is ended before anything the compile
/// wrote is read, on every way out; and the cap on what a run may write, which no setting lowers
/// below its floor. The programs and files are invented.
/// </summary>
public sealed class LocalSurveyCompilerSettlingTests : IDisposable
{
    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-settling-{Guid.NewGuid():N}");

    public LocalSurveyCompilerSettlingTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task The_log_is_read_only_after_the_settling()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The invented compiler is a shell script.");
        }

        // The settling stands in for the end of a leftover that would have written the log late:
        // what is read must be what lies there once it is over, not what lay there before.
        var settled = 0;
        var compiler = RunSizeWatchTests.Compiler(
            "echo 'written by the compile' > therion.log",
            runCap: 64L * 1024 * 1024,
            timeoutSeconds: 60,
            settle: (run, _) =>
            {
                settled++;
                run.ShouldNotBeNull();
                File.WriteAllText(Path.Combine(Project, run.LogPath ?? SandboxedTherionRunner.LogFileName), "as it lies after the settling\n");
                return Task.CompletedTask;
            });

        var result = await compiler.CompileAsync(
            new SurveyCompileRequest(Project, "invented.thconfig", TimeSpan.FromSeconds(60), 1_700_000_000),
            new Progress<SurveyCompileProgress>(),
            TestContext.Current.CancellationToken);

        settled.ShouldBe(1);
        result.LogText.ShouldContain("as it lies after the settling");
        result.LogText.ShouldNotContain("written by the compile");
    }

    [Fact]
    public async Task A_compile_past_its_time_is_settled_too()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The invented compiler is a shell script.");
        }

        var settled = 0;
        var compiler = RunSizeWatchTests.Compiler(
            "sleep 30",
            runCap: 64L * 1024 * 1024,
            timeoutSeconds: 60,
            settle: (_, _) =>
            {
                settled++;
                return Task.CompletedTask;
            });

        await Should.ThrowAsync<TimeoutException>(() => compiler.CompileAsync(
            new SurveyCompileRequest(Project, "invented.thconfig", TimeSpan.FromSeconds(2), 1_700_000_000),
            new Progress<SurveyCompileProgress>(),
            TestContext.Current.CancellationToken));

        settled.ShouldBe(1);
    }

    [Theory]
    [InlineData(0L, 64L * 1024 * 1024)]
    [InlineData(1024L, 64L * 1024 * 1024)]
    [InlineData(64L * 1024 * 1024 - 1, 64L * 1024 * 1024)]
    [InlineData(3L * 1024 * 1024 * 1024, 3L * 1024 * 1024 * 1024)]
    public void The_cap_on_a_run_is_never_below_its_floor(long setting, long cap) =>
        new SurveyCompilerOptions { MaxRunBytes = setting }.RunCap.ShouldBe(cap);

    [Fact]
    public void The_cap_on_a_run_is_two_gibibytes_unless_set() =>
        new SurveyCompilerOptions().RunCap.ShouldBe(2L * 1024 * 1024 * 1024);

    private string Project
    {
        get
        {
            var project = Path.Combine(root, "project");
            if (!Directory.Exists(project))
            {
                Directory.CreateDirectory(project);
                File.WriteAllText(Path.Combine(project, "invented.thconfig"), "source invented.th\n");
            }

            return project;
        }
    }
}
