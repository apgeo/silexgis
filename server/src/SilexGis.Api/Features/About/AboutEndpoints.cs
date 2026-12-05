// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Reflection;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;

namespace SilexGis.Api.Features.About;

public static class AboutEndpoints
{
    /// <summary>
    /// Anonymous by design: exposes name, version, license and source location
    /// (AGPL §13; on the anonymous allow-list).
    /// </summary>
    public static RouteGroupBuilder MapAboutEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/about", (IOptions<AboutOptions> about) =>
            {
                var version = typeof(AboutEndpoints).Assembly
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                    .InformationalVersion ?? "unknown";
                return TypedResults.Ok(new AboutDto(
                    "SilexGIS", version, "AGPL-3.0-or-later", about.Value.SourceUrl, about.Value.InstanceName));
            })
            .AllowAnonymous()
            .WithName("aboutGet")
            .WithTags("About")
            .WithSummary("Application name, version, license, source-code location and the installation's own name.");

        return api;
    }
}

/// <param name="Name">The application's name, the same on every installation.</param>
/// <param name="Version">The running build's version.</param>
/// <param name="License">The application's licence.</param>
/// <param name="SourceUrl">Where the source of the running build can be read.</param>
/// <param name="InstanceName">
/// What this installation calls itself, as its operator configured it. Public on purpose: it is
/// already in every message the installation sends and on its QR landing page, and a page seen
/// without an account shows it so a visitor knows whose pages these are.
/// </param>
public sealed record AboutDto(string Name, string Version, string License, string SourceUrl, string InstanceName);
