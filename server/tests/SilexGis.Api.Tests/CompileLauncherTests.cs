// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Runtime.InteropServices;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The application's side of the compile launcher: the arguments it is given for one compile — its
/// deadline is the request's own, its stop file lies beside its report, and the report lies where no
/// compile can write — what its probe answers, and how its report is read: bounded, as an ordinary
/// file through no link, against the schema, and deleted afterwards. The program itself is checked in
/// the compiler's container. The reports here are invented.
/// </summary>
public sealed class CompileLauncherTests : IDisposable
{
    private readonly string root = Directory.CreateDirectory(Path.Combine(TestScratch.Root, $"silexgis-test-launcher-{Guid.NewGuid():N}")).FullName;

    public void Dispose() => UntrustedFiles.DeleteTree(root);

    private static readonly SurveyCompilerOptions Options = new() { MaxMemoryBytes = 4294967296, MaxOutputFileBytes = 1073741824 };

    [Fact]
    public void The_deadline_is_the_requests_own_and_the_stop_file_lies_beside_the_report()
    {
        var report = Path.Combine(root, "silexgis-launch-0123.json");
        var project = Path.Combine(root, "project");

        var arguments = CompileLauncher.Arguments(report, landlock: true, project, "/usr/bin/therion", Options, TimeSpan.FromSeconds(600)).ToList();

        arguments[0].ShouldBe("run");
        Value(arguments, "--report").ShouldBe(report);
        Value(arguments, "--stop-file").ShouldBe(Path.Combine(root, "silexgis-launch-0123.stop"));
        Value(arguments, "--timeout").ShouldBe("600");
        Value(arguments, "--kill-after").ShouldBe("10");
        Value(arguments, "--cpu").ShouldBe("630");
        Value(arguments, "--as").ShouldBe("4294967296");
        Value(arguments, "--fsize").ShouldBe("1073741824");
        Value(arguments, "--confine").ShouldBe("landlock");
        Value(arguments, "--rw").ShouldBe(project);
        Value(arguments, "--chdir").ShouldBe(project);
        Values(arguments, "--rw").ShouldBe([project]);
        Values(arguments, "--rw-file").ShouldBe(["/dev/null"]);
        Values(arguments, "--ro").ShouldBe(CompileConfinement.ReadOnlyRoots);
        Values(arguments, "--ro").ShouldNotContain("/etc");
        Value(arguments, "--nofile").ShouldBe("1024");
        Value(arguments, "--max-tasks").ShouldBe("128");
        // Beside another compile, the container's count of OOM kills could be the other's.
        Value(arguments, "--oom-from-container").ShouldBe("no");
        Value(CompileLauncher.Arguments(report, landlock: true, project, "/usr/bin/therion", Options, TimeSpan.FromSeconds(600), runsAlone: true).ToList(),
            "--oom-from-container").ShouldBe("yes");
        arguments.ShouldNotContain("--");
    }

    [Fact]
    public void A_therion_outside_usr_is_readable_where_it_is_and_with_bubblewrap_the_launcher_confines_nothing_itself()
    {
        var project = Path.Combine(root, "project");
        var report = CompileLauncher.NewReportPath();

        var elsewhere = CompileLauncher.Arguments(report, landlock: true, project, "/opt/therion/bin/therion", Options, TimeSpan.FromSeconds(60));
        Values(elsewhere.ToList(), "--ro").ShouldContain("/opt/therion/bin");

        var withBubblewrap = CompileLauncher.Arguments(report, landlock: false, project, "/usr/bin/therion", Options, TimeSpan.FromSeconds(60)).ToList();
        Value(withBubblewrap, "--confine").ShouldBe("none");
        withBubblewrap.ShouldNotContain("--ro");
        withBubblewrap.ShouldNotContain("--rw-file");
        Value(withBubblewrap, "--rw").ShouldBe(project);
    }

    [Fact]
    public void The_report_lies_in_a_folder_of_this_process_alone_and_nowhere_in_a_project()
    {
        var report = CompileLauncher.NewReportPath();

        Path.GetDirectoryName(report).ShouldBe(CompileLauncher.ReportDirectory);
        Path.GetFullPath(CompileLauncher.ReportDirectory).ShouldNotStartWith(Path.GetFullPath(root));
        if (!OperatingSystem.IsWindows())
        {
            // Nobody else can lay a file or a link at a report's name before the launcher writes it.
            File.GetUnixFileMode(CompileLauncher.ReportDirectory).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Path.GetFileName(report).ShouldStartWith("silexgis-launch-");
        report.ShouldEndWith(".json");
        CompileLauncher.NewReportPath().ShouldNotBe(report);
    }

    [Theory]
    [InlineData("{\"launcher\":1,\"landlockAbi\":8}\n", 8)]
    [InlineData("{\"launcher\":1,\"landlockAbi\":0}", 0)]
    public void The_probes_line_says_the_landlock_version(string line, int abi)
    {
        CompileLauncher.ParseProbe(line).ShouldBe(new LauncherProbe(abi));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"launcher\":2,\"landlockAbi\":8}")]
    [InlineData("{\"landlockAbi\":8}")]
    [InlineData("{\"launcher\":1,\"landlockAbi\":-1}")]
    [InlineData("{\"launcher\":1,\"landlockAbi\":\"8\"}")]
    [InlineData("[1,8]")]
    [InlineData("not json")]
    public void Anything_else_from_the_probe_is_no_launcher(string line)
    {
        CompileLauncher.ParseProbe(line).ShouldBeNull();
    }

    [Theory]
    [InlineData(5, new string[] { "tcp" }, false)]
    [InlineData(6, new[] { "signal", "abstract-unix-socket", "tcp" }, true)]
    [InlineData(8, new[] { "signal", "abstract-unix-socket", "tcp" }, true)]
    [InlineData(3, new string[0], false)]
    public void Only_a_landlock_that_fences_signals_keeps_compiles_apart(int abi, string[] scopes, bool apart)
    {
        var probe = new LauncherProbe(abi);
        probe.Scopes.ShouldBe(scopes);
        new FoundLauncher("/usr/local/bin/silexgis-compile-launch", probe).KeepsCompilesApart.ShouldBe(apart);
        ConfinementFacts.ByLauncher(probe).ShouldBe(new ConfinementFacts(ConfinementFacts.Landlock, abi, scopes), new ConfinementFactsComparer());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_launcher_ends_detached_forkers_deaf_to_sigterm_and_under_landlock_refuses_every_change_of_mode(bool landlock)
    {
        if (NativeLauncher.Path is not { } launcher || CompileLauncher.Probe(launcher) is not { LandlockAbi: >= LauncherProbe.TcpAbi })
        {
            Assert.Skip("The launcher cannot be built here, or finds no Landlock to confine with.");
            return;
        }

        var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var report = CompileLauncher.NewReportPath();
        // Three forkers, each in a session of its own, ignoring SIGTERM, each starting a short-lived
        // process over and over; the compile itself ends at once. A mode change on the project is
        // tried first, the way a compile would take the service's rights to its own folders.
        const string Compile =
            "if chmod 0755 . 2>/dev/null; then echo allowed > mode; else echo refused > mode; fi; "
            + "for i in 1 2 3; do setsid sh -c 'trap \"\" TERM; echo $$ >> forkers; while :; do sleep 0.05 & wait; done' "
            + "</dev/null >/dev/null 2>&1 & done; "
            + "while [ \"$(wc -l < forkers 2>/dev/null || echo 0)\" -lt 3 ]; do sleep 0.05; done";
        var start = new ProcessStartInfo(launcher) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in CompileLauncher.Arguments(report, landlock, project, "/usr/bin/sh", Options, TimeSpan.FromSeconds(30)))
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var argument in new[] { "--", "/usr/bin/sh", "-c", Compile })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        var forkers = File.ReadAllLines(Path.Combine(project, "forkers")).Select(l => int.Parse(l.Trim(), System.Globalization.CultureInfo.InvariantCulture)).ToList();
        try
        {
            process.ExitCode.ShouldBe(0);
            var summary = (await CompileLauncher.ReadReportAsync(report, TestContext.Current.CancellationToken)).ShouldNotBeNull();
            summary.Started.ShouldBe(true);
            summary.LeftoverProcesses.ShouldNotBeNull().ShouldBeGreaterThanOrEqualTo(3);
            summary.LeftoversRemaining.ShouldBe(0);
            forkers.ShouldAllBe(pid => !Running(pid));
            SandboxedTherionRunner.ProcessesIn(project).ShouldBeEmpty();
            File.ReadAllText(Path.Combine(project, "mode")).Trim().ShouldBe(landlock ? "refused" : "allowed");
        }
        finally
        {
            foreach (var pid in forkers)
            {
                ProcessSignals.Send(pid, ProcessSignals.SigKill);
            }
        }
    }

    /// <summary>
    /// A compile that takes the launcher's descriptors away leaves it unable to list or count
    /// processes. Its limits hold all the same: ending the group needs no descriptor.
    /// </summary>
    [Theory]
    [InlineData("the time limit")]
    [InlineData("the count of its processes")]
    public async Task A_launcher_that_can_open_nothing_still_ends_its_compile(string by)
    {
        if (NativeLauncher.Path is not { } launcher || CompileLauncher.Probe(launcher) is null || !File.Exists("/usr/bin/prlimit"))
        {
            Assert.Skip("The launcher cannot be built here, or there is no prlimit.");
            return;
        }

        // Left alone it ends by itself after 40 seconds, so that a launcher that ends nothing fails this
        // and does not keep it waiting.
        var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var counts = by != "the time limit";
        var (exit, took, _) = await LaunchAsync(
            launcher,
            [
                "run", "--report", CompileLauncher.NewReportPath(), "--stop-file", Path.Combine(root, "stop"), "--confine", "none", "--rw", project,
                "--as", "4000000000", "--cpu", "100", "--fsize", "1000000", "--timeout", counts ? "50" : "2", "--kill-after", "1", "--chdir", project,
                "--max-tasks", counts ? "20" : "0",
                "--", "/usr/bin/sh", "-c", "trap '' TERM; echo $$ > pid; prlimit --pid $PPID --nofile=0:0; for i in $(seq 40); do sleep 1; done",
            ]);

        took.ShouldBeLessThan(TimeSpan.FromSeconds(30));
        exit.ShouldNotBe(0);
        Running(int.Parse(File.ReadAllText(Path.Combine(project, "pid")).Trim(), System.Globalization.CultureInfo.InvariantCulture)).ShouldBeFalse();
    }

    /// <summary>
    /// An access list set by path changes a mode as chmod does, so it is refused with it, in every
    /// confinement; and a program that is a stranger's is kept from every other process besides, while
    /// what it does to itself works.
    /// </summary>
    [Theory]
    [InlineData("no")]
    [InlineData("yes")]
    public async Task What_landlock_leaves_open_is_refused(string apart)
    {
        if (OperatingSystem.IsWindows() || NativeLauncher.Path is not { } launcher
            || CompileLauncher.Probe(launcher) is not { LandlockAbi: >= LauncherProbe.ScopedAbi }
            || !File.Exists("/usr/bin/perl") || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            Assert.Skip("The launcher cannot be built here, finds no Landlock that fences signals, or there is no perl to make the calls with.");
            return;
        }

        var project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var above = File.GetUnixFileMode(root);
        const string Script = """
            chmod 0700 . 2>/dev/null && echo "chmod accepted" || echo "chmod refused"
            prlimit --pid $PPID --nofile=64:64 2>/dev/null && echo "other limited" || echo "other kept"
            (ulimit -n 64) && prlimit --pid 0 --nofile=64:64 && nice -n 3 true && echo "itself limited"
            perl -e 'my $p="$ARGV[0]\0"; my $n="system.posix_acl_access\0"; my $a=pack("L(SSL)3",2,1,0,0xffffffff,4,0,0xffffffff,32,0,0xffffffff);
                print syscall(188,$p,$n,$a,28,0)==0 ? "list set\n" : "no list\n"; print syscall(294,0)<0 ? "no notices\n" : "notices\n";
                my $r="\0"x120; print syscall(425,4,$r)<0 ? "no ring\n" : "ring\n"; print syscall(434,$ARGV[1]+0,0)<0 ? "no handle\n" : "handle\n";' .. $PPID
            """;
        var (exit, _, said) = await LaunchAsync(
            launcher,
            [
                "run", "--report", CompileLauncher.NewReportPath(), "--stop-file", Path.Combine(root, "stop"), "--confine", "landlock", "--keep-apart", apart,
                "--rw", project, "--rw-file", "/dev/null", "--ro", "/usr", "--ro", "/bin", "--ro", "/lib", "--ro", "/lib64", "--ro", "/etc",
                "--as", "4000000000", "--cpu", "100", "--fsize", "1000000", "--timeout", "20", "--kill-after", "1", "--chdir", project,
                "--", "/usr/bin/sh", "-c", Script,
            ]);

        exit.ShouldBe(0, said);
        said.Split('\n', StringSplitOptions.RemoveEmptyEntries).ShouldBe(
            apart == "yes"
                ? ["chmod accepted", "other kept", "itself limited", "no list", "no notices", "no ring", "no handle"]
                : ["chmod refused", "other limited", "itself limited", "no list", "notices", "no ring", "handle"]);
        File.GetUnixFileMode(root).ShouldBe(above);
        File.GetUnixFileMode(project).ShouldNotBe(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, "accepted, and not done");
    }

    [Fact]
    public void A_process_whose_state_cannot_be_read_counts_as_running()
    {
        void Process(int pid, string? stat)
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "proc", pid.ToString(System.Globalization.CultureInfo.InvariantCulture))).FullName;
            if (stat is not null)
            {
                File.WriteAllText(Path.Combine(folder, "stat"), stat);
            }
        }

        Process(1, "1 (init) S 0 1 1");
        Process(2000001, "2000001 (a (b) c) S 1 1 1");
        Process(2000002, "2000002 (dead) Z 1 1 1");
        Process(2000003, null);

        ProcessSignals.OthersAlive(Path.Combine(root, "proc")).Order().ShouldBe([2000001, 2000003]);
    }

    private static async Task<(int Exit, TimeSpan Took, string Said)> LaunchAsync(string launcher, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(launcher) { RedirectStandardOutput = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        var clock = Stopwatch.StartNew();
        using var process = Process.Start(start)!;
        var said = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, clock.Elapsed, said);
    }

    private static bool Running(int pid) => ProcessSignals.StateOf(pid) is { } state && state != 'Z' && state != 'X';

    private const string ValidReport =
        "{\"schema\":\"silexgis/step-resources@1\",\"source\":\"wait4\",\"started\":true,\"wallMs\":41230,\"userMs\":38110,"
        + "\"sysMs\":1902,\"maxRssKiB\":412300,\"minorFaults\":220114,\"majorFaults\":0,\"blockInKiB\":0,\"blockOutKiB\":18240,"
        + "\"signal\":null,\"killedBy\":\"cancelled\",\"leftoverProcesses\":2,\"leftoversRemaining\":0,\"exitCode\":143,"
        + "\"limits\":{\"addressSpaceBytes\":4294967296,\"cpuSeconds\":630,\"fileSizeBytes\":1073741824,\"timeoutSeconds\":600},"
        + "\"confinement\":{\"mechanism\":\"landlock\",\"abi\":8,\"scopes\":[\"signal\",\"abstract-unix-socket\",\"tcp\"]},"
        + "\"container\":{\"oomKillsDelta\":0}}\n";

    [Fact]
    public async Task A_valid_report_is_read_with_its_leftover_counts_and_the_files_of_the_run_are_gone_afterwards()
    {
        var report = Path.Combine(root, "silexgis-launch-a.json");
        await File.WriteAllTextAsync(report, ValidReport, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(CompileLauncher.StopFileFor(report), "", TestContext.Current.CancellationToken);

        var summary = (await CompileLauncher.ReadReportAsync(report, TestContext.Current.CancellationToken)).ShouldNotBeNull();

        summary.Source.ShouldBe(StepResourceSummary.SourceWait4);
        summary.Started.ShouldBe(true);
        summary.KilledBy.ShouldBe(StepResourceSummary.KilledByCancel);
        summary.LeftoverProcesses.ShouldBe(2);
        summary.LeftoversRemaining.ShouldBe(0);
        summary.MaxRssKiB.ShouldBe(412300);
        summary.Confinement!.Abi.ShouldBe(8);
        File.Exists(report).ShouldBeFalse();
        File.Exists(CompileLauncher.StopFileFor(report)).ShouldBeFalse();
    }

    [Fact]
    public async Task A_report_that_the_launcher_could_not_start_the_compile_is_read_too()
    {
        var report = Path.Combine(root, "silexgis-launch-b.json");
        await File.WriteAllTextAsync(
            report,
            "{\"schema\":\"silexgis/step-resources@1\",\"source\":\"wait4\",\"started\":false,\"exitCode\":125,"
            + "\"confinement\":{\"mechanism\":\"landlock\",\"abi\":8,\"scopes\":[\"signal\",\"abstract-unix-socket\",\"tcp\"]}}",
            TestContext.Current.CancellationToken);

        var summary = (await CompileLauncher.ReadReportAsync(report, TestContext.Current.CancellationToken)).ShouldNotBeNull();

        summary.Started.ShouldBe(false);
        summary.ExitCode.ShouldBe(125);
    }

    [Theory]
    [InlineData("unknown-member")]
    [InlineData("killed-by-outside-the-list")]
    [InlineData("negative-figure")]
    [InlineData("not-the-launchers")]
    [InlineData("not-json")]
    [InlineData("too-large")]
    public async Task A_report_that_is_not_a_launchers_valid_summary_is_none_and_is_still_deleted(string kind)
    {
        var report = Path.Combine(root, $"silexgis-launch-{kind}.json");
        var text = kind switch
        {
            "unknown-member" => ValidReport.Replace("\"started\":true", "\"started\":true,\"invented\":1", StringComparison.Ordinal),
            "killed-by-outside-the-list" => ValidReport.Replace("\"cancelled\"", "\"memory\"", StringComparison.Ordinal),
            "negative-figure" => ValidReport.Replace("\"leftoversRemaining\":0", "\"leftoversRemaining\":-1", StringComparison.Ordinal),
            "not-the-launchers" => ValidReport.Replace("\"wait4\"", "\"step\"", StringComparison.Ordinal),
            "not-json" => "{\"schema\":",
            // Valid JSON, with white space past the bound: the bound, not the schema, refuses it.
            _ => ValidReport.TrimEnd() + new string(' ', StepContract.MaxResourcesBytes),
        };
        await File.WriteAllTextAsync(report, text, TestContext.Current.CancellationToken);

        (await CompileLauncher.ReadReportAsync(report, TestContext.Current.CancellationToken)).ShouldBeNull();
        File.Exists(report).ShouldBeFalse();
    }

    [Fact]
    public async Task A_report_reached_through_a_link_or_a_fifo_is_not_read()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Links and FIFOs are made the Unix way here.");
        }

        var target = Path.Combine(root, "elsewhere.json");
        await File.WriteAllTextAsync(target, ValidReport, TestContext.Current.CancellationToken);
        var linked = Path.Combine(root, "silexgis-launch-link.json");
        File.CreateSymbolicLink(linked, target);

        (await CompileLauncher.ReadReportAsync(linked, TestContext.Current.CancellationToken)).ShouldBeNull();
        File.Exists(target).ShouldBeTrue();
        UntrustedFiles.EntryExists(linked).ShouldBeFalse();

        var fifo = Path.Combine(root, "silexgis-launch-fifo.json");
        using (var made = Process.Start("mkfifo", [fifo]))
        {
            await made.WaitForExitAsync(TestContext.Current.CancellationToken);
            made.ExitCode.ShouldBe(0);
        }

        var read = CompileLauncher.ReadReportAsync(fifo, TestContext.Current.CancellationToken);
        (await read.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).ShouldBeNull();
    }

    [Fact]
    public async Task No_report_at_all_is_none()
    {
        (await CompileLauncher.ReadReportAsync(Path.Combine(root, "absent.json"), TestContext.Current.CancellationToken)).ShouldBeNull();
    }

    private static string Value(List<string> arguments, string name) => arguments[arguments.IndexOf(name) + 1];

    private static List<string> Values(List<string> arguments, string name) =>
        arguments.Select((a, i) => (a, i)).Where(x => x.a == name).Select(x => arguments[x.i + 1]).ToList();

    private sealed class ConfinementFactsComparer : IEqualityComparer<ConfinementFacts>
    {
        public bool Equals(ConfinementFacts? x, ConfinementFacts? y) =>
            x is not null && y is not null && x.Mechanism == y.Mechanism && x.LandlockAbi == y.LandlockAbi && x.Scopes.SequenceEqual(y.Scopes);

        public int GetHashCode(ConfinementFacts obj) => obj.Mechanism.GetHashCode(StringComparison.Ordinal);
    }
}
