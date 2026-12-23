// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Infrastructure.Jobs;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>
/// The worker of the git server's lane: the reconciliation and the token sweep, one at a time.
/// </summary>
/// <remarks>
/// A lane of its own because the reconciliation is what takes a person's access away on the git
/// server: queued behind an hour of other work, "within five minutes" would become "within the
/// hour". With the git server off it runs nothing, and a job left from before is not run.
/// </remarks>
public sealed class GitServerWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    IOptions<GitServerOptions> options,
    ILogger<GitServerWorker> logger)
    : ProcessingJobWorkerBase(JobLane.GitServer, scopeFactory, configuration, logger)
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        options.Value.Enabled ? base.ExecuteAsync(stoppingToken) : Task.CompletedTask;
}
