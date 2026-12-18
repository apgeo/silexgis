// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using SilexGis.Domain.Surveys;
using Therion.Build;
using Therion.Processing.Abstractions;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>How one Therion run ended.</summary>
/// <param name="ExitCode">The exit code of what was started (Therion's own, through the wrappers), or -1 when it never ran.</param>
/// <param name="LogPath">The log this run wrote, or null when it wrote none.</param>
public sealed record TherionRun(int ExitCode, string? LogPath);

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
/// its own path, so the full paths the compiler is given mean the same inside. The sandbox has no
/// network and none of the server's environment (which holds the database password), and its
/// <c>/tmp</c> is a directory inside the project rather than the host's, which on many machines is
/// memory and which Therion fills with a working directory per run. Around it, <c>prlimit</c>
/// bounds the address space, processor time and the size of any one written file, and
/// <c>timeout</c> stops the whole run a little after the caller's own deadline in case the caller
/// itself is stuck.
/// </para>
/// <para>
/// Without bubblewrap the runner runs Therion directly with the same limits and the same emptied
/// environment — only when the installation said so, because the filesystem boundary is the part
/// that is then missing.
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

    // Read-only, when they exist: what Therion and the TeX programs it starts read at run time. The
    // alternatives directory is where several TeX programs' links in /usr/bin point.
    private static readonly string[] ReadOnlyConfiguration =
    [
        "/etc/therion.ini", "/etc/texmf", "/etc/ld.so.cache", "/etc/alternatives", "/etc/fonts", "/var/lib/texmf",
    ];

    private readonly string therionPath;
    private readonly string? bwrapPath;
    private readonly string? prlimitPath;
    private readonly string? timeoutPath;
    private readonly SurveyCompilerOptions options;

    public SandboxedTherionRunner(string therionPath, string? bwrapPath, SurveyCompilerOptions options)
    {
        this.therionPath = therionPath;
        this.bwrapPath = bwrapPath;
        this.options = options;
        // util-linux and coreutils programs; Windows has a timeout.exe of its own that is a
        // different program entirely, so neither is looked for there.
        prlimitPath = OperatingSystem.IsWindows() ? null : ExecutableSearch.OnPath("prlimit");
        timeoutPath = OperatingSystem.IsWindows() ? null : ExecutableSearch.OnPath("timeout");
    }

    /// <summary>Whether runs go through the sandbox.</summary>
    public bool Sandboxed => bwrapPath is not null;

    /// <summary>
    /// Compiles <paramref name="configFileName"/> inside <paramref name="projectDirectory"/>, reporting
    /// each line Therion and its children print. Cancelling stops the whole run and throws once it is
    /// gone, or once it has been given <see cref="StoppedRunExit"/> to go.
    /// </summary>
    public async Task<TherionRun> RunAsync(
        string projectDirectory, string configFileName, TimeSpan timeout, Action<string> onLine, CancellationToken ct)
    {
        var project = Path.GetFullPath(projectDirectory);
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

        // The library looks through the project for what it thinks are outputs, following links
        // into folders; nothing here uses its list, so it is given a collector that finds nothing.
        var compiler = new TherionCompiler(new ConfiguredTherion(therionPath), artifacts: new NoArtefacts());
        try
        {
            var run = await compiler.CompileAsync(
                Path.Combine(project, configFileName),
                new TherionCompileOptions
                {
                    LogFile = LogFileName,
                    Quiet = true,
                    ConfigureProcess = start => Wrap(start, project, scratch, timeout),
                },
                new LineSink(onLine),
                ct);

            return new TherionRun(run.ExitCode, run.LogPath);
        }
        catch (OperationCanceledException)
        {
            // The library kills the run's processes when it is stopped and throws without waiting
            // for them to end; whoever catches this reads or deletes the project next, which is
            // only sound once nothing of the run is left in it. Its kill walks the process tree
            // from the outermost wrapper down, and can miss part of it: a timeout program that
            // takes its command down with it when it is killed (as the uutils one does) lets the
            // shell under it die before the walk reaches it, and what that shell started is handed
            // to init, out of the tree. So what is left of the run is ended here as well.
            await WaitForProcessesToEndAsync(project, StoppedRunExit, endThoseOfThisSession: true);
            throw;
        }
    }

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

        var session = endThoseOfThisSession ? SessionOf(Environment.ProcessId) : null;
        var clock = Stopwatch.StartNew();
        while (ProcessesIn(project) is { Count: > 0 } left)
        {
            if (clock.Elapsed >= limit)
            {
                return false;
            }

            if (session is not null)
            {
                foreach (var id in left.Where(id => SessionOf(id) == session))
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

    /// <summary>The session of process <paramref name="id"/>, or null once it has ended.</summary>
    private static int? SessionOf(int id)
    {
        try
        {
            // "pid (name) state ppid pgrp session …": the name may hold spaces and brackets, so the
            // fields are counted from the last closing bracket.
            var stat = File.ReadAllText(Path.Combine("/proc", id.ToString(CultureInfo.InvariantCulture), "stat"));
            var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
            return fields.Length > 3 && int.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out var session) ? session : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            return null;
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
    /// <c>therion --version</c>, which reads no survey.
    /// </summary>
    /// <remarks>
    /// The limit covers the whole conversation, the wait for the first line included: everything
    /// that reports the compiler's version waits on this one probe, so a program that prints
    /// nothing and never exits must not hold them all. Its error output is read and dropped, so a
    /// program that fills that pipe cannot stall either.
    /// </remarks>
    public static string? ProbeVersion(string therionPath, TimeSpan? limit = null)
    {
        var allowed = limit ?? TimeSpan.FromSeconds(5);
        try
        {
            var start = new ProcessStartInfo(therionPath)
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

            // "therion 6.3.4 (2025-04-08)": the name and the version, without the date.
            var words = (first ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return words.Length >= 2 && words[0] == "therion" ? $"therion {words[1]}" : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or AggregateException)
        {
            return null;
        }
    }

    internal ProcessStartInfo Wrap(ProcessStartInfo therion, string project, string scratch, TimeSpan timeout)
    {
        var command = new List<string>();

        if (prlimitPath is not null)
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

        if (timeoutPath is not null)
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
                "--setenv", "HOME", "/tmp",
                "--setenv", "TMPDIR", "/tmp",
                "--setenv", "TEXMFVAR", "/tmp/texmf-var",
                "--setenv", "LANG", "C.UTF-8",
                "--chdir", project,
            ]);
        }

        command.Add(therion.FileName);
        command.AddRange(therion.ArgumentList);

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
