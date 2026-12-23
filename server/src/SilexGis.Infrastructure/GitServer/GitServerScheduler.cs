// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>
/// Starts the git server's part when the installation has one: the first look at start, then a
/// reconciliation every interval and a sweep of tokens every hour.
/// </summary>
public sealed class GitServerScheduler(
    IServiceScopeFactory scopeFactory,
    IOptions<GitServerOptions> options,
    ILogger<GitServerScheduler> logger) : BackgroundService
{
    /// <summary>How often the tokens are swept.</summary>
    public static readonly TimeSpan SweepInterval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return;
        }

        await OnceAsync(async (scope, ct) =>
        {
            // A git server that is not there yet is no error of the application's: the state says
            // so and the first reconciliation asks again.
            await scope.ServiceProvider.GetRequiredService<GitServerBootstrap>().EnsureAsync(ct);
            await scope.ServiceProvider.GetRequiredService<GitServerSyncQueue>().NowAsync(ct);
        }, stoppingToken);

        // The staleness alarm is checked here, on this timer, and never by the job it watches: a
        // lane that does not run cannot silence the alarm about itself.
        var watchedSince = DateTimeOffset.UtcNow;
        await Task.WhenAll(
            EveryAsync(settings.SyncInterval, (scope, ct) => scope.ServiceProvider.GetRequiredService<GitServerSyncQueue>().NowAsync(ct), stoppingToken),
            EveryAsync(StalenessInterval(settings.SyncInterval), (scope, ct) => scope.ServiceProvider.GetRequiredService<GitServerStaleness>().CheckAsync(watchedSince, ct), stoppingToken),
            EveryAsync(SweepInterval, QueueSweepAsync, stoppingToken));
    }

    /// <summary>How often the staleness alarm is checked: a fifth of the interval, at least once a minute.</summary>
    public static TimeSpan StalenessInterval(TimeSpan syncInterval)
    {
        var fifth = syncInterval / 5;
        return fifth < TimeSpan.FromMinutes(1) ? fifth : TimeSpan.FromMinutes(1);
    }

    private static async Task QueueSweepAsync(IServiceScope scope, CancellationToken ct)
    {
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var waiting = await db.ProcessingJobs.AnyAsync(
            j => j.Kind == ProcessingJobKinds.GitTokenSweep
                && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running),
            ct);
        if (!waiting)
        {
            db.ProcessingJobs.Add(new ProcessingJob { Kind = ProcessingJobKinds.GitTokenSweep });
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task EveryAsync(TimeSpan interval, Func<IServiceScope, CancellationToken, Task> act, CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(interval);
        while (await WaitAsync(timer, stoppingToken))
        {
            await OnceAsync(act, stoppingToken);
        }
    }

    private async Task OnceAsync(Func<IServiceScope, CancellationToken, Task> act, CancellationToken stoppingToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            await act(scope, stoppingToken);
        }
        catch (GitServerException e) when (!stoppingToken.IsCancellationRequested)
        {
            // The git server's own answer — not there yet, or refusing — is no fault of the
            // application's: the state row says it, and the next tick asks again.
            logger.LogWarning("The git server's scheduler could not do its work this tick ({Failure}); it tries again at the next", e.Failure);
        }
        catch (Exception e) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogError(e, "The git server's scheduler could not do its work this tick; it tries again at the next");
        }
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
