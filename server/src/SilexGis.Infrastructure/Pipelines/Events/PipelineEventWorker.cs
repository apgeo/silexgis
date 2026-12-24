// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Events;

/// <summary>
/// Polls the outbox of messages to outside addresses: each pass routes, then delivers, then — once
/// an hour — prunes, one scope per unit of work.
/// </summary>
/// <remarks>
/// <para>
/// Zero or less as the poll interval switches delivery off: the worker does not start, and the
/// writer records no event, so nothing queues for a worker that does not run.
/// </para>
/// <para>
/// There is no start-up sweep: a delivery's claim is a lease, so one interrupted by a restart is due
/// again by itself when its lease ends.
/// </para>
/// </remarks>
public sealed class PipelineEventWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<PipelineOptions> options,
    TimeProvider clock,
    ILogger<PipelineEventWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PruneInterval = TimeSpan.FromHours(1);

    private DateTimeOffset lastPrune = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.WebhookDeliveryOn)
        {
            logger.LogInformation("Messages to outside addresses are switched off (Pipeline:WebhookPollSeconds <= 0)");
            return;
        }

        if (settings.WebhookAllowInternalAddresses)
        {
            logger.LogWarning(
                "Pipeline:WebhookAllowInternalAddresses is on: messages may go over http and to addresses inside this server's network. For development and tests only.");
        }

        await WaitForOutboxAsync(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(settings.WebhookPollSeconds), clock);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PassAsync(stoppingToken);
                await timer.WaitForNextTickAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                logger.LogError(e, "Webhook delivery pass failed; continuing");
                await Task.Delay(TimeSpan.FromSeconds(settings.WebhookPollSeconds), clock, stoppingToken);
            }
        }
    }

    private async Task PassAsync(CancellationToken ct)
    {
        while (await RunAsync(s => s.RouteAsync(ct)) > 0)
        {
        }

        for (var sent = 0; sent < PipelineEventDeliveryService.DeliveriesPerPass; sent++)
        {
            if (await RunAsync(async s => await s.DeliverOneAsync(ct) ? 1 : 0) == 0)
            {
                break;
            }
        }

        if (clock.GetUtcNow() - lastPrune < PruneInterval)
        {
            return;
        }

        lastPrune = clock.GetUtcNow();
        _ = await RunAsync(async s =>
        {
            await s.PruneAsync(ct);
            return 0;
        });
    }

    /// <summary>One scope per unit of work, so a long pass never holds one context open.</summary>
    private async Task<int> RunAsync(Func<PipelineEventDeliveryService, Task<int>> work)
    {
        using var scope = scopeFactory.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<PipelineEventDeliveryService>());
    }

    private async Task WaitForOutboxAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                _ = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineEvents.AnyAsync(ct);
                return;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
        }
    }
}
