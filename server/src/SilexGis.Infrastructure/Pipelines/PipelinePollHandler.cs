// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines;

/// <summary>
/// Looks at the watched branch of every pipeline project due a look and queues a run for each
/// whose head moved since the last run started.
/// </summary>
/// <remarks>
/// One project at a time, each saved on its own, so one repository that cannot be reached costs
/// the others nothing. A project with a run that has not ended is passed over until it has; the
/// head it moved to is seen at the next look. A branch that cannot be read is recorded on the
/// project and builds nothing.
/// <para>
/// A watched link builds in its owner's name, so before its repository is asked anything the
/// owner is asked whether they could build it by hand now. While they could not, nothing is
/// fetched — their token is not used either — no build is queued, the head seen does not move,
/// and the link says it is paused and since when: the commit that arrived meanwhile is built at
/// the first look after the owner may again. Why the last look failed is another column and is
/// left as it was.
/// </para>
/// </remarks>
public sealed class PipelinePollHandler(
    SilexGisDbContext db,
    GitRemote git,
    PipelineSources sources,
    IOptions<PipelineOptions> options,
    IOptions<FilesOptions> filesOptions,
    IOptions<Surveys.SurveyCompilerOptions> compilerOptions,
    Surveys.ISurveyCompiler compiler,
    TimeProvider clock,
    ILogger<PipelinePollHandler> logger,
    PipelineOwnerFitness fitness) : IProcessingJobHandler
{
    public string Kind => ProcessingJobKinds.PipelinePoll;

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        var settings = options.Value;
        if (!settings.Enabled || settings.PollInterval <= TimeSpan.Zero)
        {
            return;
        }

        var due = clock.GetUtcNow() - settings.PollInterval + TimeSpan.FromSeconds(30);
        var ids = await db.PipelineProjects.AsNoTracking()
            .Where(p => p.Watching && (p.LastPolledAt == null || p.LastPolledAt <= due))
            .OrderBy(p => p.LastPolledAt)
            .Select(p => p.Id)
            .ToListAsync(ct);

        // The compile service's shared folder is swept only while path mode is in use: otherwise the
        // service cannot be asked, and what is there stays until it can.
        var shared = compiler is Surveys.ServiceSurveyCompiler { PathModeInUse: true, SharedPathRoot: { } root } ? root : null;
        var work = await PipelineWork.PrepareAsync(
            db,
            settings.WorkRoot(filesOptions.Value.Root),
            PipelineWork.StaleAfter((int)compilerOptions.Value.Timeout.TotalSeconds),
            clock.GetUtcNow(),
            ct,
            logger,
            shared,
            shared is null ? null : compiler.ReleaseProjectPlaceAsync);
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            db.ChangeTracker.Clear();
            var project = await db.PipelineProjects.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (project is null || await PipelineBuilds.BusyAsync(db, id, ct))
            {
                continue;
            }

            project.LastPolledAt = clock.GetUtcNow();
            if (await fitness.CheckAsync(project, project.OwnerUserId, ct) != PipelineOwnerVerdict.Fit)
            {
                project.WatchPausedCode = Domain.Access.PipelineProjectRules.OwnerUnfitCode;
                project.WatchPausedSince ??= clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
                continue;
            }

            project.WatchPausedCode = null;
            project.WatchPausedSince = null;
            try
            {
                var head = await git.HeadAsync(await sources.OfAsync(project, ct), work, ct);
                project.PollErrorCode = null;
                if (!string.Equals(head, project.LastSeenCommit, StringComparison.Ordinal))
                {
                    project.LastSeenCommit = head;
                    PipelineBuilds.Queue(db, project, PipelineTrigger.Poll, head, requestedBy: null, clock);
                }
            }
            catch (PipelineGitException e)
            {
                logger.LogInformation("Pipeline project {ProjectId}: the branch could not be read ({Code})", id, e.Code);
                project.PollErrorCode = e.Code;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // One project's defect costs the others nothing: it is recorded and the look moves on.
                logger.LogError(e, "Pipeline project {ProjectId}: the look at its branch failed unexpectedly", id);
                project.PollErrorCode = PipelineGitException.UnexpectedCode;
            }

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException e) when (PipelineBuilds.IsAlreadyBuilding(e))
            {
                // A build somebody asked for in the meantime takes the head with it.
                logger.LogInformation("Pipeline project {ProjectId}: a build started meanwhile; the look queues none", id);
            }
        }
    }
}

/// <summary>
/// Queues the pipeline's periodic jobs when builds are offered: the look at the watched branches,
/// once per poll interval, and the retention of ended builds, at start and then daily. Between them it
/// looks again, every few minutes, at the confirmations public shares of protected caves rest on.
/// </summary>
/// <remarks>
/// That look is a handful of queries and queues no job. It goes on while builds are not offered, too:
/// a right lost and given back in that time must not open anything when they are offered again.
/// <para>
/// Retention has a tick of its own: with polling off (a zero interval) builds are still made by
/// hand, and their runs and stored files still have to be pruned.
/// </para>
/// </remarks>
public sealed class PipelineScheduler(
    IServiceScopeFactory scopeFactory,
    IOptions<PipelineOptions> options,
    ILogger<PipelineScheduler> logger) : BackgroundService
{
    /// <summary>How often retention is queued.</summary>
    public static readonly TimeSpan RetentionInterval = TimeSpan.FromDays(1);

    /// <summary>
    /// How often the confirmations of public shares are looked at. The longest a right taken away, or a
    /// protection lifted, can last unnoticed on a share nobody reads.
    /// </summary>
    public static readonly TimeSpan ShareReviewInterval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        var confirmations = ReviewSharesAsync(stoppingToken);
        if (!settings.Enabled)
        {
            await confirmations;
            return;
        }

        var retention = QueueEveryAsync(ProcessingJobKinds.PipelineRetention, RetentionInterval, atStart: true, stoppingToken);
        var poll = settings.PollInterval > TimeSpan.Zero
            ? QueueEveryAsync(ProcessingJobKinds.PipelinePoll, settings.PollInterval, atStart: false, stoppingToken)
            : Task.CompletedTask;
        await Task.WhenAll(retention, poll, confirmations);
    }

    private async Task ReviewSharesAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(ShareReviewInterval);
        do
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                await scope.ServiceProvider.GetRequiredService<Sharing.PipelineShareGate>().ReviewAllAsync(stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(e, "Could not look at the confirmations of public shares; will retry next tick");
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
        while (await SafeWaitAsync(timer, stoppingToken));
    }

    private async Task QueueEveryAsync(string kind, TimeSpan interval, bool atStart, CancellationToken stoppingToken)
    {
        if (atStart)
        {
            await QueueAsync(kind, stoppingToken);
        }

        using var timer = new PeriodicTimer(interval);
        while (await SafeWaitAsync(timer, stoppingToken))
        {
            await QueueAsync(kind, stoppingToken);
        }
    }

    /// <summary>
    /// Queues one job of <paramref name="kind"/> unless one is already waiting or running. Retention is
    /// decided under the build store's lock, which every other place that queues it takes too.
    /// </summary>
    private async Task QueueAsync(string kind, CancellationToken stoppingToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            if (kind == ProcessingJobKinds.PipelineRetention)
            {
                await Engine.PipelineRetentionHandler.QueueDailyAsync(db, stoppingToken);
                return;
            }

            var pending = await db.ProcessingJobs.AnyAsync(
                j => j.Kind == kind
                    && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running),
                stoppingToken);
            if (!pending)
            {
                db.ProcessingJobs.Add(new ProcessingJob { Kind = kind });
                await db.SaveChangesAsync(stoppingToken);
            }
        }
        catch (Exception e) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogError(e, "Could not queue the pipeline's {Kind} job; will retry next tick", kind);
        }
    }

    private static async Task<bool> SafeWaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
