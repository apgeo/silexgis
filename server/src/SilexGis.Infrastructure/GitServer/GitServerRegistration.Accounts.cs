// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.DependencyInjection;
using SilexGis.Infrastructure.Jobs;

namespace SilexGis.Infrastructure.GitServer;

public static partial class GitServerRegistration
{
    /// <summary>People's accounts on the git server and their tokens.</summary>
    public static IServiceCollection AddGitServerAccounts(this IServiceCollection services)
    {
        services.AddScoped<GitAccounts>();
        services.AddScoped<GitTokens>();
        services.AddScoped<IProcessingJobHandler, GitTokenSweepHandler>();
        return services;
    }
}
