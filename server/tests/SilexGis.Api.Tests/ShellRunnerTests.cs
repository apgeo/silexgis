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
    private static readonly ShellWaits Waits = new(
        Away: TimeSpan.FromSeconds(3), Stop: TimeSpan.FromSeconds(3), Quiet: TimeSpan.FromSeconds(1), Tick: TimeSpan.FromMilliseconds(20));

    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-shell-{Guid.NewGuid():N}");
    private readonly FakeShellRunner fake;

    public ShellRunnerTests() => fake = new FakeShellRunner(root);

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

    private Task<ShellRunner> OpenAsync(ShellWaits? waits = null, CancellationToken? ct = null) => ShellRunner.OpenAsync(
        new ShellImageOptions { Name = "tools", Image = FakeShellRunner.Image, WorkDir = fake.WorkDir }, TimeProvider.System, ct ?? Ct, waits ?? Waits);

    private async Task<string> RefusedAsync()
    {
        var refused = await Should.ThrowAsync<StepTransientException>(() => OpenAsync());
        refused.Code.ShouldBe(PipelineFailureSentences.ShellUnavailable);
        return refused.Message;
    }

    /// <summary>A job's folder as an earlier step left it, with the words given.</summary>
    private string Earlier(params string[] words)
    {
        var job = Directory.CreateDirectory(Path.Combine(fake.Jobs, Guid.NewGuid().ToString("N"))).FullName;
        Directory.CreateDirectory(Path.Combine(job, "run", "out"));
        foreach (var word in words)
        {
            File.WriteAllText(Path.Combine(job, word), string.Empty);
        }

        return job;
    }

    [Fact]
    public async Task A_runner_is_used_only_while_it_lives_is_of_the_configured_image_and_can_confine()
    {
        fake.Ready();
        // What a runner that has gone leaves behind, dated as if it were alive for years to come.
        File.WriteAllText(Path.Combine(fake.WorkDir, "beat"), "7");
        File.SetLastWriteTimeUtc(Path.Combine(fake.WorkDir, "beat"), DateTime.UtcNow.AddYears(50));
        File.SetLastWriteTimeUtc(Path.Combine(fake.WorkDir, "ready.json"), DateTime.UtcNow.AddYears(50));
        (await RefusedAsync()).ShouldContain("shows no life");

        fake.Start(ready: false);
        // And one that lives, dated as if it had long gone.
        File.SetLastWriteTimeUtc(Path.Combine(fake.WorkDir, "ready.json"), DateTime.UnixEpoch);
        (await OpenAsync()).Dispose();
        fake.Ready(image: $"docker.io/invented/tools@sha256:{new string('b', 64)}");
        (await RefusedAsync()).ShouldContain("another image");
        fake.Ready(landlock: 5);
        (await RefusedAsync()).ShouldContain("Linux 6.12");
        fake.Ready(schema: "silexgis/shell-runner@1");
        (await RefusedAsync()).ShouldContain("another version");
        File.WriteAllText(Path.Combine(fake.WorkDir, "ready.json"), "[]");
        await RefusedAsync();
        File.WriteAllText(Path.Combine(fake.WorkDir, "ready.json"), "{");
        await RefusedAsync();
        await fake.GoAwayAsync();
        UntrustedFiles.DeleteTree(fake.WorkDir);
        (await RefusedAsync()).ShouldContain("not there");
        Directory.CreateDirectory(fake.Jobs);
    }

    [Fact]
    public async Task What_earlier_jobs_left_goes_when_nothing_of_it_can_run_whatever_its_date()
    {
        fake.Start(serves: false);
        var over = Earlier("taken", "over");
        var never = Earlier("script");
        var waiting = Earlier("go");
        var withdrawn = Earlier("back");
        File.WriteAllText(Path.Combine(fake.Jobs, "a-file"), string.Empty);
        var half = Directory.CreateDirectory(Path.Combine(fake.WorkDir, "gone", "half")).FullName;

        using var runner = await OpenAsync();
        var job = runner.MakeJob();

        Directory.GetFileSystemEntries(fake.Jobs).ShouldBe([job]);
        new[] { over, never, waiting, withdrawn, half }.ShouldAllBe(folder => !Directory.Exists(folder));
        Directory.Exists(Path.Combine(job, "run", "out")).ShouldBeTrue();
        runner.End(job);
        Directory.GetFileSystemEntries(fake.Jobs).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_folder_whose_commands_may_still_run_is_never_removed_however_old_it_says_it_is()
    {
        fake.Start(serves: false);
        var running = Earlier("taken");
        File.WriteAllText(Path.Combine(running, "run", "out", "a"), "a");
        // A command can date every file of its account.
        Directory.SetLastWriteTimeUtc(running, DateTime.UnixEpoch);
        File.SetLastWriteTimeUtc(Path.Combine(running, "taken"), DateTime.UnixEpoch);

        // Nothing new is started beside it, and it is asked to stop: nobody waits for it any more.
        (await RefusedAsync()).ShouldContain("may still be running");

        File.Exists(Path.Combine(running, "run", "out", "a")).ShouldBeTrue();
        File.Exists(Path.Combine(running, "stop")).ShouldBeTrue();

        // The runner's next life says that it is over.
        await fake.GoAwayAsync();
        fake.Start(serves: false);
        (await OpenAsync()).Dispose();
        Directory.Exists(running).ShouldBeFalse();
    }

    [Fact]
    public async Task No_job_is_made_through_a_link()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs a privilege there.");
        fake.Start(serves: false);
        UntrustedFiles.DeleteTree(fake.Jobs);
        File.WriteAllText(Path.Combine(Out, "kept"), "x");
        Directory.CreateSymbolicLink(fake.Jobs, Out);

        (await RefusedAsync()).ShouldContain("not as it makes it");

        Directory.GetFileSystemEntries(Out).Length.ShouldBe(1);
        File.Delete(fake.Jobs);
        Directory.CreateDirectory(fake.Jobs);
    }

    [Fact]
    public async Task One_step_at_a_time_has_the_runner_and_a_job_lies_beside_no_other()
    {
        fake.Start();
        fake.Does = _ =>
        {
            Thread.Sleep(50);
            return string.Empty;
        };

        async Task<ShellOutcome?> StepAsync()
        {
            using var runner = await OpenAsync();
            var job = runner.MakeJob();
            var outcome = await runner.RunAsync(job, "true", 5, _ => { }, Ct);
            runner.End(job);
            return outcome;
        }

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(StepAsync, Ct)));

        outcomes.ShouldAllBe(o => o == new ShellOutcome(0, null, true));
        fake.Beside.ShouldBe([0, 0, 0, 0]);
    }

    [Fact]
    public async Task Waiting_for_the_turn_can_be_given_up()
    {
        fake.Start();
        using var held = await OpenAsync();
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Should.ThrowAsync<OperationCanceledException>(() => OpenAsync(ct: stop.Token));
    }

    /// <summary>The runner has another account and the same group: what it writes in is the group's, and what the commands may write is told to it.</summary>
    [Fact]
    public async Task A_job_is_open_to_the_runners_group_and_says_how_much_may_be_written()
    {
        fake.Start();
        using var runner = await OpenAsync();
        var job = runner.MakeJob();
        if (!OperatingSystem.IsWindows())
        {
            foreach (var folder in (string[])[job, Path.Combine(job, "run"), Path.Combine(job, "run", "out"), Path.Combine(job, "run", "tmp")])
            {
                File.GetUnixFileMode(folder).ShouldBe((UnixFileMode)Convert.ToInt32("770", 8), folder);
            }
        }

        (await runner.RunAsync(job, "true", 5, _ => { }, Ct)).ShouldBe(new ShellOutcome(0, null));

        File.ReadAllText(Path.Combine(job, "bytes")).ShouldBe("536870912");
        File.ReadAllText(Path.Combine(job, "entries")).ShouldBe("50000");
    }

    [Fact]
    public async Task What_the_runner_ended_for_writing_too_much_says_so_without_a_report()
    {
        fake.TooMuch = true;
        fake.Report = null;
        fake.Start();
        using var runner = await OpenAsync();

        (await runner.RunAsync(runner.MakeJob(), "true", 5, _ => { }, Ct)).ShouldBe(new ShellOutcome(1, null, Reported: false, TooMuch: true));
    }

    /// <summary>A log no one may read keeps nobody waiting, and one grown with nothing in it is not read to its end.</summary>
    [Fact]
    public async Task A_log_that_cannot_be_read_or_has_no_end_does_not_hold_the_step()
    {
        const long Grown = 256L * 1024 * 1024;
        var log = string.Empty;
        // While the commands run, so that the runner's own writing of the log is over.
        fake.Endless = true;
        fake.Start();
        using var runner = await OpenAsync();
        foreach (var grown in (bool[])[false, true])
        {
            if (!grown && OperatingSystem.IsWindows())
            {
                continue;
            }

            var job = runner.MakeJob();
            log = Path.Combine(job, "log");
            using var stop = new CancellationTokenSource();
            long printed = 0;
            var running = runner.RunAsync(job, "true", 5, text => printed += text.Length, stop.Token);
            while (!File.Exists(log))
            {
                await Task.Delay(10, Ct);
            }

            await Task.Delay(100, Ct);
            if (grown)
            {
                await using var stream = new FileStream(log, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                stream.SetLength(Grown);
            }
            else if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(log, UnixFileMode.None);
            }

            await stop.CancelAsync();
            (await running).ShouldNotBeNull();
            printed.ShouldBeLessThanOrEqualTo(grown ? 17L * 1024 * 1024 : 0);
            runner.End(job);
            Directory.Exists(job).ShouldBeFalse();
        }
    }

    [Fact]
    public async Task Commands_nobody_has_begun_are_taken_back_at_once()
    {
        fake.Start(serves: false);
        using var runner = await OpenAsync();
        var job = runner.MakeJob();
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var outcome = await runner.RunAsync(job, "true", 5, _ => { }, stop.Token);

        outcome.ShouldBe(new ShellOutcome(0, StepResourceSummary.KilledByCancel));
        File.Exists(Path.Combine(job, "go")).ShouldBeFalse();
        runner.End(job);
        Directory.Exists(job).ShouldBeFalse();
    }

    [Fact]
    public async Task Commands_that_are_stopped_are_answered_for_only_once_they_are_over()
    {
        fake.Endless = true;
        fake.Report = FakeShellRunner.Ended(143, StepResourceSummary.KilledByCancel);
        fake.Start();
        using var runner = await OpenAsync();
        var job = runner.MakeJob();
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        var outcome = await runner.RunAsync(job, "sleep 60", 5, _ => { }, stop.Token);

        outcome.ShouldBe(new ShellOutcome(143, StepResourceSummary.KilledByCancel));
        File.Exists(Path.Combine(job, "over")).ShouldBeTrue();
    }

    [Fact]
    public async Task A_report_alone_ends_nothing()
    {
        // The launcher wrote that all is well, and the runner did not come back: a report is no
        // proof that nothing runs.
        fake.ComesBack = false;
        fake.Start();
        using var runner = await OpenAsync();
        var job = runner.MakeJob();

        var outcome = await runner.RunAsync(job, "true", 5, _ => { }, Ct);
        runner.End(job);

        outcome.ShouldBeNull();
        File.Exists(Path.Combine(job, "report")).ShouldBeTrue();
        runner.Dispose();

        fake.ComesBack = true;
        await fake.GoAwayAsync();
        fake.Start();
        (await OpenAsync()).Dispose();
        Directory.Exists(job).ShouldBeFalse();
    }

    [Fact]
    public async Task A_life_that_ended_before_the_commands_did_leaves_no_report_and_says_so()
    {
        fake.Report = null;
        fake.Start();
        using var runner = await OpenAsync();

        (await runner.RunAsync(runner.MakeJob(), "true", 5, _ => { }, Ct)).ShouldBe(new ShellOutcome(1, null, Reported: false));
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
