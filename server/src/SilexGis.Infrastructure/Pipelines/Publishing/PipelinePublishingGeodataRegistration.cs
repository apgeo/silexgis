// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.DependencyInjection;
using SilexGis.Infrastructure.Geodata;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>The services that write a release into a cave's map sheets and vector layers.</summary>
public static class PipelinePublishingGeodataRegistration
{
    public static IServiceCollection AddPipelinePublishingGeodata(this IServiceCollection services)
    {
        // Shared with the sheets' own upload and replace routes, which need it whether or not
        // repository builds are switched on.
        services.AddScoped<GeoreferencedMapSources>();
        services.AddScoped<GeofileSources>();
        services.AddSingleton<ShapefileArchive>();
        services.AddScoped<ISlotWriter, MapSheetSlotWriter>();
        services.AddScoped<ISlotWriter, VectorLayerSlotWriter>();
        return services;
    }
}
