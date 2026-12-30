// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Geo;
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
/// <para>
/// A compile first takes a turn at the compiler (<see cref="CompileTurns"/>), and the step begins —
/// its time limit starts to run — only once it has one. A compile that waits longer than the
/// installation allows (<see cref="PipelineOptions.CompileQueueWait"/>) is not started: the compiler
/// was busy, and the queue tries the step again.
/// </para>
/// </remarks>
public sealed class TherionCompileStepRunner(
    ISurveyCompiler compiler,
    CompileTurns turns,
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

    /// <summary>What a compile stopped for writing more than a run may hold says ended it.</summary>
    public const string KilledByDisk = "disk";

    /// <summary>The compiler's log in <c>out/</c>.</summary>
    public const string LogFile = "therion.log";

    /// <summary>
    /// The member of a compile's result data that counts the lines of the repository's own
    /// <c>therion.ini</c> left out of the build; more than none is a note on the build.
    /// </summary>
    public const string IniLinesDroppedMember = PipelineRunNotes.IniLinesDroppedMember;

    private const int BufferSize = 81920;

    /// <summary>How long the compiler is given to confirm that a shared place is compiled in no longer.</summary>
    private static readonly TimeSpan ReleaseAllowance = TimeSpan.FromMinutes(2);

    /// <summary>What a stop is allowed beyond the sum of its own waits.</summary>
    private static readonly TimeSpan StopMargin = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<Guid, (CancellationTokenSource Cancel, StepFolderPaths Folders)> running = new();

    /// <summary>What an attempt keeps as its worker when a compile service compiled it.</summary>
    public const string ServiceName = "therion-service";

    /// <summary>What it keeps when this application compiled it itself.</summary>
    public const string LocalName = "therion-local";

    public string Name => compiler is ServiceSurveyCompiler ? ServiceName : LocalName;

    /// <summary>
    /// How long a stopped compile can take to end here: on this machine, the sandbox's whole stop
    /// sequence (<see cref="SandboxedTherionRunner.LongestStop"/>); through a compile service, the
    /// release of its shared place, which the step waits for on every way out. A margin is added for
    /// a machine under load.
    /// </summary>
    public TimeSpan StopAllowance =>
        (compiler is ServiceSurveyCompiler ? ReleaseAllowance : SandboxedTherionRunner.LongestStop) + StopMargin;

    public RunnerCapabilities Capabilities
    {
        get
        {
            // Confinement is the compiler's: a sandbox on this machine runs each compile in a
            // namespace of its own; a compile service is one container every build shares, whose
            // compiles are kept apart from each other only when it says so.
            var confined = compiler.IsAvailable && compiler.Confined;
            var settings = compilerOptions.Value;
            return new RunnerCapabilities(
                CancelStep: true,
                LiveLogs: false,
                NetworkIsolation: confined,
                ResourceLimits: confined,
                Confined: confined,
                PerJobIsolation: confined && compiler.IsolatesCompiles,
                ResourceMetrics: compiler.MeasuresResources,
                RunnerCapabilities.CopyInputs,
                options.Value.MaxRepositoryBytes,
                settings.MaxOutputBytes,
                compiler.IsAvailable ? compiler.Version : null,
                compiler.IsAvailable ? compiler.Environment : null);
        }
    }

    public bool Serves(string placement) => placement == StepPlacements.TherionWorker && compiler.IsAvailable;

    public async Task<StepExecution> DispatchAsync(StepInvocation step, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!compiler.IsAvailable)
        {
            throw new StepTransientException(SurveyPipelineFailures.CompilerUnavailable, "This installation has no survey compiler.");
        }

        // A compile service is taken as confined until it has said otherwise, so nothing is sent to
        // one that has not answered: it is asked now, and a step it cannot hold to its sandbox once
        // it has answered is refused as the engine refuses one before dispatch — on the queue's next
        // try, from the capabilities it now knows.
        if (compiler is ServiceSurveyCompiler { State: not SurveyCompilerServiceState.Answered } service)
        {
            await service.AskVersionAsync();
            if (service.State != SurveyCompilerServiceState.Answered)
            {
                throw new StepTransientException(SurveyPipelineFailures.CompilerUnavailable, "The survey compiler service has not answered.");
            }

            if (SandboxRequirements.Unmet(step.Request.Sandbox, Capabilities).Count > 0)
            {
                throw new StepTransientException(
                    PipelineFailureSentences.RequirementRefused, "The survey compiler service does not confine its compiles as the step asks.");
            }
        }

        var request = step.Request;
        var cancel = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        running[request.AttemptId] = (cancel, step.Folders);
        var completion = Task.Run(async () =>
        {
            try
            {
                return await RunAsync(step, started, cancel.Token, ct);
            }
            finally
            {
                running.TryRemove(request.AttemptId, out _);
                cancel.Dispose();
            }
        }, CancellationToken.None);
        return new StepExecution(request.AttemptId, completion, started.Task);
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

    private async Task<StepLaunchOutcome> RunAsync(
        StepInvocation step, TaskCompletionSource started, CancellationToken cancelled, CancellationToken aborted)
    {
        var request = step.Request;
        var watch = Stopwatch.StartNew();
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancelled, aborted);
        var ct = both.Token;
        try
        {
            // The turn is taken before anything else, and the step's clock — this one and the
            // engine's — starts once it is held. A stop while waiting is a stop like any other.
            ReportStage(step, 0, StepProgressCodes.CompileWaiting);
            var wait = options.Value.EffectiveCompileQueueWait;
            using var turn = await turns.WaitAsync(wait, ct)
                ?? throw new StepTransientException(
                    PipelineFailureSentences.CompilerBusy,
                    $"No turn at the compiler came within {wait.TotalMinutes:0.#} minutes.");
            watch.Restart();
            started.TrySetResult();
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

        // Where the compiler wants the project made, so it need not be sent (a compile service's
        // shared directory), or the attempt's own work folder. Once the compile is asked for,
        // nothing under a shared place is read, walked or deleted here: what the compile made is
        // read from where the compiler put it out of the compile's reach, and the place is given
        // back, and removed only once the compiler confirms nothing of the compile runs there.
        var place = compiler.ProjectPlaceFor(request.AttemptId);
        try
        {
            return await CompileInAsync(step, parameters, source, place, watch, ct);
        }
        finally
        {
            if (place is not null)
            {
                await ReleaseAsync(request, place);
            }
        }
    }

    /// <summary>
    /// Gives a shared place back: asks the compiler to confirm that nothing of the compile runs there
    /// and its project is gone, and only then removes the run's directory, which by then holds only
    /// what the compiler wrote. Unconfirmed, nothing there is deleted or walked; the stale sweep asks
    /// again later.
    /// </summary>
    private async Task ReleaseAsync(StepRequest request, string place)
    {
        // A token of its own: the step's may be cancelled, and the release is owed on every way out.
        using var deadline = new CancellationTokenSource(ReleaseAllowance);
        bool released;
        try
        {
            released = await compiler.ReleaseProjectPlaceAsync(request.AttemptId, deadline.Token);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            logger.LogWarning(e, "The compile of run {RunId} could not give its shared place back", request.RunId);
            released = false;
        }

        if (!released)
        {
            logger.LogWarning(
                "The compile of run {RunId} left its shared place: the compiler did not confirm it ended there; it is removed later", request.RunId);
            return;
        }

        // The compile's account owns the run's directory and the ones above it on the shared volume,
        // and Landlock does not fence a change of mode: their owner's rights are given back first.
        var run = Path.GetDirectoryName(place)!;
        UntrustedFiles.RestoreOwnerRights(Path.GetDirectoryName(Path.GetDirectoryName(run)!)!, run);
        if (!UntrustedFiles.DeleteTree(run))
        {
            logger.LogWarning("The compile of run {RunId}: its shared place could not be removed whole", request.RunId);
        }
    }

    private async Task<StepLaunchOutcome> CompileInAsync(
        StepInvocation step, CompileParameters parameters, StepRequestInput source, string? place, Stopwatch watch, CancellationToken ct)
    {
        var request = step.Request;
        Report(step, 0.02, "Unpacking the repository.");
        var project = place ?? Path.Combine(step.Folders.Root, StepContract.WorkFolder, "project");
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
            project, parameters.Thconfig, parameters.Exports, parameters.Scale, parameters.ScaleGiven, parameters.OwnExports, out var drawnAt);

        // Therion writes a shapefile export into a folder and leaves what lies there: shapefiles the
        // repository committed in that folder would be taken for this compile's.
        foreach (var take in parameters.Take.Where(t => IsShapefile(t.Path)))
        {
            RemoveShapefiles(project, take.Path);
        }

        // The configuration is taken as written, before the compile: a file the repository inputs
        // can export over it, so what is in the folder afterwards is not what was compiled.
        var copier = new OutputCopier(project, step.Folders.Output, request.Limits);
        var configuration = await copier.CopyAsync(scaffold.ConfigFileName, "config", $"{ConfigFolder}/{RepositoryScaffold.ConfigFileName}", null, ct);

        Report(step, 0.1, "Compiling with Therion.");
        var timeout = compilerOptions.Value.Timeout;
        // The engine always gives the time; a request written by hand without one gets the floor,
        // never this machine's clock.
        var epoch = request.SourceDateEpoch ?? CompileEpoch.Floor;
        SurveyCompileResult compiled;
        try
        {
            // Alone when no other compile can hold a turn beside this one, and nothing an unsettled
            // one left may still run: only then may what the compiler counts for its whole
            // container — the kernel's kills for want of memory — be read as this compile's.
            compiled = await compiler.CompileAsync(
                new SurveyCompileRequest(project, scaffold.ConfigFileName, timeout, epoch, RunsAlone: turns.RunsAlone),
                new Progress(step, clock),
                ct);
        }
        catch (TimeoutException e)
        {
            // What the launcher measured until the compile was stopped stays with the step — its
            // processor time and peak memory are what tells a survey that is slow from one stuck —
            // and says what ended it, whatever the launcher had named: the step's time ran out.
            step.Log.Write(StepLogStreams.Engine, $"Therion did not finish within {timeout.TotalMinutes:0.#} minutes and was stopped.\n");
            var measured = (e as SurveyCompileTimeoutException)?.Resources;
            return Outcome(
                StepExitCodes.TimedOut, true, null, watch, measured is null ? null : measured with { KilledBy = StepResourceSummary.KilledByTimeout });
        }
        catch (SurveyCompileRunTooLargeException e)
        {
            // The disk ended it, not Therion: the step fails as having written too much.
            step.Log.Write(StepLogStreams.Engine, e.Message + "\n");
            var stopped = new Dictionary<string, object?> { ["killedBy"] = KilledByDisk, ["sourceDateEpoch"] = epoch };
            return Outcome(
                1,
                false,
                Result(request, StepContract.StatusFailed, PipelineFailureSentences.OutputTooLarge, [], null, stopped),
                watch,
                StepResourceSummary.Empty(StepResourceSummary.SourceRunner) with { KilledBy = StepResourceSummary.KilledByDisk });
        }
        catch (SurveyCompileUnsettledException e)
        {
            // Something the compile started may still run in the project: nothing of it is read, and
            // the engine leaves the attempt's folder as it is rather than walking and deleting it.
            // The turn goes back as the step ends, and the compiles after it are told they may not
            // be running alone.
            turns.MarkUnsettled();
            step.Log.Write(StepLogStreams.Engine, e.Message + "\n");
            logger.LogWarning("The compile of run {RunId} ended unsettled: {Reason}", request.RunId, e.Message);
            return Outcome(
                1,
                false,
                Result(request, StepContract.StatusFailed, PipelineFailureSentences.CompileUnsettled, [], null, null),
                watch,
                unsettled: true);
        }
        catch (SurveyCompilerUnavailableException e)
        {
            logger.LogWarning("The compile of run {RunId} could not reach the compiler: {Reason}", request.RunId, e.Message);
            throw new StepTransientException(SurveyPipelineFailures.CompilerUnavailable, "The survey compiler is not available at the moment.", e);
        }

        // Read after the compile: a compile service says its version when it is asked, and the
        // reuse key of what this compile made must carry the version that made it.
        var version = compiler.Version;
        var environment = compiler.Environment;
        if (compiled.IniLinesDropped > 0)
        {
            step.Log.Write(StepLogStreams.Engine, string.Create(
                CultureInfo.InvariantCulture,
                $"{compiled.IniLinesDropped} line(s) of the repository's {TherionIni.FileName} were left out of the build: only its settings for text, fonts, units and languages are kept, never one that names a program, and font files only when they are named plainly inside the repository.\n"));
        }

        if (!string.IsNullOrEmpty(compiled.LogText))
        {
            step.Log.Write(StepLogStreams.Tool, compiled.LogText);
        }

        var log = TherionLogParser.LooksLikeTherionLog(SandboxedTherionRunner.LogFileName, compiled.LogText)
            ? TherionLogParser.Parse(compiled.LogText)
            : null;
        // Where the outputs are: the project, or the folder the compiler moved them into. There an
        // output counts as produced only when the compiler moved it; a file of the repository lying
        // at an output's name that the compile did not write is not one.
        var outputs = compiled.OutputRoot ?? project;
        var logged = log?.OutputFiles ?? [];
        if (compiled.OutputRoot is not null)
        {
            var moved = compiled.OutputFiles.Select(NormalOutputName).ToHashSet(StringComparer.Ordinal);
            logged = [.. logged.Where(f => moved.Contains(NormalOutputName(f.Path)))];
        }

        var reconciled = OutputReconciler.Reconcile(scaffold.ExpectedOutputs.Select(o => o.RelativePath), logged, project);

        // A file the configuration's own exports write is taken only when Therion's log says this
        // compile finished writing it: a file of that name committed to the repository, or left by
        // an export that failed half-way, is not this build's.
        var takenWritten = OutputReconciler.Reconcile(parameters.Take.Select(t => t.Path), logged, project).Produced
            .ToHashSet(StringComparer.Ordinal);
        var taken = parameters.Take.Where(t => takenWritten.Contains(t.Path)).ToList();
        var takenMissing = parameters.Take.Where(t => !takenWritten.Contains(t.Path)).Select(t => t.Id).ToList();
        var data = new Dictionary<string, object?>
        {
            ["asked"] = scaffold.ExpectedOutputs.Count,
            ["produced"] = reconciled.Produced,
            ["missing"] = reconciled.Missing,
            ["taken"] = taken.Select(t => t.Id).ToList(),
            ["takenMissing"] = takenMissing,
            ["therionExitCode"] = compiled.ExitCode,
            ["linksSkipped"] = unpacked.LinksSkipped,
            ["scratchSkipped"] = unpacked.ScratchSkipped,
            ["scale"] = drawnAt,
            ["sourceDateEpoch"] = epoch,
            [IniLinesDroppedMember] = compiled.IniLinesDropped,
        };
        var tool = version is null ? null : new StepTool(ToolName, version, environment);

        var names = scaffold.ExpectedOutputs.ToLookup(o => o.RelativePath, o => o.Name, StringComparer.Ordinal);
        var modelProduced = reconciled.Produced.Any(p => names[p].Any(SurveyCompileOutcome.IsModel));
        var verdict = SurveyCompileOutcome.JudgeBuild(
            compiled.ExitCode, log is null || log.Outcome == TherionLogOutcome.Failed, reconciled.Produced.Count + taken.Count, modelProduced);
        switch (verdict)
        {
            case SurveyCompileVerdict.CompilerFailed:
                step.Log.Write(StepLogStreams.Engine, log is null
                    ? "Therion stopped without writing its log.\n"
                    : $"Therion could not compile the survey ({log.Errors.Count()} errors).\n");
                return Outcome(1, false, Result(request, StepContract.StatusFailed, SurveyPipelineFailures.CompileFailed, [], tool, data), watch, compiled.Resources);
            case SurveyCompileVerdict.NothingProduced:
                step.Log.Write(StepLogStreams.Engine, "Therion compiled the survey but wrote none of the outputs asked for.\n");
                return Outcome(1, false, Result(request, StepContract.StatusFailed, SurveyPipelineFailures.OutputMissing, [], tool, data), watch, compiled.Resources);
            case SurveyCompileVerdict.ModelProduced:
                // The model is what the cave's survey is read from; a drawing Therion could not
                // make is recorded as missing by the import rather than costing the model too.
                // Only a drawing the build asked for is drawn at the build's scale: one of the
                // configuration's own that is too large is not cured by another.
                var extent = SurveyUploadImport.ExtentOf(log);
                var mapTooLarge = reconciled.Missing.Any(IsDrawing)
                    && SurveyCompileOutcome.MapTooLarge(compiled.LogText, extent is null ? null : TrialScales.PageLongestM(extent, drawnAt));
                var maximal = mapTooLarge ? SurveyCompileOutcome.MaximalScale(compiled.LogText) : null;
                step.Log.Write(StepLogStreams.Engine, TrialScales.RulesOutEveryScale(maximal)
                    ? "Therion wrote the survey's model, then stopped: a map is too large for a PDF page, and by Therion's own limit it fits none at any scale a build draws at. The model is kept; look for a part of the survey or of a drawing that lies very far from the rest.\n"
                    : mapTooLarge
                    ? "Therion wrote the survey's model, then stopped: a map is too large for a PDF page at this scale. The model is kept; give a larger scale in the pipeline file to draw the map.\n"
                    : $"Therion wrote the survey's model, then stopped with an error ({log?.Errors.Count() ?? 0} errors). What it wrote is kept; the rest is missing.\n");
                data["warning"] = PipelinePlanner.OutputsMissingWarning;
                data[TrialScales.MapTooLargeMember] = mapTooLarge;
                if (mapTooLarge)
                {
                    // What a smaller scale to try is reckoned from: the survey's extent as Therion
                    // measured it, and the largest scale it said the map fits at, when it said one.
                    // Figures only — no station's name or position.
                    if (extent is not null)
                    {
                        data[TrialScales.ExtentMember] = TrialScales.ExtentData(extent);
                    }

                    if (maximal is { } largest)
                    {
                        data[TrialScales.MaximalScaleMember] = largest;
                    }
                }

                break;
        }

        // Therion ends well when it passes over an export it has nothing to make of, and says so
        // only in its log: what is not there is said on the build whichever way the compile ended.
        var missingWarning = verdict == SurveyCompileVerdict.ModelProduced
            ? PipelinePlanner.OutputsMissingWarning
            : PipelinePlanner.OutputsSkippedWarning;
        if (reconciled.Missing.Count > 0)
        {
            data["warning"] = missingWarning;
            if (verdict != SurveyCompileVerdict.ModelProduced)
            {
                step.Log.Write(StepLogStreams.Engine, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Therion finished but did not write {reconciled.Missing.Count} of the outputs asked for; its log says why.\n"));
            }
        }

        Report(step, 0.9, "Collecting what Therion wrote.");
        var collected = new List<StepResultOutput> { configuration };
        var collector = copier.Over(outputs);
        foreach (var produced in reconciled.Produced)
        {
            var name = names[produced].First();
            var outputId = parameters.OutputIds.TryGetValue(name, out var id) ? id : name;
            if (name == ShapefileExport)
            {
                if (await collector.BundleAsync(produced, "outputs", $"{FilesFolder}/{NormalOutputName(produced).Split('/')[^1]}.zip", outputId, ct) is { } bundle)
                {
                    collected.Add(bundle);
                }

                continue;
            }

            collected.AddRange(await collector.CopyTreeAsync(produced, "outputs", FilesFolder, outputId, ct));
        }

        foreach (var take in taken)
        {
            var fileName = take.Path[(take.Path.LastIndexOf('/') + 1)..];
            var copiedOutput = IsShapefile(take.Path)
                ? await collector.BundleAsync(take.Path, "outputs", $"{FilesFolder}/{take.Id}/{fileName}.zip", take.Id, ct)
                : await collector.CopyTakenAsync(take.Path, "outputs", $"{FilesFolder}/{take.Id}/{fileName}", take.Id, ct);
            if (copiedOutput is { } copied)
            {
                collected.Add(copied);
            }
            else
            {
                takenMissing.Add(take.Id);
            }
        }

        if (takenMissing.Count > 0)
        {
            step.Log.Write(StepLogStreams.Engine, string.Create(
                CultureInfo.InvariantCulture,
                $"{takenMissing.Count} file(s) the configuration's own exports were to write are not there; they are missing from this build.\n"));
            data["warning"] = missingWarning;
        }

        if (!string.IsNullOrEmpty(compiled.LogText))
        {
            collected.Add(await collector.WriteAsync(LogFile, "log", compiled.LogText, ct));
        }

        return Outcome(StepExitCodes.Ok, false, Result(request, StepContract.StatusOk, null, collected, tool, data), watch, compiled.Resources);
    }

    /// <summary>The catalogue's export that Therion writes as a folder of shapefiles.</summary>
    private const string ShapefileExport = "shp";

    /// <summary>
    /// Whether a file to take is a shapefile export: Therion makes a folder of the name the export
    /// gives — <c>-o gis/plan.shp</c> is the folder <c>gis/plan.shp</c> — and writes the shapefiles in it.
    /// </summary>
    private static bool IsShapefile(string path) =>
        path.EndsWith(ShapefileSet.ShapeExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Removes the shapefiles' files lying in the project's folder <paramref name="relative"/>, reaching through no link.</summary>
    private static void RemoveShapefiles(string project, string relative)
    {
        var root = Path.GetFullPath(project);
        if (StepFolders.ResolveUnder(root, relative) is not { } folder
            || UntrustedFiles.LinkOnTheWay(root, folder)
            || !Directory.Exists(folder))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(folder).Where(f => ShapefileSet.IsPart(Path.GetFileName(f))).ToList())
        {
            File.Delete(file);
        }
    }

    private static bool IsDrawing(string path) =>
        path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);

    /// <summary>An output's name as the log and the compiler may each write it: forward slashes, no leading <c>./</c>.</summary>
    private static string NormalOutputName(string name)
    {
        var normal = name.Trim().Replace('\\', '/');
        while (normal.StartsWith("./", StringComparison.Ordinal))
        {
            normal = normal[2..];
        }

        return normal;
    }

    private void Report(StepInvocation step, double fraction, string message) =>
        step.Progress.Report(new StepProgress(step.Request.AttemptId, fraction, message, clock.GetUtcNow()));

    /// <summary>A stage of the closed list: its code, and its English words as the message.</summary>
    private void ReportStage(StepInvocation step, double? fraction, string code) =>
        step.Progress.Report(new StepProgress(step.Request.AttemptId, fraction, StepProgressCodes.Words(code), clock.GetUtcNow(), code));

    private StepLaunchOutcome Outcome(
        int exit, bool timedOut, StepResult? result, Stopwatch watch, StepResourceSummary? resources = null, bool unsettled = false) =>
        new(exit, timedOut, result, Name, compiler.Version, watch.Elapsed.TotalSeconds, resources, unsettled);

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

    /// <summary>A file the configuration's own exports write, taken as the output <paramref name="Id"/>.</summary>
    private sealed record TakenFile(string Id, string Path);

    /// <summary>The compile's parameters, as its plan gives them.</summary>
    private sealed record CompileParameters(
        string Thconfig,
        int Scale,
        bool ScaleGiven,
        IReadOnlyList<string> Exports,
        IReadOnlyDictionary<string, string> OutputIds,
        bool OwnExports,
        IReadOnlyList<TakenFile> Take)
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
                var ownExports = parameters.TryGetProperty("ownExports", out var own) && own.ValueKind == JsonValueKind.True;

                // A path to take is a path of the repository in normal form, and an id a name a file
                // can be written under; anything else is not a plan's, and the parameters are refused.
                var take = new List<TakenFile>();
                if (parameters.TryGetProperty("take", out var taking) && taking.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in taking.EnumerateArray())
                    {
                        var takeId = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var takeName) ? takeName.GetString() : null;
                        var takePath = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("path", out var at) ? at.GetString() : null;
                        if (takeId is null || takePath is null || PipelineDefinition.RelativePath(takePath) != takePath
                            || takeId.Contains('/') || PipelineDefinition.RelativePath(takeId) != takeId)
                        {
                            return null;
                        }

                        take.Add(new TakenFile(takeId, takePath));
                    }
                }

                return new CompileParameters(
                    path, scale.GetInt32(), given, [.. exports.EnumerateArray().Select(e => e.GetString()!)], ids, ownExports, take);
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

    /// <summary>
    /// Passes the compiler's own progress on as the step's, within the compile's share of it. The
    /// figure never falls: a compile service says first that the project is with it and then what
    /// its compiler says, which starts from nothing.
    /// </summary>
    private sealed class Progress(StepInvocation step, TimeProvider clock) : IProgress<SurveyCompileProgress>
    {
        private readonly Lock gate = new();
        private int furthest;

        public void Report(SurveyCompileProgress value)
        {
            lock (gate)
            {
                furthest = Math.Max(furthest, Math.Clamp(value.Percent, 0, 100));
                step.Progress.Report(new StepProgress(
                    step.Request.AttemptId,
                    0.1 + (0.8 * furthest / 100.0),
                    StepProgressCodes.Words(value.Code) ?? $"Compiling with Therion: {value.Stage}.",
                    clock.GetUtcNow(),
                    value.Code));
            }
        }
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

        /// <summary>
        /// A copier over another folder laid out as the project — where a compiler moved the outputs
        /// — that goes on counting against the same limits as this one.
        /// </summary>
        public OutputCopier Over(string folder) =>
            string.Equals(Path.GetFullPath(folder), projectRoot, StringComparison.Ordinal)
                ? this
                : new OutputCopier(folder, outDirectory, limits) { total = total, count = count, walked = walked };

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

        /// <summary>
        /// A file of the project the configuration's own exports wrote, by its path relative to the
        /// project, to <paramref name="target"/> in <c>out/</c>; null when nothing is there. It may lie
        /// anywhere in the project, not only in the outputs folder, but must stay inside it, reach no
        /// link on its way and be an ordinary file.
        /// </summary>
        public async Task<StepResultOutput?> CopyTakenAsync(string relative, string port, string target, string outputId, CancellationToken ct)
        {
            var full = StepFolders.ResolveUnder(projectRoot, relative) ?? throw Refused("A file to take is outside the compiler's folder.");
            if (UntrustedFiles.LinkOnTheWay(projectRoot, full))
            {
                throw Refused("A file to take is a link, or lies behind one.");
            }

            return UntrustedFiles.EntryExists(full) ? await CopyFileAsync(full, projectRoot, port, target, outputId, ct) : null;
        }

        /// <summary>
        /// A folder of shapefiles Therion wrote, as one archive at <paramref name="target"/> in
        /// <c>out/</c>: only the shapefiles' own files, under their names, and null when there are
        /// none. The same files always make the same archive — sorted, and stamped with one fixed
        /// time — so an unchanged survey is told as unchanged. What a folder is refused for elsewhere
        /// refuses it here: a link, a file that is not ordinary, too many entries, too many bytes.
        /// </summary>
        public async Task<StepResultOutput?> BundleAsync(string relative, string port, string target, string outputId, CancellationToken ct)
        {
            var folder = StepFolders.ResolveUnder(projectRoot, relative) ?? throw Refused("An output is outside the compiler's folder.");
            if (UntrustedFiles.LinkOnTheWay(projectRoot, folder))
            {
                throw Refused("An output is a link, or lies behind one.");
            }

            if (!Directory.Exists(folder))
            {
                return null;
            }

            var parts = new List<string>();
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                ct.ThrowIfCancellationRequested();
                if (++walked > limits.MaxOutputFiles)
                {
                    throw TooLarge();
                }

                // What else lies in a folder of the repository's own is not the export's.
                if (ShapefileSet.IsPart(Path.GetFileName(entry)) && (UntrustedFiles.IsLink(entry) || !Directory.Exists(entry)))
                {
                    parts.Add(entry);
                }
            }

            if (parts.Count == 0)
            {
                return null;
            }

            if (parts.Count > ShapefileSet.MaxFiles)
            {
                throw TooLarge();
            }

            if (PipelineDefinition.RelativePath(target) != target || parts.Any(p => !ShapefileSet.IsPlainName(Path.GetFileName(p))))
            {
                throw Refused("An output's name cannot be written as a path of the build.");
            }

            var bound = Math.Min(limits.MaxOutputFileBytes, limits.MaxOutputBytes - total);
            var destination = Destination(target);
            long read = 0;
            await using (var written = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true))
            using (var archive = new ZipArchive(written, ZipArchiveMode.Create))
            {
                foreach (var part in parts.OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal))
                {
                    await using var source = UntrustedFiles.OpenRegularFile(part) ?? throw Refused("An output is not an ordinary file.");
                    var entry = archive.CreateEntry(Path.GetFileName(part), CompressionLevel.Optimal);
                    entry.LastWriteTime = BundleTime;
                    entry.ExternalAttributes = 0;
                    await using var content = entry.Open();
                    var buffer = new byte[BufferSize];
                    int count;
                    while ((count = await source.ReadAsync(buffer, ct)) > 0)
                    {
                        read += count;
                        if (read > bound)
                        {
                            throw TooLarge();
                        }

                        await content.WriteAsync(buffer.AsMemory(0, count), ct);
                    }
                }
            }

            await using var made = File.OpenRead(destination);
            Admit(made.Length);
            total += made.Length;
            return new StepResultOutput(port, target, Convert.ToHexStringLower(await SHA256.HashDataAsync(made, ct)), made.Length, outputId);
        }

        /// <summary>The time every file of an archive is stamped with: the earliest the format holds.</summary>
        private static readonly DateTimeOffset BundleTime = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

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
