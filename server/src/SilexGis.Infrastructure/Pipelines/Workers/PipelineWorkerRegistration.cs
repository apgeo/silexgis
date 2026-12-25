// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace SilexGis.Infrastructure.Pipelines.Workers;

/// <summary>Build workers: their settings, checked when the application starts, their records, who may be sent what, and the steps they hold.</summary>
public static class PipelineWorkerRegistration
{
    public static IServiceCollection AddPipelineWorkers(this IServiceCollection services)
    {
        services.AddOptions<PipelineWorkerOptions>()
            .BindConfiguration(PipelineWorkerOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PipelineWorkerOptions>, PipelineWorkerOptionsValidator>();
        services.AddScoped<WorkerRegistry>();
        services.AddScoped<WorkerTrust>();
        services.AddScoped<WorkerDownloads>();
        services.AddScoped<WorkerTasks>();
        services.AddSingleton<WorkerStepSinks>();
        return services;
    }
}
