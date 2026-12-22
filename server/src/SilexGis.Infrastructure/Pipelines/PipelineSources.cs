// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Infrastructure.Pipelines;

/// <summary>
/// Where a link is read from, as git is to reach it: the one function the branch watch and the
/// fetch build their source through, so that no third place can forget that a hosted repository is
/// read differently.
/// </summary>
/// <remarks>
/// A link to an address somebody typed is read at that address, with the token stored for it. A
/// link to a repository on the installation's own git server stores neither: it is read at the
/// server's internal address with the service account's own token, and only this function makes
/// such a source — the address is built from the installation's settings and the repository's name,
/// never from the link's row.
/// </remarks>
public sealed class PipelineSources(
    IPipelineTokenProtector tokens,
    IOptions<GitServerOptions> gitServer,
    GitServiceSession session,
    GitServerBootstrap bootstrap)
{
    /// <summary>The source of <paramref name="project"/>; a failure is a <see cref="PipelineGitException"/> with its code.</summary>
    public async Task<GitSource> OfAsync(PipelineProject project, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.HostedRepository is not { } hosted)
        {
            string? token = null;
            if (project.ProtectedToken is { } stored)
            {
                token = tokens.Unprotect(stored)
                    ?? throw new PipelineGitException(
                        Steps.GitFetchStep.TokenUnreadableCode, "The project's token can no longer be read on this server; enter it again.");
            }

            return new GitSource(project.RepositoryUrl, project.Branch, project.Username, token);
        }

        var settings = gitServer.Value;
        if (!settings.Enabled)
        {
            throw new PipelineGitException(
                GitRemote.UnreachableCode, "This installation's own git server is switched off, so its repositories cannot be read.");
        }

        // The service account's token lives in memory and is made by the first look at the server;
        // a look before it made one makes it now.
        if (session.Token is null)
        {
            await bootstrap.EnsureAsync(ct);
        }

        var serviceToken = session.Token
            ?? throw new PipelineGitException(GitRemote.AuthCode, "The installation's own git server did not let SilexGIS in yet.");
        return HostedRepositories.SourceOf(settings, hosted, project.Branch, serviceToken);
    }
}
