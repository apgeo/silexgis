// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain;
using SilexGis.Domain.Documents;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.RasterMaps;

namespace SilexGis.Infrastructure.Jobs;

/// <summary>
/// Deletes documents whose restore window has run out, and the bytes they hold.
///
/// <para>
/// This is the half of soft deletion that makes it a deletion. Marking a document takes it out
/// of every listing at once, which is what the person clicking asked for; this is what
/// eventually makes the disk agree. Without it the store only ever grows — which is the state
/// the development archive is in, and the reason the requirement asks for a delete path at all.
/// </para>
/// <para>
/// The order is deliberate: rows first, inside one transaction, then the blobs. A blob deleted
/// before its rows would leave a document pointing at content that is not there, which every
/// reader would report as a fault; a row deleted before its blob leaves an unreferenced file,
/// which is untidy and harmless and is swept the next time an operator looks. Given the choice,
/// leave litter rather than a broken row.
/// </para>
/// </summary>
public sealed class DocumentPurgeHandler(
    SilexGisDbContext db,
    StoredContentRemover content,
    IOptions<DocumentRetentionOptions> options,
    ILogger<DocumentPurgeHandler> logger) : IProcessingJobHandler
{
    /// <summary>
    /// How many documents one pass takes. A club emptying a year of mistakes should not hold
    /// the queue while it does, and the sweep runs often enough to catch up.
    /// </summary>
    private const int BatchSize = 100;

    public string Kind => ProcessingJobKinds.DocumentPurge;

    /// <summary>Safe to run again from the start: each document is purged in a transaction of its own and a purged one is not found again.</summary>
    public bool RetriesPassingFailures => true;

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        // No window means this installation keeps what is deleted until somebody decides
        // otherwise: nothing is selected, so a pass that was queued before the setting changed
        // removes nothing.
        if (SoftDeleteRules.PurgeCutoff(DateTimeOffset.UtcNow, options.Value.Window) is not { } cutoff)
        {
            return;
        }

        // An indexed comparison over the filtered index rather than a predicate per row: the
        // rule computes the cut-off precisely so the database can use one.
        // Through the model-wide filter, which hides exactly the rows this exists to collect.
        var due = await db.Documents.AsNoTracking().IgnoreQueryFilters()
            .Where(d => d.DeletedAt != null && d.DeletedAt <= cutoff)
            .OrderBy(d => d.DeletedAt)
            .Select(d => d.Id)
            .Take(BatchSize)
            .ToListAsync(ct);

        foreach (var documentId in due)
        {
            try
            {
                await PurgeAsync(documentId, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // One document that will not go is a fact about that document — most often
                // something still holding a foreign key to one of its files. The sweep carries
                // on; the row stays marked and is tried again next time.
                logger.LogWarning(e, "Could not purge document {DocumentId}", documentId);
            }
        }
    }

    private async Task PurgeAsync(Guid documentId, CancellationToken ct)
    {
        var versionIds = await db.DocumentVersions.AsNoTracking()
            .Where(v => v.DocumentId == documentId)
            .Select(v => v.Id)
            .ToListAsync(ct);
        var files = await db.StoredFiles
            .Where(f => versionIds.Contains(f.DocumentVersionId))
            .ToListAsync(ct);

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // Everything that names the document without a foreign key of its own. The rest —
            // versions, files, pages, memberships, taggings, attachments — goes by cascade from
            // the document row, which is what those cascades are for.
            // A place pinned on a map of this picture means nothing without it, removed pins
            // included: the whole link goes, and its members with it by cascade.
            var pins = await PlacePointQueries.PlacePoints(db, db.ResLinks)
                .Where(l => db.ResLinkMembers.Any(m => m.ResLinkId == l.Id
                    && m.EntityType == AttachedEntityType.Document && m.EntityId == documentId))
                .ExecuteDeleteAsync(ct);
            var memberships = await db.ResLinkMembers
                .Where(m => m.EntityType == AttachedEntityType.Document && m.EntityId == documentId)
                .ExecuteDeleteAsync(ct);

            // The rules naming the document, or a file of it, go too. The statement below
            // removes the row behind the change tracker's back — and its versions and files by
            // cascade — so the rule that takes them is asked here and saved first, which puts
            // each one in the audit trail.
            await AccessAnchorCleanup.RemoveRowsNamingAsync(db, typeof(Document), [documentId], ct);

            // The document leaves the history as it leaves the database: by a statement the change
            // tracker never sees, so its removal and what went with it are recorded here. Its title
            // is the one thing a reader of the history can still recognise it by.
            var title = await db.Documents.IgnoreQueryFilters().Where(d => d.Id == documentId)
                .Select(d => d.Title).FirstOrDefaultAsync(ct);

            // Somebody else's words are what the history exists to keep: the remarks are removed
            // one by one through the save, each with its text, rather than by the cascade.
            var comments = await db.DocumentComments.IgnoreQueryFilters()
                .Where(c => c.DocumentId == documentId)
                .ToListAsync(ct);
            db.DocumentComments.RemoveRange(comments);
            BulkWriteHistory.ChildrenRemoved(db, nameof(Document), documentId.ToString(), new Dictionary<string, int>
            {
                ["PlacePoint"] = pins,
                [nameof(ResLinkMember)] = memberships,
            });
            await CascadeHistory.StageAsync<Document>(db, [documentId], ct);
            db.AuditEntries.Add(new AuditEntry
            {
                Action = AuditActions.Deleted,
                EntityType = nameof(Document),
                EntityId = documentId.ToString(),
                Changes = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, Dictionary<string, object?>>
                {
                    [nameof(Document.Title)] = new() { ["old"] = title, ["new"] = null },
                }),
            });
            await db.SaveChangesAsync(ct);

            // An album's cover pointing at this picture is set null by its own foreign key; the
            // membership rows go with it. Nothing else has to be unpicked by hand.
            await db.Documents.IgnoreQueryFilters()
                .Where(d => d.Id == documentId)
                .ExecuteDeleteAsync(ct);
            await transaction.CommitAsync(ct);
        }

        // Only now, and best effort: the rows are gone, so nothing can reach these bytes.
        await content.DropAsync(files);
    }
}

/// <summary>How long a deleted document stays restorable.</summary>
public sealed class DocumentRetentionOptions
{
    public const string SectionName = "DocumentRetention";

    /// <summary>
    /// Days a deleted document can still be got back before its rows and bytes are removed for
    /// good. Zero or less — the default — switches the removal off: deleted documents are kept,
    /// and stay restorable, until an installation sets a window.
    /// </summary>
    /// <remarks>
    /// The same reading as a deleted trip's setting, and for the same reason: removing the bytes
    /// is the one step that cannot be undone, so nothing takes it unless somebody chose to. A
    /// window of zero therefore no longer means "remove at the next pass".
    /// </remarks>
    public int RetentionDays { get; set; }

    /// <summary>How often the sweep runs. Well inside the window, so nothing waits long past it.</summary>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromHours(6);

    /// <summary>The window those days stand for, or null when nothing is removed.</summary>
    public TimeSpan? Window => SoftDeleteRules.Window(RetentionDays);
}

/// <summary>
/// Queues the periodic purge of documents past their restore window.
/// </summary>
/// <remarks>
/// Scheduled rather than triggered, because what it responds to is time passing rather than
/// anything happening. Nothing is queued at startup: a restart loop would otherwise fill the
/// queue with sweeps.
/// </remarks>
public sealed class DocumentPurgeScheduler(
    IServiceScopeFactory scopeFactory,
    IOptions<DocumentRetentionOptions> options,
    ILogger<DocumentPurgeScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = options.Value.SweepInterval;
        if (options.Value.Window is null)
        {
            logger.LogInformation("Deleted documents are kept: no retention window is set");
            return;
        }

        if (interval <= TimeSpan.Zero)
        {
            logger.LogInformation("Scheduled document purging is disabled");
            return;
        }

        using var timer = new PeriodicTimer(interval);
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
                logger.LogError(e, "Could not queue the document purge; will retry next tick");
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

    private async Task QueuePassAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();

        var pending = await db.ProcessingJobs.AnyAsync(
            j => j.Kind == ProcessingJobKinds.DocumentPurge
                && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running),
            ct);
        if (pending)
        {
            return;
        }

        // No requester: a scheduled sweep notifies nobody.
        db.ProcessingJobs.Add(new ProcessingJob { Kind = ProcessingJobKinds.DocumentPurge });
        await db.SaveChangesAsync(ct);
    }
}
