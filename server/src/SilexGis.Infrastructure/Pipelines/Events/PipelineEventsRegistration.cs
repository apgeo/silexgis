// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.DependencyInjection;

namespace SilexGis.Infrastructure.Pipelines.Events;

/// <summary>
/// The services that tell outside addresses about a linked repository: the delivery of its events,
/// the sender, and the protection of the addresses' secrets.
/// </summary>
public static class PipelineEventsRegistration
{
    public static IServiceCollection AddPipelineEvents(this IServiceCollection services) => services;
}
