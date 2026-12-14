// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics.Metrics;
using System.Threading.Channels;

namespace SilexGis.Infrastructure.Activity;

/// <summary>
/// The hand-over between a request and the activity log's writer. A request never waits on it:
/// when the queue is full the act is dropped and counted, because a request slowed down to keep
/// a log row is the wrong trade for an installation that is already behind.
/// </summary>
public sealed class ActivityQueue
{
    /// <summary>The meter's name — what a tool that watches counters is pointed at.</summary>
    public const string MeterName = "SilexGis.Activity";

    /// <summary>Acts written to the log.</summary>
    public const string WrittenCounterName = "silexgis.activity.written";

    /// <summary>Acts that never reached the log, by <c>reason</c>: <c>full</c> or <c>failed</c>.</summary>
    public const string DroppedCounterName = "silexgis.activity.dropped";

    /// <summary>
    /// Room for a few seconds of a busy installation's acts while the database is slow; beyond it
    /// the writer is not keeping up, and holding more would only grow the process.
    /// </summary>
    internal const int Capacity = 10_000;

    private readonly Channel<object> channel = Channel.CreateBounded<object>(
        new BoundedChannelOptions(Capacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });

    private readonly Counter<long> written;
    private readonly Counter<long> dropped;

    public ActivityQueue(IMeterFactory meters)
    {
        // Through the factory so the meter belongs to this application: a test process builds
        // many, and a static meter would add all of their counts into one instrument.
        var meter = meters.Create(MeterName);
        written = meter.CreateCounter<long>(
            WrittenCounterName, unit: "{act}", description: "Acts written to the activity log.");
        dropped = meter.CreateCounter<long>(
            DroppedCounterName, unit: "{act}",
            description: "Acts that never reached the activity log, by reason: full or failed.");
    }

    internal ChannelReader<object> Reader => channel.Reader;

    /// <summary>Hands an act to the writer; false when the queue was full and it was dropped.</summary>
    public bool Enqueue(ActivityRecord record)
    {
        if (channel.Writer.TryWrite(record)) return true;
        dropped.Add(1, new KeyValuePair<string, object?>("reason", "full"));
        return false;
    }

    /// <summary>
    /// Completes once every act handed over before the call is written, or given up. For tests,
    /// which read the tables right after a request, and for an orderly stop.
    /// </summary>
    public async Task FlushAsync(CancellationToken ct = default)
    {
        var mark = new FlushMark();
        await channel.Writer.WriteAsync(mark, ct);
        await mark.Done.Task.WaitAsync(ct);
    }

    internal void Written(int count) => written.Add(count);

    internal void Failed(int count) => dropped.Add(count, new KeyValuePair<string, object?>("reason", "failed"));

    internal sealed class FlushMark
    {
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
