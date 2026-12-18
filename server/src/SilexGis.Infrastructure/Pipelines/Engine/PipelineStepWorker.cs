// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Infrastructure.Jobs;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>
/// The worker for pipeline steps: one serial loop, so one step at a time on this server.
/// </summary>
/// <remarks>
/// <para>
/// A lane of its own because a compile takes minutes: on the general lane it would stand in front
/// of every import behind it, and on the heavy lane it would wait behind hour-long terrain builds.
/// </para>
/// <para>
/// One, and not a setting. The job's fence covers the engine's rows only; what a step running in
/// the application writes on its own — a survey upload's import — is not fenced, and two attempts
/// of one such step at once could both write it. With one worker in one process that cannot
/// happen. A second worker waits for a lock that step holds for its whole run.
/// </para>
/// <para>
/// After each stale sweep it fails the steps whose job ended while they were still open — the
/// handler threw on its last attempt — which no sweep of the queue would ever close.
/// </para>
/// </remarks>
public sealed class PipelineStepWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    IOptions<PipelineOptions> options,
    ILogger<PipelineStepWorker> logger)
    : ProcessingJobWorkerBase(JobLane.Pipeline, scopeFactory, configuration, logger)
{
    // With builds off nothing queues a step, and a step left from before is not run.
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return Task.CompletedTask;
        }

        if (QueueOptions.PollSeconds > 0 && QueueOptions.SweepSeconds <= 0)
        {
            logger.LogWarning(
                "Pipeline steps are swept only once, at start (Jobs:SweepSeconds <= 0): a step whose job "
                + "ended while it was still open is then never failed, and its build holds its project until a restart");
        }

        return base.ExecuteAsync(stoppingToken);
    }

    protected override async Task AfterSweepAsync(IServiceScopeFactory scopes, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PipelineEngine>().SweepOrphansAsync(ct);
    }
}
