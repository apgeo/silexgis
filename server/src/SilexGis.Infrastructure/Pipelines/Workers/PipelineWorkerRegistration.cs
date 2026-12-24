// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace SilexGis.Infrastructure.Pipelines.Workers;

/// <summary>Build workers: their settings, checked when the application starts.</summary>
public static class PipelineWorkerRegistration
{
    public static IServiceCollection AddPipelineWorkers(this IServiceCollection services)
    {
        services.AddOptions<PipelineWorkerOptions>()
            .BindConfiguration(PipelineWorkerOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PipelineWorkerOptions>, PipelineWorkerOptionsValidator>();
        return services;
    }
}
