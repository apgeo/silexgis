// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The brake on a compile that writes without end: the sum of its directory, which follows no link
/// and stops at the bound, and a compile stopped once it is past the cap. The programs and files
/// are invented.
/// </summary>
public sealed class RunSizeWatchTests : IDisposable
{
    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-runsize-{Guid.NewGuid():N}");

    public RunSizeWatchTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void A_directory_past_the_bound_exceeds_it_and_one_within_does_not()
    {
        var run = Directory.CreateDirectory(Path.Combine(root, "run", "nested")).Parent!.FullName;
        Sized(Path.Combine(run, "a.bin"), 600_000);
        Sized(Path.Combine(run, "nested", "b.bin"), 600_000);

        RunSizeWatch.Exceeds(run, 1_000_000, out _).ShouldBeTrue();
        RunSizeWatch.Exceeds(run, 1_300_000, out _).ShouldBeFalse();
    }

    [Fact]
    public void A_link_to_a_large_tree_or_file_is_not_followed()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Links are exercised on Linux.");
        }

        var large = Directory.CreateDirectory(Path.Combine(root, "large")).FullName;
        Sized(Path.Combine(large, "huge.bin"), 512L * 1024 * 1024);
        var run = Directory.CreateDirectory(Path.Combine(root, "run")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(run, "linked-folder"), large);
        File.CreateSymbolicLink(Path.Combine(run, "linked-file.bin"), Path.Combine(large, "huge.bin"));
        Sized(Path.Combine(run, "own.bin"), 1000);

        RunSizeWatch.Exceeds(run, 1024 * 1024, out _).ShouldBeFalse();
    }

    [Fact]
    public void The_walk_ends_at_the_first_entry_past_the_bound()
    {
        var run = Directory.CreateDirectory(Path.Combine(root, "run")).FullName;
        for (var i = 0; i < 2000; i++)
        {
            Sized(Path.Combine(run, $"f{i:D4}.bin"), 1024);
        }

        RunSizeWatch.Exceeds(run, 10 * 1024, out var looked).ShouldBeTrue();
        looked.ShouldBeLessThanOrEqualTo(11);
    }

    [Fact]
    public void Empty_files_folders_and_links_count_by_their_number_where_that_is_bounded()
    {
        var run = Directory.CreateDirectory(Path.Combine(root, "run")).FullName;
        for (var i = 0; i < 20; i++)
        {
            Directory.CreateDirectory(Path.Combine(run, $"d{i}"));
            File.WriteAllBytes(Path.Combine(run, $"d{i}", "empty"), []);
        }

        RunSizeWatch.Exceeds(run, 1024, out _).ShouldBeFalse();
        RunSizeWatch.Exceeds(run, 1024, out _, maxEntries: 40).ShouldBeFalse();
        RunSizeWatch.Exceeds(run, 1024, out var looked, maxEntries: 39).ShouldBeTrue();
        looked.ShouldBe(40);
    }

    [Fact]
    public async Task A_file_removed_while_it_is_looked_at_does_not_count_as_past_the_bound()
    {
        // What Therion and TeX do all through a compile: files made and removed again.
        var run = Directory.CreateDirectory(Path.Combine(root, "run")).FullName;
        using var ended = new CancellationTokenSource();
        var churn = Task.Run(() =>
        {
            for (var i = 0; !ended.IsCancellationRequested; i = (i + 1) % 50)
            {
                var file = Path.Combine(run, $"scratch-{i}.tmp");
                File.WriteAllBytes(file, new byte[64]);
                File.Delete(Path.Combine(run, $"scratch-{(i + 25) % 50}.tmp"));
            }
        });

        var past = 0;
        for (var look = 0; look < 5000; look++)
        {
            past += RunSizeWatch.Exceeds(run, 1024L * 1024 * 1024, out _) ? 1 : 0;
        }

        await ended.CancelAsync();
        await churn;
        past.ShouldBe(0);
    }

    [Fact]
    public void A_folder_the_walk_cannot_list_counts_as_past_the_bound()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Folder modes are exercised on Linux.");
            return;
        }

        // What a compile can make of its own folder to hide what it writes there: writable and
        // enterable, never listable.
        var run = Directory.CreateDirectory(Path.Combine(root, "run")).FullName;
        var hidden = Directory.CreateDirectory(Path.Combine(run, "hidden")).FullName;
        Sized(Path.Combine(hidden, "a.bin"), 10);
        File.SetUnixFileMode(hidden, UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            RunSizeWatch.Exceeds(run, 1024L * 1024 * 1024, out _).ShouldBeTrue();
        }
        finally
        {
            File.SetUnixFileMode(hidden, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task A_volume_with_less_free_than_the_floor_stops_the_compile_and_one_with_more_does_not()
    {
        var run = Directory.CreateDirectory(Path.Combine(root, "run")).FullName;

        // Bounded, so that a watch that never looks at the free space fails rather than waits for ever.
        using var stopped = new CancellationTokenSource();
        using var looking = new CancellationTokenSource(RunSizeWatch.Every * 5);
        (await RunSizeWatch.WatchAsync(run, long.MaxValue, stopped, looking.Token, floor: long.MaxValue)).ShouldBeTrue();
        stopped.IsCancellationRequested.ShouldBeTrue();

        using var kept = new CancellationTokenSource();
        using var watching = new CancellationTokenSource(RunSizeWatch.Every * 3);
        (await RunSizeWatch.WatchAsync(run, long.MaxValue, kept, watching.Token, floor: 0)).ShouldBeFalse();
        kept.IsCancellationRequested.ShouldBeFalse();
    }

    [Fact]
    public async Task A_compile_that_writes_past_the_cap_is_stopped_as_too_large()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The invented compiler is a shell script.");
        }

        // An invented program in Therion's place that writes 16 MB files, a little apart, for ever.
        var compiler = Compiler(
            "i=0; while true; do i=$((i+1)); head -c 16777216 /dev/zero > \"big$i.bin\"; sleep 0.2; done",
            runCap: 64L * 1024 * 1024,
            timeoutSeconds: 120);
        var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        File.WriteAllText(Path.Combine(project, "invented.thconfig"), "source invented.th\n");

        var started = DateTime.UtcNow;
        await Should.ThrowAsync<SurveyCompileRunTooLargeException>(() => compiler.CompileAsync(
            new SurveyCompileRequest(project, "invented.thconfig", TimeSpan.FromSeconds(120), 1_700_000_000),
            new Progress<SurveyCompileProgress>(),
            TestContext.Current.CancellationToken));

        (DateTime.UtcNow - started).ShouldBeLessThan(TimeSpan.FromSeconds(60));
    }

    /// <summary>
    /// The local compiler over an invented program in Therion's place, which answers its version
    /// and, as a compile, runs <paramref name="asCompile"/> in the project.
    /// </summary>
    /// <param name="landlock">Whether it is made to run without bubblewrap, confined by Landlock where this machine can.</param>
    /// <param name="settle">What the compiler is given to settle each compile with.</param>
    internal static LocalSurveyCompiler Compiler(
        string asCompile, long runCap, int timeoutSeconds, string? scratch = null, bool landlock = false, CompileSettling? settle = null,
        string? launcherPath = null)
    {
        var directory = Directory.CreateDirectory(Path.Combine(scratch ?? TestScratch.Root, "bin-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        var program = Path.Combine(directory, "therion");
        File.WriteAllText(program, string.Join('\n',
        [
            "#!/bin/sh",
            "if [ \"$1\" = \"--version\" ]; then echo \"therion 6.3.4 (2025-04-08)\"; exit 0; fi",
            asCompile,
            "exit 0",
            string.Empty,
        ]));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var compiler = new LocalSurveyCompiler(
            Options.Create(new SurveyCompilerOptions
            {
                Mode = SurveyCompilerOptions.ModeLocal,
                TherionPath = program,
                BwrapPath = landlock ? Path.Combine(directory, "no-bwrap-here") : "",
                AllowUnsandboxed = landlock || ExecutableSearch.OnPath("bwrap") is null,
                TimeoutSeconds = timeoutSeconds,
                MaxRunBytes = runCap,
                LauncherPath = launcherPath ?? "",
            }),
            NullLogger<LocalSurveyCompiler>.Instance,
            settle);
        compiler.IsAvailable.ShouldBeTrue();
        return compiler;
    }

    private static void Sized(string path, long length)
    {
        using var file = File.Create(path);
        file.SetLength(length);
    }
}
