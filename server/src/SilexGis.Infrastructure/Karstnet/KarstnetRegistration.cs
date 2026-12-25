// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Infrastructure.Jobs;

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
        return services;
    }
}

/// <summary>
/// The worker of the karstnet lane: one job at a time, because the container behind it runs one at a
/// time. While that container shows no sign of life its jobs stay queued, instead of each failing in
/// turn until the queue is empty. With it switched off it runs nothing, and a job left from before
/// stays queued.
/// </summary>
public sealed class KarstnetJobWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    IOptions<KarstnetOptions> options,
    KarstnetHandoff handoff,
    ILogger<KarstnetJobWorker> logger)
    : ProcessingJobWorkerBase(JobLane.Karstnet, scopeFactory, configuration, logger)
{
    protected override bool MayTakeWork => handoff.WorkerAlive;

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.Enabled)
        {
            return base.ExecuteAsync(stoppingToken);
        }

        handoff.DiscardAll();
        return Task.CompletedTask;
    }
}
