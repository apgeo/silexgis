// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.TherionService.Worker;

/// <summary>The loop's waits and bounds, seconds in production and milliseconds in a test.</summary>
public sealed record WorkerLoopSettings
{
    /// <summary>How often a sign of life is sent; what each task says when not given.</summary>
    public TimeSpan? HeartbeatEvery { get; init; }

    /// <summary>How long a sign of life may go without an answer; never longer than what is left of the lease.</summary>
    public TimeSpan HeartbeatTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How the time between two signs of life is waited out.</summary>
    public Func<TimeSpan, CancellationToken, Task> HeartbeatPause { get; init; } = Task.Delay;

    /// <summary>How long to wait before a compiler that does not answer is asked again.</summary>
    public TimeSpan CompilerPause { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>One-shot: how long a compiler may take to answer before the program gives up. One started beside it needs a moment.</summary>
    public TimeSpan CompilerWait { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>The pause after a claim that was answered "nothing" at once, by a server that holds none open.</summary>
    public TimeSpan IdlePause { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>One-shot: how often a check-in or a claim that nobody answers is tried.</summary>
    public int OneShotTries { get; init; } = 4;

    /// <summary>The least a step asked to stop is given to end, when its runner's own stop takes less.</summary>
    public TimeSpan StopGrace { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How long a program told to stop may spend on telling the server so.</summary>
    public TimeSpan StopReport { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>The most a task's files may hold together; a task with more is refused.</summary>
    public long MaxInputBytes { get; init; } = long.MaxValue;

    /// <summary>Called whenever the server has answered: the program is alive and does its work.</summary>
    public Action? Alive { get; init; }
}

/// <summary>
/// The build worker: asks its server for a step to run, downloads what the step reads, runs it with
/// the runner the application itself would use, sends back what it wrote and says how it ended. One
/// task at a time.
/// </summary>
/// <remarks>
/// <para>
/// It decides nothing about a build. What a step's result is worth, whether its outputs are what it
/// says, what becomes of the build: the server judges all of it, as it judges a step it ran itself.
/// The result is therefore passed on as it is, whichever way the runner gave it — as an object, which
/// is how the survey compiler's runner gives every one, or as a file among the outputs.
/// </para>
/// <para>
/// What a step wrote is read as a hostile program's work, as the engine reads it: ordinary files
/// inside its own folder, reached through no link. A link among the outputs would otherwise make this
/// program upload a file of its own, and its token is one.
/// </para>
/// <para>
/// Nothing of a task stays here when it ends, however it ends, but for one: a step of which something
/// may still be running. Its folder is neither read nor removed until that cannot be any more.
/// </para>
/// </remarks>
public sealed class WorkerLoop(
    WorkerClient client,
    WorkerAnnouncer announcer,
    IWorkerCompiler compiler,
    WorkerTaskFolder folder,
    WorkerLoopSettings settings,
    ILogger<WorkerLoop> logger,
    TimeProvider? clock = null)
{
    private enum Ending
    {
        /// <summary>The step ran and says it succeeded.</summary>
        Succeeded,

        /// <summary>The step ran and failed, or could not be run; the server was told.</summary>
        Failed,

        /// <summary>The task was taken away.</summary>
        TakenAway,

        /// <summary>The program was told to stop, and gave the task back.</summary>
        GivenBack,
    }

    private readonly TimeProvider time = clock ?? TimeProvider.System;

    /// <summary>Checks in, then claims and runs tasks until told to stop. Answers what the program ends with.</summary>
    public async Task<int> RunAsync(CancellationToken stopping)
    {
        try
        {
            await SweepAsync(stopping);
            var hold = 0;
            var checkedIn = false;
            var swept = false;
            var backoff = new WorkerBackoff(new WorkerClientSettings());
            var away = false;
            while (true)
            {
                stopping.ThrowIfCancellationRequested();
                if (!await compiler.AnswersAsync(stopping))
                {
                    if (!away)
                    {
                        logger.LogWarning("The compiler does not answer, or cannot compile: no work is taken until it does");
                        away = true;
                    }

                    await Task.Delay(settings.CompilerPause, stopping);
                    continue;
                }

                if (away)
                {
                    logger.LogInformation("The compiler answers");
                    away = false;
                }

                if (!swept)
                {
                    // What was left where a compile service works can be cleared only by asking it.
                    await SweepAsync(stopping);
                    swept = true;
                }

                try
                {
                    if (!checkedIn)
                    {
                        hold = await CheckInAsync(once: false, int.MaxValue, stopping);
                        checkedIn = true;
                    }

                    var askedAt = time.GetTimestamp();
                    var offer = await client.ClaimAsync(Claim(once: false, hold), stopping);
                    settings.Alive?.Invoke();
                    backoff.Reset();
                    if (offer is not null)
                    {
                        await RunTaskAsync(offer, askedAt, stopping);
                        await SweepAsync(stopping);
                    }
                    else if (time.GetElapsedTime(askedAt) < settings.IdlePause)
                    {
                        await Task.Delay(settings.IdlePause, stopping);
                    }
                }
                catch (Exception e) when (e is WorkerUnreachableException or WorkerRefusedException)
                {
                    var pause = backoff.Next();
                    logger.LogWarning("No work could be asked for: {Reason} Trying again in {Seconds:0.#} seconds", e.Message, pause.TotalSeconds);
                    await Task.Delay(pause, stopping);
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            logger.LogInformation("Told to stop");
            return WorkerExitCodes.Ok;
        }
        catch (WorkerEndException e)
        {
            logger.LogError("The worker ends: {Reason}", e.Message);
            return e.ExitCode;
        }
    }

    /// <summary>
    /// Checks in, asks once for a task — a request the server may hold open for up to
    /// <paramref name="wait"/> — runs the one it is given and leaves. Answers what the program ends with.
    /// </summary>
    public async Task<int> RunOnceAsync(TimeSpan wait, CancellationToken stopping)
    {
        try
        {
            var asked = time.GetTimestamp();
            while (!await compiler.AnswersAsync(stopping))
            {
                if (time.GetElapsedTime(asked) >= settings.CompilerWait)
                {
                    logger.LogError("The compiler does not answer, or cannot compile: nothing is asked for");
                    return WorkerExitCodes.NotReady;
                }

                await Task.Delay(settings.CompilerPause, stopping);
            }

            await SweepAsync(stopping);
            await CheckInAsync(once: true, settings.OneShotTries, stopping);
            long askedAt = 0;
            var offer = await client.RetryAsync(
                c =>
                {
                    askedAt = time.GetTimestamp();
                    return client.ClaimAsync(Claim(once: true, (int)wait.TotalSeconds), c);
                },
                "ask for a task", stopping, settings.OneShotTries);
            settings.Alive?.Invoke();
            if (offer is null)
            {
                logger.LogInformation("There is nothing to do");
                return WorkerExitCodes.Ok;
            }

            var ending = await RunTaskAsync(offer, askedAt, stopping);
            await SweepAsync(CancellationToken.None);
            return ending switch
            {
                Ending.Failed => WorkerExitCodes.StepFailed,
                Ending.TakenAway => WorkerExitCodes.TaskTaken,
                _ => WorkerExitCodes.Ok,
            };
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            logger.LogInformation("Told to stop");
            return WorkerExitCodes.Ok;
        }
        catch (WorkerEndException e)
        {
            logger.LogError("The worker ends: {Reason}", e.Message);
            return e.ExitCode;
        }
        catch (Exception e) when (e is WorkerUnreachableException or WorkerRefusedException)
        {
            logger.LogError("No work could be asked for: {Reason}", e.Message);
            return WorkerExitCodes.Unreachable;
        }
    }

    private async Task<int> CheckInAsync(bool once, int tries, CancellationToken ct)
    {
        var answer = await client.HelloAsync(announcer.Announce(once), ct, tries);
        settings.Alive?.Invoke();
        logger.LogInformation("Checked in with {Server} as {Name}", answer.Server, answer.Worker.Name);
        foreach (var offer in answer.Offers.Where(o => !o.Offered))
        {
            logger.LogWarning(
                "The server offers this worker no {Capability} work: {Reason}", offer.Capability, WorkerWords.Of(offer.Reason));
        }

        return answer.ClaimHoldSeconds;
    }

    private WorkerClaim Claim(bool once, int waitSeconds)
    {
        var said = announcer.Announce(once);
        return new WorkerClaim(
            said.Protocol, said.Software, said.Capabilities, said.Steps, said.Runner,
            Math.Clamp(waitSeconds, 0, WorkerProtocol.MaxWaitSeconds), said.FreeDiskBytes, said.Once);
    }

    private async Task<Ending> RunTaskAsync(WorkerTaskOffer offer, long askedAt, CancellationToken stopping)
    {
        if (offer.TraceParent is { } trace)
        {
            logger.LogInformation("Task {Task}: {StepType}, trace {Trace}", offer.Id, offer.StepType, ActivityContext.Parse(trace, null).TraceId);
        }
        else
        {
            logger.LogInformation("Task {Task}: {StepType}", offer.Id, offer.StepType);
        }

        Ending ending;
        WorkerEndException? end;
        StepFolderPaths? folders = null;
        var step = new StepRun();
        await using (var held = new WorkerHeldTask(offer, askedAt, client, settings, time, logger, stopping))
        {
            held.KeepAlive();
            try
            {
                folders = folder.Make(offer.Id);
                ending = await WorkAsync(held, folders, step);
            }
            catch (WorkerTaskGoneException e)
            {
                held.TakeAway(e.Message);
                ending = Ending.TakenAway;
            }
            catch (WorkerEndException e)
            {
                held.TakeAway(e.Message, e);
                ending = Ending.TakenAway;
            }
            catch (Exception) when (held.IsTaken)
            {
                ending = Ending.TakenAway;
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                await GiveBackAsync(held, step);
                ending = Ending.GivenBack;
            }
            catch (Exception e)
            {
                logger.LogError(e, "Task {Task} could not be worked on", offer.Id);
                ending = await CrashedAsync(held);
            }

            await held.StopBeatingAsync();
            end = held.End;
        }

        if (folders is not null)
        {
            if (step.Unsettled)
            {
                folder.KeepUnsettled(folders);
            }
            else
            {
                folder.Remove(folders);
            }
        }

        logger.LogInformation("Task {Task} ended: {Ending}", offer.Id, ending);
        return end is null ? ending : throw end;
    }

    private async Task<Ending> WorkAsync(WorkerHeldTask held, StepFolderPaths folders, StepRun step)
    {
        var offer = held.Offer;
        var ct = held.Working;
        var text = offer.Request.GetRawText();
        if (StepContract.ParseRequest(text) is not { } request || request.Type != offer.StepType)
        {
            return await FailAsync(held, WorkerProtocol.FailRefused, PipelineFailureSentences.StepRefusedInput, "The task's request could not be read.");
        }

        if (announcer.TypeOf(offer.Capability, offer.StepType) is not { } type || announcer.RunnerFor(offer.Capability) is not { } runner)
        {
            return await FailAsync(
                held, WorkerProtocol.FailRefused, PipelineFailureSentences.CapabilityMissing, "This worker does not run steps of the task's type.");
        }

        // As the engine wrote it, through a temporary name.
        var requestFile = Path.Combine(folders.Control, StepContract.RequestFile);
        await File.WriteAllTextAsync(requestFile + ".part", text, ct);
        File.Move(requestFile + ".part", requestFile, overwrite: true);

        if (offer.Inputs.Aggregate(0m, (sum, i) => sum + i.Bytes) > settings.MaxInputBytes)
        {
            return await FailAsync(
                held, WorkerProtocol.FailRefused, PipelineFailureSentences.InputRefused, "The task's files are larger than this worker takes.");
        }

        foreach (var input in offer.Inputs)
        {
            if (InputPath(folders, input.Path) is not { } destination)
            {
                return await FailAsync(
                    held, WorkerProtocol.FailRefused, PipelineFailureSentences.InputRefused, "An input's path leaves the inputs folder.");
            }

            try
            {
                await client.DownloadAsync(offer, input, destination, ct);
            }
            catch (WorkerInputMismatchException e)
            {
                return await FailAsync(held, WorkerProtocol.FailCrashed, PipelineFailureSentences.ArtefactMismatch, e.Message);
            }
        }

        held.Phase = WorkerProtocol.PhaseRunning;
        // Never longer than either side allows. The runner holds its tool to this machine's setting
        // and does not read the request's limit; what it does not hold is held here.
        var limit = Math.Clamp(request.TimeoutSeconds, 1, announcer.TimeLimitOf(type));
        var invocation = new StepInvocation(request with { TimeoutSeconds = limit }, folders, held.Log, held.Progress);
        StepLaunchOutcome outcome;
        try
        {
            outcome = await RunStepAsync(held, runner, invocation, TimeSpan.FromSeconds(limit), step);
        }
        catch (StepTransientException e)
        {
            return await FailAsync(held, WorkerProtocol.FailTransient, e.Code, e.Message);
        }

        ct.ThrowIfCancellationRequested();
        if (step.Unsettled)
        {
            // Said and left alone: its folder may still be written, so nothing of it is read or sent.
            return await FailAsync(
                held, WorkerProtocol.FailUnsettled, PipelineFailureSentences.CompileUnsettled,
                "Not everything the step started could be confirmed ended.");
        }

        held.Phase = WorkerProtocol.PhaseUploading;
        await held.LastBeatAsync(ct);
        var result = await ResultOfAsync(outcome, folders, ct);
        var read = result is { } json ? StepContract.ParseResult(json.GetRawText()) : null;
        var sent = await UploadAsync(held, folders, read, ct);
        if (!held.Log.IsEmpty)
        {
            await held.LastBeatAsync(ct);
        }

        try
        {
            await held.ReportAsync(new WorkerComplete(
                WorkerProtocol.Version, outcome.ExitCode, outcome.TimedOut, Math.Clamp(outcome.WallSeconds, 0, 604800), result, ResourcesOf(outcome, folders)));
        }
        catch (WorkerRefusedException e)
        {
            return await FailAsync(
                held, WorkerProtocol.FailRefused, PipelineFailureSentences.ResultInvalid, "The server did not take the step's result: " + e.Message);
        }
        catch (OperationCanceledException) when (!held.IsTaken && !held.Stopping.IsCancellationRequested)
        {
            // Told that the task is not held, and never that the report arrived.
            return Ending.TakenAway;
        }

        return sent && outcome is { ExitCode: StepExitCodes.Ok, TimedOut: false } && read?.Status == StepContract.StatusOk
            ? Ending.Succeeded
            : Ending.Failed;
    }

    /// <summary>
    /// Runs the step to its end. When the task is taken away, the program is told to stop or the
    /// step's time runs out, the step is stopped and its end waited for: what becomes of its folder
    /// depends on whether it ended.
    /// </summary>
    private async Task<StepLaunchOutcome> RunStepAsync(
        WorkerHeldTask held, IStepRunner runner, StepInvocation invocation, TimeSpan limit, StepRun step)
    {
        using var abort = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource();
        using var interrupt = CancellationTokenSource.CreateLinkedTokenSource(held.Working, timeout.Token);
        held.Working.ThrowIfCancellationRequested();
        var execution = await runner.DispatchAsync(invocation, abort.Token);
        var completion = execution.Completion;
        var arming = ArmAsync(execution, timeout, limit);
        try
        {
            var outcome = await completion.WaitAsync(interrupt.Token);
            step.Unsettled = outcome.Unsettled;
            return outcome;
        }
        catch (OperationCanceledException) when (interrupt.IsCancellationRequested)
        {
            // Stopped below.
        }

        // The server is told at once, not after the step has ended: whoever stops this program may
        // not wait that long, and until it is told the build waits for the lease to run out.
        var giveBack = held.Stopping.IsCancellationRequested && !held.IsTaken ? GiveBackAsync(held, step) : Task.CompletedTask;
        try
        {
            await runner.CancelAsync(execution, CancellationToken.None);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "The step's runner could not be asked to stop");
        }

        var allowance = runner.StopAllowance > settings.StopGrace ? runner.StopAllowance : settings.StopGrace;
        if (!await EndedAsync(completion, allowance))
        {
            await abort.CancelAsync();
            await EndedAsync(completion, allowance);
        }

        step.Unsettled = !completion.IsCompleted || (completion.IsCompletedSuccessfully && completion.Result.Unsettled);
        await giveBack;
        held.Working.ThrowIfCancellationRequested();
        await arming;
        held.Log.Write(StepLogStreams.Engine, $"The step did not end within {limit.TotalMinutes:0.#} minutes and was stopped.\n");
        return new StepLaunchOutcome(StepExitCodes.TimedOut, TimedOut: true, null, runner.Name, null, limit.TotalSeconds);
    }

    /// <summary>The step's time starts when it has really begun, not while it waits for a turn at the compiler.</summary>
    private static async Task ArmAsync(StepExecution execution, CancellationTokenSource timeout, TimeSpan limit)
    {
        await Task.WhenAny(execution.Started, execution.Completion);
        if (!execution.Completion.IsCompleted)
        {
            try
            {
                timeout.CancelAfter(limit);
            }
            catch (ObjectDisposedException)
            {
                // Ended meanwhile.
            }
        }
    }

    /// <summary>Whether the step ended within <paramref name="most"/>, however it ended.</summary>
    private static async Task<bool> EndedAsync(Task completion, TimeSpan most)
    {
        try
        {
            await completion.WaitAsync(most);
        }
        catch (Exception)
        {
            // Not ended in time, or ended by throwing: told apart below.
        }

        return completion.IsCompleted;
    }

    /// <summary>
    /// The step's result as it is to be passed on: the object the runner handed back, or the text of
    /// <c>out/result.json</c>; null when there is neither. A file that is not a result a report can
    /// carry — a link, too large, not an object — goes as an empty one, which the server judges
    /// unreadable, as it would the file.
    /// </summary>
    private static async Task<JsonElement?> ResultOfAsync(StepLaunchOutcome outcome, StepFolderPaths folders, CancellationToken ct)
    {
        if (outcome.Result is { } handed)
        {
            return Element(StepContract.ToJson(handed));
        }

        var file = Path.Combine(folders.Output, StepContract.ResultFile);
        if (!UntrustedFiles.EntryExists(file))
        {
            return null;
        }

        var text = await UntrustedFiles.ReadHeadAsync(folders.Output, file, StepContract.MaxResultBytes + 1, ct);
        return text is not null && Encoding.UTF8.GetByteCount(text) <= StepContract.MaxResultBytes && Element(text) is { ValueKind: JsonValueKind.Object } read
            ? read
            : Element("{}");
    }

    /// <summary>What the runner measured, else what the step wrote of itself, as the engine takes them.</summary>
    private static JsonElement? ResourcesOf(StepLaunchOutcome outcome, StepFolderPaths folders) =>
        (outcome.Resources ?? StepFolders.ReadResources(folders)) is { } summary ? Element(StepContract.ToJson(summary)) : null;

    private static JsonElement? Element(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Uploads every file the result names, the largest last; answers whether all went. One that is
    /// not an ordinary file of the step's own, or that the server will not take, is left out and said
    /// in the step's log: the server then finds it missing, and fails the step as it would its own.
    /// </summary>
    private async Task<bool> UploadAsync(WorkerHeldTask held, StepFolderPaths folders, StepResult? result, CancellationToken ct)
    {
        var all = true;
        var files = new List<(string Path, string Full, long Length)>();
        foreach (var path in (result?.Outputs ?? []).Select(o => o.Path).Distinct(StringComparer.Ordinal))
        {
            using var file = OpenOutput(folders, path);
            if (file is null)
            {
                all = false;
                held.Log.Write(StepLogStreams.Engine, "An output the step names is not an ordinary file of its own, and was not sent.\n");
                continue;
            }

            files.Add((path, file.Name, file.Length));
        }

        foreach (var (path, _, _) in files.OrderBy(f => f.Length))
        {
            await using var file = OpenOutput(folders, path);
            if (file is null)
            {
                return false;
            }

            var sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
            try
            {
                await client.UploadAsync(held.Offer, path, file, sha256, ct);
            }
            catch (WorkerRefusedException e)
            {
                logger.LogWarning("The server did not take an output of task {Task}: {Reason}", held.Offer.Id, e.Message);
                held.Log.Write(StepLogStreams.Engine, $"The server did not take an output of the step ({e.Code ?? e.Status.ToString()}); no further one was sent.\n");
                return false;
            }
        }

        return all;
    }

    /// <summary>An output opened to be read: an ordinary file inside <c>out/</c>, reached through no link; null for anything else.</summary>
    private static FileStream? OpenOutput(StepFolderPaths folders, string path) =>
        StepFolders.OutputPath(folders.Output, path).Full is { } full
        && !StepContract.IsEngineFile(path)
        && UntrustedFiles.EntryExists(full)
        && !UntrustedFiles.LinkOnTheWay(Path.GetFullPath(folders.Output), full)
            ? UntrustedFiles.OpenRegularFile(full)
            : null;

    /// <summary>Where an input the task names goes: its path must be <c>in/&lt;port&gt;/…</c> and stay there.</summary>
    private static string? InputPath(StepFolderPaths folders, string path) =>
        path.StartsWith(StepContract.InputFolder + "/", StringComparison.Ordinal)
            ? StepFolders.OutputPath(folders.Input, path[(StepContract.InputFolder.Length + 1)..]).Full
            : null;

    /// <summary>Says the step could not be run, once the rest of its log is sent.</summary>
    private async Task<Ending> FailAsync(WorkerHeldTask held, string reason, string code, string message)
    {
        logger.LogWarning("Task {Task} is given up ({Reason}, {Code}): {Message}", held.Offer.Id, reason, code, message);
        await held.LastBeatAsync(held.Working);
        await client.FailAsync(held.Offer, Fail(reason, code, message), held.Working);
        return Ending.Failed;
    }

    /// <summary>This program went wrong: said without the exception's words, which may name what is this machine's own.</summary>
    private async Task<Ending> CrashedAsync(WorkerHeldTask held)
    {
        try
        {
            return await FailAsync(held, WorkerProtocol.FailCrashed, PipelineFailureSentences.Unexpected, "The worker's program failed while it ran the step.");
        }
        catch (Exception e)
        {
            // The lease runs out by itself.
            logger.LogWarning("Task {Task}: the failure could not be reported: {Reason}", held.Offer.Id, e.Message);
            return held.IsTaken ? Ending.TakenAway : Ending.Failed;
        }
    }

    /// <summary>
    /// The program is told to stop: the task goes back at once, so that the server offers the step
    /// again instead of waiting for the lease to run out. Tried for a moment only.
    /// </summary>
    private async Task GiveBackAsync(WorkerHeldTask held, StepRun step)
    {
        if (step.GivenBack)
        {
            return;
        }

        step.GivenBack = true;
        await held.StopBeatingAsync();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(held.Taken);
        deadline.CancelAfter(settings.StopReport);
        try
        {
            await held.LastBeatAsync(deadline.Token);
            await client.FailAsync(
                held.Offer, Fail(WorkerProtocol.FailTransient, PipelineFailureSentences.WorkerUnavailable, "The worker was told to stop."), deadline.Token);
        }
        catch (Exception e)
        {
            logger.LogWarning("Task {Task} could not be given back; its lease runs out by itself: {Reason}", held.Offer.Id, e.Message);
        }
    }

    private static WorkerFail Fail(string reason, string code, string message) => new(
        WorkerProtocol.Version, reason, StepContract.IsUsableErrorCode(code) ? code : null, message.Length <= 2000 ? message : message[..2000]);

    private async Task SweepAsync(CancellationToken ct)
    {
        try
        {
            await compiler.SweepAsync(await folder.SweepAsync(ct), ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "What earlier work left could not be cleared now; it is tried again after the next task");
        }
    }

    /// <summary>What is known of the step a task is about, for whoever clears up after it.</summary>
    private sealed class StepRun
    {
        /// <summary>Something of it may still run.</summary>
        public bool Unsettled { get; set; }

        /// <summary>The server was told that this program is stopping.</summary>
        public bool GivenBack { get; set; }
    }
}
