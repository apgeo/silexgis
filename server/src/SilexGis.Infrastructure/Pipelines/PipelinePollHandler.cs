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
/// </remarks>
public sealed class PipelinePollHandler(
    SilexGisDbContext db,
    GitRemote git,
    IPipelineTokenProtector tokens,
    IOptions<PipelineOptions> options,
    IOptions<FilesOptions> filesOptions,
    TimeProvider clock,
    ILogger<PipelinePollHandler> logger) : IProcessingJobHandler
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

        var work = PipelineWork.Prepare(filesOptions.Value.Root, settings.GitTimeout, clock.GetUtcNow());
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
            try
            {
                string? token = null;
                if (project.ProtectedToken is { } stored)
                {
                    token = tokens.Unprotect(stored)
                        ?? throw new PipelineGitException(PipelineRunHandler.TokenUnreadableCode, "The token can no longer be read.");
                }

                var head = await git.HeadAsync(new GitSource(project.RepositoryUrl, project.Branch, project.Username, token), work, ct);
                project.PollErrorCode = null;
                if (!string.Equals(head, project.LastSeenCommit, StringComparison.Ordinal))
                {
                    project.LastSeenCommit = head;
                    PipelineBuilds.Queue(db, project, PipelineTrigger.Poll, head, requestedBy: null);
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

/// <summary>Queues the look at the watched branches, once per poll interval, when builds are offered.</summary>
public sealed class PipelineScheduler(
    IServiceScopeFactory scopeFactory,
    IOptions<PipelineOptions> options,
    ILogger<PipelineScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled || settings.PollInterval <= TimeSpan.Zero)
        {
            return;
        }

        using var timer = new PeriodicTimer(settings.PollInterval);
        while (await SafeWaitAsync(timer, stoppingToken))
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
                var pending = await db.ProcessingJobs.AnyAsync(
                    j => j.Kind == ProcessingJobKinds.PipelinePoll
                        && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running),
                    stoppingToken);
                if (!pending)
                {
                    db.ProcessingJobs.Add(new ProcessingJob { Kind = ProcessingJobKinds.PipelinePoll });
                    await db.SaveChangesAsync(stoppingToken);
                }
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(e, "Could not queue the pipeline poll; will retry next tick");
            }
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
