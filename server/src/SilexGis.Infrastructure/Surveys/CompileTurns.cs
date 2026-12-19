// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Options;
using SilexGis.Infrastructure.Pipelines;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>
/// The turns at the compiler this application takes: how many compiles it starts at once, and the
/// queue of those waiting for one. Taken by every caller of the compiler before it hands a project
/// over, so a compile waits here — before its own clock starts — and never inside the compiler,
/// where the wait would be spent out of its deadline.
/// </summary>
/// <remarks>
/// <para>
/// The number is the setting held to what the compiler says it honours (<see cref="ISurveyCompiler.Slots"/>).
/// A compile service that clamped itself to one compile would otherwise still be sent two, and the
/// second would wait inside the service; local mode that does not keep compiles apart would run two
/// unconfined compiles side by side. In local mode this is the only bound there is; in service mode
/// the service keeps its own as the backstop for a second application process.
/// </para>
/// <para>
/// What the compiler honours can change while the application runs — a service says it with each
/// answer about its version — so the number is read whenever a turn is asked for or given back, and
/// by a waiter every little while, and this is a counter with a queue rather than a semaphore of a
/// fixed size: a lowered number takes effect as turns come back, a raised one lets waiters in.
/// Waiters are let in in the order they came.
/// </para>
/// <para>
/// A compile that ended unsettled — not everything it started could be confirmed ended — gives its
/// turn back like any other, since a turn kept for good would stop every compile after it. What it
/// left may still run, though, so from then on no compile is said to run alone (<see cref="RunsAlone"/>)
/// for as long as anything a compile started can live: the work directory's sweep period.
/// </para>
/// </remarks>
public sealed class CompileTurns(IOptions<SurveyCompilerOptions> options, ISurveyCompiler compiler, TimeProvider? clock = null)
{
    /// <summary>How often a waiter looks again at what the compiler honours, in case it was raised.</summary>
    internal static readonly TimeSpan Recheck = TimeSpan.FromSeconds(2);

    private readonly Lock gate = new();
    private readonly LinkedList<TaskCompletionSource<IDisposable>> waiters = [];
    private int inUse;

    /// <summary>How many compiles the application starts at once: the setting, held to 1–8 and to what the compiler honours.</summary>
    public int Capacity => Math.Min(Math.Clamp(options.Value.MaxConcurrentCompiles, 1, 8), Math.Max(compiler.Slots, 1));

    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private long unsettledUntil = long.MinValue;

    /// <summary>
    /// Whether a compile holding a turn is the only one in flight on the compiler, whatever else is
    /// asked meanwhile: only one turn is given at a time.
    /// </summary>
    public bool OneAtATime => Capacity == 1;

    /// <summary>
    /// Whether a compile holding a turn may be taken as the only thing of any compile's running on
    /// the compiler: one turn at a time, and no compile ended unsettled within the period what it
    /// left could still be running (<see cref="MarkUnsettled"/>). Only then may what the compiler
    /// counts for its whole container be read as this compile's.
    /// </summary>
    public bool RunsAlone => OneAtATime && time.GetUtcNow().UtcTicks >= Interlocked.Read(ref unsettledUntil);

    /// <summary>
    /// Says that a compile ended unsettled: what it left may still run beside the compiles after it,
    /// for as long as anything a compile started can live — the work directory's sweep period.
    /// </summary>
    public void MarkUnsettled()
    {
        var until = (time.GetUtcNow() + PipelineWork.StaleAfter((int)options.Value.Timeout.TotalSeconds)).UtcTicks;
        long seen;
        do
        {
            seen = Interlocked.Read(ref unsettledUntil);
            if (seen >= until)
            {
                return;
            }
        }
        while (Interlocked.CompareExchange(ref unsettledUntil, until, seen) != seen);
    }

    /// <summary>How many turns are taken now.</summary>
    public int InUse
    {
        get
        {
            lock (gate)
            {
                return inUse;
            }
        }
    }

    /// <summary>How many callers wait for a turn now.</summary>
    public int Waiting
    {
        get
        {
            lock (gate)
            {
                return waiters.Count;
            }
        }
    }

    /// <summary>A turn at once, or null when every turn is taken or somebody is already waiting for one.</summary>
    public IDisposable? TryTake()
    {
        lock (gate)
        {
            if (waiters.Count == 0 && inUse < Capacity)
            {
                inUse++;
                return new Turn(this);
            }

            return null;
        }
    }

    /// <summary>
    /// Waits for a turn; disposing what it answers gives the turn back. Throws
    /// <see cref="OperationCanceledException"/> with <paramref name="ct"/>, having taken no turn.
    /// </summary>
    public async Task<IDisposable> WaitAsync(CancellationToken ct)
    {
        TaskCompletionSource<IDisposable> waiter;
        LinkedListNode<TaskCompletionSource<IDisposable>> node;
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            if (waiters.Count == 0 && inUse < Capacity)
            {
                inUse++;
                return new Turn(this);
            }

            waiter = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
            node = waiters.AddLast(waiter);
        }

        // A waiter that is let in and cancelled at the same moment either was let in — its turn is
        // answered and the caller gives it back — or was taken out of the queue first; never both.
        await using var leaving = ct.Register(() =>
        {
            lock (gate)
            {
                if (node.List is null)
                {
                    return;
                }

                waiters.Remove(node);
                LetInLocked();
            }

            waiter.TrySetCanceled(ct);
        });

        while (true)
        {
            var settled = await Task.WhenAny(waiter.Task, Task.Delay(Recheck, CancellationToken.None));
            if (settled == waiter.Task)
            {
                return await waiter.Task;
            }

            lock (gate)
            {
                LetInLocked();
            }
        }
    }

    /// <summary>
    /// Waits for a turn for at most <paramref name="most"/>; null when it did not come in that time,
    /// with no turn taken. Throws <see cref="OperationCanceledException"/> with <paramref name="ct"/>.
    /// </summary>
    public async Task<IDisposable?> WaitAsync(TimeSpan most, CancellationToken ct)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bounded.CancelAfter(most);
        try
        {
            return await WaitAsync(bounded.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && bounded.IsCancellationRequested)
        {
            return null;
        }
    }

    private void GiveBack()
    {
        lock (gate)
        {
            inUse--;
            LetInLocked();
        }
    }

    /// <summary>Lets waiters in, first come first, while there are turns to give.</summary>
    private void LetInLocked()
    {
        while (waiters.First is { } first && inUse < Capacity)
        {
            waiters.RemoveFirst();
            inUse++;
            first.Value.TrySetResult(new Turn(this));
        }
    }

    /// <summary>One turn; given back once however often it is disposed.</summary>
    private sealed class Turn(CompileTurns turns) : IDisposable
    {
        private int given;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref given, 1) == 0)
            {
                turns.GiveBack();
            }
        }
    }
}
