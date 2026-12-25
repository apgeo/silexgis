// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.TherionService;

/// <summary>
/// The path-mode runs a request is at work on, by name: a compile, or an end. A second request for
/// a run already here is refused, so one run's directory is compiled in, answered from and deleted
/// by one request at a time.
/// </summary>
public sealed class PathRuns
{
    private readonly ConcurrentDictionary<string, PathRun> runs = new(StringComparer.Ordinal);

    /// <summary>Takes <paramref name="run"/> for a request; null when another request has it.</summary>
    public PathRun? TryTake(string run)
    {
        var taken = new PathRun();
        if (runs.TryAdd(run, taken))
        {
            return taken;
        }

        taken.Dispose();
        return null;
    }

    /// <summary>The request at work on <paramref name="run"/>, if any.</summary>
    public PathRun? Find(string run) => runs.TryGetValue(run, out var found) ? found : null;

    /// <summary>Gives <paramref name="run"/> back, once its request is done with it.</summary>
    public void Give(string run, PathRun taken)
    {
        runs.TryRemove(new KeyValuePair<string, PathRun>(run, taken));
        taken.Done.TrySetResult();
    }
}

/// <summary>One request's hold on a path-mode run: how to stop it, and when it is done.</summary>
public sealed class PathRun : IDisposable
{
    /// <summary>Cancelled when the run is to be stopped.</summary>
    public CancellationTokenSource Stop { get; } = new();

    /// <summary>Completed when the request has given the run back, its directory dealt with.</summary>
    public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Dispose() => Stop.Dispose();
}

public static partial class TherionServiceHost
{
    /// <summary>
    /// Path mode: compiles <c>&lt;WorkDir&gt;/path/&lt;run&gt;/project</c> in place, then — however the
    /// compile ended, once it is settled — puts its log and the outputs it named into
    /// <c>answer/</c> beside the project, out of any compile's reach, deletes the project and answers.
    /// </summary>
    /// <remarks>
    /// The application wrote the project and reads nothing of it once the compile is asked for; it
    /// reads only <c>answer/</c> and <c>progress.json</c>. The request names a run, never a path. A
    /// directory is compiled in once: afterwards its project is gone, and a second request for the
    /// same run finds nothing to compile.
    /// </remarks>
    private static async Task<IResult> CompilePathAsync(
        HttpContext http,
        ISurveyCompiler compiler,
        IOptions<SurveyCompilerOptions> compilerOptions,
        IOptions<TherionServiceOptions> serviceOptions,
        CompileTurns turns,
        ServiceWorkDirectory work,
        PathRuns runs,
        ILoggerFactory loggers,
        CancellationToken ct)
    {
        var logger = loggers.CreateLogger(typeof(TherionServiceHost));
        if (!compiler.IsAvailable)
        {
            return Refusal(StatusCodes.Status503ServiceUnavailable, "therion_service.unavailable",
                "This service cannot compile: Therion, or the sandbox it is to run in, is missing.");
        }

        if (!PathModeOffered(compiler, serviceOptions.Value, work))
        {
            return Refusal(StatusCodes.Status409Conflict, SurveyCompilerServiceProtocol.PathModeOffCode,
                "This service compiles projects sent to it only; it does not compile a shared directory in place.");
        }

        var name = http.Request.Query[SurveyCompilerServiceProtocol.RunParameter].ToString();
        if (!SurveyCompilerServiceProtocol.IsRunName(name))
        {
            return Refusal(StatusCodes.Status400BadRequest, SurveyCompilerServiceProtocol.RunInvalidCode,
                "Name the run as 32 lower-case hexadecimal digits.");
        }

        var config = http.Request.Query[SurveyCompilerServiceProtocol.ConfigParameter].ToString();
        if (!IsConfigName(config))
        {
            return Refusal(StatusCodes.Status400BadRequest, "therion_service.config_invalid",
                "Name the configuration file at the top of the project.");
        }

        if (EpochOf(http.Request.Query[SurveyCompilerServiceProtocol.EpochParameter].ToString()) is not { } epoch)
        {
            return Refusal(StatusCodes.Status400BadRequest, SurveyCompilerServiceProtocol.EpochInvalidCode,
                $"Give the time the outputs are stamped with as {SurveyCompilerServiceProtocol.EpochParameter}: whole seconds from 1980 to 2099.");
        }

        var settings = compilerOptions.Value;
        var timeout = TimeoutOf(http, settings);
        if (runs.TryTake(name) is not { } taken)
        {
            return Refusal(StatusCodes.Status409Conflict, SurveyCompilerServiceProtocol.RunBusyCode,
                "Another request is at work on this run.");
        }

        var directory = work.RunDirectory(name);
        var project = Path.Combine(directory, SurveyCompilerServiceProtocol.ProjectFolder);
        var answer = Path.Combine(directory, SurveyCompilerServiceProtocol.AnswerFolder);
        var turned = false;
        var asked = false;
        var unsettled = false;
        var dropped = 0;
        SurveyCompileResult? result = null;
        IResult? refusal = null;
        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(ct, taken.Stop.Token);
        try
        {
            // Checked while nothing runs in it: the application wrote it, and no compile has been
            // asked for. Neither the run's directory nor its project may be a link.
            if (!Directory.Exists(directory) || UntrustedFiles.IsLink(directory)
                || !Directory.Exists(project) || UntrustedFiles.IsLink(project)
                || UntrustedFiles.EntryExists(answer))
            {
                return Refusal(StatusCodes.Status404NotFound, SurveyCompilerServiceProtocol.RunMissingCode,
                    "There is no project of this run to compile: it was never made, or it was compiled already.");
            }

            asked = true;
            var configPath = Path.Combine(project, config);
            await using (var opened = UntrustedFiles.IsLink(configPath) ? null : UntrustedFiles.OpenRegularFile(configPath))
            {
                if (opened is null)
                {
                    return Refusal(StatusCodes.Status400BadRequest, "therion_service.config_missing",
                        "The project holds no file of the configuration's name.");
                }
            }

            if (ProjectTooLarge(project, serviceOptions.Value.ProjectCap, MaxProjectEntries))
            {
                return Refusal(StatusCodes.Status413PayloadTooLarge, "therion_service.project_too_large", "The project is too large.");
            }

            await turns.WaitAsync(stopped.Token);
            turned = true;
            var progress = new ProgressFile(directory, name);
            progress.Report(new SurveyCompileProgress("handed to the compiler", 0, StepProgressCodes.CompileHandedOver));
            try
            {
                result = await compiler.CompileAsync(
                    new SurveyCompileRequest(project, config, timeout, epoch, RunsAlone: turns.Capacity == 1), progress, stopped.Token);
            }
            catch (TimeoutException e)
            {
                refusal = TimeoutRefusal(timeout, e);
            }
            catch (SurveyCompileRunTooLargeException e)
            {
                refusal = Refusal(StatusCodes.Status413PayloadTooLarge, SurveyCompilerServiceProtocol.RunTooLargeCode, e.Message);
            }
            catch (SurveyCompileUnsettledException e)
            {
                // Nothing of the run is touched: no answer is made from it and its project stays.
                unsettled = true;
                logger.LogError("A path-mode compile's run was left unread and in place: {Reason}", e.Message);
                refusal = Refusal(StatusCodes.Status500InternalServerError, UnsettledCode, e.Message);
            }
        }
        catch (OperationCanceledException) when (stopped.IsCancellationRequested)
        {
            refusal = Refusal(StatusCodes.Status409Conflict, "therion_service.run_stopped", "The compile was stopped.");
        }
        finally
        {
            // However the compile ended — and the compiler settled it before it read the log, so
            // nothing of it runs and a check made by path stands — its answer is put together, its
            // project deleted, and only then is the run given back.
            try
            {
                if (asked && !unsettled)
                {
                    // A compile may have taken its owner's rights from its run's directory or the
                    // ones above it — Landlock does not fence a change of mode — and the answer is
                    // made there.
                    UntrustedFiles.RestoreOwnerRights(work.Root!, directory);
                    (result, dropped) = await AnswerAsync(directory, project, answer, result, settings, logger);
                }
            }
            finally
            {
                runs.Give(name, taken);
                taken.Dispose();
                if (turned)
                {
                    turns.Release();
                }
            }
        }

        if (refusal is not null)
        {
            return refusal;
        }

        return Results.Json(
            new SurveyCompilerServiceResult(
                result!.Succeeded, result.ExitCode, result.OutputFiles, result.OutputTail, compiler.Version, result.IniLinesDropped,
                result.Resources, dropped),
            JsonSerializerOptions.Web);
    }

    /// <summary>
    /// Makes sure nothing of a path-mode run is running and that its project is gone: a compile at
    /// work on it is stopped and its request waited for; otherwise the run is held for the length of
    /// this call and its project deleted if it is there. 200 when both hold — also for a run that was
    /// never there; any other answer means it could not be confirmed.
    /// </summary>
    /// <remarks>
    /// Nothing of a run without a request at work on it can be running: a compile that ended was
    /// settled before its run was given back, and a service that has just started has none.
    /// </remarks>
    private static async Task<IResult> EndPathAsync(HttpContext http, ServiceWorkDirectory work, PathRuns runs, CancellationToken ct)
    {
        var name = http.Request.Query[SurveyCompilerServiceProtocol.RunParameter].ToString();
        if (!SurveyCompilerServiceProtocol.IsRunName(name))
        {
            return Refusal(StatusCodes.Status400BadRequest, SurveyCompilerServiceProtocol.RunInvalidCode,
                "Name the run as 32 lower-case hexadecimal digits.");
        }

        if (work.PathRoot is null)
        {
            return Refusal(StatusCodes.Status503ServiceUnavailable, "therion_service.unavailable", "This service has no work directory.");
        }

        while (true)
        {
            if (runs.TryTake(name) is { } taken)
            {
                try
                {
                    var project = Path.Combine(work.RunDirectory(name), SurveyCompilerServiceProtocol.ProjectFolder);
                    UntrustedFiles.RestoreOwnerRights(work.Root!, work.RunDirectory(name));
                    if (!UntrustedFiles.DeleteTree(project))
                    {
                        return Refusal(StatusCodes.Status500InternalServerError, "therion_service.run_not_ended",
                            "The run's project could not be removed whole.");
                    }
                }
                finally
                {
                    runs.Give(name, taken);
                    taken.Dispose();
                }

                return Results.Json(new { ended = true }, JsonSerializerOptions.Web);
            }

            if (runs.Find(name) is { } busy)
            {
                try
                {
                    busy.Stop.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Given back meanwhile.
                }

                await busy.Done.Task.WaitAsync(ct);
            }
        }
    }

    /// <summary>
    /// The answer of a path-mode compile, in the order that keeps a compile's leftovers out of it:
    /// <c>answer/</c> made, the log written from the text the compiler read, each output it named
    /// moved there after its checks, the project deleted.
    /// </summary>
    private static async Task<(SurveyCompileResult? Result, int Dropped)> AnswerAsync(
        string directory, string project, string answer, SurveyCompileResult? result, SurveyCompilerOptions settings, ILogger logger)
    {
        var dropped = 0;
        Directory.CreateDirectory(answer);
        if (result is not null)
        {
            if (result.LogText.Length > 0)
            {
                await using var written = new FileStream(
                    Path.Combine(answer, SandboxedTherionRunner.LogFileName), FileMode.CreateNew, FileAccess.Write);
                await using var writer = new StreamWriter(written);
                await writer.WriteAsync(RelativeToProject(result.LogText, project));
            }

            var files = Path.Combine(answer, SurveyCompilerServiceProtocol.AnswerFilesFolder);
            Directory.CreateDirectory(files);
            var moved = new List<string>();
            foreach (var output in result.OutputFiles.Where(o => o != SandboxedTherionRunner.LogFileName).Distinct(StringComparer.Ordinal))
            {
                var (taken, refused) = MoveOutput(project, files, output, settings.OutputFileCap);
                if (taken > 0)
                {
                    moved.Add(output);
                }

                dropped += refused;
            }

            if (dropped > 0)
            {
                logger.LogWarning(
                    "{Count} of the outputs a compile named were not moved into its answer: a link, or behind one, not an ordinary file, a name outside the project, or too large",
                    dropped);
            }

            result = result with { OutputFiles = moved };
        }

        if (!UntrustedFiles.DeleteTree(project))
        {
            logger.LogWarning("A path-mode run's project could not be removed whole: {Run}", Path.GetFileName(directory));
        }

        return (result, dropped);
    }

    /// <summary>
    /// Moves one output the log named, by rename, from the project to <paramref name="files"/> at the
    /// same name, and answers how many files were moved and how many were not. A folder's ordinary
    /// files are moved one by one, as a tar-mode answer carries them. Nothing is moved that is a
    /// link or lies behind one, is not an ordinary file, has a name that is not a path inside the
    /// project, or is larger than one file may be.
    /// </summary>
    private static (int Moved, int Dropped) MoveOutput(string project, string files, string output, long cap)
    {
        if (SurveyProjectTar.SafeName(output) is not { } name || name != output)
        {
            return (0, 1);
        }

        var source = Path.Combine([project, .. name.Split('/')]);
        if (!UntrustedFiles.EntryExists(source))
        {
            return (0, 0);
        }

        if (UntrustedFiles.LinkOnTheWay(project, source))
        {
            return (0, 1);
        }

        if (!Directory.Exists(source))
        {
            return MoveFile(source, Path.Combine([files, .. name.Split('/')]), cap) ? (1, 0) : (0, 1);
        }

        var moved = 0;
        var dropped = 0;
        var pending = new Stack<string>([source]);
        while (pending.TryPop(out var folder))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                if (UntrustedFiles.IsLink(entry))
                {
                    dropped++;
                }
                else if (Directory.Exists(entry))
                {
                    pending.Push(entry);
                }
                else if (MoveFile(entry, Path.Combine(files, Path.GetRelativePath(project, entry)), cap))
                {
                    moved++;
                }
                else
                {
                    dropped++;
                }
            }
        }

        return (moved, dropped);
    }

    /// <summary>Moves an ordinary file within the volume, by rename; false, and nothing moved, for anything else.</summary>
    /// <remarks>
    /// By path, not by directory handle: what is checked here and then moved cannot change in between,
    /// because nothing that could change it runs. Only the compile's own processes can write its
    /// project (Landlock), and none of them is alive once the settling has returned — the launcher
    /// reported that it had no child left, or every other process of the container was killed and
    /// none was seen running afterwards, or the service has stopped itself before anything here ran.
    /// </remarks>
    private static bool MoveFile(string source, string destination, long cap)
    {
        using (var opened = UntrustedFiles.OpenRegularFile(source))
        {
            if (opened is null || opened.Length > cap)
            {
                return false;
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Move(source, destination);
        return true;
    }

    /// <summary>
    /// Whether the project holds more than <paramref name="maxBytes"/> or <paramref name="maxEntries"/>
    /// entries: a walk that follows no link and stops at the first excess.
    /// </summary>
    private static bool ProjectTooLarge(string project, long maxBytes, int maxEntries)
    {
        long bytes = 0;
        var entries = 0;
        var pending = new Stack<DirectoryInfo>([new DirectoryInfo(project)]);
        while (pending.TryPop(out var folder))
        {
            foreach (var entry in folder.EnumerateFileSystemInfos())
            {
                if (++entries > maxEntries)
                {
                    return true;
                }

                if (entry.LinkTarget is not null)
                {
                    continue;
                }

                if (entry is DirectoryInfo child)
                {
                    pending.Push(child);
                }
                else if (entry is FileInfo file && (bytes += file.Length) > maxBytes)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>The caller's time limit, held to the service's own and to at least ten seconds.</summary>
    private static TimeSpan TimeoutOf(HttpContext http, SurveyCompilerOptions settings)
    {
        var timeout = settings.Timeout;
        if (long.TryParse(http.Request.Query[SurveyCompilerServiceProtocol.TimeoutParameter], out var asked) && asked > 0)
        {
            timeout = TimeSpan.FromSeconds(Math.Min(timeout.TotalSeconds, Math.Max(10, asked)));
        }

        return timeout;
    }

    /// <summary>
    /// Writes a path-mode run's <c>progress.json</c> beside its project from the compiler's stages:
    /// each one that is further than the last, by rename, so the application never reads half of one.
    /// Every such stage is written at once — a survey can be read and calculated within the same
    /// second and then take minutes to draw, and a stage held back would be the one shown all that
    /// time — and a hundred steps of a percent are the most there can be.
    /// </summary>
    private sealed class ProgressFile(string directory, string run) : IProgress<SurveyCompileProgress>
    {
        private readonly Lock gate = new();
        private readonly Guid attempt = Guid.ParseExact(run, "N");
        private int furthest = -1;

        public void Report(SurveyCompileProgress value)
        {
            lock (gate)
            {
                var percent = Math.Clamp(value.Percent, 0, 100);
                if (percent <= furthest)
                {
                    return;
                }

                furthest = percent;
                var code = value.Code is { } c && StepProgressCodes.All.Contains(c) ? c : null;
                var file = new StepProgressFile(
                    StepContract.ProgressSchema, attempt, percent / 100.0, code, DateTimeOffset.UtcNow);
                try
                {
                    var part = Path.Combine(directory, StepContract.ProgressPartFile);
                    File.WriteAllText(part, StepContract.ToJson(file));
                    File.Move(part, Path.Combine(directory, StepContract.ProgressFile), overwrite: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // The run's directory went meanwhile, or a compile took its rights away; progress
                    // is a courtesy, and the reader of the compile's output must not stop over it.
                }
            }
        }
    }
}
