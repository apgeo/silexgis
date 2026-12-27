// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;

namespace SilexGis.Infrastructure.Pipelines.Workers;

/// <summary>
/// How many claims of each worker this process holds open. A held claim looks for work every second
/// and asks who may be sent what each time, so one token opening any number of them would keep the
/// database busy for nothing.
/// </summary>
public sealed class WorkerHeldClaims
{
    /// <summary>The most of one worker at once: two, so that a claim whose caller has gone does not shut out the next.</summary>
    public const int Most = 2;

    private readonly ConcurrentDictionary<Guid, int> held = new();

    /// <summary>A place among the worker's held claims, given back when it is disposed; null when they are all taken.</summary>
    public IDisposable? TryHold(Guid workerId)
    {
        if (held.AddOrUpdate(workerId, 1, (_, count) => count + 1) <= Most)
        {
            return new Place(this, workerId);
        }

        GiveBack(workerId);
        return null;
    }

    /// <summary>
    /// How many places the worker holds now. To look with: <see cref="TryHold"/> takes the place it
    /// asks about, and a claim that comes in that moment is sent away.
    /// </summary>
    public int HeldBy(Guid workerId) => held.GetValueOrDefault(workerId);

    private void GiveBack(Guid workerId)
    {
        // The entry goes with its last claim, unless another came between the two.
        if (held.AddOrUpdate(workerId, 0, (_, count) => count - 1) == 0)
        {
            held.TryRemove(new KeyValuePair<Guid, int>(workerId, 0));
        }
    }

    private sealed class Place(WorkerHeldClaims claims, Guid workerId) : IDisposable
    {
        private int given;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref given, 1) == 0)
            {
                claims.GiveBack(workerId);
            }
        }
    }
}
