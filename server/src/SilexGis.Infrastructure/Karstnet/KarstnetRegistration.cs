// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Karstnet;

public static class KarstnetRegistration
{
    public static IServiceCollection AddKarstnet(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<KarstnetOptions>()
            .Bind(configuration.GetSection(KarstnetOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<KarstnetOptions>, KarstnetOptionsValidator>();
        services.AddSingleton<KarstnetHandoff>();
        services.AddScoped<IProcessingJobHandler, KarstReferenceReadingHandler>();
        services.AddScoped<IProcessingJobHandler, KarstReferenceBackfillHandler>();
        services.AddScoped<IProcessingJobHandler, KarstAnalysisRunHandler>();
        return services;
    }
}

/// <summary>
/// The worker of the karstnet lane: one job at a time, because the container behind it runs one at a
/// time. While that container shows no sign of life its jobs stay queued, instead of each failing in
/// turn until the queue is empty. With it switched off it runs nothing: a check left from before stays
/// queued, and an analysis somebody is waiting for is ended.
/// </summary>
public sealed class KarstnetJobWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    IOptions<KarstnetOptions> options,
    KarstnetHandoff handoff,
    TimeProvider clock,
    ILogger<KarstnetJobWorker> logger)
    : ProcessingJobWorkerBase(JobLane.Karstnet, scopeFactory, configuration, logger)
{
    protected override bool MayTakeWork => handoff.WorkerAlive;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.Enabled)
        {
            await base.ExecuteAsync(stoppingToken);
            return;
        }

        handoff.DiscardAll();
        if (QueueOptions.PollSeconds > 0)
        {
            await WaitForQueueAsync(stoppingToken);
            await CloseAsync(Scopes, KarstAnalysisCleanup.CloseUnfinishedAsync, stoppingToken);
        }
    }

    protected override Task AfterSweepAsync(IServiceScopeFactory scopes, CancellationToken ct) =>
        CloseAsync(scopes, KarstAnalysisCleanup.CloseStrandedAsync, ct);

    private async Task CloseAsync(
        IServiceScopeFactory scopes, Func<SilexGisDbContext, DateTime, CancellationToken, Task<int>> close, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var closed = await close(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>(), clock.GetUtcNow().UtcDateTime, ct);
            if (closed > 0)
            {
                logger.LogWarning("{Count} karst analyses nothing would have finished were ended", closed);
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // The next sweep, or the next start, looks again.
            logger.LogWarning(e, "Unfinished karst analyses could not be looked through");
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }
}
