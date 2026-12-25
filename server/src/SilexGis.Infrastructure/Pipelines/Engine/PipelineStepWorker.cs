// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Workers;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>
/// A worker for pipeline steps: one serial loop, so one step at a time per worker. A process runs as
/// many as <see cref="PipelineOptions.StepWorkers"/> says, all on the same lane.
/// </summary>
/// <remarks>
/// <para>
/// A lane of its own because a compile takes minutes: on the general lane it would stand in front
/// of every import behind it, and on the heavy lane it would wait behind hour-long terrain builds.
/// </para>
/// <para>
/// More than one is sound because of three things. The queue's claim is safe between claimants, as
/// it is for every lane and every process. Every write of a run is made under that run's lock, and
/// one repository has one active build, so two workers are two repositories building at once. And
/// what the job's fence does not cover — a step running in the application writing on its own, the
/// release step recording a release — is covered by the step's own fence: every attempt holds a lock
/// on its step for its whole run, and a second worker handed the same step waits for it.
/// </para>
/// <para>
/// Compiles are bounded apart from workers, by the turns at the compiler: a worker whose compile
/// finds every turn taken waits for one, for a while, and steps of other repositories queue behind
/// the workers that are left.
/// </para>
/// <para>
/// After each stale sweep it fails the steps whose job ended while they were still open — the
/// handler threw on its last attempt — which no sweep of the queue would ever close. Every worker
/// does; the failing is idempotent under the run's lock.
/// </para>
/// </remarks>
/// <param name="index">Which of this process's step workers this is, from zero; named in its log lines.</param>
public sealed class PipelineStepWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    IOptions<PipelineOptions> options,
    ILogger<PipelineStepWorker> logger,
    int index = 0)
    : ProcessingJobWorkerBase(JobLane.Pipeline, scopeFactory, configuration, logger)
{
    // With builds off nothing queues a step, and a step left from before is not run.
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return Task.CompletedTask;
        }

        if (index == 0 && QueueOptions.PollSeconds > 0 && QueueOptions.SweepSeconds <= 0)
        {
            logger.LogWarning(
                "Pipeline steps are swept only once, at start (Jobs:SweepSeconds <= 0): a step whose job "
                + "ended while it was still open is then never failed, and its build holds its project until a restart");
        }

        return RunAsync(stoppingToken);
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        using var scope = logger.BeginScope(new Dictionary<string, object> { ["PipelineStepWorker"] = index });
        await base.ExecuteAsync(stoppingToken);
    }

    protected override async Task AfterSweepAsync(IServiceScopeFactory scopes, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PipelineEngine>().SweepOrphansAsync(ct);
        if (scope.ServiceProvider.GetRequiredService<IOptions<PipelineWorkerOptions>>().Value.Enabled)
        {
            await WorkerTasksSql.CloseOrphanedAsync(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>(), ct);
        }
    }
}
