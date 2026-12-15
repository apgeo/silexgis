// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Activity;

/// <summary>
/// Writes the activity log from its queue, a batch at a time, off every request's path; and every
/// half minute (by default) takes up the switches an administrator saved, so every node follows a
/// change made on any one of them.
/// </summary>
/// <remarks>
/// A batch is whatever has gathered while the previous one was being written, up to a limit: one
/// act at a time when the installation is quiet, a few hundred per statement when it is busy. A
/// batch that fails is tried once more, then given up and counted — a log that stops the
/// installation when the database hiccups is worse than a log with a counted gap.
/// </remarks>
internal sealed partial class ActivityWriter(
    ActivityQueue queue,
    ActivitySwitches switches,
    IServiceScopeFactory scopes,
    TimeProvider time,
    IOptions<ActivityLogOptions> options,
    ILogger<ActivityWriter> logger) : BackgroundService
{
    private const int BatchSize = 500;
    private static readonly TimeSpan DrainOnStop = TimeSpan.FromSeconds(5);

    // Ids are remembered for a day at most: pruning takes away contexts no sitting names any more,
    // and a node running for longer than the retention period would otherwise hand out an id whose
    // row is gone.
    private static readonly TimeSpan ForgetEvery = TimeSpan.FromDays(1);

    private readonly ActivityWriteCache cache = new();
    private DateTimeOffset forgotAt;

    /// <summary>
    /// Reads the saved switches once before the host serves anything, so the first requests are
    /// judged by them and no request shares its moment with the read.
    /// </summary>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await RefreshOnceAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        forgotAt = time.GetUtcNow();
        var refreshing = RefreshLoopAsync(stoppingToken);
        await WriteLoopAsync(stoppingToken);
        await refreshing;
    }

    private async Task WriteLoopAsync(CancellationToken stop)
    {
        var reader = queue.Reader;
        var batch = new List<ActivityRecord>(BatchSize);
        while (true)
        {
            try
            {
                if (!await reader.WaitToReadAsync(stop)) return;
            }
            catch (OperationCanceledException)
            {
                break;
            }

            await WriteWhatIsWaitingAsync(batch, CancellationToken.None);
        }

        // Whatever was handed over before the stop is written if it can be in a few seconds; past
        // that it is lost with the process, which is the trade a log off the request path makes.
        using var drain = new CancellationTokenSource(DrainOnStop);
        try
        {
            while (reader.TryPeek(out _) && !drain.IsCancellationRequested)
            {
                await WriteWhatIsWaitingAsync(batch, drain.Token);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task WriteWhatIsWaitingAsync(List<ActivityRecord> batch, CancellationToken ct)
    {
        ActivityQueue.FlushMark? mark = null;
        batch.Clear();
        while (batch.Count < BatchSize && queue.Reader.TryRead(out var item))
        {
            if (item is ActivityQueue.FlushMark m)
            {
                mark = m;
                break;
            }

            batch.Add((ActivityRecord)item);
        }

        if (batch.Count > 0)
        {
            await WriteAsync(batch, ct);
        }

        mark?.Done.TrySetResult();
    }

    private async Task WriteAsync(List<ActivityRecord> batch, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (now - forgotAt > ForgetEvery)
        {
            cache.Clear();
            forgotAt = now;
        }
        else if (cache.Sessions.Count > 50_000)
        {
            cache.ForgetClosed(now);
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
                await ActivityLogSql.WriteBatchAsync(db, batch, cache, ct);
                queue.Written(batch.Count);
                return;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // What the failed transaction added to the memory may name rows it never kept.
                cache.Clear();
                if (attempt < 2)
                {
                    LogRetrying(logger, e, batch.Count);
                    continue;
                }

                LogDropped(logger, e, batch.Count);
                queue.Failed(batch.Count);
                return;
            }
        }
    }

    private async Task RefreshLoopAsync(CancellationToken stop)
    {
        if (options.Value.RefreshSeconds <= 0) return;
        var every = TimeSpan.FromSeconds(options.Value.RefreshSeconds);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(every, time, stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await RefreshOnceAsync(stop);
        }
    }

    private async Task RefreshOnceAsync(CancellationToken stop)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var settings = scope.ServiceProvider.GetRequiredService<IAppSettingsService>();
            switches.Apply(await settings.GetActivityLogAsync(stop));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            // The configured switches stay as they are; the next pass tries again.
            LogRefreshFailed(logger, e);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Activity log: writing {Count} acts failed; trying once more")]
    private static partial void LogRetrying(ILogger logger, Exception e, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Activity log: {Count} acts could not be written and were dropped")]
    private static partial void LogDropped(ILogger logger, Exception e, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Activity log: could not read the saved switches; keeping the ones in force")]
    private static partial void LogRefreshFailed(ILogger logger, Exception e);
}
