// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.DependencyInjection;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// The services that write a release into a cave's survey model, documents, survey version and record.
/// </summary>
public static class PipelinePublishingEngineRegistration
{
    public static IServiceCollection AddPipelinePublishingEngine(this IServiceCollection services)
    {
        services.AddScoped<ISlotWriter, ModelSlotWriter>();
        services.AddScoped<ISlotWriter, DocumentSlotWriter>();
        services.AddScoped<PublishedSurveyVersion>();
        services.AddScoped<IPublishedVersionWriter>(sp => sp.GetRequiredService<PublishedSurveyVersion>());
        services.AddScoped<ICaveRecordWriter, CaveRecordWriter>();
        services.AddScoped<ISurveyModelReadObserver, PublishedModelReadObserver>();
        return services;
    }
}
