// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using Therion.Build;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>
/// Compiles uploaded surveys with a Therion installed on this machine, inside the sandbox the
/// runner applies. Refuses to compile at all when the sandbox program is missing, unless the
/// installation allowed running without it.
/// </summary>
/// <remarks>
/// <para>
/// Without bubblewrap — allowed by the installation, and always so in the compiler service's
/// container — compiles are confined with Landlock where this machine can, which the first compile,
/// or the first question about the confinement, finds out once: through the compile launcher when
/// it is installed (<see cref="CompileLauncher"/>), else through <c>setpriv</c>. That keeps a compile
/// to its own project for files, but not out of the server's process list, so <see cref="Confined"/>
/// stays false for it here. Through <c>setpriv</c> it does not keep two compiles from signalling each
/// other either; through the launcher on a kernel whose Landlock also fences signals (version 6 or
/// later) it does, and only then, or under bubblewrap, are compiles
/// <see cref="IsolatesCompiles">kept apart</see>.
/// </para>
/// <para>
/// With the launcher, a compile's deadline is the launcher's: it ends the compile at the request's
/// timeout and reports it. This class's own deadline is then a net a minute later, reached only if
/// the launcher and the runner's net behind it both failed.
/// </para>
/// </remarks>
public sealed partial class LocalSurveyCompiler : ISurveyCompiler
{
    /// <summary>How much of the compiler's printed output is handed back for the status row.</summary>
    public const int OutputTailLength = 4096;

    /// <summary>The most of a log read back; Therion's log of a large cave is a few hundred kilobytes.</summary>
    public const int MaxLogBytes = 8 * 1024 * 1024;

    private readonly SandboxedTherionRunner? runner;
    private readonly CompileSettling? settle;
    private readonly long runCap;
    private readonly Lazy<string?> version;
    private readonly Lazy<string?> environment;

    /// <summary>How many compiles it honours at once when they are kept apart from each other.</summary>
    public const int IsolatedSlots = 8;

    /// <summary>How long after the request's timeout this class stops a compile that the launcher, and the runner's net behind it, did not.</summary>
    public static readonly TimeSpan LauncherDeadlineMargin = TimeSpan.FromSeconds(60);

    /// <param name="options">The installation's compiler settings.</param>
    /// <param name="logger">Where what confines compiles is said, once.</param>
    /// <param name="settle">
    /// What a compile service waits for once each compile has ended and before its log is read:
    /// that nothing the compile started still runs (<see cref="CompileSettling"/>). The application
    /// gives none — under bubblewrap the sandbox's process namespace ends everything with it, and
    /// without it the runner waits for what a stopped compile left.
    /// </param>
    public LocalSurveyCompiler(IOptions<SurveyCompilerOptions> options, ILogger<LocalSurveyCompiler> logger, CompileSettling? settle = null)
    {
        this.settle = settle;
        var settings = options.Value;
        runCap = settings.RunCap;
        var therion = ExecutableSearch.Resolve(settings.TherionPath, "therion");
        var bwrap = OperatingSystem.IsLinux() ? ExecutableSearch.Resolve(settings.BwrapPath, "bwrap") : null;

        if (therion is null)
        {
            logger.LogError("The survey compiler is set to local mode, but no Therion program was found; uploads are not compiled");
        }
        else if (bwrap is null && !settings.AllowUnsandboxed)
        {
            logger.LogError(
                "The survey compiler is set to local mode, but the sandbox program (bubblewrap) was not found; "
                + "uploads are not compiled. Install bubblewrap, or allow unsandboxed compiling explicitly");
        }
        else
        {
            // Found and asked when first needed, like the confinement; said once, then.
            var launcherPath = settings.LauncherPath;
            var launcher = new Lazy<FoundLauncher?>(() =>
            {
                var found = CompileLauncher.Find(launcherPath);
                if (found is not null)
                {
                    logger.LogInformation(
                        "The survey compiler starts each compile through {Launcher} (Landlock version {Abi}); compiles "
                        + "{Apart} kept apart from each other",
                        found.Path,
                        found.Probe.LandlockAbi,
                        bwrap is not null || found.KeepsCompilesApart ? "are" : "are not");
                }
                else if (!string.IsNullOrWhiteSpace(launcherPath))
                {
                    logger.LogWarning("The compile launcher configured at {Path} was not found or did not answer; compiles are started without it", launcherPath);
                }

                return found;
            });

            Lazy<string?>? landlock = null;
            if (bwrap is null)
            {
                // Found now, tried when first needed; what it found is said once, then.
                var setpriv = OperatingSystem.IsLinux() ? ExecutableSearch.OnPath(CompileConfinement.SetprivProgram) : null;
                landlock = new Lazy<string?>(() =>
                {
                    if (setpriv is not null && CompileConfinement.SetprivLandlockUsable(setpriv))
                    {
                        logger.LogWarning(
                            "The survey compiler runs Therion without bubblewrap, as this installation allowed, confined by "
                            + "Landlock through setpriv: a compile can write only its own project and read only the system's "
                            + "programs and settings, but it can reach the network and signal this server's other processes "
                            + "of the same account, so compiles run one at a time");
                        return setpriv;
                    }

                    logger.LogWarning(
                        "The survey compiler runs Therion WITHOUT a sandbox, as this installation allowed, and Landlock "
                        + "cannot confine it here ({Reason}): an uploaded survey can make it read any file this server can "
                        + "read; compiles run one at a time",
                        setpriv is null ? "no setpriv program" : "setpriv could not apply a Landlock rule");
                    return null;
                });
            }

            runner = new SandboxedTherionRunner(therion, bwrap, settings, landlock, launcher);
        }

        version = new Lazy<string?>(() => therion is null ? null : SandboxedTherionRunner.ProbeVersion(therion));
        environment = new Lazy<string?>(() => therion is null ? null : SandboxedTherionRunner.ProbeEnvironment(therion));
    }

    public bool IsAvailable => runner is not null;

    public bool Confined => runner?.Sandboxed == true;

    /// <summary>What confines its compiles, or null when it cannot compile; asking may try Landlock once.</summary>
    public ConfinementFacts? Confinement => runner?.Confinement;

    /// <summary>
    /// Whether one compile cannot reach another running beside it: bubblewrap, whose compiles each
    /// have a filesystem, a process list and a network of their own; or the launcher confining with
    /// Landlock at a version that fences signals too. Landlock through <c>setpriv</c> fences files
    /// but not signals.
    /// </summary>
    public bool IsolatesCompiles =>
        runner is not null
        && (runner.Sandboxed
            || (runner.Launcher is { KeepsCompilesApart: true } && runner.Confinement.Mechanism == ConfinementFacts.Landlock));

    /// <summary>Whether compiles go through the launcher, which measures them.</summary>
    public bool MeasuresResources => runner?.Launcher is not null;

    /// <summary><see cref="IsolatedSlots"/> when compiles are kept apart from each other, else one.</summary>
    public int Slots => IsolatesCompiles ? IsolatedSlots : 1;

    public string? Version => IsAvailable ? version.Value : null;

    /// <summary>The fingerprint of the programs a compile here runs (<see cref="SandboxedTherionRunner.ProbeEnvironment"/>), worked out once.</summary>
    public string? Environment => IsAvailable ? environment.Value : null;

    public async Task<SurveyCompileResult> CompileAsync(
        SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct)
    {
        if (runner is null)
        {
            throw new InvalidOperationException("This installation's local survey compiler cannot run; ask IsAvailable first.");
        }

        var tail = new OutputTail(OutputTailLength);
        var stages = new Stages(progress);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(request.Timeout + (runner.Launcher is not null ? LauncherDeadlineMargin : TimeSpan.Zero));

        // The run's directory is summed every second while the compile runs, and the compile is
        // stopped the first time it holds more than a run may (RunSizeWatch).
        using var tooLarge = new CancellationTokenSource();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, tooLarge.Token);
        using var watching = new CancellationTokenSource();
        var watch = RunSizeWatch.WatchAsync(request.ProjectDirectory, runCap, tooLarge, watching.Token);

        TherionRun? run = null;
        try
        {
            run = await runner.RunAsync(
                request.ProjectDirectory,
                request.ConfigFileName,
                request.Timeout,
                request.SourceDateEpoch ?? CompileEpoch.Floor,
                line =>
                {
                    stages.Read(line);
                    if (!OwnProgressLine().IsMatch(line))
                    {
                        tail.Add(line);
                    }
                },
                stop.Token,
                request.RunsAlone);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested && tooLarge.IsCancellationRequested)
        {
            run = (e as TherionRunStoppedException)?.Run;
            throw new SurveyCompileRunTooLargeException(
                $"The compile wrote more than a run may hold ({runCap / (1024 * 1024)} MB) and was stopped.");
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            run = (e as TherionRunStoppedException)?.Run;
            throw new SurveyCompileTimeoutException($"Therion did not finish within {request.Timeout.TotalSeconds:0} seconds.", run?.Resources);
        }
        catch (TherionRunStoppedException e)
        {
            run = e.Run;
            throw;
        }
        finally
        {
            await watching.CancelAsync();
            await watch;
            // On every way out, and before anything the compile wrote is looked at: while something
            // of it still runs, a link can be swapped in at the log's name between a check and a read.
            // A settling that cannot make sure nothing runs throws, and so does a run the runner could
            // not settle when there is no settling to do it: either replaces whatever was thrown,
            // since it forbids the caller what the other would let it do — read or delete the run.
            if (settle is not null)
            {
                await settle(run, CancellationToken.None);
            }
            else if (run is { Unsettled: true })
            {
                throw new SurveyCompileUnsettledException(
                    "The compile ended without its processes being confirmed ended; its directory is left as it is.");
            }
        }

        // The launcher's deadline, or the runner's net behind it: a timeout, as this class's own
        // deadline is without the launcher. Settled above like any other end. What the launcher
        // measured until then goes with it.
        if (run.TimedOut)
        {
            throw new SurveyCompileTimeoutException($"Therion did not finish within {request.Timeout.TotalSeconds:0} seconds.", run.Resources);
        }

        // The log is in the folder the compile could write: it is read only as an ordinary file
        // inside the project and reached through no link, and anything else is no log at all.
        var log = run.LogPath is null ? "" : await UntrustedFiles.ReadHeadAsync(request.ProjectDirectory, run.LogPath, MaxLogBytes, ct) ?? "";
        var written = log.Length == 0
            ? []
            : TherionLogParser.Parse(log).OutputFiles.Where(f => f.Completed).Select(f => Relative(request.ProjectDirectory, f.Path)).ToList();

        return new SurveyCompileResult(run.ExitCode == 0, run.ExitCode, log, written, tail.Text, run.IniLinesDropped, run.Resources);
    }

    /// <summary>
    /// A line Therion prints only to say how far it is. Left out of the lines handed back, which are
    /// kept for what the compile complained about: there are dozens of these to a survey, and the
    /// few kilobytes kept would hold little else.
    /// </summary>
    [GeneratedRegex(
        @"^(?:therion \d.*|(?:initialization|configuration) file: .*|average (?:distortion|loop error): .*|compilation time: .*"
        + @"|(?:reading|checking|preprocessing|scanning|searching|calculating|processing|selecting|writing|converting|making|morphing|generating) .*\.\.\.(?: ?done\.?| NOT INSTALLED)?|\.? ?done\.?)\s*$",
        RegexOptions.CultureInvariant)]
    private static partial Regex OwnProgressLine();

    /// <summary>
    /// Therion's own step words, turned into a stage and a share of the compile. A line arrives once
    /// it is complete, so most name a step that has just ended. The printed line itself is never
    /// handed on: it can name stations, files and, in an error, a coordinate.
    /// </summary>
    /// <remarks>
    /// Therion goes back to words it has used — it works out a projection between two outputs — so a
    /// stage is reported only when it is further than the last one was.
    /// </remarks>
    private sealed class Stages(IProgress<SurveyCompileProgress> progress)
    {
        private static readonly SurveyCompileProgress Reading = new("reading the survey", 10, StepProgressCodes.CompileReading);
        private static readonly SurveyCompileProgress Calculating = new("calculating the survey", 40, StepProgressCodes.CompileCalculating);
        private static readonly SurveyCompileProgress Writing = new("writing the outputs", 75, StepProgressCodes.CompileWriting);

        private readonly Lock gate = new();
        private int last = -1;

        /// <summary>Reads one printed line; the compile's two streams are read at once.</summary>
        public void Read(string line)
        {
            if (Of(line) is not { } stage)
            {
                return;
            }

            lock (gate)
            {
                if (stage.Percent > last)
                {
                    last = stage.Percent;
                    progress.Report(stage);
                }
            }
        }

        private static SurveyCompileProgress? Of(string line)
        {
            bool Says(string words) => line.StartsWith(words, StringComparison.Ordinal);
            return Says("configuration file:") ? Reading
                : Says("reading source files ... done") || Says("preprocessing ") || Says("calculating ") || Says("processing ") ? Calculating
                : Says("selecting export objects") || Says("writing ") || Says("making ") ? Writing
                : null;
        }
    }

    private static string Relative(string projectDirectory, string path)
    {
        var full = Path.IsPathRooted(path) ? path : Path.Combine(projectDirectory, path);
        return Path.GetRelativePath(Path.GetFullPath(projectDirectory), Path.GetFullPath(full)).Replace('\\', '/');
    }

    /// <summary>The last lines printed, up to a length, kept as they arrive from two readers at once.</summary>
    private sealed class OutputTail(int length)
    {
        private readonly Queue<string> lines = new();
        private int size;

        public void Add(string line)
        {
            lock (lines)
            {
                lines.Enqueue(line);
                size += line.Length + 1;
                while (size > length && lines.Count > 1)
                {
                    size -= lines.Dequeue().Length + 1;
                }
            }
        }

        public string Text
        {
            get
            {
                lock (lines)
                {
                    var text = string.Join('\n', lines);
                    return text.Length <= length ? text : text[^length..];
                }
            }
        }
    }
}
