// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.DependencyInjection;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Data;

/// <summary>
/// The services of a linked repository's survey data: the reading of its published export, the
/// evidence of its model's flagged stations, and the acts that bind them.
/// </summary>
public static class PipelineDataRegistration
{
    public static IServiceCollection AddPipelineData(this IServiceCollection services)
    {
        services.AddScoped<IProcessingJobHandler, PipelineDataReadHandler>();
        services.AddScoped<ISurveyModelReadObserver, StationEvidenceObserver>();
        return services;
    }
}
