// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Shell;

namespace SilexGis.Api.Tests;

/// <summary>The folder a command runner and the application share, and what commands may leave in theirs.</summary>
public sealed class ShellRunnerTests : IAsyncDisposable
{
    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-shell-{Guid.NewGuid():N}");
    private readonly FakeShellRunner fake;
    private readonly ShellRunner runner;

    public ShellRunnerTests()
    {
        fake = new FakeShellRunner(root);
        runner = new ShellRunner(new ShellImageOptions { Name = "tools", Image = FakeShellRunner.Image, WorkDir = fake.WorkDir }, TimeProvider.System);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Out
    {
        get
        {
            var path = Path.Combine(root, "out");
            Directory.CreateDirectory(path);
            return path;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await fake.DisposeAsync();
        UntrustedFiles.DeleteTree(root);
    }

    [Fact]
    public async Task A_runner_is_used_only_while_it_lives_is_of_the_configured_image_and_can_confine()
    {
        (await runner.StartedAsync(Ct)).ShouldBeNull();
        fake.Ready(start: "7");
        (await runner.StartedAsync(Ct)).ShouldBe("7");
        fake.Ready(image: $"docker.io/invented/tools@sha256:{new string('b', 64)}");
        (await runner.StartedAsync(Ct)).ShouldBeNull();
        fake.Ready(landlock: 2);
        (await runner.StartedAsync(Ct)).ShouldBeNull();
        fake.Ready();
        File.SetLastWriteTimeUtc(Path.Combine(fake.WorkDir, "ready.json"), DateTime.UtcNow.AddMinutes(-2));
        (await runner.StartedAsync(Ct)).ShouldBeNull();
        File.WriteAllText(Path.Combine(fake.WorkDir, "ready.json"), "[]");
        (await runner.StartedAsync(Ct)).ShouldBeNull();
    }

    [Fact]
    public void No_job_is_made_through_a_link_and_an_abandoned_one_is_removed()
    {
        var jobs = Path.Combine(fake.WorkDir, "jobs");
        var old = Directory.CreateDirectory(Path.Combine(jobs, "0123")).FullName;
        File.WriteAllText(Path.Combine(old, "script"), "x");
        Directory.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2));

        var job = runner.MakeJob().ShouldNotBeNull();

        Directory.Exists(old).ShouldBeFalse();
        Directory.Exists(Path.Combine(job, "run", "out")).ShouldBeTrue();
        if (!OperatingSystem.IsWindows())
        {
            UntrustedFiles.DeleteTree(jobs);
            Directory.CreateSymbolicLink(jobs, Out);
            runner.MakeJob().ShouldBeNull();
            Directory.GetFileSystemEntries(Out).ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task Commands_nobody_has_begun_are_taken_back_at_once()
    {
        // The runner lives and is busy with another job.
        fake.Ready();
        var job = runner.MakeJob()!;
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var clock = Stopwatch.StartNew();

        var outcome = await runner.RunAsync(job, "1", "true", 5, _ => { }, stop.Token);

        outcome.ShouldBe(new ShellOutcome(0, StepResourceSummary.KilledByCancel, Settled: true));
        File.Exists(Path.Combine(job, "go")).ShouldBeFalse();
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public void Ordinary_files_are_listed_in_order_by_their_plain_names()
    {
        Directory.CreateDirectory(Path.Combine(Out, "b", "c"));
        File.WriteAllText(Path.Combine(Out, "b", "c", "d.txt"), "1");
        File.WriteAllText(Path.Combine(Out, "a.txt"), "2");
        File.WriteAllText(Path.Combine(Out, "constructor"), "3");

        ShellOutputs.List(Out, 100).ShouldSatisfyAllConditions(
            l => l.Refusal.ShouldBeNull(),
            l => l.Files.ShouldBe(["a.txt", "b/c/d.txt", "constructor"]));
    }

    [Fact]
    public void What_is_not_ordinary_files_with_plain_names_is_refused_whole()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "None of these can be made there.");
        void Refused(string what, Action<string> make)
        {
            UntrustedFiles.DeleteTree(Out);
            File.WriteAllText(Path.Combine(Out, "good.txt"), "good");
            make(Out);
            var (files, refusal) = ShellOutputs.List(Out, 1000);
            refusal.ShouldNotBeNull(what);
            files.ShouldBeEmpty(what);
        }

        Refused("a link to a file", o => File.CreateSymbolicLink(Path.Combine(o, "a"), "/etc/passwd"));
        Refused("a link to a folder", o => Directory.CreateSymbolicLink(Path.Combine(o, "a"), "/etc"));
        Refused("a link to nothing", o => File.CreateSymbolicLink(Path.Combine(o, "a"), "nowhere"));
        Refused("a link in a folder", o => File.CreateSymbolicLink(Path.Combine(Directory.CreateDirectory(Path.Combine(o, "b")).FullName, "a"), "../good.txt"));
        Refused("a pipe", o => Process.Start("mkfifo", Path.Combine(o, "a")).WaitForExit());
        Refused("a line end in a name", o => File.WriteAllText(Path.Combine(o, "a\nb"), "x"));
        Refused("a backslash in a name", o => File.WriteAllText(Path.Combine(o, "..\\..\\a"), "x"));
        Refused("a drive in a name", o => File.WriteAllText(Path.Combine(o, "C:a"), "x"));
        Refused("a name that turns the reading direction", o => File.WriteAllText(Path.Combine(o, "a\u202etxt.exe"), "x"));
        Refused("a name ending in a dot", o => File.WriteAllText(Path.Combine(o, "a."), "x"));
        Refused("two names alike but for case", o => File.WriteAllText(Path.Combine(o, "Good.txt"), "x"));
        Refused("too many bytes", o => File.WriteAllText(Path.Combine(o, "a"), new string('x', 1000)));
        Refused("a file larger than the disk", o =>
        {
            using var file = File.Create(Path.Combine(o, "a"));
            file.SetLength(1L << 40);
        });
        Refused("a folder nobody may read", o => File.SetUnixFileMode(Directory.CreateDirectory(Path.Combine(o, "b")).FullName, UnixFileMode.None));
        Refused("more files than a step may leave", o =>
        {
            for (var i = 0; i <= ShellOutputs.MaxFiles; i++)
            {
                File.WriteAllText(Path.Combine(o, $"f{i}"), string.Empty);
            }
        });
        Refused("folders without end", o =>
        {
            for (var i = 0; i < 5 * ShellOutputs.MaxFiles; i++)
            {
                Directory.CreateDirectory(Path.Combine(o, $"d{i}"));
            }
        });

        // The output folder itself exchanged for a link.
        UntrustedFiles.DeleteTree(Out);
        UntrustedFiles.DeleteTree(Path.Combine(root, "out"));
        Directory.CreateSymbolicLink(Path.Combine(root, "out"), "/etc");
        ShellOutputs.List(Path.Combine(root, "out"), 1000).Refusal.ShouldNotBeNull();
    }

    [Theory]
    [InlineData("tools", "debian@sha256:", 64, true)]
    [InlineData("tools", "debian:latest", 0, false)]
    [InlineData("tools", "debian@sha256:", 63, false)]
    [InlineData("tools", "-v/:/host@sha256:", 64, false)]
    [InlineData("Tools", "debian@sha256:", 64, false)]
    [InlineData("../tools", "debian@sha256:", 64, false)]
    [InlineData("", "debian@sha256:", 64, false)]
    public void An_image_is_offered_only_by_its_digest_and_under_a_plain_name(string name, string image, int digits, bool usable)
    {
        var options = new PipelineOptions();
        options.ShellImages.Add(new ShellImageOptions { Name = name, Image = image + new string('0', digits), WorkDir = root });

        options.ShellImage(name).ShouldBe(usable ? options.ShellImages[0] : null);
    }
}
