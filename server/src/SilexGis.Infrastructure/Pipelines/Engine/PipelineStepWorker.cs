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
/// A worker for pipeline steps: one serial loop, so one step at a time per worker, beside those that
/// only wait for another machine. A process runs as many as <see cref="PipelineOptions.StepWorkers"/> says, all on the same lane.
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
/// A step offered to build workers is not one of those a worker runs: this process does nothing for it
/// but look whether it was taken and has ended, and a machine that is away or has its hands full can
/// keep it waiting for many minutes. Its handler gives its place up (<see cref="StepSeat"/>), and the
/// worker claims the next step beside it. How many it lets go at once is bounded, since each still
/// holds its fence's database session.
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
    /// <summary>
    /// The most steps all of this process's workers together let go while other machines have them. One
    /// more keeps its worker, as any step does.
    /// </summary>
    public const int MostElsewhere = 16;

    /// <summary>
    /// How many steps this process lets go in all with these settings, beside those its workers run: its
    /// workers' equal shares of <see cref="MostElsewhere"/>, at least one each.
    /// </summary>
    public static int ElsewhereOf(PipelineOptions settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.EffectiveStepWorkers * ElsewhereEach(settings);
    }

    private static int ElsewhereEach(PipelineOptions settings) => Math.Max(1, MostElsewhere / settings.EffectiveStepWorkers);

    private readonly List<Task> elsewhere = [];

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
        try
        {
            await base.ExecuteAsync(stoppingToken);
        }
        finally
        {
            // Each takes its offer back when it is stopped; the process does not end under them.
            await Task.WhenAll(elsewhere);
        }
    }

    /// <summary>Claims the next step and stays with it until it ends, or has left for another machine.</summary>
    protected override async Task<bool> TakeNextAsync(CancellationToken ct)
    {
        elsewhere.RemoveAll(job => job.IsCompleted);
        var room = elsewhere.Count < ElsewhereEach(options.Value);
        var left = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = RunNextAsync(ct, services => services.GetRequiredService<StepSeat>().Given(() => room && left.TrySetResult()));
        if (await Task.WhenAny(job, left.Task) == job)
        {
            return await job;
        }

        elsewhere.Add(EndOfAsync(job, ct));
        return true;
    }

    /// <summary>Waits for a job this worker let go, whose failure to be recorded nobody else would tell.</summary>
    private async Task EndOfAsync(Task job, CancellationToken ct)
    {
        try
        {
            await job;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            logger.LogError(e, "How a pipeline step on another machine ended could not be recorded; its lease will run out");
        }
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
