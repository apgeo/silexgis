// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.DependencyInjection;

namespace SilexGis.Infrastructure.Pipelines.Sharing;

/// <summary>
/// The services of a linked repository's public shares: the gate every public read passes, and the
/// making, confirming, opening and withdrawing of a share.
/// </summary>
public static class PipelineSharingRegistration
{
    public static IServiceCollection AddPipelineSharing(this IServiceCollection services)
    {
        services.AddScoped<PipelineShareGate>();
        services.AddScoped<PipelineShares>();
        services.AddScoped<PipelineShareFollowUps>();
        services.AddSingleton<PublicShareDownloads>();
        return services;
    }
}
