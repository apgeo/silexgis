// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Activity;

/// <summary>
/// Queues the daily pass that takes away activity-log rows past their time. The pass rides the
/// ordinary processing queue, visible and retryable like any other job; nothing is queued at
/// start-up, so a restart loop cannot fill the queue with sweeps.
/// </summary>
public sealed partial class ActivityLogPruneScheduler(
    IServiceScopeFactory scopeFactory,
    TimeProvider time,
    ILogger<ActivityLogPruneScheduler> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, time);
        while (true)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken)) return;
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
                var pending = await db.ProcessingJobs.AnyAsync(
                    j => j.Kind == ProcessingJobKinds.ActivityLogPrune
                        && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running),
                    stoppingToken);
                if (pending) continue;

                db.ProcessingJobs.Add(new ProcessingJob { Kind = ProcessingJobKinds.ActivityLogPrune });
                await db.SaveChangesAsync(stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                // A scheduler that dies takes the schedule with it for the process's lifetime.
                LogQueueFailed(logger, e);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not queue the activity-log prune; will retry next tick")]
    private static partial void LogQueueFailed(ILogger logger, Exception e);
}
