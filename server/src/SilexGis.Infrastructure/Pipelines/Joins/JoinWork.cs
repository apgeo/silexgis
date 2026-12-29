// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Pipelines.Joins;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>
/// Reads surveys for joins, one at a time in the whole process, on a thread of its own with a stack
/// of a known size and a time limit.
/// </summary>
/// <remarks>
/// <para>
/// Not every step of a reading takes a sign to stop. At the limit the work is given up and told to
/// stop, and its thread ends when it gets to it. Until then it holds the one seat there is: however
/// long a hostile survey keeps a thread, it is one thread and the memory of one reading, and never one
/// more for each time somebody tries again. Work that finds the seat taken waits for as long as it
/// might itself have taken, and is then refused with a code that says so.
/// </para>
/// <para>
/// The stack is stated rather than taken as the system gives it, because how deep the files may be
/// nested was measured against it.
/// </para>
/// </remarks>
public sealed class JoinWork : IDisposable
{
    /// <summary>The stack the readers run on.</summary>
    public const int StackBytes = 16 * 1024 * 1024;

    private readonly SemaphoreSlim seat = new(1, 1);

    /// <summary>Whether no reading is under way, one that was given up and has not ended included.</summary>
    public bool IsFree => seat.CurrentCount > 0;

    /// <param name="work">The reading; it is given the sign to stop.</param>
    /// <param name="seated">Awaited when the seat is taken and before the reading begins; not when it is not to be had.</param>
    /// <param name="limit">How long the work may take, and how long it waits for the seat before.</param>
    /// <exception cref="JoinRefusal">
    /// Another reading has not ended (<see cref="JoinCodes.Busy"/>), the time is over
    /// (<see cref="JoinCodes.TimedOut"/>), or what <paramref name="work"/> threw.
    /// </exception>
    public async Task<T> RunAsync<T>(Func<CancellationToken, T> work, Func<Task> seated, TimeSpan limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(seated);
        if (!await seat.WaitAsync(limit, ct))
        {
            throw new JoinRefusal(JoinCodes.Busy);
        }

        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Not disposed here: the thread may still ask it after the wait for it was given up.
        var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var started = false;
        try
        {
            await seated();
            new Thread(() => Read(work, stop.Token, done), StackBytes) { IsBackground = true, Name = "survey join" }.Start();
            started = true;
        }
        finally
        {
            if (!started)
            {
                seat.Release();
            }
        }

        try
        {
            return await done.Task.WaitAsync(limit, ct);
        }
        catch (TimeoutException)
        {
            await stop.CancelAsync();
            throw new JoinRefusal(JoinCodes.TimedOut);
        }
    }

    public void Dispose() => seat.Dispose();

    /// <summary>What the thread does: the seat is free again when this comes to its end, and at no other time.</summary>
    private void Read<T>(Func<CancellationToken, T> work, CancellationToken stop, TaskCompletionSource<T> done)
    {
        try
        {
            var made = work(stop);
            Free();
            done.TrySetResult(made);
        }
        catch (Exception e)
        {
            Free();
            done.TrySetException(e);

            // A failure nobody waits for any more has been answered already.
            _ = done.Task.Exception;
        }

        void Free()
        {
            try
            {
                seat.Release();
            }
            catch (ObjectDisposedException)
            {
                // The application is going down, and nobody is left to take it.
            }
        }
    }
}
