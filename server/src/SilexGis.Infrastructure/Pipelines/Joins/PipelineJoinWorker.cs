// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Infrastructure.Jobs;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>
/// The worker that reads and checks the surveys being joined: one serial loop, so that one is read at
/// a time in the whole installation.
/// </summary>
/// <remarks>
/// A lane of its own because somebody sits in front of a join waiting for the list of its stations,
/// and an import on the general lane can take an hour. And because it is one at a time: what a hostile
/// survey can make the reading cost, however far under its limits, it costs once
/// (<see cref="JoinWork"/> holds to it even for a reading that was given up).
/// </remarks>
public sealed class PipelineJoinWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    IOptions<PipelineOptions> pipelines,
    IOptions<PipelineJoinOptions> joins,
    ILogger<PipelineJoinWorker> logger)
    : ProcessingJobWorkerBase(JobLane.Join, scopeFactory, configuration, logger)
{
    // With builds off nothing is joined. With joining alone switched off the worker still runs: the
    // joins made before end when their time is over, and take their trial builds with them.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        pipelines.Value.Enabled ? base.ExecuteAsync(stoppingToken) : Task.CompletedTask;

    protected override async Task AfterSweepAsync(IServiceScopeFactory scopes, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var swept = await scope.ServiceProvider.GetRequiredService<PipelineJoins>().SweepAsync(ct);
            if (swept > 0)
            {
                logger.LogInformation("{Count} joins of surveys were removed: their {Days} days were over", swept, joins.Value.Keep.TotalDays);
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // The next pass tries again: the rows and folders still say what is left to do.
            logger.LogWarning("The sweep of joins failed: {Failure}", e.GetType().Name);
        }
    }
}
