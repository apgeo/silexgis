// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Jobs;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>Joining surveys to a project: who may, the joins themselves, and their files.</summary>
public static class PipelineJoinRegistration
{
    public static IServiceCollection AddPipelineJoins(this IServiceCollection services)
    {
        services.AddSingleton(sp => new PipelineJoinFolders(
            sp.GetRequiredService<IOptions<PipelineOptions>>().Value.StoreRoot(sp.GetRequiredService<IOptions<FilesOptions>>().Value.Root)));
        services.AddSingleton<JoinWork>();
        services.AddScoped<PipelineJoinRights>();
        services.AddScoped<PipelineJoinBuilds>();
        services.AddScoped<PipelineJoins>();
        services.AddScoped<PipelineJoinFiles>();
        services.AddSingleton<PipelineJoinDownloads>();
        services.AddScoped<PipelineJoinMeasures>();
        services.AddScoped<IProcessingJobHandler, PipelineJoinPrepareHandler>();
        services.AddScoped<IProcessingJobHandler, PipelineJoinCheckHandler>();
        services.AddHostedService<PipelineJoinWorker>();
        return services;
    }
}
