// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.DependencyInjection;
using SilexGis.Infrastructure.Jobs;

namespace SilexGis.Infrastructure.GitServer;

public static partial class GitServerRegistration
{
    /// <summary>The hosted repositories, and the reconciliation of who may reach them.</summary>
    public static IServiceCollection AddGitServerRepositories(this IServiceCollection services)
    {
        services.AddScoped<HostedRepositories>();
        services.AddScoped<HostedRepositoryGenerations>();
        services.AddScoped<GitServerAccessSync>();
        services.AddScoped<GitServerStaleness>();
        services.AddScoped<Pipelines.PipelineLinkRights>();
        services.AddScoped<Pipelines.PipelineSources>();
        services.AddScoped<IProcessingJobHandler, GitServerSyncHandler>();
        services.AddScoped<IProcessingJobHandler, GitPublishTagHandler>();
        return services;
    }
}
