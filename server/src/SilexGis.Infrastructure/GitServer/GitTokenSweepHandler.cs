// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Jobs;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>
/// The hourly sweep of git tokens: per account, the tokens on the server against the rows —
/// deleting there every token whose date has come, whose row is revoked, or that no live row
/// names — then the rows of pending and long-ended tokens removed.
/// </summary>
/// <remarks>
/// The git server's tokens carry no end date of their own, so this is what ends a token on its
/// date. The same step runs inside every reconciliation; the sweep is what ends tokens on time
/// when nothing else changes.
/// </remarks>
public sealed class GitTokenSweepHandler(
    GitServerBootstrap bootstrap,
    GitTokens tokens,
    ILogger<GitTokenSweepHandler> logger) : IProcessingJobHandler
{
    public string Kind => ProcessingJobKinds.GitTokenSweep;

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        if (await bootstrap.EnsureAsync(ct) != GitServerStanding.Ready)
        {
            return;
        }

        try
        {
            await tokens.SweepAsync(findings: null, ct);
        }
        catch (GitServerException e)
        {
            logger.LogWarning("The sweep of git tokens stopped ({Failure}); the next one starts again", e.Failure);
        }
    }
}
