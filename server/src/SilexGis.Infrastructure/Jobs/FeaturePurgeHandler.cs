// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Features;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Jobs;

/// <summary>
/// Removes for good the caves, entrances and surface features deleted longer ago than this
/// installation keeps them, where it sets such a window at all.
/// </summary>
/// <remarks>
/// <para>
/// <b>One deletion is what goes, whole or not at all.</b> A delete stamps a feature and everything
/// contained in it with one moment, and the row nothing above shares that moment with is its top.
/// Only tops are taken up here: a row that went with its container is never removed ahead of it,
/// so what is still offered back is still complete. What was deleted before its container was has
/// a moment of its own, and goes by it. What a deletion may be removed at, and which are kept
/// whatever the window, is <see cref="FeatureRetention"/>'s to say.
/// </para>
/// <para>
/// <b>Each is removed in a context of its own.</b> The worker saves on the context it hands this
/// pass once the pass returns, and removing a feature stages tracked changes: if it then failed,
/// the worker's save would carry them out. A scope thrown away with whatever it had staged also
/// means that one feature that will not go costs the rest of the pass nothing.
/// </para>
/// <para>
/// <b>No bytes go.</b> Photographs, documents and survey files that hung on a feature are the
/// library's: only their pin on it is removed with it, as when a trip is, and they have a window
/// of their own if somebody deletes them.
/// </para>
/// </remarks>
public sealed class FeaturePurgeHandler(
    SilexGisDbContext db,
    IServiceScopeFactory scopes,
    IOptions<FeatureRetentionOptions> options,
    TimeProvider clock,
    ILogger<FeaturePurgeHandler> logger) : IProcessingJobHandler
{
    /// <summary>How many deletions are asked about at once.</summary>
    private const int BatchSize = 100;

    /// <summary>
    /// How long one pass goes on. It shares its worker with every conversion and reading queued
    /// behind it, and what it leaves waits for the next pass.
    /// </summary>
    private static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(10);

    private static readonly FeatureKind[] Kinds =
        [.. Enum.GetValues<FeatureKind>().Where(FeatureDeletionRules.IsRestorableKind)];

    public string Kind => ProcessingJobKinds.FeaturePurge;

    /// <summary>Safe to run again from the start: each deletion is claimed and removed in a transaction of its own.</summary>
    public bool RetriesPassingFailures => true;

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        // Asked here as well as by the schedule: a pass queued by a host that had a window may be
        // picked up, after a restart, by one that has been told to keep everything.
        var window = options.Value.Window;
        if (FeatureDeletionRules.PurgeCutoff(clock.GetUtcNow(), window) is not { } cutoff)
        {
            return;
        }

        var started = clock.GetTimestamp();
        var removed = 0;
        try
        {
            // The whole list of ids at once rather than batch by batch: what is kept or will not go
            // stays due, and would otherwise fill every batch after it.
            var past = db.Features.AsNoTracking().IgnoreQueryFilters();
            var due = await past
                .Where(f => f.DeletedAt != null && f.DeletedAt <= cutoff
                    && Kinds.Contains(f.Kind)
                    && !past.Any(a => a.DeletedAt == f.DeletedAt && a.Id != f.Id && f.AncestorIds.Contains(a.Id)))
                .OrderBy(f => f.DeletedAt).ThenBy(f => f.Id)
                .Select(f => f.Id)
                .ToListAsync(ct);

            foreach (var batch in due.Chunk(BatchSize))
            {
                var removedAt = await FeatureRetention.RemovedAtAsync(db, batch, window, ct);
                foreach (var featureId in batch.Where(id => removedAt[id] is { } at && at <= cutoff + window))
                {
                    // Between two deletions, where nothing is half done: what is removed stays
                    // removed, and the rest is still due on the next pass.
                    ct.ThrowIfCancellationRequested();
                    if (clock.GetElapsedTime(started) >= MaxDuration)
                    {
                        logger.LogInformation(
                            "Stopped removing deleted features after {Limit}; the next pass goes on", MaxDuration);
                        return;
                    }

                    try
                    {
                        if (await PurgeAsync(featureId, cutoff, ct))
                        {
                            removed++;
                        }
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        logger.LogWarning(e, "Could not remove deleted feature {FeatureId}", featureId);
                    }
                }
            }
        }
        finally
        {
            if (removed > 0)
            {
                logger.LogInformation(
                    "Removed {Count} deleted caves and features past their restore window", removed);
            }
        }
    }

    private async Task<bool> PurgeAsync(Guid featureId, DateTimeOffset cutoff, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var scoped = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var writer = scope.ServiceProvider.GetRequiredService<FeatureWriteService>();

        await using var transaction = await scoped.Database.BeginTransactionAsync(ct);
        if (!await writer.PurgeDeletionAsync(featureId, cutoff, ct))
        {
            // Restored, or something in it was, in the instant this reached it. Left as it is.
            return false;
        }

        await scoped.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}

/// <summary>How long a deleted cave, entrance or surface feature stays restorable.</summary>
public sealed class FeatureRetentionOptions
{
    public const string SectionName = "Features";

    /// <summary>
    /// Days a deleted cave, entrance or surface feature can still be put back before it is removed
    /// for good. Zero or less, the default, keeps them, restorable, until this is set to a number
    /// of days: an archive forgets nothing unless somebody decides that it should.
    /// </summary>
    public int DeletedRetentionDays { get; set; }

    /// <summary>The window those days stand for, or null when nothing is removed.</summary>
    public TimeSpan? Window => FeatureDeletionRules.Window(DeletedRetentionDays);

    /// <summary>
    /// How often the pass is queued. Not an operator's setting: the window is counted in days, and
    /// a pass four times a day leaves a feature at most a few hours past it.
    /// </summary>
    public static readonly TimeSpan SweepInterval = TimeSpan.FromHours(6);
}

/// <summary>
/// Queues the periodic removal of features past their restore window, where one is set.
/// </summary>
/// <remarks>
/// Nothing is queued at startup: a restart loop would otherwise fill the queue with passes.
/// </remarks>
public sealed class FeaturePurgeScheduler(
    IServiceScopeFactory scopeFactory,
    IOptions<FeatureRetentionOptions> options,
    ILogger<FeaturePurgeScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.Window is null)
        {
            logger.LogInformation(
                "Deleted caves and features are kept: no restore window is set, so nothing is scheduled to remove them");
            return;
        }

        using var timer = new PeriodicTimer(FeatureRetentionOptions.SweepInterval);
        while (await SafeWaitAsync(timer, stoppingToken))
        {
            try
            {
                await QueuePassAsync(stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                // A scheduler that dies takes the schedule with it for the process's lifetime,
                // so no failure here is worth stopping for.
                logger.LogError(e, "Could not queue the removal of deleted features; will retry next tick");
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

    /// <summary>
    /// Queues one pass, unless one is already waiting or running, or there is no window for it to
    /// measure by. Reachable without a live schedule so that a tick can be asked for directly.
    /// </summary>
    public async Task QueuePassAsync(CancellationToken ct)
    {
        if (options.Value.Window is null)
        {
            return;
        }

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();

        var pending = await db.ProcessingJobs.AnyAsync(
            j => j.Kind == ProcessingJobKinds.FeaturePurge
                && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running),
            ct);
        if (pending)
        {
            return;
        }

        // No requester: a scheduled pass notifies nobody.
        db.ProcessingJobs.Add(new ProcessingJob { Kind = ProcessingJobKinds.FeaturePurge });
        await db.SaveChangesAsync(ct);
    }
}
