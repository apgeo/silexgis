// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Pipelines.Joins;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>Runs the reading of a survey on a thread of its own, with a stack of a known size and a time limit.</summary>
/// <remarks>
/// The readers take no sign to stop. At the limit the work is given up and its thread left to end by
/// itself, which the limits put on what it reads make a matter of seconds. The stack is stated rather
/// than taken as the system gives it, because how deep the files may be nested was measured against it.
/// </remarks>
internal static class JoinWork
{
    /// <summary>The stack the readers run on.</summary>
    public const int StackBytes = 16 * 1024 * 1024;

    /// <exception cref="JoinRefusal">The time is over (<see cref="JoinCodes.TimedOut"/>), or what <paramref name="work"/> threw.</exception>
    public static async Task<T> RunAsync<T>(Func<CancellationToken, T> work, TimeSpan limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(work);
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Not disposed here: the thread may still ask it after the wait for it was given up.
        var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = stop.Token;
        var thread = new Thread(
            () =>
            {
                try
                {
                    done.TrySetResult(work(token));
                }
                catch (Exception e)
                {
                    done.TrySetException(e);
                }
            },
            StackBytes)
        {
            IsBackground = true,
            Name = "survey join",
        };
        thread.Start();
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
}
