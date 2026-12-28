// SPDX-License-Identifier: AGPL-3.0-or-later
using Docker.DotNet;
using DotNet.Testcontainers.Containers;

namespace SilexGis.Api.Tests.Support;

/// <summary>Starts a container whose image may first have to be fetched from a registry.</summary>
/// <remarks>
/// A machine that has never run the suite fetches the images it needs, and a registry that does not
/// answer for a moment fails every test that shares the container, each in a millisecond and none
/// saying why. So a start the container engine refuses is tried again, further apart each time. One
/// refused for a lasting reason fails as before, a minute later and with the engine's own words.
/// </remarks>
internal static class ContainerStart
{
    private static readonly TimeSpan[] Waits = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(40)];

    /// <summary>The container <paramref name="build"/> makes, started. It is asked for a new one at each try.</summary>
    public static async Task<TContainer> StartedAsync<TContainer>(Func<TContainer> build)
        where TContainer : IContainer
    {
        for (var tried = 0; ; tried++)
        {
            var container = build();
            try
            {
                await container.StartAsync();
                return container;
            }
            catch (DockerApiException) when (tried < Waits.Length)
            {
                await container.DisposeAsync();
                await Task.Delay(Waits[tried]);
            }
        }
    }
}
