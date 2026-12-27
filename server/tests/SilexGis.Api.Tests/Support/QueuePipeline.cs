// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// The step engine on the real queue, as a test drives it: a host whose step types, planner and
/// runner are the test's own, one pipeline project of an invented cave, and the pipeline lane
/// claimed a turn at a time by the test rather than by a worker on a timer.
/// </summary>
/// <remarks>
/// The host's own workers and the pipeline's scheduler are taken out, so nothing claims or queues
/// beside the test. A job put back for a passing failure is made due at once by the drain, so a
/// retry does not wait out the queue's delay.
/// </remarks>
public sealed class QueuePipeline : IAsyncDisposable
{
    private QueuePipeline(SilexGisApiFactory factory, PipelineStepObserver observer)
    {
        Factory = factory;
        Observer = observer;
        Lane = new LaneWorker(
            factory.Services.GetRequiredService<IServiceScopeFactory>(),
            factory.Services.GetRequiredService<IConfiguration>());
    }

    public SilexGisApiFactory Factory { get; }

    public IServiceProvider Services => Factory.Services;

    /// <summary>The engine's test hooks; a test sets them before it drains.</summary>
    public PipelineStepObserver Observer { get; }

    public Guid ProjectId { get; private set; }

    public Guid OwnerId { get; private set; }

    public Guid CaveId { get; private set; }

    /// <summary>The pipeline lane, turned by the test.</summary>
    public LaneWorker Lane { get; }

    public static async Task<QueuePipeline> CreateAsync(
        PostgresFixture postgres,
        ConformanceSetup setup,
        IReadOnlyDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? services = null)
    {
        // A take-over waits for nothing and a held fence is asked for again often, unless a test
        // that is about them says otherwise: the engine's own intervals are tens of seconds, and the
        // tests here take steps over from runners they killed on purpose.
        var observer = new PipelineStepObserver
        {
            AfterInputs = setup.AfterInputs,
            FencePoll = TimeSpan.FromMilliseconds(100),
            FenceSettle = TimeSpan.Zero,
        };
        var all = new Dictionary<string, string?>
        {
            ["Files:Root"] = Path.GetFullPath(Path.Combine(setup.WorkRoot, "..", "files")),
            ["Keys:Path"] = Path.GetFullPath(Path.Combine(setup.WorkRoot, "..", "keys")),
            ["Pipeline:Enabled"] = "true",
            ["Pipeline:WorkDir"] = setup.WorkRoot,
            ["Pipeline:StorePath"] = setup.StoreRoot,
            ["Pipeline:StoreMinFreeBytes"] = "1048576",
            ["Pipeline:CancelGrace"] = setup.CancelGrace.ToString("c", CultureInfo.InvariantCulture),
        };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            all[key] = value;
        }

        var factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            all,
            s =>
            {
                JobWorkers.RemoveFrom(s);
                foreach (var scheduler in s.Where(d => d.ImplementationType == typeof(PipelineScheduler)).ToList())
                {
                    s.Remove(scheduler);
                }

                s.Replace(ServiceDescriptor.Singleton(setup.Catalogue));
                s.Replace(ServiceDescriptor.Scoped<IRunPlanSource>(_ => new FixedPlanSource(setup.Plan)));
                // The test's runner alone: the application's own would take the placements first.
                s.RemoveAll<IStepRunner>();
                s.AddSingleton<IStepRunner>(setup.Runner);
                s.AddSingleton(observer);
                services?.Invoke(s);
            });

        var pipeline = new QueuePipeline(factory, observer);
        await pipeline.SeedProjectAsync();
        return pipeline;
    }

    private async Task SeedProjectAsync()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        OwnerId = await AuthHelper.CreateUserAsync(Factory, GlobalRoles.Editor, $"pipe-engine-{tag}@t.local");
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var caveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();
        var cave = await scope.ServiceProvider.GetRequiredService<FeatureWriteService>().CreateCaveAsync(
            new Feature { Name = $"Invented cave {tag}", OwnerUserId = OwnerId, Visibility = Visibility.Private },
            new Cave { CaveTypeId = caveTypeId },
            parents: []);
        await db.SaveChangesAsync();
        CaveId = cave.Id;
        var project = new PipelineProject
        {
            CaveFeatureId = cave.Id,
            Name = $"invented-{tag}",
            RepositoryUrl = "https://git.invalid/invented.git",
            Branch = "main",
            Watching = false,
            CreatedBy = OwnerId,
            OwnerUserId = OwnerId,
            // The audience a link made on this private cave by the routes would take.
            Visibility = Visibility.Private,
            CavingGroupId = null,
        };
        db.PipelineProjects.Add(project);
        await db.SaveChangesAsync();
        ProjectId = project.Id;
    }

    /// <summary>Queues a build of <paramref name="commit"/> on the engine, as a build asked for by hand.</summary>
    public Task<Guid> StartAsync(string? commit) => QueueAsync(PipelineTrigger.Manual, commit, null, null);

    /// <summary>Queues a retry of an ended run from a step, of the commit it built.</summary>
    public async Task<Guid> RetryAsync(Guid runId, string fromStep)
    {
        await using var scope = Services.CreateAsyncScope();
        var commit = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineRuns
            .Where(r => r.Id == runId).Select(r => r.CommitSha).SingleAsync();
        return await QueueAsync(PipelineTrigger.Retry, commit, runId, fromStep);
    }

    private async Task<Guid> QueueAsync(PipelineTrigger trigger, string? commit, Guid? retryOf, string? retryFrom)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var project = await db.PipelineProjects.SingleAsync(p => p.Id == ProjectId);
        var run = PipelineBuilds.Queue(
            db, project, trigger, commit, OwnerId, scope.ServiceProvider.GetRequiredService<TimeProvider>(), retryOf, retryFrom);
        await db.SaveChangesAsync();
        return run.Id;
    }

    /// <summary>Claims and runs pipeline steps until none is ready, making put-back jobs due at once.</summary>
    public async Task DrainAsync(CancellationToken ct = default)
    {
        while (true)
        {
            await MakeDueAsync(ct);
            if (!await Lane.TurnAsync(ct))
            {
                return;
            }
        }
    }

    /// <summary>Makes every queued pipeline step due now.</summary>
    public async Task MakeDueAsync(CancellationToken ct = default)
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs
            .Where(j => j.Kind == ProcessingJobKinds.PipelineStep && j.Status == ProcessingJobStatus.Queued && j.NotBefore != null)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.NotBefore, (DateTimeOffset?)null), ct);
    }

    public async Task<bool> CancelAsync(Guid runId)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PipelineEngine>().RequestCancelAsync(runId, OwnerId, CancellationToken.None);
    }

    /// <summary>The newest job that names a step.</summary>
    public async Task<ProcessingJob> JobOfAsync(Guid stepRunId)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var jobs = await db.ProcessingJobs.AsNoTracking()
            .Where(j => j.Kind == ProcessingJobKinds.PipelineStep)
            .OrderByDescending(j => j.Id)
            .ToListAsync();
        return jobs.First(j => j.Payload.Contains(stepRunId.ToString(), StringComparison.Ordinal));
    }

    /// <summary>
    /// Hands the job that ran a step to its handler once more as a claim would, Running with the
    /// attempt count it had: a repeated delivery of the same attempt. The job's row is put back as
    /// it was afterwards. A job still running is left as it is: the delivery is a second runner
    /// beside the first, which waits at the step's fence and may outlast the first's own end, and
    /// putting the row back then would undo what the first wrote at its close.
    /// </summary>
    public async Task ClaimAgainAsync(Guid stepRunId)
    {
        var before = await JobOfAsync(stepRunId);
        if (before.Status == ProcessingJobStatus.Running)
        {
            await RunHandlerAsync(before.Id);
            return;
        }

        await SetJobAsync(before.Id, ProcessingJobStatus.Running, before.Attempts);
        try
        {
            await RunHandlerAsync(before.Id);
        }
        finally
        {
            await SetJobAsync(before.Id, before.Status, before.Attempts);
        }
    }

    /// <summary>Runs the step handler on a job as it stands in the table, without claiming it.</summary>
    public async Task RunHandlerAsync(long jobId, CancellationToken ct = default)
    {
        await using var scope = Services.CreateAsyncScope();
        var job = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs.SingleAsync(j => j.Id == jobId, ct);
        var handler = scope.ServiceProvider.GetServices<IProcessingJobHandler>().Single(h => h.Kind == ProcessingJobKinds.PipelineStep);
        await handler.ExecuteAsync(job, ct);
    }

    public async Task SetJobAsync(long jobId, ProcessingJobStatus status, int attempts)
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs
            .Where(j => j.Id == jobId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, status)
                .SetProperty(j => j.Attempts, attempts)
                .SetProperty(j => j.LeaseExpiresAt, status == ProcessingJobStatus.Running ? DateTimeOffset.UtcNow.AddMinutes(5) : null));
    }

    public async Task<ConformanceRun> ReadAsync(Guid runId)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var run = await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId);
        var steps = await db.PipelineStepRuns.AsNoTracking().Where(s => s.PipelineRunId == runId).OrderBy(s => s.Position).ToListAsync();
        var ids = steps.Select(s => s.Id).ToList();
        var attempts = await db.PipelineStepAttempts.AsNoTracking().Where(a => ids.Contains(a.PipelineStepRunId)).ToListAsync();
        var artefacts = await db.PipelineArtefacts.AsNoTracking().Where(a => a.PipelineRunId == runId).OrderBy(a => a.Id).ToListAsync();
        var byId = steps.ToDictionary(s => s.Id, s => s.StepId);
        return new ConformanceRun(
            runId,
            run.Status,
            run.ErrorCode,
            run.ErrorMessage,
            [
                .. steps.Select(s => new ConformanceStep(
                    s.Id,
                    s.StepId,
                    s.Status,
                    s.ErrorCode,
                    s.ErrorMessage,
                    s.ReusedFromStepRunId,
                    s.ReuseKey,
                    s.LogBytes,
                    [
                        .. attempts.Where(a => a.PipelineStepRunId == s.Id).OrderBy(a => a.Attempt)
                            .Select(a => new ConformanceAttempt(a.Attempt, a.Status, a.ExitCode, a.TimedOut, a.ErrorCode, a.LogOffset)),
                    ])),
            ],
            [.. artefacts.Select(a => new ConformanceArtefact(byId[a.PipelineStepRunId], a.Port, a.Path, a.Sha256, a.SizeBytes))]);
    }

    public async Task<IReadOnlyList<ConformanceLogChunk>> ReadLogAsync(Guid stepRunId, long offset, int limit)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineStepLogs.AsNoTracking()
            .Where(l => l.PipelineStepRunId == stepRunId && l.ByteOffset >= offset)
            .OrderBy(l => l.ByteOffset)
            .Take(limit)
            .Select(l => new ConformanceLogChunk(l.Attempt, l.Stream, l.ByteOffset, l.Content))
            .ToListAsync();
    }

    /// <summary>The stale sweep of the lane and, after it, the orphan sweep the pipeline worker runs after every one.</summary>
    public async Task SweepAsync(CancellationToken ct = default)
    {
        await Lane.SweepStaleAsync(ct);
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PipelineEngine>().SweepOrphansAsync(ct);
    }

    /// <summary>
    /// Ends the jobs this one's builds left unfinished: the tests of a class share a database, and the
    /// next one's sweep would take such a job back once its lease has run out, and its drain run it.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var steps = await db.PipelineStepRuns.AsNoTracking()
                .Where(s => db.PipelineRuns.Any(r => r.Id == s.PipelineRunId && r.PipelineProjectId == ProjectId))
                .Select(s => s.Id)
                .ToListAsync();
            var open = await db.ProcessingJobs.AsNoTracking()
                .Where(j => j.Kind == ProcessingJobKinds.PipelineStep
                    && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running))
                .Select(j => new { j.Id, j.Payload })
                .ToListAsync();
            var ours = open.Where(j => steps.Exists(s => j.Payload.Contains(s.ToString(), StringComparison.Ordinal))).Select(j => j.Id).ToList();
            await db.ProcessingJobs.Where(j => ours.Contains(j.Id)).ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, ProcessingJobStatus.Failed)
                .SetProperty(j => j.LeaseExpiresAt, (DateTimeOffset?)null));
        }
        finally
        {
            Factory.Dispose();
        }
    }

    /// <summary>The pipeline lane's worker, a turn or a sweep at a time.</summary>
    public sealed class LaneWorker(IServiceScopeFactory scopes, IConfiguration configuration)
        : ProcessingJobWorkerBase(JobLane.Pipeline, scopes, configuration, NullLogger.Instance)
    {
        public Task<bool> TurnAsync(CancellationToken ct) => RunNextAsync(ct);

        public Task SweepStaleAsync(CancellationToken ct) => ReturnStaleAsync(ct);
    }
}
