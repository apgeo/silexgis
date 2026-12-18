// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Surveys;
using Therion.Build;

namespace SilexGis.Infrastructure.Pipelines.Runners;

/// <summary>
/// Runs <c>therion.compile</c> steps with the installation's survey compiler: the commit's snapshot
/// unpacked, the build's configuration written around the repository's own, compiled, and what the
/// compiler wrote copied out as the step's outputs.
/// </summary>
/// <remarks>
/// <para>
/// The compile itself happens where the installation's compiler runs it — a sandbox on this
/// machine or a compile service of its own — and so does what the repository's configuration can
/// do. What comes back is the compiler's folder, and it is read as a hostile step's would be: only
/// the outputs the compiler's log says it wrote in full are taken, each of them, and every file under
/// an output that is a folder, must be an ordinary file reached through no link and inside the
/// outputs folder, within the step's limits; anything else fails the step with
/// <c>pipeline.output_refused</c> and nothing of it is kept.
/// </para>
/// <para>
/// How it ended is told as an exit code like any runner's: a repository that cannot be built as it
/// stands is refused (65), a compile Therion failed or that wrote nothing asked for fails (1), a
/// compile past the compiler's own deadline times out (124). A compiler that cannot be reached is
/// the runner's "not now": the queue tries the step again later.
/// </para>
/// </remarks>
public sealed class TherionCompileStepRunner(
    ISurveyCompiler compiler,
    IOptions<PipelineOptions> options,
    IOptions<SurveyCompilerOptions> compilerOptions,
    TimeProvider clock,
    ILogger<TherionCompileStepRunner> logger) : IStepRunner
{
    /// <summary>The tool name a compile's result reports beside the compiler's version.</summary>
    public const string ToolName = "therion";

    /// <summary>Where in <c>out/</c> the compiled outputs are written, below the outputs folder's own layout.</summary>
    public const string FilesFolder = "files";

    /// <summary>Where in <c>out/</c> the configuration that was compiled is written.</summary>
    public const string ConfigFolder = "config";

    /// <summary>The compiler's log in <c>out/</c>.</summary>
    public const string LogFile = "therion.log";

    private const int BufferSize = 81920;

    private readonly ConcurrentDictionary<Guid, (CancellationTokenSource Cancel, StepFolderPaths Folders)> running = new();

    public string Name => compiler is ServiceSurveyCompiler ? "therion-service" : "therion-local";

    public RunnerCapabilities Capabilities
    {
        get
        {
            // Confinement is the compiler's: a sandbox on this machine runs each compile in a
            // namespace of its own; a compile service is one container every build shares.
            var confined = compiler.IsAvailable && compiler.Confined;
            var settings = compilerOptions.Value;
            return new RunnerCapabilities(
                CancelStep: true,
                LiveLogs: false,
                NetworkIsolation: confined,
                ResourceLimits: confined,
                Confined: confined,
                PerJobIsolation: confined && compiler is LocalSurveyCompiler,
                ResourceMetrics: false,
                RunnerCapabilities.CopyInputs,
                options.Value.MaxRepositoryBytes,
                settings.MaxOutputBytes,
                compiler.IsAvailable ? compiler.Version : null);
        }
    }

    public bool Serves(string placement) => placement == StepPlacements.TherionWorker && compiler.IsAvailable;

    public Task<StepExecution> DispatchAsync(StepInvocation step, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!compiler.IsAvailable)
        {
            throw new StepTransientException(SurveyPipelineFailures.CompilerUnavailable, "This installation has no survey compiler.");
        }

        var request = step.Request;
        var cancel = new CancellationTokenSource();
        running[request.AttemptId] = (cancel, step.Folders);
        var completion = Task.Run(async () =>
        {
            try
            {
                return await RunAsync(step, cancel.Token, ct);
            }
            finally
            {
                running.TryRemove(request.AttemptId, out _);
                cancel.Dispose();
            }
        }, CancellationToken.None);
        return Task.FromResult(new StepExecution(request.AttemptId, completion));
    }

    public Task CancelAsync(StepExecution execution, CancellationToken ct)
    {
        if (running.TryGetValue(execution.AttemptId, out var attempt))
        {
            StepFolders.MarkCancelled(attempt.Folders);
            try
            {
                attempt.Cancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Ended meanwhile.
            }
        }

        return Task.CompletedTask;
    }

    private async Task<StepLaunchOutcome> RunAsync(StepInvocation step, CancellationToken cancelled, CancellationToken aborted)
    {
        var request = step.Request;
        var watch = Stopwatch.StartNew();
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancelled, aborted);
        var ct = both.Token;
        try
        {
            return await CompileAsync(step, watch, ct);
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested && !aborted.IsCancellationRequested)
        {
            return Outcome(StepExitCodes.Ok, false, Result(request, StepContract.StatusCancelled, null, [], null, null), watch);
        }
        catch (StepRefusal e)
        {
            step.Log.Write(StepLogStreams.Engine, e.Message + "\n");
            return Outcome(StepExitCodes.RefusedInput, false, Result(request, StepContract.StatusRefused, e.Code, [], null, null), watch);
        }
        catch (OutputRefusal e)
        {
            step.Log.Write(StepLogStreams.Engine, e.Message + "\n");
            return Outcome(1, false, Result(request, StepContract.StatusFailed, e.Code, [], null, null), watch);
        }
        catch (SurveyPipelineException e)
        {
            step.Log.Write(StepLogStreams.Engine, e.Message + "\n");
            return Outcome(StepExitCodes.RefusedInput, false, Result(request, StepContract.StatusRefused, e.Code, [], null, null), watch);
        }
        catch (Exception e) when (e is not (OperationCanceledException or StepTransientException))
        {
            logger.LogError(e, "The compile of run {RunId} failed unexpectedly", request.RunId);
            return Outcome(StepExitCodes.Crashed, false, null, watch);
        }
    }

    private async Task<StepLaunchOutcome> CompileAsync(StepInvocation step, Stopwatch watch, CancellationToken ct)
    {
        var request = step.Request;
        var parameters = CompileParameters.Read(request.Parameters)
            ?? throw new StepRefusal(PipelineFailureSentences.StepRefusedInput, "The compile's parameters could not be read.");
        var source = request.Inputs.SingleOrDefault(i => i.Port == "source")
            ?? throw new StepRefusal(PipelineFailureSentences.InputRefused, "The compile was given no snapshot.");

        Report(step, 0.02, "Unpacking the repository.");
        var project = Path.Combine(step.Folders.Root, StepContract.WorkFolder, "project");
        var settings = options.Value;
        RepositorySnapshotReading unpacked;
        await using (var stream = File.OpenRead(Path.Combine([step.Folders.Input, source.Port, .. source.Path.Split('/')])))
        {
            // The repository's own top-level scratch folder is left out: the sandbox makes that
            // folder the compiler's home, and a home the repository supplied would be read for
            // Therion's settings, the programs it runs among them.
            unpacked = await RepositorySnapshot.ExtractAsync(
                stream, project, settings.MaxRepositoryBytes, settings.MaxRepositoryFiles, ct, SandboxedTherionRunner.ScratchDirectoryName);
        }

        Report(step, 0.05, "Preparing the build.");
        var scaffold = RepositoryScaffold.Write(
            project, parameters.Thconfig, parameters.Exports, parameters.Scale, parameters.ScaleGiven, out var drawnAt);

        // The configuration is taken as written, before the compile: a file the repository inputs
        // can export over it, so what is in the folder afterwards is not what was compiled.
        var copier = new OutputCopier(project, step.Folders.Output, request.Limits);
        var configuration = await copier.CopyAsync(scaffold.ConfigFileName, "config", $"{ConfigFolder}/{RepositoryScaffold.ConfigFileName}", null, ct);

        Report(step, 0.1, "Compiling with Therion.");
        var timeout = compilerOptions.Value.Timeout;
        SurveyCompileResult compiled;
        try
        {
            compiled = await compiler.CompileAsync(
                new SurveyCompileRequest(project, scaffold.ConfigFileName, timeout),
                new Progress(step, clock),
                ct);
        }
        catch (TimeoutException)
        {
            step.Log.Write(StepLogStreams.Engine, $"Therion did not finish within {timeout.TotalMinutes:0.#} minutes and was stopped.\n");
            return Outcome(StepExitCodes.TimedOut, true, null, watch);
        }
        catch (SurveyCompilerUnavailableException e)
        {
            logger.LogWarning("The compile of run {RunId} could not reach the compiler: {Reason}", request.RunId, e.Message);
            throw new StepTransientException(SurveyPipelineFailures.CompilerUnavailable, "The survey compiler is not available at the moment.", e);
        }

        // Read after the compile: a compile service says its version when it is asked, and the
        // reuse key of what this compile made must carry the version that made it.
        var version = compiler.Version;
        if (!string.IsNullOrEmpty(compiled.LogText))
        {
            step.Log.Write(StepLogStreams.Tool, compiled.LogText);
        }

        var log = TherionLogParser.LooksLikeTherionLog(SandboxedTherionRunner.LogFileName, compiled.LogText)
            ? TherionLogParser.Parse(compiled.LogText)
            : null;
        var reconciled = OutputReconciler.Reconcile(scaffold.ExpectedOutputs.Select(o => o.RelativePath), log?.OutputFiles ?? [], project);
        var data = new Dictionary<string, object?>
        {
            ["asked"] = scaffold.ExpectedOutputs.Count,
            ["produced"] = reconciled.Produced,
            ["missing"] = reconciled.Missing,
            ["therionExitCode"] = compiled.ExitCode,
            ["linksSkipped"] = unpacked.LinksSkipped,
            ["scratchSkipped"] = unpacked.ScratchSkipped,
            ["scale"] = drawnAt,
        };
        var tool = version is null ? null : new StepTool(ToolName, version);

        var names = scaffold.ExpectedOutputs.ToLookup(o => o.RelativePath, o => o.Name, StringComparer.Ordinal);
        var modelProduced = reconciled.Produced.Any(p => names[p].Any(SurveyCompileOutcome.IsModel));
        switch (SurveyCompileOutcome.JudgeBuild(
            compiled.ExitCode, log is null || log.Outcome == TherionLogOutcome.Failed, reconciled.Produced.Count, modelProduced))
        {
            case SurveyCompileVerdict.CompilerFailed:
                step.Log.Write(StepLogStreams.Engine, log is null
                    ? "Therion stopped without writing its log.\n"
                    : $"Therion could not compile the survey ({log.Errors.Count()} errors).\n");
                return Outcome(1, false, Result(request, StepContract.StatusFailed, SurveyPipelineFailures.CompileFailed, [], tool, data), watch);
            case SurveyCompileVerdict.NothingProduced:
                step.Log.Write(StepLogStreams.Engine, "Therion compiled the survey but wrote none of the outputs asked for.\n");
                return Outcome(1, false, Result(request, StepContract.StatusFailed, SurveyPipelineFailures.OutputMissing, [], tool, data), watch);
            case SurveyCompileVerdict.ModelProduced:
                // The model is what the cave's survey is read from; a drawing Therion could not
                // make is recorded as missing by the import rather than costing the model too.
                var mapTooLarge = SurveyCompileOutcome.MapTooLarge(compiled.LogText);
                step.Log.Write(StepLogStreams.Engine, mapTooLarge
                    ? "Therion wrote the survey's model, then stopped: a map is too large for a PDF page at this scale. The model is kept; give a larger scale in the pipeline file to draw the map.\n"
                    : $"Therion wrote the survey's model, then stopped with an error ({log?.Errors.Count() ?? 0} errors). What it wrote is kept; the rest is missing.\n");
                data["warning"] = PipelinePlanner.OutputsMissingWarning;
                data["mapTooLarge"] = mapTooLarge;
                break;
        }

        Report(step, 0.9, "Collecting what Therion wrote.");
        var outputs = new List<StepResultOutput> { configuration };
        foreach (var produced in reconciled.Produced)
        {
            var name = names[produced].First();
            var outputId = parameters.OutputIds.TryGetValue(name, out var id) ? id : name;
            outputs.AddRange(await copier.CopyTreeAsync(produced, "outputs", FilesFolder, outputId, ct));
        }

        if (!string.IsNullOrEmpty(compiled.LogText))
        {
            outputs.Add(await copier.WriteAsync(LogFile, "log", compiled.LogText, ct));
        }

        return Outcome(StepExitCodes.Ok, false, Result(request, StepContract.StatusOk, null, outputs, tool, data), watch);
    }

    private void Report(StepInvocation step, double fraction, string message) =>
        step.Progress.Report(new StepProgress(step.Request.AttemptId, fraction, message, clock.GetUtcNow()));

    private StepLaunchOutcome Outcome(int exit, bool timedOut, StepResult? result, Stopwatch watch) =>
        new(exit, timedOut, result, Name, compiler.Version, watch.Elapsed.TotalSeconds);

    private static StepResult Result(
        StepRequest request, string status, string? code, IReadOnlyList<StepResultOutput> outputs, StepTool? tool, Dictionary<string, object?>? data) =>
        new(
            StepContract.ResultSchema,
            request.AttemptId,
            status,
            code,
            null,
            outputs,
            tool,
            data is null ? null : JsonSerializer.SerializeToElement(data, JsonSerializerOptions.Web));

    /// <summary>The compile's parameters, as its plan gives them.</summary>
    private sealed record CompileParameters(
        string Thconfig, int Scale, bool ScaleGiven, IReadOnlyList<string> Exports, IReadOnlyDictionary<string, string> OutputIds)
    {
        public static CompileParameters? Read(JsonElement parameters)
        {
            try
            {
                if (parameters.ValueKind != JsonValueKind.Object
                    || !parameters.TryGetProperty("thconfig", out var thconfig) || thconfig.GetString() is not { } path
                    || !parameters.TryGetProperty("scale", out var scale)
                    || !parameters.TryGetProperty("exports", out var exports) || exports.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                var ids = new Dictionary<string, string>(StringComparer.Ordinal);
                if (parameters.TryGetProperty("outputIds", out var named) && named.ValueKind == JsonValueKind.Object)
                {
                    foreach (var pair in named.EnumerateObject())
                    {
                        ids[pair.Name] = pair.Value.GetString() ?? pair.Name;
                    }
                }

                // A plan that does not say whether the scale was given for the build gave it.
                var given = !parameters.TryGetProperty("scaleGiven", out var stated) || stated.ValueKind != JsonValueKind.False;
                return new CompileParameters(path, scale.GetInt32(), given, [.. exports.EnumerateArray().Select(e => e.GetString()!)], ids);
            }
            catch (Exception e) when (e is InvalidOperationException or FormatException)
            {
                return null;
            }
        }
    }

    /// <summary>A refusal of what the step was given, with its code.</summary>
    private sealed class StepRefusal(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    /// <summary>What the compiler wrote, refused or too large to keep, with its code: the step fails and keeps nothing.</summary>
    private sealed class OutputRefusal(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    /// <summary>Passes the compiler's own progress on as the step's, within the compile's share of it.</summary>
    private sealed class Progress(StepInvocation step, TimeProvider clock) : IProgress<SurveyCompileProgress>
    {
        public void Report(SurveyCompileProgress value) =>
            step.Progress.Report(new StepProgress(
                step.Request.AttemptId, 0.1 + (0.8 * Math.Clamp(value.Percent, 0, 100) / 100.0), $"Compiling with Therion: {value.Stage}.", clock.GetUtcNow()));
    }

    /// <summary>
    /// Copies files out of the compiler's folder into <c>out/</c>, trusting nothing of what it finds:
    /// a path must stay inside the outputs folder, reach no link on its way and end at an ordinary
    /// file; the copies together stay within the step's limits, counted in the bytes copied, and a
    /// folder's walk within the step's count of files, every entry counted.
    /// </summary>
    private sealed class OutputCopier(string project, string outDirectory, StepLimits limits)
    {
        private readonly string projectRoot = Path.GetFullPath(project);
        private readonly string outputsRoot = Path.GetFullPath(Path.Combine(project, RepositoryScaffold.OutputDirectory));
        private long total;
        private int count;
        private int walked;

        /// <summary>One file of the project, by its path relative to the project, to <paramref name="target"/> in <c>out/</c>.</summary>
        public async Task<StepResultOutput> CopyAsync(string relative, string port, string target, string? outputId, CancellationToken ct)
        {
            var full = StepFolders.ResolveUnder(projectRoot, relative) ?? throw Refused("An output is outside the compiler's folder.");
            return await CopyFileAsync(full, projectRoot, port, target, outputId, ct);
        }

        /// <summary>
        /// One output the compiler wrote, a file or a folder of files, each to <c>out/&lt;folder&gt;/</c>
        /// at its path below the outputs folder.
        /// </summary>
        public async Task<IReadOnlyList<StepResultOutput>> CopyTreeAsync(string relative, string port, string folder, string outputId, CancellationToken ct)
        {
            var full = StepFolders.ResolveUnder(projectRoot, relative);
            if (full is null || !full.StartsWith(outputsRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw Refused("An output is outside the outputs folder.");
            }

            if (UntrustedFiles.LinkOnTheWay(projectRoot, full))
            {
                throw Refused("An output is a link, or lies behind one.");
            }

            if (!Directory.Exists(full))
            {
                return [await CopyFileAsync(full, outputsRoot, port, folder + "/" + Relative(outputsRoot, full), outputId, ct)];
            }

            var copied = new List<StepResultOutput>();
            var pending = new Stack<string>([full]);
            while (pending.TryPop(out var directory))
            {
                // Every entry counts against the step's files, folders too, and the walk stops at
                // the first past the limit: a folder of millions is never held, let alone sorted.
                var entries = new List<string>();
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    ct.ThrowIfCancellationRequested();
                    if (++walked > limits.MaxOutputFiles)
                    {
                        throw TooLarge();
                    }

                    entries.Add(entry);
                }

                entries.Sort(StringComparer.Ordinal);
                foreach (var entry in entries)
                {
                    if (UntrustedFiles.IsLink(entry))
                    {
                        throw Refused("An output folder holds a link.");
                    }

                    if (Directory.Exists(entry))
                    {
                        pending.Push(entry);
                        continue;
                    }

                    copied.Add(await CopyFileAsync(entry, outputsRoot, port, folder + "/" + Relative(outputsRoot, entry), outputId, ct));
                }
            }

            return copied;
        }

        /// <summary>Text the runner holds, written to <c>out/</c> as an output.</summary>
        public async Task<StepResultOutput> WriteAsync(string target, string port, string text, CancellationToken ct)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            Admit(bytes.LongLength);
            total += bytes.LongLength;
            var destination = Destination(target);
            await File.WriteAllBytesAsync(destination, bytes, ct);
            return new StepResultOutput(port, target, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.LongLength);
        }

        private async Task<StepResultOutput> CopyFileAsync(string full, string root, string port, string target, string? outputId, CancellationToken ct)
        {
            if (UntrustedFiles.LinkOnTheWay(root, full) || UntrustedFiles.LinkOnTheWay(projectRoot, full))
            {
                throw Refused("An output is a link, or lies behind one.");
            }

            if (PipelineDefinition.RelativePath(target) != target)
            {
                throw Refused("An output's name cannot be written as a path of the build.");
            }

            await using var source = UntrustedFiles.OpenRegularFile(full) ?? throw Refused("An output is not an ordinary file.");

            // The length at the open refuses early; the bound on the copy is what holds.
            Admit(source.Length);
            var bound = Math.Min(limits.MaxOutputFileBytes, limits.MaxOutputBytes - total);
            var destination = Destination(target);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var written = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true))
            {
                var buffer = new byte[BufferSize];
                long length = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct)) > 0)
                {
                    length += read;
                    if (length > bound)
                    {
                        throw TooLarge();
                    }

                    hash.AppendData(buffer, 0, read);
                    await written.WriteAsync(buffer.AsMemory(0, read), ct);
                }

                total += length;
                return new StepResultOutput(port, target, Convert.ToHexStringLower(hash.GetHashAndReset()), length, outputId);
            }
        }

        /// <summary>One more file of <paramref name="length"/> bytes, refused when it would take the step past a limit.</summary>
        private void Admit(long length)
        {
            count++;
            if (count > limits.MaxOutputFiles || length > limits.MaxOutputFileBytes || total + length > limits.MaxOutputBytes)
            {
                throw TooLarge();
            }
        }

        private string Destination(string target)
        {
            var destination = StepFolders.ResolveUnder(outDirectory, target) ?? throw Refused("An output's name leaves the outputs folder.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            return destination;
        }

        private static string Relative(string root, string full) =>
            Path.GetRelativePath(root, full).Replace(Path.DirectorySeparatorChar, '/');

        private static OutputRefusal Refused(string message) => new(PipelineFailureSentences.OutputRefused, message);

        private static OutputRefusal TooLarge() =>
            new(PipelineFailureSentences.OutputTooLarge, "What Therion wrote is larger than a build may keep.");
    }
}
