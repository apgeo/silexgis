// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.DependencyInjection;
using SilexGis.Infrastructure.Jobs;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// Takes the queue drains out of a test host.
/// </summary>
/// <remarks>
/// A class owns its own database, so a drain can no longer reach another class's rows — but it
/// still races the class that queued them. The worker claims a job on its own schedule, and a test
/// that then runs the same job by hand is a second writer rather than a retry; work landing under
/// a key its queuer fixed collides, and a sweep silently runs twice. A class that drives its own
/// jobs and wants nothing else touching them takes the drains out here. There is one worker per
/// lane and a class that wants no drain wants all of them gone — removing the general one alone
/// would leave the terrain lane draining, which is the same hazard wearing a different name.
/// The render nodes' lane has no worker in the process, but it has a sweep that takes its lapsed
/// leases back; that is a drain of the same table on its own schedule, and goes with the workers.
/// A class that must keep a worker (because something it does depends on the queue carrying a job)
/// drives its own jobs through the claiming helper instead.
/// </remarks>
internal static class JobWorkers
{
    public static void RemoveFrom(IServiceCollection services) => RemoveFrom(services, keep: null);

    /// <param name="services">The host's services.</param>
    /// <param name="keep">A worker type to leave in place, for a class about what that worker does on its own.</param>
    public static void RemoveFrom(IServiceCollection services, Type? keep)
    {
        var workers = services
            .Where(s => ImplementationOf(s) is { } type
                && type != keep
                && (typeof(ProcessingJobWorkerBase).IsAssignableFrom(type)
                    || type == typeof(SilexGis.Infrastructure.Rendering.RenderNodeSweeper)))
            .ToList();

        foreach (var worker in workers)
        {
            services.Remove(worker);
        }
    }

    /// <summary>
    /// The type a registration makes: named, or — for one made by a factory, as the pipeline's step
    /// workers are, one per index — the type the factory is declared to return. A step worker left
    /// behind because its registration names no type would be a drain this class thinks it removed.
    /// </summary>
    private static Type? ImplementationOf(ServiceDescriptor descriptor)
    {
        if (descriptor.IsKeyedService)
        {
            return descriptor.KeyedImplementationType;
        }

        if (descriptor.ImplementationType is { } type)
        {
            return type;
        }

        return descriptor.ImplementationFactory?.GetType() is { IsGenericType: true } factory
            && factory.GetGenericTypeDefinition() == typeof(Func<,>)
            ? factory.GetGenericArguments()[1]
            : null;
    }
}
