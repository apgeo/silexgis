// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;

namespace SilexGis.TherionService.Worker;

/// <summary>
/// A task this worker holds: its lease kept alive on a timer of its own whatever else goes on, its
/// step's log and progress carried along, and the one place where "it is not ours any more" is
/// decided.
/// </summary>
/// <remarks>
/// Once a task is taken away — a person stopped the build, the server took it back, nobody answered
/// for as long as the lease lasts — <see cref="Working"/> is cancelled and nothing more is sent for
/// it. A report would say nothing the server does not know, and race what it has already decided.
/// </remarks>
internal sealed class WorkerHeldTask : IAsyncDisposable
{
    private readonly WorkerClient client;
    private readonly WorkerLoopSettings settings;
    private readonly ILogger logger;
    private readonly TimeProvider clock;
    private readonly TimeSpan every;
    private readonly CancellationTokenSource taken = new();
    private readonly CancellationTokenSource working;
    private readonly CancellationTokenSource beating = new();
    private readonly CancellationTokenSource reporting = new();
    private readonly SemaphoreSlim one = new(1);
    private readonly LatestProgress progress = new();
    private Task beats = Task.CompletedTask;
    private long renewedAt;
    private TimeSpan lease;
    private volatile string phase = WorkerProtocol.PhaseFetching;
    private volatile bool reportSent;

    /// <param name="offer">The task.</param>
    /// <param name="askedAt">When the claim that brought it was sent: the lease is no younger than that.</param>
    /// <param name="client">The server.</param>
    /// <param name="settings">The loop's waits.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">Where a lease in danger is said.</param>
    /// <param name="stopping">The program was told to stop.</param>
    public WorkerHeldTask(
        WorkerTaskOffer offer, long askedAt, WorkerClient client, WorkerLoopSettings settings, TimeProvider clock, ILogger logger,
        CancellationToken stopping)
    {
        Offer = offer;
        Stopping = stopping;
        this.client = client;
        this.settings = settings;
        this.clock = clock;
        this.logger = logger;
        renewedAt = askedAt;
        lease = TimeSpan.FromSeconds(Math.Max(1, offer.LeaseSeconds));
        every = settings.HeartbeatEvery ?? TimeSpan.FromSeconds(Math.Max(1, offer.HeartbeatSeconds));
        working = CancellationTokenSource.CreateLinkedTokenSource(taken.Token, stopping);
    }

    public WorkerTaskOffer Offer { get; }

    /// <summary>The program was told to stop.</summary>
    public CancellationToken Stopping { get; }

    /// <summary>Cancelled when the task is taken away or the program is told to stop: work on the task ends.</summary>
    public CancellationToken Working => working.Token;

    /// <summary>Cancelled when the task is taken away: nothing more is sent for it.</summary>
    public CancellationToken Taken => taken.Token;

    public bool IsTaken => taken.IsCancellationRequested;

    /// <summary>What ends the program, when a sign of life met it: the token was refused.</summary>
    public WorkerEndException? End { get; private set; }

    /// <summary>The step's log.</summary>
    public WorkerStepLog Log { get; } = new();

    /// <summary>How far the step has got; the latest is what a sign of life carries.</summary>
    public IProgress<StepProgress> Progress => progress;

    /// <summary>How far the task has got, one of the protocol's phases.</summary>
    public string Phase
    {
        get => phase;
        set => phase = value;
    }

    /// <summary>Starts the signs of life.</summary>
    public void KeepAlive() => beats = Task.Run(BeatAsync);

    /// <summary>Ends the signs of life; none is under way when this returns.</summary>
    public async Task StopBeatingAsync()
    {
        await beating.CancelAsync();
        await beats;
    }

    /// <summary>The task is not this worker's any more.</summary>
    public void TakeAway(string why, WorkerEndException? end = null)
    {
        if (IsTaken)
        {
            return;
        }

        End ??= end;
        logger.LogWarning("Task {Task} was taken away: {Why}", Offer.Id, why);
        taken.Cancel();
    }

    /// <summary>
    /// Sends what is left of the log, in one more sign of life or as many as it takes; one is sent
    /// even when nothing is left, so that what follows starts on a fresh lease.
    /// </summary>
    /// <remarks>
    /// The step's runner writes its own lines when the step ends — why an input was refused, what was
    /// left out — which no timed sign of life carries any more: without this one the end of every log
    /// would be lost.
    /// </remarks>
    public async Task LastBeatAsync(CancellationToken ct)
    {
        do
        {
            await client.RetryAsync(
                async c =>
                {
                    try
                    {
                        await SendAsync(last: true, settings.HeartbeatTimeout, c);
                    }
                    catch (WorkerRefusedException e)
                    {
                        logger.LogWarning("The end of a step's log was not taken: {Reason}", e.Message);
                    }

                    return true;
                },
                "send the end of a step's log", ct);
            ct.ThrowIfCancellationRequested();
        }
        while (!Log.IsEmpty);
    }

    /// <summary>
    /// Says how the step ended. From here on a sign of life that is told the task is not held says
    /// only that the report arrived: the report's own answer decides.
    /// </summary>
    public async Task ReportAsync(WorkerComplete complete)
    {
        reportSent = true;
        // A program told to stop still finishes saying what is already done, for a moment.
        await using var stop = Stopping.Register(() => reporting.CancelAfter(settings.StopReport));
        using var either = CancellationTokenSource.CreateLinkedTokenSource(taken.Token, reporting.Token);
        try
        {
            await client.CompleteAsync(Offer, complete, either.Token);
        }
        catch (WorkerRefusedException)
        {
            reportSent = false;
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopBeatingAsync();
        working.Dispose();
        taken.Dispose();
        beating.Dispose();
        reporting.Dispose();
        one.Dispose();
    }

    private async Task BeatAsync()
    {
        var ct = beating.Token;
        var backoff = new WorkerBackoff(new WorkerClientSettings());
        var pause = every;
        try
        {
            while (!IsTaken)
            {
                var left = LeaseLeft();
                if (left > TimeSpan.Zero)
                {
                    await settings.HeartbeatPause(pause < left ? pause : left, ct);
                    left = LeaseLeft();
                }

                if (left <= TimeSpan.Zero)
                {
                    TakeAway("the server has not answered for as long as the task's lease lasts.");
                    return;
                }

                try
                {
                    await SendAsync(last: false, left < settings.HeartbeatTimeout ? left : settings.HeartbeatTimeout, ct);
                    pause = every;
                    backoff.Reset();
                }
                catch (WorkerUnreachableException e)
                {
                    var sooner = backoff.Next();
                    pause = sooner < every ? sooner : every;
                    logger.LogWarning("A sign of life for task {Task} was not answered: {Reason}", Offer.Id, e.Message);
                }
                catch (WorkerRefusedException e)
                {
                    logger.LogWarning("A sign of life for task {Task} was refused: {Reason}", Offer.Id, e.Message);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Told to stop beating, or the task was taken away meanwhile.
        }
        catch (WorkerTaskGoneException e)
        {
            if (reportSent)
            {
                // The report's answer is on its way, or its next try will be told the same.
                reporting.CancelAfter(lease);
                return;
            }

            TakeAway(e.Message);
        }
        catch (WorkerEndException e)
        {
            TakeAway(e.Message, e);
        }
    }

    /// <summary>One sign of life. They are sent one at a time, so that the log's pieces arrive in their order.</summary>
    private async Task SendAsync(bool last, TimeSpan within, CancellationToken ct)
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(taken.Token, ct);
        await one.WaitAsync(either.Token);
        try
        {
            either.Token.ThrowIfCancellationRequested();
            var piece = Log.Next();
            var sentAt = clock.GetTimestamp();
            WorkerHeartbeatAnswer answer;
            try
            {
                answer = await client.HeartbeatAsync(
                    Offer, new WorkerHeartbeat(WorkerProtocol.Version, phase, last ? null : Said(), piece), within, either.Token);
            }
            catch (WorkerRefusedException) when (piece is not null)
            {
                // Sent again it would be refused again, and every sign of life after it.
                Log.Acknowledge(piece);
                throw;
            }

            if (piece is not null)
            {
                Log.Acknowledge(piece);
            }

            if (answer.LeaseSeconds is > 0 and var seconds)
            {
                lease = TimeSpan.FromSeconds(seconds);
            }

            Interlocked.Exchange(ref renewedAt, sentAt);
            settings.Alive?.Invoke();
            if (answer.Action == WorkerProtocol.ActionCancel)
            {
                TakeAway("the build was stopped.");
            }
        }
        finally
        {
            one.Release();
        }
    }

    private WorkerProgress? Said() => phase switch
    {
        WorkerProtocol.PhaseFetching => new WorkerProgress(null, StepProgressCodes.WorkerFetching),
        WorkerProtocol.PhaseUploading => new WorkerProgress(null, StepProgressCodes.WorkerUploading),
        _ => progress.Latest is { } said && (said.Fraction is not null || StepProgressCodes.IsKnown(said.Code))
            ? new WorkerProgress(
                said.Fraction is { } fraction && double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : null,
                StepProgressCodes.IsKnown(said.Code) ? said.Code : null)
            : null,
    };

    private TimeSpan LeaseLeft() => lease - clock.GetElapsedTime(Interlocked.Read(ref renewedAt));

    /// <summary>Keeps the last thing said, at once: the runner's words are read by a timer, never waited for.</summary>
    private sealed class LatestProgress : IProgress<StepProgress>
    {
        private volatile StepProgress? latest;

        public StepProgress? Latest => latest;

        public void Report(StepProgress value) => latest = value;
    }
}
