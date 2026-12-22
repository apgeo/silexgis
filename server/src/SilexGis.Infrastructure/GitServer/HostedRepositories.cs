// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Infrastructure.Pipelines;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>
/// The repositories SilexGIS made on the installation's own git server, and how a build reaches one.
/// </summary>
public static class HostedRepositories
{
    /// <summary>
    /// The one place a trusted source is made: a hosted repository at the git server's internal
    /// address, read with the service account's own token. Its address is built here from the
    /// installation's settings and the repository's name, never taken from a row or a request: a
    /// trusted source may name an http address on the server's own network, which no address a
    /// person types may.
    /// </summary>
    public static GitSource SourceOf(GitServerOptions options, string repository, string branch, string serviceToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrEmpty(repository);
        var url = $"{options.InternalUrl.TrimEnd('/')}/{Uri.EscapeDataString(options.Organization)}/{Uri.EscapeDataString(repository)}.git";
        return GitSource.MadeTrusted(url, branch, options.ServiceUser, serviceToken);
    }
}
