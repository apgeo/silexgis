// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.DependencyInjection;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Pipelines.Releases;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// Publishing's services: who may publish, what a change of a link does to its automatic
/// publishing, the publish lane's worker and its sweep, the publish job and its parts, the
/// follow-up of a release — what it is compared with included — and of a publication.
/// </summary>
public static class PipelinePublishingRegistration
{
    public static IServiceCollection AddPipelinePublishingRights(this IServiceCollection services)
    {
        services.AddScoped<PublisherFitness>();
        services.AddScoped<PipelineAutoPublish>();
        services.AddScoped<IProcessingJobHandler, ReleaseFollowUpHandler>();
        services.AddScoped<ReleaseScans>();
        services.AddScoped<ReleaseSurveyReader>();
        services.AddScoped<PublicationFollowUps>();
        services.AddScoped<PublishFactsReader>();
        services.AddScoped<PublishStaging>();
        services.AddScoped<PublishApply>();
        services.AddScoped<CaveDocumentMaker>();
        services.AddScoped<OutputDocuments>();
        services.AddScoped<PublicationCleanup>();
        services.AddScoped<IProcessingJobHandler, PipelinePublishHandler>();
        services.AddHostedService<PipelinePublishWorker>();
        return services;
    }
}
