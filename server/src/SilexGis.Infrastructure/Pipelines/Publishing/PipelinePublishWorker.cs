// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Infrastructure.Jobs;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// The worker for publications and the follow-ups of new releases: one serial loop.
/// </summary>
/// <remarks>
/// A lane of its own because a publication holds its link's one-at-a-time mark from the moment it
/// is asked for: on the general lane it would hold it for as long as whatever was queued before it
/// ran. Its jobs copy files and write rows, so they wait behind nothing but each other.
/// </remarks>
public sealed class PipelinePublishWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    IOptions<PipelineOptions> options,
    ILogger<PipelinePublishWorker> logger)
    : ProcessingJobWorkerBase(JobLane.Publish, scopeFactory, configuration, logger)
{
    // With builds off nothing is released or published, and a job left from before is not run.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        options.Value.Enabled ? base.ExecuteAsync(stoppingToken) : Task.CompletedTask;

    // At start and after every sweep: a publication whose job ended without ending it is failed,
    // and whatever a publication that is not applying still lists as staged is deleted — so a
    // stale row never blocks its link, and a dead process never leaves a file no row names.
    protected override async Task AfterSweepAsync(IServiceScopeFactory scopes, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PublicationCleanup>().SweepAsync(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // The next pass tries again: the rows still say what is left to do.
            logger.LogWarning(e, "The sweep of publications failed");
        }

        // Once per process, at the first sweep — when the queue's tables are known to be there.
        // The links' rows say who was told, so a second start tells nobody twice.
        if (!arrivalsSent)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<PublishArrivalNotices>().SendAsync(ct);
                arrivalsSent = true;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(e, "The notices that builds now wait for Publish could not be sent; the next sweep tries again");
            }
        }
    }

    private bool arrivalsSent;
}
