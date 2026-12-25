// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using Therion.Build;
using Therion.Processing.Abstractions;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>How one Therion run ended.</summary>
/// <param name="ExitCode">The exit code of what was started (Therion's own, through the wrappers), or -1 when it never ran.</param>
/// <param name="LogPath">The log this run wrote, or null when it wrote none.</param>
/// <param name="IniLinesDropped">The lines of the project's own <c>therion.ini</c> left out before the run (<see cref="TherionIni"/>).</param>
/// <param name="Resources">
/// What the runner itself knows of the run: how long it took, its exit code, the limits it ran under
/// and what confined it (<see cref="StepResourceSummary.SourceRunner"/>).
/// </param>
/// <param name="Confinement">What the runner confined the run with, as it applied it — never as the run's own report says.</param>
/// <param name="Launched">
/// Whether the compile launcher started the run (<see cref="CompileLauncher"/>). With it, <paramref name="Resources"/>
/// is the launcher's report (<see cref="StepResourceSummary.SourceWait4"/>) when one was read, and the
/// runner's own summary when the launcher left none — which is itself a sign the run did not end cleanly.
/// </param>
/// <param name="Unsettled">
/// Whether the runner could not confirm that nothing the run started still runs: a launcher that left
/// no clean report and could not be ended by ancestry from here, or processes still found in the
/// project or the compile's session when it gave up waiting. Nothing of the project may then be read,
/// moved or deleted — a process still running can swap a link in between a check and a use.
/// </param>
public sealed record TherionRun(
    int ExitCode, string? LogPath, int IniLinesDropped = 0, StepResourceSummary? Resources = null, ConfinementFacts? Confinement = null,
    bool Launched = false, bool Unsettled = false)
{
    /// <summary>Whether the launcher's own deadline ended the run, or the runner's net behind it.</summary>
    public bool TimedOut => Launched && ExitCode == StepExitCodes.TimedOut && Resources?.KilledBy == StepResourceSummary.KilledByTimeout;
}

/// <summary>
/// A run was stopped by its caller. It is thrown only once nothing of the run works in the project
/// any more, and it carries what is known of how the run ended — the launcher's report among it —
/// for whoever has to decide whether anything it started may still run.
/// </summary>
public sealed class TherionRunStoppedException(TherionRun run, CancellationToken token)
    : OperationCanceledException("The compile was stopped.", token)
{
    public TherionRun Run { get; } = run;
}

/// <summary>
/// Starts Therion over a project built around an uploaded survey, inside a sandbox. The one class
/// in the application that may start the compiler; an architecture test holds every other class
/// to that.
/// </summary>
/// <remarks>
/// <para>
/// Therion opens any path a survey names and writes what it read into its log, and drawings make it
/// run TeX and MetaPost over text derived from the upload. So it is started through bubblewrap with
/// a filesystem of its own: the system's programs and libraries read-only, the few configuration
/// files Therion and TeX read, and the project directory as the one place it can write — bound at
/// its own path, so a full path a survey names means the same inside. The compiler itself is given
/// the paths inside the project relative to it, and the time to stamp its outputs with, so that
/// the same files compiled in another folder or at another hour give the same bytes. The sandbox has no
/// network and none of the server's environment (which holds the database password), and its
/// <c>/tmp</c> is a directory inside the project rather than the host's, which on many machines is
/// memory and which Therion fills with a working directory per run. Around it, <c>prlimit</c>
/// bounds the address space, processor time and the size of any one written file, and
/// <c>timeout</c> stops the whole run a little after the caller's own deadline in case the caller
/// itself is stuck.
/// </para>
/// <para>
/// Without bubblewrap — in the compiler service's container, where it cannot run, or in local mode
/// when the installation allowed compiling without it — the runner confines the run with Landlock
/// through <c>setpriv</c> wherever this machine supports it (<see cref="CompileConfinement"/>): the
/// filesystem boundary is then the kernel's, with the same limits and the same emptied environment
/// inside it, though the network and the other processes are not taken away. Where Landlock cannot
/// be used either, Therion runs with the limits and the emptied environment alone.
/// </para>
/// </remarks>
public sealed class SandboxedTherionRunner
{
    /// <summary>The directory, inside the project, the sandbox's <c>/tmp</c> is.</summary>
    public const string ScratchDirectoryName = ".tmp";

    /// <summary>The log file each run writes, in the project directory.</summary>
    public const string LogFileName = TherionCompiler.DefaultLogFileName;

    private const string SystemPath = "/usr/bin:/bin";

    /// <summary>How long a stopped run is given to be gone before the stop is answered.</summary>
    private static readonly TimeSpan StoppedRunExit = TimeSpan.FromSeconds(10);

    /// <summary>How long the launcher is given to end its compile after SIGTERM from here, unless a test shortens it.</summary>
    private static readonly TimeSpan DefaultLauncherTermWait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The longest a stop of a run can take before it is answered: the launcher's own stop (its kill,
    /// its leftovers and a margin), the launcher's ending from here when it has not done it, and the
    /// two looks for what is left — the sessions, then the project. Whoever waits for a stopped run is
    /// to wait at least this long, and it is worked out from the waits themselves so the two cannot
    /// drift apart.
    /// </summary>
    public static readonly TimeSpan LongestStop = CompileLauncher.StopGrace + DefaultLauncherTermWait + StoppedRunExit + StoppedRunExit;

    // Read-only, when they exist: what Therion and the TeX programs it starts read at run time,
    // besides /usr, which bubblewrap binds whole — the one table Landlock's rules are made from too.
    // The alternatives directory is where several TeX programs' links in /usr/bin point.
    private static readonly string[] ReadOnlyConfiguration = [.. CompileConfinement.ReadOnlyRoots.Where(r => r != "/usr")];

    private readonly string therionPath;
    private readonly string? bwrapPath;
    private readonly string? prlimitPath;
    private readonly string? timeoutPath;
    private readonly Lazy<string?> landlockSetpriv;
    private readonly Lazy<FoundLauncher?> launcher;
    private readonly SurveyCompilerOptions options;

    /// <param name="landlockSetpriv">
    /// A <c>setpriv</c> that can confine with Landlock on this machine, worked out when first needed
    /// (<see cref="CompileConfinement.SetprivLandlockUsable"/>), or null for none. Not used when
    /// <paramref name="bwrapPath"/> is given — the two cannot be combined — nor when the launcher is.
    /// </param>
    /// <param name="launcher">
    /// The compile launcher and what its probe said, worked out when first needed, or null for none
    /// (<see cref="CompileLauncher"/>). With it, it is the outermost program of every run.
    /// </param>
    public SandboxedTherionRunner(
        string therionPath, string? bwrapPath, SurveyCompilerOptions options, Lazy<string?>? landlockSetpriv = null,
        Lazy<FoundLauncher?>? launcher = null)
    {
        this.therionPath = therionPath;
        this.bwrapPath = bwrapPath;
        this.options = options;
        this.landlockSetpriv = bwrapPath is null && landlockSetpriv is not null ? landlockSetpriv : new Lazy<string?>((string?)null);
        this.launcher = launcher ?? new Lazy<FoundLauncher?>((FoundLauncher?)null);
        // util-linux and coreutils programs; Windows has a timeout.exe of its own that is a
        // different program entirely, so neither is looked for there.
        prlimitPath = OperatingSystem.IsWindows() ? null : ExecutableSearch.OnPath("prlimit");
        timeoutPath = OperatingSystem.IsWindows() ? null : ExecutableSearch.OnPath("timeout");
    }

    /// <summary>Whether runs go through the sandbox.</summary>
    public bool Sandboxed => bwrapPath is not null;

    /// <summary>The compile launcher every run is started through, or null when there is none.</summary>
    public FoundLauncher? Launcher => launcher.Value;

    /// <summary>
    /// What confines a run: bubblewrap when it is there; else Landlock — through the launcher, at the
    /// version its probe gave, when the launcher is there, or through <c>setpriv</c> when this
    /// machine supports it; else nothing. With the launcher, <c>setpriv</c> is not used at all.
    /// </summary>
    public ConfinementFacts Confinement =>
        bwrapPath is not null ? ConfinementFacts.ByBubblewrap
        : launcher.Value is { } found ? found.Probe.LandlockAbi > 0 ? ConfinementFacts.ByLauncher(found.Probe) : ConfinementFacts.Unconfined
        : landlockSetpriv.Value is not null ? ConfinementFacts.BySetpriv
        : ConfinementFacts.Unconfined;

    /// <summary>How long after the deadline the runner stops waiting for a launcher that has not ended the run itself; a test shortens it.</summary>
    internal TimeSpan LauncherNet { get; init; } = TimeSpan.FromSeconds(45);

    /// <summary>How long a stop waits for the launcher before the run's processes are killed from here; a test shortens it.</summary>
    internal TimeSpan StopGrace { get; init; } = CompileLauncher.StopGrace;

    /// <summary>How long the launcher is given to end its compile after SIGTERM from here before its tree is ended by ancestry; a test shortens it.</summary>
    internal TimeSpan LauncherTermWait { get; init; } = DefaultLauncherTermWait;

    /// <summary>
    /// Compiles <paramref name="configFileName"/> inside <paramref name="projectDirectory"/>, reporting
    /// each line Therion and its children print. Cancelling stops the whole run and throws a
    /// <see cref="TherionRunStoppedException"/> once it is gone, or once it has been given
    /// <see cref="StoppedRunExit"/> to go.
    /// </summary>
    /// <param name="sourceDateEpoch">
    /// The time the tools stamp their outputs with (<c>SOURCE_DATE_EPOCH</c>), in Unix seconds, as the
    /// caller decided it (<see cref="CompileEpoch"/>): never read from a clock here.
    /// </param>
    /// <remarks>
    /// <para>
    /// How a run is stopped. Without the launcher, the library kills the run's process tree. With it,
    /// nothing is killed from here while the launcher can still do it better: a cancel creates the
    /// launcher's stop file, and the library's own stop — which kills the launcher outright, so that
    /// it can neither report nor end what the compile left — follows only if the launcher has not
    /// ended the run within <see cref="StopGrace"/>. The launcher's deadline is the request's
    /// timeout; this runner's net behind it is <see cref="LauncherNet"/> later, and the caller's own
    /// deadline later still.
    /// </para>
    /// <para>
    /// A run ended by the launcher's deadline, or by the net, comes back as a run with exit code 124
    /// and <c>killedBy: "timeout"</c> (<see cref="TherionRun.TimedOut"/>), not as an exception.
    /// </para>
    /// </remarks>
    /// <param name="runsAlone">
    /// Whether no other compile runs in this container meanwhile: only then may the launcher read a
    /// kill it did not send as the kernel's for want of memory, from the container's counter.
    /// </param>
    public async Task<TherionRun> RunAsync(
        string projectDirectory, string configFileName, TimeSpan timeout, long sourceDateEpoch, Action<string> onLine, CancellationToken ct,
        bool runsAlone = false)
    {
        var project = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
        var scratch = Path.Combine(project, ScratchDirectoryName);

        // The scratch folder is the run's home, its temporary folder and TeX's cache, and Therion
        // reads its settings from the home — the programs it starts as MetaPost and pdfTeX among
        // them. So it must be the run's own: one that holds anything already came from whoever
        // laid out the project, and a run started on it would take its settings from them.
        if (Directory.Exists(scratch) && Directory.EnumerateFileSystemEntries(scratch).Any())
        {
            throw new SurveyPipelineException(
                SurveyPipelineFailures.SourceInvalid,
                $"The project holds a folder named '{ScratchDirectoryName}' with something in it; that name is the compile's own scratch folder.");
        }

        Directory.CreateDirectory(scratch);

        // Therion reads a therion.ini in the folder it runs in — the project — and that file can
        // name the programs it runs; the scratch folder's rule above does not reach it. Whoever laid
        // the project out, it is held here to the settings that run nothing, the net under every
        // caller.
        var iniLinesDropped = TherionIni.Restrict(project);

        // The library looks through the project for what it thinks are outputs, following links
        // into folders; nothing here uses its list, so it is given a collector that finds nothing.
        var compiler = new TherionCompiler(new ConfiguredTherion(therionPath), artifacts: new NoArtefacts());
        var confinement = Confinement;
        var found = launcher.Value;
        var report = found is null ? null : CompileLauncher.NewReportPath();
        var clock = Stopwatch.StartNew();

        // The library is given a token of its own rather than the caller's, for two reasons. With
        // the launcher, a cancel must reach the launcher first (see the remarks). And the library's
        // answer to a cancel is not reliable: when the stop lands before it has begun to wait for
        // the process — the kill it registers then runs at once, and the process is gone by the time
        // it looks — it returns an ordinary result instead of throwing, and a caller would read a
        // project in which what the run left behind still works. So whether the run was stopped is
        // decided here, from the caller's token, after the library's call has ended either way.
        using var net = new CancellationTokenSource();
        using var grace = new CancellationTokenSource();
        using var library = CancellationTokenSource.CreateLinkedTokenSource(net.Token, grace.Token);
        // With the launcher, neither the grace nor the net cancels the library's token by itself:
        // the library's own stop kills the launcher first, which then can neither report nor end
        // what the compile left, and orphans it all. Each ends the launcher from here first —
        // SIGTERM, then, if it does not go, its whole tree by ancestry — and cancels only then.
        var launched = report is null ? null : new LauncherEnding(report, LauncherTermWait);
        using var netDue = new CancellationTokenSource();
        using var graceDue = new CancellationTokenSource();
        if (launched is not null)
        {
            netDue.Token.Register(() => launched.EndThenCancel(net));
            graceDue.Token.Register(() => launched.EndThenCancel(grace));
            netDue.CancelAfter(timeout + LauncherNet);
        }

        CompileResult? result = null;
        try
        {
            using (ct.Register(() =>
                   {
                       if (report is null)
                       {
                           grace.Cancel();
                           return;
                       }

                       CompileLauncher.RequestStop(report);
                       graceDue.CancelAfter(StopGrace);
                   }))
            {
                result = await compiler.CompileAsync(
                    Path.Combine(project, configFileName),
                    new TherionCompileOptions
                    {
                        LogFile = LogFileName,
                        // Not quiet: the words Therion prints as it goes are the only sign of how
                        // far it is. Its log holds the same either way.
                        Quiet = false,
                        ConfigureProcess = start => Wrap(start, project, scratch, timeout, sourceDateEpoch, confinement, report, runsAlone),
                    },
                    new LineSink(onLine),
                    library.Token);
            }
        }
        catch (OperationCanceledException) when (library.IsCancellationRequested)
        {
            // Answered below: a stop, or the net.
        }

        // The library's call has ended: the launcher exited, or was ended from here before the
        // library's token was cancelled. An ending still under way is waited for, so nothing below
        // runs beside it.
        if (launched is not null)
        {
            launched.Close();
            await launched.Settled();
        }

        var reported = report is null ? null : await CompileLauncher.ReadReportAsync(report, CancellationToken.None);
        var stopped = ct.IsCancellationRequested;
        var caughtByNet = !stopped && net.IsCancellationRequested;
        var exitCode = caughtByNet ? StepExitCodes.TimedOut : result?.ExitCode ?? StepExitCodes.NotSeen;
        var summary = reported is not null
            ? Completed(reported, exitCode, confinement)
            : Summary(
                exitCode,
                clock.Elapsed,
                timeout,
                confinement,
                stopped ? StepResourceSummary.KilledByCancel : caughtByNet ? StepResourceSummary.KilledByTimeout : null,
                launched: report is not null);

        // Whether nothing of the run can still be running. A launcher's report that it started the
        // compile and that nothing it started was alive at the end (the kernel's word: it had no
        // child left), or that it never started it, settles it. Anything else is settled only by
        // what is done here, and only as far as it can be confirmed.
        var cleanReport = reported is { Started: true, LeftoversRemaining: 0 }
            || (reported is { Started: false } && exitCode == LauncherFailedExit);
        var unsettled = false;
        if (stopped || caughtByNet || (launched is not null && !cleanReport))
        {
            // The library kills the run's processes when it is stopped and does not wait for them
            // to end; whoever catches this reads or deletes the project next, which is only sound
            // once nothing of the run is left in it. Its kill walks the process tree from the
            // outermost wrapper down, and can miss part of it: a timeout program that takes its
            // command down with it when it is killed (as the uutils one does) lets the shell under
            // it die before the walk reaches it, and what that shell started is handed to init, out
            // of the tree. So what is left of the run is ended here as well — also when the run
            // happened to end by itself just as the stop came. With a launcher, what was in the
            // session of the compile it started is ended too.
            var sessionsEnded = launched is null || await launched.EndSessionsAsync(StoppedRunExit);
            var projectFree = await WaitForProcessesToEndAsync(project, StoppedRunExit, endThoseOfThisSession: true);
            // Without a clean report, a process that left both the compile's session and its
            // project (a chdir to "/" and an argument list of its own) would be found by neither
            // look: only an ending by ancestry, done while the launcher was alive, rules it out.
            unsettled = !sessionsEnded || !projectFree || (launched is not null && !cleanReport && !launched.EndedByAncestry);
        }

        var run = new TherionRun(
            exitCode, caughtByNet ? null : result?.LogPath, iniLinesDropped, summary, confinement, Launched: report is not null, Unsettled: unsettled);
        return stopped ? throw new TherionRunStoppedException(run, ct) : run;
    }

    /// <summary>The launcher's exit code for its own failure, a compile it could not start among them.</summary>
    private const int LauncherFailedExit = 125;

    /// <summary>
    /// The launcher's report, completed with what this side knows better: the exit code it saw, and
    /// bubblewrap as the confinement when that, not the launcher, confined the run.
    /// </summary>
    private static StepResourceSummary Completed(StepResourceSummary reported, int exitCode, ConfinementFacts confinement) =>
        reported with
        {
            ExitCode = exitCode,
            Confinement = confinement.Mechanism == ConfinementFacts.Bubblewrap ? confinement.ToSummary() : reported.Confinement,
        };

    /// <summary>
    /// Waits until no process works in <paramref name="project"/> — none has its working directory
    /// there or an argument naming a path in it — or <paramref name="limit"/> has passed; answers
    /// whether none is left. Only Linux is looked at; elsewhere the answer is at once yes.
    /// </summary>
    /// <param name="endThoseOfThisSession">
    /// Whether the ones still in this process's session are killed meanwhile: a run's processes
    /// stay in the session of the server that started them, wrappers that make a process group of
    /// their own included, while one that started a session of its own has left the run and is
    /// waited for rather than killed.
    /// </param>
    internal static async Task<bool> WaitForProcessesToEndAsync(string project, TimeSpan limit, bool endThoseOfThisSession = false)
    {
        if (!OperatingSystem.IsLinux())
        {
            return true;
        }

        var session = endThoseOfThisSession ? ProcessSignals.SessionOf(Environment.ProcessId) : null;
        var clock = Stopwatch.StartNew();
        while (ProcessesIn(project) is { Count: > 0 } left)
        {
            if (clock.Elapsed >= limit)
            {
                return false;
            }

            if (session is not null)
            {
                foreach (var id in left.Where(id => ProcessSignals.SessionOf(id) == session))
                {
                    Kill(id);
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), CancellationToken.None);
        }

        return true;
    }

    private static void Kill(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            process.Kill();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It ended meanwhile.
        }
    }

    /// <summary>The ids of the processes of this account that work in <paramref name="project"/>, this one aside.</summary>
    internal static IReadOnlyList<int> ProcessesIn(string project)
    {
        var root = Path.GetFullPath(project);
        var found = new List<int>();
        foreach (var entry in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(entry), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id == Environment.ProcessId)
            {
                continue;
            }

            try
            {
                var directory = new DirectoryInfo(Path.Combine(entry, "cwd")).LinkTarget;
                if ((directory is not null && Within(directory, root))
                    || File.ReadAllText(Path.Combine(entry, "cmdline")).Split('\0').Any(argument => Within(argument, root)))
                {
                    found.Add(id);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Another account's process, or one that ended meanwhile.
            }
        }

        return found;
    }

    private static bool Within(string path, string root) =>
        path == root || path.StartsWith(root + "/", StringComparison.Ordinal);

    /// <summary>
    /// The compiler's own words about which version it is, such as <c>therion 6.3.4</c>, or null
    /// when it does not answer within <paramref name="limit"/> (five seconds when not given). Runs
    /// <c>therion --version</c>, which reads no survey, as <see cref="ProbeFirstLine"/> runs a program.
    /// </summary>
    public static string? ProbeVersion(string therionPath, TimeSpan? limit = null)
    {
        // "therion 6.3.4 (2025-04-08)": the name and the version, without the date.
        var words = (ProbeFirstLine(therionPath, limit) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length >= 2 && words[0] == "therion" ? $"therion {words[1]}" : null;
    }

    /// <summary>The file an image of the compiler writes when it is built: a hash of every package installed in it, with its version.</summary>
    public const string PackagesFile = "/etc/silexgis-compiler-packages";

    /// <summary>The programs a compile runs besides Therion whose versions are part of the environment, in the fingerprint's order.</summary>
    private static readonly string[] EnvironmentPrograms = ["cavern", "pdftex", "mpost"];

    /// <summary>
    /// A fingerprint of the programs a compile runs: the first twelve hexadecimal digits of the
    /// SHA-256 of five lines joined by line feeds — the first line each of <c>therion</c>,
    /// <c>cavern</c>, <c>pdftex</c> and <c>mpost</c> prints for <c>--version</c>, or <c>absent</c>,
    /// and the content of <see cref="PackagesFile"/>, trimmed, or <c>absent</c>.
    /// </summary>
    /// <remarks>
    /// Two compiles by one Therion version among other programs are not the same compile: another
    /// MetaPost or pdfTeX draws other bytes. The first lines alone would miss an image rebuilt with
    /// other TeX packages, fonts, PROJ data or ImageMagick, none of which moves a version line and
    /// each of which can move an output; the packages file, which the compiler's image writes when it
    /// is built, covers those. Outside that image the file is absent and the four lines are the
    /// fingerprint: the environment of a compiler on the server's own machine is its
    /// administrator's to keep still. The programs are the ones a compile finds — the system's
    /// search path the sandbox gives it — each asked as <see cref="ProbeVersion"/> asks Therion:
    /// bounded, with an emptied environment.
    /// </remarks>
    public static string ProbeEnvironment(string therionPath, TimeSpan? limit = null)
    {
        var lines = new List<string> { ProbeFirstLine(therionPath, limit) ?? Absent };
        foreach (var program in EnvironmentPrograms)
        {
            lines.Add(CompileProgram(program) is { } path ? ProbeFirstLine(path, limit) ?? Absent : Absent);
        }

        lines.Add(ReadPackages() ?? Absent);
        return Fingerprint(lines);
    }

    /// <summary>The fingerprint of the environment's lines: the first twelve hexadecimal digits of the SHA-256 of them joined by line feeds.</summary>
    public static string Fingerprint(IReadOnlyList<string> lines) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))))[..12];

    private const string Absent = "absent";

    /// <summary>Where a compile finds <paramref name="name"/>: in the system's directories the sandbox's search path names, or on Windows the server's search path.</summary>
    private static string? CompileProgram(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return ExecutableSearch.OnPath(name);
        }

        return SystemPath.Split(':').Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);
    }

    private static string? ReadPackages()
    {
        try
        {
            if (!File.Exists(PackagesFile) || new FileInfo(PackagesFile).Length > 4096)
            {
                return null;
            }

            return File.ReadAllText(PackagesFile).Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The first line <paramref name="program"/> prints for <c>--version</c>, or null when it does
    /// not answer within <paramref name="limit"/> (five seconds when not given). Reads no survey.
    /// </summary>
    /// <remarks>
    /// The limit covers the whole conversation, the wait for the first line included: everything
    /// that reports the compiler's version waits on this probe, so a program that prints nothing
    /// and never exits must not hold them all. Its error output is read and dropped, so a program
    /// that fills that pipe cannot stall either.
    /// </remarks>
    internal static string? ProbeFirstLine(string program, TimeSpan? limit = null)
    {
        var allowed = limit ?? TimeSpan.FromSeconds(5);
        try
        {
            var start = new ProcessStartInfo(program)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add("--version");
            ScrubEnvironment(start);

            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            var clock = Stopwatch.StartNew();
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            process.StandardInput.Close();
            var firstLine = process.StandardOutput.ReadLineAsync();
            if (!firstLine.Wait(allowed))
            {
                // Killing it closes the pipe, which ends the read left waiting above.
                process.Kill(entireProcessTree: true);
                return null;
            }

            var first = firstLine.Result;
            _ = process.StandardOutput.ReadToEndAsync();
            var left = allowed - clock.Elapsed;
            if (!process.WaitForExit(left > TimeSpan.Zero ? left : TimeSpan.Zero))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }

            return first?.Trim();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or AggregateException)
        {
            return null;
        }
    }

    /// <summary>
    /// What the runner knows of a run that ended: its time, its exit code, the limits <see cref="Wrap"/>
    /// set and what confined it. Processor time, memory and the rest are not measured here.
    /// </summary>
    /// <param name="killedBy">Why the run was stopped from outside, as far as the runner knows: a cancel, the net's deadline, or nothing.</param>
    /// <param name="launched">Whether the launcher applied the limits — the run then had them whether or not <c>prlimit</c> is here.</param>
    internal StepResourceSummary Summary(
        int exitCode, TimeSpan wall, TimeSpan timeout, ConfinementFacts confinement, string? killedBy = null, bool launched = false)
    {
        var limited = launched || prlimitPath is not null;
        return StepResourceSummary.Empty(StepResourceSummary.SourceRunner) with
        {
            WallMs = (long)wall.TotalMilliseconds,
            ExitCode = exitCode,
            KilledBy = killedBy,
            Limits = new StepResourceLimits(
                limited ? options.MemoryCap : null,
                limited ? (long)Math.Ceiling((timeout + CompileLauncher.CpuBeyondTimeout).TotalSeconds) : null,
                limited ? options.OutputFileCap : null,
                (long)Math.Ceiling(timeout.TotalSeconds)),
            Confinement = confinement.ToSummary(),
        };
    }

    /// <summary>
    /// The command that starts Therion as <paramref name="therion"/> describes it, wrapped in the
    /// confinement and the limits. One of four chains, outermost first:
    /// <list type="bullet">
    /// <item>The launcher (when <paramref name="reportPath"/> is given): <c>silexgis-compile-launch run</c>
    /// with its Landlock rules — none when bubblewrap is there — its limits and its deadline, then
    /// <c>bwrap</c> when it is there, then Therion. No <c>prlimit</c>, no <c>timeout</c>: the launcher
    /// does both.</item>
    /// <item>bubblewrap: <c>prlimit</c>, <c>timeout</c>, <c>bwrap</c>, Therion — the epoch and the
    /// run's own folders set inside the sandbox.</item>
    /// <item>Landlock: <c>setpriv</c> with the rules of <see cref="CompileConfinement.SetprivRules"/>,
    /// then <c>prlimit</c>, <c>timeout</c>, Therion. <c>setpriv</c> is first, so the limits'
    /// programs and everything after them run inside the ruleset.</item>
    /// <item>Neither: <c>prlimit</c>, <c>timeout</c>, Therion.</item>
    /// </list>
    /// Outside bubblewrap the epoch and the run's folders are in the environment.
    /// </summary>
    /// <param name="reportPath">Where the launcher writes its report, when the run goes through it; null for none.</param>
    internal ProcessStartInfo Wrap(
        ProcessStartInfo therion, string project, string scratch, TimeSpan timeout, long sourceDateEpoch, ConfinementFacts? confinement = null,
        string? reportPath = null, bool runsAlone = false)
    {
        confinement ??= Confinement;
        var epoch = sourceDateEpoch.ToString(CultureInfo.InvariantCulture);

        var command = new List<string>();
        var found = reportPath is null ? null : launcher.Value ?? throw new InvalidOperationException("A run for the launcher has no launcher.");

        // The facts are read once per run by the caller, so the chain and the run's summary say the
        // same thing. Facts that say Landlock with nothing to apply it are a defect, and nothing is
        // started rather than a run started unconfined.
        if (found is not null)
        {
            var landlock = confinement.Mechanism == ConfinementFacts.Landlock;
            if (landlock && (bwrapPath is not null || found.Probe.LandlockAbi < 1))
            {
                throw new InvalidOperationException("A run to be confined with Landlock has no launcher that can apply it.");
            }

            command.Add(found.Path);
            command.AddRange(CompileLauncher.Arguments(reportPath!, landlock, project, therionPath, options, timeout, runsAlone));
            command.Add("--");
        }
        else if (confinement.Mechanism == ConfinementFacts.Landlock)
        {
            var setpriv = bwrapPath is null ? landlockSetpriv.Value : null;
            if (setpriv is null)
            {
                throw new InvalidOperationException("A run to be confined with Landlock has no setpriv that can apply it.");
            }

            command.Add(setpriv);
            command.AddRange(CompileConfinement.SetprivRules(project, therionPath));
            command.Add("--");
        }

        if (found is null && prlimitPath is not null)
        {
            command.AddRange(
            [
                prlimitPath,
                "--as=" + options.MemoryCap.ToString(CultureInfo.InvariantCulture),
                "--cpu=" + Seconds(timeout + TimeSpan.FromSeconds(30)),
                "--fsize=" + options.OutputFileCap.ToString(CultureInfo.InvariantCulture),
                "--",
            ]);
        }

        if (found is null && timeoutPath is not null)
        {
            command.AddRange([timeoutPath, "--kill-after=10", Seconds(timeout + TimeSpan.FromSeconds(15))]);
        }

        if (bwrapPath is not null)
        {
            command.AddRange(
            [
                bwrapPath,
                "--unshare-all", "--die-with-parent", "--new-session", "--clearenv",
                "--ro-bind", "/usr", "/usr",
                "--symlink", "usr/bin", "/bin",
                "--symlink", "usr/lib", "/lib",
                "--symlink", "usr/lib64", "/lib64",
                "--symlink", "usr/sbin", "/sbin",
            ]);
            foreach (var path in ReadOnlyConfiguration)
            {
                command.AddRange(["--ro-bind-try", path, path]);
            }

            // A Therion installed somewhere else than under /usr is visible at its own path.
            var therionDirectory = Path.GetDirectoryName(Path.GetFullPath(therionPath))!;
            if (!therionDirectory.StartsWith("/usr/", StringComparison.Ordinal))
            {
                command.AddRange(["--ro-bind", therionDirectory, therionDirectory]);
            }

            command.AddRange(
            [
                "--proc", "/proc",
                "--dev", "/dev",
                "--bind", project, project,
                "--bind", scratch, "/tmp",
                "--setenv", "PATH", SystemPath,
                // The scratch folder by its own path, as without bubblewrap: Therion works in a
                // folder it makes under TMPDIR, and a layout's TeX that climbs out of that folder
                // (an input of ../../tex/macros.tex) then reaches the project on this machine
                // exactly as it does in the compile service. Under /tmp it would reach the
                // sandbox's root and fail. /tmp stays bound to the same folder for programs that
                // name it themselves.
                "--setenv", "HOME", scratch,
                "--setenv", "TMPDIR", scratch,
                "--setenv", "TEXMFVAR", Path.Combine(scratch, "texmf-var"),
                "--setenv", "LANG", "C.UTF-8",
                "--setenv", "SOURCE_DATE_EPOCH", epoch,
                "--chdir", project,
            ]);
        }

        command.Add(therion.FileName);
        command.AddRange(RelativeArguments(therion.ArgumentList, project));

        var wrapped = new ProcessStartInfo(command[0])
        {
            WorkingDirectory = project,
            RedirectStandardOutput = therion.RedirectStandardOutput,
            RedirectStandardError = therion.RedirectStandardError,
            RedirectStandardInput = therion.RedirectStandardInput,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in command.Skip(1))
        {
            wrapped.ArgumentList.Add(argument);
        }

        // The server's environment holds its secrets; none of it reaches the compiler or the
        // wrappers around it. Unsandboxed, the run's temporary files still go to the project.
        ScrubEnvironment(wrapped);
        wrapped.Environment["LANG"] = "C.UTF-8";
        if (bwrapPath is null)
        {
            wrapped.Environment["SOURCE_DATE_EPOCH"] = epoch;
            wrapped.Environment["HOME"] = scratch;
            wrapped.Environment["TMPDIR"] = scratch;
            wrapped.Environment["TEXMFVAR"] = Path.Combine(scratch, "texmf-var");
            if (OperatingSystem.IsWindows())
            {
                wrapped.Environment["TMP"] = scratch;
                wrapped.Environment["TEMP"] = scratch;
            }
        }

        return wrapped;
    }

    /// <summary>
    /// The arguments with every path inside the project given relative to it; the run starts in the
    /// project, so they name the same files. Therion resolves an output's name against the
    /// configuration's folder and writes the result into the ids of an SVG's clipping paths, so with
    /// the configuration given by its full path every drawing would carry the folder the run
    /// happened to be made in, and two compiles of the same files would differ. Only an argument
    /// that is the project's path followed by a separator and more is changed: the project itself,
    /// and a sibling whose name merely starts with the project's, are not inside it. A relative
    /// path that would start with a dash is given as <c>./</c> and the name, so that Therion reads a
    /// file and never an option.
    /// </summary>
    internal static IEnumerable<string> RelativeArguments(IEnumerable<string> arguments, string project)
    {
        var prefix = project + Path.DirectorySeparatorChar;
        return arguments.Select(a =>
            a.Length > prefix.Length && a.StartsWith(prefix, StringComparison.Ordinal)
                ? a[prefix.Length] == '-' ? "." + Path.DirectorySeparatorChar + a[prefix.Length..] : a[prefix.Length..]
                : a);
    }

    /// <summary>
    /// Takes the server's own settings out of a child's environment. On Linux and macOS nothing of
    /// it is kept but a system search path, which is all Therion and the TeX programs need. Windows
    /// programs cannot start without the system's own variables (<c>SystemRoot</c>, the search path
    /// that finds MetaPost and TeX), so there the inherited environment is kept and only what
    /// belongs to the application is removed: its <c>SILEXGIS__</c> settings, connection strings
    /// and the host's <c>ASPNETCORE_</c>/<c>DOTNET_</c> settings.
    /// </summary>
    internal static void ScrubEnvironment(ProcessStartInfo start)
    {
        if (!OperatingSystem.IsWindows())
        {
            start.Environment.Clear();
            start.Environment["PATH"] = SystemPath;
            return;
        }

        string[] applicationPrefixes = ["SILEXGIS", "ConnectionStrings", "ASPNETCORE_", "DOTNET_"];
        foreach (var key in start.Environment.Keys.ToList())
        {
            if (applicationPrefixes.Any(p => key.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            {
                start.Environment.Remove(key);
            }
        }
    }

    private static string Seconds(TimeSpan span) =>
        ((long)Math.Ceiling(span.TotalSeconds)).ToString(CultureInfo.InvariantCulture);

    /// <summary>Answers the compiler's question of where Therion is with the one path this installation resolved.</summary>
    private sealed class ConfiguredTherion(string path) : IExternalToolLocator
    {
        public ValueTask<ToolInfo?> FindAsync(string toolId, CancellationToken ct = default) =>
            ValueTask.FromResult<ToolInfo?>(new ToolInfo(toolId, path, null, "configured"));
    }

    /// <summary>Finds nothing: what the compiler wrote is read from its log, never from a look through the project.</summary>
    private sealed class NoArtefacts : IOutputArtifactCollector
    {
        public ImmutableArray<OutputArtifact> Collect(string workingDirectory, DateTimeOffset? since = null) => [];
    }

    /// <summary>Hands each printed line on at once, on the thread that read it.</summary>
    private sealed class LineSink(Action<string> onLine) : IProgress<CompilerOutputLine>
    {
        public void Report(CompilerOutputLine value) => onLine(value.Text);
    }
}

/// <summary>Finds a program the way a shell would, without starting anything.</summary>
public static class ExecutableSearch
{
    /// <summary>The configured path when one is given and exists, else the first <paramref name="name"/> on the search path.</summary>
    public static string? Resolve(string? configured, string name)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return File.Exists(configured) ? Path.GetFullPath(configured) : null;
        }

        return OnPath(name);
    }

    /// <summary>
    /// The first file called <paramref name="name"/> in a directory of the search path, or null. On
    /// Windows a name without an extension is also tried with each of the extensions <c>PATHEXT</c>
    /// lists (<c>therion</c> is <c>therion.exe</c> there).
    /// </summary>
    public static string? OnPath(string name)
    {
        var path = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var directories = OperatingSystem.IsWindows() ? path : path.Concat(["/usr/bin", "/bin", "/usr/local/bin"]);
        var names = CandidateNames(name);
        foreach (var directory in directories)
        {
            foreach (var candidateName in names)
            {
                var candidate = Path.Combine(directory, candidateName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static List<string> CandidateNames(string name)
    {
        var names = new List<string> { name };
        if (OperatingSystem.IsWindows() && string.IsNullOrEmpty(Path.GetExtension(name)))
        {
            var extensions = Environment.GetEnvironmentVariable("PATHEXT") is { Length: > 0 } listed
                ? listed.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : [".EXE", ".CMD", ".BAT", ".COM"];
            names.AddRange(extensions.Select(e => name + e.ToLowerInvariant()));
        }

        return names;
    }
}
