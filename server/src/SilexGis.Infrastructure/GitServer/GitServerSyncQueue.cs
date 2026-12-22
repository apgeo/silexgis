// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>
/// Queues the reconciliation of the git server: after a change SilexGIS can see that moves
/// somebody's access there, and again, with a growing delay, after a run whose removals did not
/// all succeed.
/// </summary>
/// <remarks>
/// One queued run at a time: a second request while one waits makes no second job — the waiting
/// one will read everything as it is when it runs. A request while one runs does queue another,
/// since the running one may already have read what has just changed. A request now brings a
/// waiting retry forward rather than leaving it to its delay.
/// </remarks>
public sealed class GitServerSyncQueue(SilexGisDbContext db, IOptions<GitServerOptions> options, TimeProvider clock)
{
    /// <summary>The first delay before a run is tried again; it doubles up to the interval.</summary>
    public static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(10);

    /// <summary>Queues a run now, unless the git server is off or a run is already waiting.</summary>
    public async Task NowAsync(CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        var waiting = await db.ProcessingJobs
            .Where(j => j.Kind == ProcessingJobKinds.GitServerSync && j.Status == ProcessingJobStatus.Queued)
            .ToListAsync(ct);
        if (waiting.Count > 0)
        {
            foreach (var job in waiting.Where(j => j.NotBefore is not null))
            {
                job.NotBefore = null;
            }

            await db.SaveChangesAsync(ct);
            return;
        }

        db.ProcessingJobs.Add(new ProcessingJob { Kind = ProcessingJobKinds.GitServerSync });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Queues the run after a run whose removals did not all succeed: ten seconds after the first,
    /// then twice as long each time, never longer than the interval — until a run succeeds.
    /// </summary>
    public async Task RetryAsync(int previousRetries, CancellationToken ct)
    {
        var retries = Math.Max(0, previousRetries) + 1;
        var delay = DelayBefore(retries, options.Value.SyncInterval);
        var waiting = await db.ProcessingJobs.AnyAsync(
            j => j.Kind == ProcessingJobKinds.GitServerSync && j.Status == ProcessingJobStatus.Queued, ct);
        if (waiting)
        {
            return;
        }

        db.ProcessingJobs.Add(new ProcessingJob
        {
            Kind = ProcessingJobKinds.GitServerSync,
            Payload = JsonSerializer.Serialize(new SyncPayload(retries), JsonSerializerOptions.Web),
            NotBefore = clock.GetUtcNow().Add(delay),
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The delay before the <paramref name="retry"/>-th retry.</summary>
    public static TimeSpan DelayBefore(int retry, TimeSpan interval)
    {
        var delay = FirstRetry;
        for (var i = 1; i < retry && delay < interval; i++)
        {
            delay += delay;
        }

        return delay < interval ? delay : interval;
    }

    /// <summary>How many retries in a row a run is.</summary>
    public static int RetriesOf(ProcessingJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        try
        {
            return JsonSerializer.Deserialize<SyncPayload>(job.Payload, JsonSerializerOptions.Web)?.Retries ?? 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    private sealed record SyncPayload(int Retries);
}
