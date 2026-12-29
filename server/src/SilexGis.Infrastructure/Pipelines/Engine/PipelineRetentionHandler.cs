// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>What a clean-up of the build store is asked to do.</summary>
/// <param name="Urgent">
/// Queued because free space ran short: stored files no build names are removed after the short grace
/// (<see cref="PipelineOptions.StoreUrgentGrace"/>) instead of a day's.
/// </param>
public sealed record PipelineRetentionPayload(bool Urgent);

/// <summary>The urgent clean-up of the build store that is under way.</summary>
/// <param name="JobId">Its job.</param>
/// <param name="Queued">
/// Whether the call that answered this put it there — queued it, or made a waiting daily one urgent —
/// rather than finding it already waiting or running.
/// </param>
public sealed record UrgentRetention(long JobId, bool Queued);

/// <summary>
/// Keeps each linked repository's newest ended builds and deletes the rest — their steps, attempts,
/// logs and artefact rows go with them — then holds every repository, and all of them together, within
/// their space limits, and then deletes the stored files no row names any more.
/// </summary>
/// <remarks>
/// <para>
/// The order matters: the rows go first, so the collection that follows can take the files only they
/// named in the same pass. Counting and deleting rows happen under the store's lock
/// (<see cref="PipelineStoreSql.LockAsync"/>), as every other place that drops builds does.
/// </para>
/// <para>
/// A build whose release is held — Live for a target, or a live slot's — is never dropped (see
/// <see cref="Releases.PipelineReleasesSql.Held"/>). A stored file is deleted only
/// once it was last written or touched longer ago than the grace — a day, or for an urgent clean-up
/// the short grace: a step putting the same content again, or a reuse copying rows that name it, makes
/// it young first (see <see cref="PipelineArtefactStore.CollectAsync"/>).
/// </para>
/// </remarks>
public sealed class PipelineRetentionHandler(
    SilexGisDbContext db,
    PipelineArtefactStore store,
    PipelineStoreCaps caps,
    IAppSettingsService settings,
    IOptions<PipelineOptions> options,
    ILogger<PipelineRetentionHandler> logger) : IProcessingJobHandler
{
    /// <summary>How long a stored file no row names is kept by the daily clean-up before it is deleted.</summary>
    public static readonly TimeSpan StoreGrace = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Kind => ProcessingJobKinds.PipelineRetention;

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        var urgent = IsUrgent(job.Payload);
        var limits = await settings.GetRepositoryBuildLimitsAsync(ct);
        int runs;
        int dropped;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await PipelineStoreSql.LockAsync(db, ct);
            runs = await PipelineRunsSql.DeleteRunsBeyondAsync(
                db, limits.EffectiveKeepRuns, ct, options.Value.EffectivePublicSharingMaxLifetimeDays);
            dropped = await caps.MakeRoomEverywhereAsync(db, ct);
            await transaction.CommitAsync(ct);
        }

        var grace = urgent ? options.Value.EffectiveStoreUrgentGrace : StoreGrace;
        var blobs = await store.CollectAsync(grace, NamedAsync, ct);
        if (runs > 0 || dropped > 0 || blobs > 0)
        {
            logger.LogInformation(
                "Pipeline retention{Urgent} deleted {Runs} ended build(s) beyond the count kept, {Dropped} more for space, and {Blobs} stored file(s)",
                urgent ? " (urgent)" : string.Empty, runs, dropped, blobs);
        }
    }

    /// <summary>
    /// The urgent clean-up waiting or running, read without the store's lock, or null when there is
    /// none. Only an answer of "one is under way" can be trusted without the lock: a clean-up asked
    /// for while a pass holds the lock is refused at once when an urgent one is already under way,
    /// rather than waiting the pass out to be told the same; when this answers none, the question is
    /// asked again under the lock by <see cref="QueueUrgentAsync"/>.
    /// </summary>
    public static async Task<long?> UrgentUnderWayAsync(SilexGisDbContext db, CancellationToken ct) =>
        UrgentOf(await PendingAsync(db, ct));

    /// <summary>
    /// Queues an urgent clean-up, unless one is already waiting or running, and answers the urgent
    /// clean-up under way after the call and whether this call is what put it there — by queuing one
    /// or by making a waiting daily one urgent. Decided under the store's lock, in a transaction of
    /// its own, so two callers at the same moment — workers short of space, an administrator asking
    /// for it by hand, the daily schedule — queue one between them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A daily clean-up that is waiting is made urgent rather than joined by a second job. One that is
    /// already running is not enough: it collects with the day's grace and would leave what an urgent
    /// one is for, so an urgent one is queued behind it.
    /// </para>
    /// <para>
    /// So "under way" means an <em>urgent</em> clean-up waiting or running, for every caller: a
    /// running daily pass does not stand in for one.
    /// </para>
    /// </remarks>
    /// <param name="requestedBy">The account that asked for it by hand, recorded on a job this call adds.</param>
    public static async Task<UrgentRetention> QueueUrgentAsync(SilexGisDbContext db, CancellationToken ct, Guid? requestedBy = null)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PipelineStoreSql.LockAsync(db, ct);
        var pending = await PendingAsync(db, ct);
        if (UrgentOf(pending) is { } underWay)
        {
            return new UrgentRetention(underWay, Queued: false);
        }

        var payload = JsonSerializer.Serialize(new PipelineRetentionPayload(Urgent: true), Json);

        // Only while it is still waiting: a worker that claimed it meanwhile has read its payload.
        long jobId;
        if (pending.FirstOrDefault(j => j.Status == ProcessingJobStatus.Queued) is { } waiting
            && await db.ProcessingJobs
                .Where(j => j.Id == waiting.Id && j.Status == ProcessingJobStatus.Queued)
                .ExecuteUpdateAsync(u => u.SetProperty(j => j.Payload, payload).SetProperty(j => j.NotBefore, (DateTimeOffset?)null), ct) > 0)
        {
            jobId = waiting.Id;
        }
        else
        {
            var job = new ProcessingJob { Kind = ProcessingJobKinds.PipelineRetention, Payload = payload, RequestedBy = requestedBy };
            db.ProcessingJobs.Add(job);
            await db.SaveChangesAsync(ct);
            jobId = job.Id;
        }

        await transaction.CommitAsync(ct);
        return new UrgentRetention(jobId, Queued: true);
    }

    /// <summary>
    /// Queues the daily clean-up unless one, daily or urgent, is already waiting or running; answers
    /// whether it queued one. Under the store's lock, like <see cref="QueueUrgentAsync"/>: decided
    /// without it, a tick of the schedule and a clean-up asked for at the same moment could each find
    /// none and queue two.
    /// </summary>
    public static async Task<bool> QueueDailyAsync(SilexGisDbContext db, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PipelineStoreSql.LockAsync(db, ct);
        if ((await PendingAsync(db, ct)).Count > 0)
        {
            return false;
        }

        db.ProcessingJobs.Add(new ProcessingJob { Kind = ProcessingJobKinds.PipelineRetention });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>The clean-ups waiting or running, oldest first.</summary>
    private static Task<List<ProcessingJob>> PendingAsync(SilexGisDbContext db, CancellationToken ct) =>
        db.ProcessingJobs.AsNoTracking()
            .Where(j => j.Kind == ProcessingJobKinds.PipelineRetention
                && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running))
            .OrderBy(j => j.Id)
            .ToListAsync(ct);

    private static long? UrgentOf(IEnumerable<ProcessingJob> pending) =>
        pending.FirstOrDefault(j => IsUrgent(j.Payload))?.Id;

    private static bool IsUrgent(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return false;
        }

        try
        {
            return JsonSerializer.Deserialize<PipelineRetentionPayload>(payload, Json)?.Urgent == true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task<IReadOnlySet<string>> NamedAsync(IReadOnlyCollection<string> hashes, CancellationToken ct)
    {
        var named = await db.PipelineArtefacts.AsNoTracking()
            .Where(a => hashes.Contains(a.Sha256))
            .Select(a => a.Sha256)
            .Distinct()
            .ToListAsync(ct);
        return named.ToHashSet(StringComparer.Ordinal);
    }
}
