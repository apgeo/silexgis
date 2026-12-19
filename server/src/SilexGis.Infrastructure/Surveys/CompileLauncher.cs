// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>What the launcher said when asked: the Landlock version the kernel offers, 0 for none.</summary>
public sealed record LauncherProbe(int LandlockAbi)
{
    /// <summary>The first version that fences signals and abstract sockets: below it a compile can signal its own launcher.</summary>
    public const int ScopedAbi = 6;

    /// <summary>The first version that handles TCP (bind and connect; never UDP or other socket families).</summary>
    public const int TcpAbi = 4;

    /// <summary>What Landlock fences besides files at this version, as a resource summary names them.</summary>
    public IReadOnlyList<string> Scopes =>
        [
            .. LandlockAbi >= ScopedAbi ? new[] { StepConfinement.ScopeSignal, StepConfinement.ScopeAbstractUnixSocket } : [],
            .. LandlockAbi >= TcpAbi ? new[] { StepConfinement.ScopeTcp } : [],
        ];
}

/// <summary>The compile launcher found on this machine and what it said when asked.</summary>
public sealed record FoundLauncher(string Path, LauncherProbe Probe)
{
    /// <summary>
    /// Whether compiles it confines cannot reach each other: Landlock at a version that also fences
    /// signals, so a compile can signal neither another compile nor its own launcher.
    /// </summary>
    public bool KeepsCompilesApart => Probe.LandlockAbi >= LauncherProbe.ScopedAbi;
}

/// <summary>
/// The compile launcher, <c>silexgis-compile-launch</c>: a small static program of the compiler's
/// image that starts a compile under its limits and, where the kernel offers it, Landlock; waits for
/// it; ends whatever it left running; and writes a report of how it ended with the figures only the
/// process that waited for it can have.
/// </summary>
/// <remarks>
/// <para>
/// It sits where <c>prlimit</c> and <c>timeout</c> sit without it, and replaces them: its deadline
/// is the compile's own. A compile is stopped by creating the stop file this class names beside the
/// report, never by killing the launcher — a launcher killed outright writes no report and ends
/// nothing its compile left behind.
/// </para>
/// <para>
/// The report is written in a folder of this process's own under the system's temporary directory,
/// which a compile cannot reach: no Landlock rule names it, and under bubblewrap the sandbox's own
/// <c>/tmp</c> is the project's scratch folder. The folder is this account's alone, so no other
/// account on the machine can lay a file or a link at a report's name before the launcher writes it. Only where nothing confines the compile could it write there, and then the report
/// is as informational as everything else such a compile touches.
/// </para>
/// </remarks>
public static class CompileLauncher
{
    public const string ProgramName = "silexgis-compile-launch";

    /// <summary>How long a stopped compile's processes are given after SIGTERM before SIGKILL.</summary>
    public const int KillAfterSeconds = 10;

    /// <summary>How long the launcher keeps ending what a compile left before it gives up and says how many remain.</summary>
    public static readonly TimeSpan LeftoverAllowance = TimeSpan.FromSeconds(10);

    /// <summary>The processor time a compile is given beyond its deadline: the deadline, not this, should end it.</summary>
    public static readonly TimeSpan CpuBeyondTimeout = TimeSpan.FromSeconds(30);

    /// <summary>How long a stop waits for the launcher before the compile's processes are killed from here: its kill, its leftovers and a margin.</summary>
    public static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(KillAfterSeconds) + LeftoverAllowance + TimeSpan.FromSeconds(5);

    /// <summary>
    /// The files each process of a compile may hold open. TeX and MetaPost need a few dozen; the
    /// bound also bounds how much a compile can hold in files it has deleted and keeps open, which
    /// no look at its folder can see.
    /// </summary>
    public const int MaxOpenFiles = 1024;

    /// <summary>
    /// The processes and threads one compile may have alive at once: a survey's compile has fewer
    /// than ten. Two compiles share the container's process limit (512), the service needs some of
    /// it too, so this keeps one compile from taking all of it — the launcher looks every fifth of a
    /// second and, past it, ends every process of the compile with <c>killedBy: "processes"</c>.
    /// </summary>
    public const int MaxTasks = 128;

    private const string ReportPrefix = "silexgis-launch-";

    // Made once per process, readable and writable by this account only: another account on the
    // machine can then neither make a run's stop file, nor lay a file where a report is to be
    // written, nor learn the names, which the launcher's argument list shows to anyone.
    private static readonly Lazy<string> PrivateDirectory = new(() =>
        Path.TrimEndingDirectorySeparator(Directory.CreateTempSubdirectory(ReportPrefix).FullName));

    /// <summary>
    /// The launcher at <paramref name="configuredPath"/>, or the first on the search path when none is
    /// configured, with its probe's answer; null when there is none, it does not answer, or this is
    /// not Linux. Asks once.
    /// </summary>
    public static FoundLauncher? Find(string? configuredPath)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        var path = ExecutableSearch.Resolve(configuredPath, ProgramName);
        return path is not null && Probe(path) is { } probe ? new FoundLauncher(path, probe) : null;
    }

    /// <summary>
    /// Runs <c>probe</c>; null when the program is not there, fails, or does not answer within five
    /// seconds. Answers once and starts nothing else.
    /// </summary>
    public static LauncherProbe? Probe(string launcherPath)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists(launcherPath))
        {
            return null;
        }

        try
        {
            var start = new ProcessStartInfo(launcherPath)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            start.ArgumentList.Add("probe");
            SandboxedTherionRunner.ScrubEnvironment(start);

            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromSeconds(5)) || !output.Wait(TimeSpan.FromSeconds(1)))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }

            return process.ExitCode == 0 ? ParseProbe(output.Result) : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or AggregateException)
        {
            return null;
        }
    }

    /// <summary>The probe's one line, <c>{"launcher":1,"landlockAbi":N}</c>; null for anything else.</summary>
    public static LauncherProbe? ParseProbe(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("launcher", out var version) && version.ValueKind == JsonValueKind.Number
                && version.TryGetInt32(out var launcher) && launcher == 1
                && root.TryGetProperty("landlockAbi", out var abiValue) && abiValue.ValueKind == JsonValueKind.Number
                && abiValue.TryGetInt32(out var abi) && abi is >= 0 and <= 99
                    ? new LauncherProbe(abi)
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A fresh report path in <see cref="ReportDirectory"/>.</summary>
    public static string NewReportPath() =>
        Path.Combine(ReportDirectory, ReportPrefix + Guid.NewGuid().ToString("N") + ".json");

    /// <summary>
    /// Where reports are written: a directory of this process's own under the system's temporary
    /// directory, made when first asked for with no access for anyone but this account — never the
    /// project, where a report could be met by a link or a report the compile laid there first, and
    /// never the shared temporary directory itself, where another account could.
    /// </summary>
    public static string ReportDirectory => PrivateDirectory.Value;

    /// <summary>The stop file of a run: the report's path with <c>.stop</c> in place of <c>.json</c>.</summary>
    public static string StopFileFor(string reportPath) => Path.ChangeExtension(reportPath, ".stop");

    /// <summary>
    /// The arguments before <c>--</c> for one compile: the report and the stop file, the
    /// confinement — Landlock with the read-only places of the compile's table, <c>/dev/null</c>, and
    /// the project as the one place it writes; none when bubblewrap confines it — the limits, the
    /// request's own timeout as the deadline, and the project as the working directory.
    /// </summary>
    /// <param name="runsAlone">
    /// Whether no other compile runs in the same container meanwhile; only then may the launcher take
    /// a kill it did not send for the kernel's, for want of memory, from the container's counter.
    /// </param>
    public static IReadOnlyList<string> Arguments(
        string reportPath, bool landlock, string project, string therionPath, SurveyCompilerOptions options, TimeSpan timeout,
        bool runsAlone = false)
    {
        var projectPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project));
        var arguments = new List<string>
        {
            "run",
            "--report", reportPath,
            "--stop-file", StopFileFor(reportPath),
            "--confine", landlock ? "landlock" : "none",
            "--rw", projectPath,
        };

        if (landlock)
        {
            foreach (var root in CompileConfinement.ReadOnlyRoots)
            {
                arguments.AddRange(["--ro", root]);
            }

            // A Therion installed somewhere else than under /usr is readable at its own place.
            var therionDirectory = Path.GetDirectoryName(Path.GetFullPath(therionPath))!;
            if (!therionDirectory.StartsWith("/usr/", StringComparison.Ordinal))
            {
                arguments.AddRange(["--ro", therionDirectory]);
            }

            arguments.AddRange(["--rw-file", "/dev/null"]);
        }

        arguments.AddRange(
        [
            "--as", options.MemoryCap.ToString(CultureInfo.InvariantCulture),
            "--cpu", Seconds(timeout + CpuBeyondTimeout),
            "--fsize", options.OutputFileCap.ToString(CultureInfo.InvariantCulture),
            "--timeout", Seconds(timeout),
            "--kill-after", KillAfterSeconds.ToString(CultureInfo.InvariantCulture),
            "--chdir", projectPath,
            "--nofile", MaxOpenFiles.ToString(CultureInfo.InvariantCulture),
            "--max-tasks", MaxTasks.ToString(CultureInfo.InvariantCulture),
            "--oom-from-container", runsAlone ? "yes" : "no",
        ]);
        return arguments;
    }

    /// <summary>
    /// Makes the stop file; the launcher looks for it every fifth of a second and stops the compile
    /// when it appears. Made new: whatever already lies at its name — a stop asked before, or a link —
    /// is never opened, and is itself a stop to the launcher.
    /// </summary>
    public static void RequestStop(string reportPath)
    {
        try
        {
            using var _ = new FileStream(StopFileFor(reportPath), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Nothing else can be done from here; the runner's own net ends the compile.
        }
    }

    /// <summary>
    /// The report a run left, or null: at most <see cref="StepContract.MaxResourcesBytes"/>, read as an
    /// ordinary file and through no link, valid against the resource summary's schema and written by
    /// a launcher (<c>source: "wait4"</c>). The report, its part file and the stop file are deleted
    /// whatever was found.
    /// </summary>
    public static async Task<StepResourceSummary?> ReadReportAsync(string reportPath, CancellationToken ct)
    {
        try
        {
            if (UntrustedFiles.IsLink(reportPath))
            {
                return null;
            }

            await using var stream = UntrustedFiles.OpenRegularFile(reportPath);
            if (stream is null || stream.Length > StepContract.MaxResourcesBytes)
            {
                return null;
            }

            var buffer = new byte[StepContract.MaxResourcesBytes + 1];
            var read = 0;
            int got;
            while (read < buffer.Length && (got = await stream.ReadAsync(buffer.AsMemory(read), ct)) > 0)
            {
                read += got;
            }

            if (read > StepContract.MaxResourcesBytes)
            {
                return null;
            }

            var text = Encoding.UTF8.GetString(buffer, 0, read);
            using var document = JsonDocument.Parse(text);
            if (PipelineSchemaValidation.Validate(PipelineSchemas.StepResourcesV1, document.RootElement).Count > 0)
            {
                return null;
            }

            return StepContract.ParseResources(text) is { Source: StepResourceSummary.SourceWait4 } summary ? summary : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or DecoderFallbackException)
        {
            return null;
        }
        finally
        {
            Forget(reportPath);
        }
    }

    /// <summary>Removes a run's report, its part file and its stop file, whichever exist.</summary>
    public static void Forget(string reportPath)
    {
        foreach (var path in new[] { reportPath, reportPath + ".part", StopFileFor(reportPath) })
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Left in the report folder; it names no project.
            }
        }
    }

    private static string Seconds(TimeSpan span) =>
        ((long)Math.Ceiling(span.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
}
