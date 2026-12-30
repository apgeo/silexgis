// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;
using Npgsql;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Features;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Import;
using SilexGis.Domain;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Import;

/// <summary>A candidate that could not be created, and why — reported, never swallowed.</summary>
public sealed record ImportFailure(long SourceId, string? Name, string Code, string Reason);

/// <summary>
/// The attachments one line of a batch hung, as the row stores them. A tiny reader with one
/// home, because both the confirmation that writes them and the undo that takes them down have
/// to agree about the shape, and a list of ids in a jsonb column is easy to write two ways.
/// </summary>
public static class ImportBatchAttachments
{
    public static string Write(IEnumerable<Guid> ids) => ImportJson.Serialize(ids);

    public static IReadOnlyList<Guid> Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return ImportJson.Deserialize<List<Guid>>(json) ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            // A line nothing can read is a line whose attachments undo cannot find. Saying so
            // by leaving them is better than refusing to undo the rest of the batch.
            return [];
        }
    }
}

/// <summary>What one confirmation did.</summary>
public sealed record ImportCommitResult(
    ImportBatch Batch, IReadOnlyList<ImportFailure> Failures);

/// <summary>Refusal of a whole commit, before anything was written.</summary>
public sealed class ImportCommitException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Turns reviewed candidates into registry objects, in one transaction, with a batch recording
/// what it did.
///
/// <para>
/// Every object goes through <see cref="FeatureWriteService"/> like any other write: an import
/// is a bulk create, not a second creation path, and the derived state it maintains
/// (containment edges, ancestor arrays, effective protection, the cave's entrance mirror) is
/// exactly what a hand-rolled bulk insert would get wrong and the integrity verifier would
/// then find months later.
/// </para>
/// </summary>
public sealed class ImportCommitService(
    SilexGisDbContext db,
    FeatureWriteService writer,
    ImportCandidateService candidates,
    IAccessService access,
    Trips.TripLogWriteService tripWrites,
    IOptions<ImportLimitOptions> limits,
    IChangeContext changes)
{
    /// <summary>Entrance type a cave built around an imported waypoint gets when no rule said otherwise.</summary>
    private const string DefaultEntranceTypeCode = "natural";

    /// <summary>Cave type an imported cave gets when no rule said otherwise.</summary>
    private const string DefaultCaveTypeCode = "cave";

    /// <summary>
    /// The batch's primary key, which doubles as the idempotency key of a queued confirmation.
    /// </summary>
    private const string BatchPrimaryKey = "pk_import_batches";

    // The widths of the columns an imported row's own text lands in. A value past them is the
    // row's refusal, decided before anything of the row is written; reaching the database it
    // would fail the whole confirmation's single save instead.
    private const int FeatureNameMaxLength = 255;
    private const int CaveCodeMaxLength = 50;

    private static void RequireFits(string? value, int maxLength, string what)
    {
        if (value is not null && value.Length > maxLength)
        {
            throw new ImportCommitException(
                "import.value_too_long",
                $"The row's {what} is {value.Length} characters long; the registry keeps at most {maxLength}.");
        }
    }

    public async Task<ImportCommitResult> CommitAsync(
        Geofile geofile,
        TermRuleSet? ruleSet,
        ImportOptions options,
        IReadOnlyCollection<long> selection,
        IReadOnlyDictionary<long, ImportDecision> decisions,
        ImportBatchMode mode,
        AccessContext ctx,
        Guid? batchId = null,
        Func<int, int, Task>? progress = null,
        CancellationToken ct = default,
        HeldCommit? into = null)
    {
        // A row named twice is one row: walked twice it would be created twice, and on a held
        // confirmation the second object would land on no line, out of reach of the undo.
        selection = selection.Distinct().ToList();
        var maxCommitItems = limits.Value.MaxCommitItems;
        if (selection.Count > maxCommitItems)
        {
            throw new ImportCommitException(
                "import.selection_too_large",
                $"A single confirmation creates at most {maxCommitItems} objects; {selection.Count} were selected. "
                + "Confirm them in smaller batches — each one reverts on its own.");
        }

        var rules = TermRuleSetStore.RulesOf(ruleSet);
        var (scanned, _, _) = await candidates.ScanAsync(geofile.Id, rules, options, ct);
        var byId = scanned.ToDictionary(c => c.SourceId);

        var taxonomies = await Taxonomies.LoadAsync(db, ct);
        // Read once for the batch rather than per created object: the tag set is the same for
        // every row, and asking again three hundred times is three hundred round trips.
        var tagIds = options.TagIds.Count == 0
            ? []
            : await db.Tags.AsNoTracking()
                .Where(t => options.TagIds.Contains(t.Id))
                .Select(t => t.Id)
                .ToListAsync(ct);
        var batch = new ImportBatch
        {
            // Supplied by the caller when the work runs on the queue, so the address of the
            // result exists before the work does and the reviewer can be sent to it immediately
            // rather than being made to hunt for whichever batch appeared most recently.
            Id = into?.BatchId ?? batchId ?? Guid.CreateVersion7(),
            GeofileId = geofile.Id,
            TermRuleSetId = ruleSet?.Id,
            TermRuleSetName = ruleSet?.Name,
            ConfirmedByUserId = ctx.UserId,
            Mode = mode,
            Options = ImportJson.Serialize(options),
            SkippedCount = scanned.Count - selection.Count,
        };

        // Everything this confirmation writes is one change set of the batch, the batch's own row
        // included, so the history can say where each object came from and an undo can find it.
        // A held confirmation a reviewer accepted is filed under the decision's change set.
        if (into is null)
        {
            changes.Begin(ChangeSource.FileImport, batch.Id);
        }

        var failures = new List<ImportFailure>();
        var items = new List<ImportBatchItem>();
        var touchedCaves = new HashSet<Guid>();

        await using var transaction = into is null ? await db.Database.BeginTransactionAsync(ct) : null;

        // One recompute for the batch rather than one per row. Per row it reads the whole edge
        // table and walks every tracked feature, so the cost grew with the square of the
        // selection — and only the final pass could be right in any case.
        writer.BeginDeferredDerivedState();

        // The deferred recompute takes the hierarchy lock only at the end, when the walk already
        // holds the rows of every cave it touched; a protection switched on above one of them by
        // somebody holding the lock would then wait for that cave while this waits for the lock,
        // and the database would roll the whole import back. Taken now, before any row, the other
        // writer waits for the import instead.
        await writer.HoldHierarchyAsync(ct);

        // How far the walk has got, told as each row is reached so a confirmation of thousands
        // of rows is more than "running" on the page waiting for it.
        var reached = 0;
        foreach (var sourceId in selection)
        {
            if (progress is not null)
            {
                await progress(reached++, selection.Count);
            }

            if (!byId.TryGetValue(sourceId, out var candidate))
            {
                failures.Add(new ImportFailure(
                    sourceId, null, "import.candidate_missing",
                    "The row is no longer in the file — it was read again while the review was open."));
                into?.Failed.TryAdd(KeyOf(sourceId), new HeldCommitFailure(failures[^1].Code, failures[^1].Reason));
                continue;
            }

            var decision = decisions.GetValueOrDefault(sourceId) ?? new ImportDecision();
            try
            {
                var item = await ApplyAsync(
                    geofile, candidate, decision, options, taxonomies, tagIds, ctx, touchedCaves, ct);
                if (item is null)
                {
                    batch.SkippedCount++;
                    continue;
                }

                item.ImportBatchId = batch.Id;
                items.Add(item);
                into?.Written.TryAdd(KeyOf(sourceId), item);
                if (item.Action == ImportDecisionAction.Attach)
                {
                    batch.AttachedCount++;
                }
                else
                {
                    batch.CreatedCount++;
                }
            }
            catch (FeatureWriteException ex)
            {
                // One odd row must not cost the other three hundred. The failure is reported
                // with the row it came from, so it can be fixed and re-confirmed on its own.
                failures.Add(new ImportFailure(
                    sourceId, candidate.SourceName, ex.Code, string.Join("; ", ex.Errors)));
                into?.Failed.TryAdd(KeyOf(sourceId), new HeldCommitFailure(ex.Code, failures[^1].Reason));
            }
            catch (ImportCommitException ex)
            {
                failures.Add(new ImportFailure(sourceId, candidate.SourceName, ex.Code, ex.Message));
                into?.Failed.TryAdd(KeyOf(sourceId), new HeldCommitFailure(ex.Code, ex.Message));
            }
        }

        if (progress is not null)
        {
            await progress(selection.Count, selection.Count);
        }

        if (items.Count == 0 && failures.Count > 0)
        {
            // Nothing landed: a batch recording only failures is a row nobody can act on, and
            // the failures themselves are the answer.
            if (transaction is not null)
            {
                await transaction.RollbackAsync(ct);
            }

            throw new ImportCommitException(
                "import.nothing_created",
                $"None of the {failures.Count} selected rows could be created. {failures[0].Reason}");
        }

        // Recorded on the batch, not merely returned: on the queue there is no longer a caller
        // listening when a row is refused, and "why did a hundred of my three thousand not
        // arrive" has to be answerable afterwards.
        batch.Failures = failures.Count == 0 ? null : ImportJson.Serialize(failures);

        // A held batch and its lines exist already; what was written is handed back on the held
        // lines instead.
        if (into is null)
        {
            db.ImportBatches.Add(batch);
            db.ImportBatchItems.AddRange(items);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (batchId is not null && IsDuplicateBatchId(e))
        {
            // Somebody else is already inside this confirmation and got there first. The batch id
            // came from whoever queued the work, so it is an idempotency key: a second runner
            // finding it taken has not failed, it has arrived late, and the objects it was about
            // to create are the ones already being created under that id.
            //
            // The read a few lines into the handler cannot answer this on its own — it is taken
            // outside the transaction that creates the batch, so both runners pass it while
            // neither can see the other's uncommitted row. The unique index is the only thing that
            // sees both, which is why the decision is taken here, off the error it raises, rather
            // than off a check that can be overtaken.
            await transaction!.RollbackAsync(ct);
            return await ExistingBatchAsync(batchId.Value, ct);
        }

        // Now that every row of the batch is in, the state derived from the hierarchy is computed
        // once over all of them — including the protection each one inherits, which is why this
        // must happen before anything is readable rather than lazily afterwards.
        await writer.FlushDerivedStateAsync(ct);

        // Caves that gained an entrance need their mirror refreshed after the entrances exist.
        foreach (var caveId in touchedCaves)
        {
            await writer.SyncCaveMirrorAsync(caveId, ct);
        }

        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return new ImportCommitResult(batch, failures);
    }

    /// <summary>A candidate's key in a held confirmation: its row id in the file.</summary>
    public static string KeyOf(long sourceId) => sourceId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Whether a failed save is this confirmation's own id being taken by another runner of the
    /// same confirmation, rather than any other write that happens to reach the database as a
    /// conflict. Only the batch's own key counts: a duplicate anywhere else in the same save is a
    /// real failure and must still be reported as one.
    /// </summary>
    private static bool IsDuplicateBatchId(DbUpdateException e) =>
        e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } violation
        && violation.ConstraintName == BatchPrimaryKey;

    /// <summary>Whether an archive import's recording line says the import brought a deleted recording back.</summary>
    private static bool ImportedRecordingWasRevived(string sourceProperties)
    {
        using var document = System.Text.Json.JsonDocument.Parse(sourceProperties);
        return document.RootElement.TryGetProperty("revived", out var revived)
            && revived.ValueKind == System.Text.Json.JsonValueKind.True;
    }

    /// <summary>
    /// The batch another runner of this confirmation created, read back as this one's answer.
    /// </summary>
    /// <remarks>
    /// Read outside a transaction of our own and untracked, because the rows this context still
    /// holds are the ones that lost — clearing them is what stops a later save on the same context
    /// replaying an insert the database has already refused once.
    /// </remarks>
    private async Task<ImportCommitResult> ExistingBatchAsync(Guid batchId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();

        var existing = await db.ImportBatches.AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == batchId, ct)
            ?? throw new ImportCommitException(
                "import.batch_conflict",
                $"The confirmation's own id ({batchId}) is already taken by a batch that cannot be read back.");

        var failures = existing.Failures is null
            ? []
            : ImportJson.Deserialize<List<ImportFailure>>(existing.Failures) ?? [];

        return new ImportCommitResult(existing, failures);
    }

    /// <summary>
    /// Undoes a confirmation: every object it created is soft-deleted, every attachment it hung
    /// is taken back down, and the batch is stamped. Caves that only gained an entrance keep
    /// their other entrances and are re-mirrored, so reverting an import that added a second
    /// entrance to somebody's cave leaves that cave exactly as it was.
    /// <para>
    /// One revert serves every kind of batch. A vector import creates objects and nothing else,
    /// so taking the objects back is the whole of it; a photo import also hangs pictures on
    /// things that were already there, and soft-deleting what it created would leave those
    /// behind — on somebody else's cave, which is precisely the case undo exists for.
    /// </para>
    /// <para>
    /// A spreadsheet of trips creates two kinds of thing at once, and both go the same way: the
    /// trips themselves, and the caves and areas the same confirmation invented along the way,
    /// are all marked deleted and none of them is removed. A trip is deleted through the one
    /// place that says what deleting a trip does — the same act the trip's own page performs —
    /// so every trip an undo took down is on the list of deleted trips and can be put back from
    /// it, one at a time, with its roster and its links as the import wrote them. The people and
    /// the vocabulary terms a confirmation added stay: a person is not something an undo may
    /// quietly remove from a club's roster, where by then they may be named on trips this batch
    /// never touched.
    /// </para>
    /// <para>
    /// A device recording creates positions on a trip's timeline. Recorded onto a trip that
    /// already existed, they are taken off it — removed, the way the tracking log's own
    /// correction removes them, rather than stamped — and the trip stays: a line naming a trip
    /// it did not create names it as the place the positions went, and deleting somebody's trip
    /// because an import wrote onto it would be a far larger act than the one they asked for.
    /// Recorded into a trip this same confirmation created, they are left on it and the trip is
    /// deleted like any other the undo takes down, so that putting it back gives the recording
    /// back with it.
    /// </para>
    /// </summary>
    /// <summary>The refusal of an undo of a batch that has been undone already.</summary>
    public const string AlreadyRevertedCode = "import_batch.already_reverted";

    /// <summary>Takes a whole import back; answers how many of its lines had made a feature that was still to be taken back.</summary>
    public async Task<int> RevertAsync(ImportBatch batch, Guid userId, CancellationToken ct = default)
    {
        // Taking a batch back is a change set of its own, filed under the batch it takes back, so
        // the batch's timeline ends with its undo.
        changes.Begin(ChangeSource.Undo, batch.Id);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Claimed first, in one statement under the row lock: two undos of one batch at once both
        // read it as not yet undone, and without this both would run — recording every removal
        // twice and answering both as done. The second waits on the lock, then finds the batch
        // undone and is refused.
        var revertedAt = DateTimeOffset.UtcNow;
        var claimed = await db.ImportBatches
            .Where(b => b.Id == batch.Id && b.RevertedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(b => b.RevertedAt, revertedAt)
                .SetProperty(b => b.RevertedByUserId, userId), ct);
        if (claimed == 0)
        {
            throw new ImportCommitException(AlreadyRevertedCode, "This import has already been undone.");
        }

        // The lines are read only now that the claim holds the batch: candidates of a search of the
        // ground are added to its import one acceptance at a time, and one that was being accepted
        // when the undo was asked for is in the batch once the claim has waited for it.
        //
        // Read, never written — and read untracked deliberately. A line is deleted by statement
        // when the position it names goes, which the change tracker cannot see; a tracked copy of
        // such a line is then still sitting there when the trip is removed, and the relationship
        // fix-up dutifully writes "set trip_log_id = null" against a row the database no longer
        // has. That update matches nothing and the whole undo fails as a concurrency conflict.
        // Untracked, the null-out is left to the foreign key that already declares it, which is
        // where it belonged.
        var allItems = await db.ImportBatchItems
            .AsNoTracking()
            .Where(i => i.ImportBatchId == batch.Id)
            .ToListAsync(ct);

        // A line taken back by itself earlier is not taken back again: its object may have been
        // restored since, by somebody who meant to keep it.
        var items = allItems.Where(i => i.FeatureId != null && i.UndoneAt is null).ToList();

        var createdIds = items.Select(i => i.FeatureId!.Value).ToHashSet();
        // A line naming a trip is a line that *created* one. The lines of a device-recording
        // import all name the trip they were recorded onto, which is usually a trip that already
        // existed and must survive the undo — so the trips to remove are the ones a line named and
        // nothing else on that line did.
        var tripIds = allItems
            .Where(i => i.TripLogId != null && i.TripPositionEventId is null && i.FeatureId is null)
            .Select(i => i.TripLogId!.Value)
            .ToHashSet();
        // The positions to take off a log are the ones recorded onto a trip that stays. Those of
        // a trip this same undo is about to delete are left where they are: that trip is kept
        // whole so it can be put back, its positions are hidden with it, and removing them here
        // would hand back, on a restore, a recording with nothing recorded.
        var eventIds = allItems
            .Where(i => i.TripPositionEventId != null
                && !(i.TripLogId is { } recordedOnto && tripIds.Contains(recordedOnto)))
            .Select(i => i.TripPositionEventId!.Value)
            .ToHashSet();
        var caves = await db.CaveEntrances.AsNoTracking()
            .Where(e => createdIds.Contains(e.Id))
            .Select(e => e.CaveFeatureId)
            .Distinct()
            .ToListAsync(ct);

        BulkWriteHistory.Updated(
            db,
            nameof(ImportBatch),
            [batch.Id.ToString()],
            new Dictionary<string, (object?, object?)>
            {
                [nameof(ImportBatch.RevertedAt)] = (null, revertedAt),
                [nameof(ImportBatch.RevertedByUserId)] = (null, userId),
            });

        // Positions first, and they are removed rather than stamped: a report of something that
        // never happened is taken off the log, which is what the tracking surface itself does with
        // one, so an undo speaks the same language.
        //
        // Read past the filter that hides a deleted trip's rows. The trip a recording went onto
        // may itself have been deleted since, and the undo still has to take back what this
        // import wrote there: left behind, the positions would return with the trip the day
        // somebody restored it, as the one part of an undone import that was never undone.
        //
        // The same filter hides a position somebody took off the trip's log, and the undo takes
        // that one too. A removed position is kept so that it can be put back; left behind here it
        // could be put back onto the log after the import that wrote it had been undone.
        if (eventIds.Count > 0)
        {
            // Recorded from the lines rather than read back: a line names the position and the
            // trip it was recorded onto, which is all a removal row says, and a second read of the
            // positions past the filter would be one more statement that sees deleted trips.
            db.Set<AuditEntry>().AddRange(allItems
                .Where(i => i.TripPositionEventId is { } e && eventIds.Contains(e))
                .Select(i => new AuditEntry
                {
                    UserId = userId,
                    Action = AuditActions.Deleted,
                    EntityType = nameof(TripPositionEvent),
                    EntityId = i.TripPositionEventId!.Value.ToString(),
                    RootEntityType = i.TripLogId is null ? null : nameof(TripLog),
                    RootEntityId = i.TripLogId?.ToString(),
                }));
            await db.TripPositionEvents.IgnoreQueryFilters()
                .Where(e => eventIds.Contains(e.Id))
                .ExecuteDeleteAsync(ct);
        }

        // Trips next. Each is marked deleted and keeps everything it had, exactly as when
        // somebody deletes one from its own page; a trip of this batch that was already deleted
        // by hand is not found here, and keeps the stamp it was given then.
        if (tripIds.Count > 0)
        {
            var trips = await db.TripLogs.Where(t => tripIds.Contains(t.Id)).ToListAsync(ct);
            foreach (var trip in trips)
            {
                tripWrites.SoftDelete(trip, userId);
            }

            await db.SaveChangesAsync(ct);
        }

        // The recording an archive import marked as made into its trip. The mark comes off, so the
        // recording can become a report again — by a phone's upload or by the next import — instead
        // of being refused forever for a report that was taken back. A recording the import brought
        // into being, or back from deleted, goes again: deleted, so the phones carrying it are told.
        var recordingLines = allItems.Where(i => i.TripRecordingId is not null).ToList();
        if (recordingLines.Count > 0 && batch.TripLogId is { } reportId)
        {
            var recordingIds = recordingLines.Select(i => i.TripRecordingId!.Value).ToList();
            var released = await db.TripRecordings.IgnoreQueryFilters()
                .Where(r => recordingIds.Contains(r.Id) && r.ConvertedTripLogId == reportId)
                .Select(r => r.Id)
                .ToListAsync(ct);
            await db.TripRecordings.IgnoreQueryFilters()
                .Where(r => released.Contains(r.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.ConvertedTripLogId, (Guid?)null), ct);
            BulkWriteHistory.Updated(
                db,
                nameof(TripRecording),
                released.Select(id => id.ToString()),
                new Dictionary<string, (object?, object?)> { [nameof(TripRecording.ConvertedTripLogId)] = (reportId, null) });

            var broughtIn = recordingLines
                .Where(i => i.Action == ImportDecisionAction.Create || ImportedRecordingWasRevived(i.SourceProperties))
                .Select(i => i.TripRecordingId!.Value)
                .ToList();
            var going = await db.TripRecordings.Where(r => broughtIn.Contains(r.Id)).ToListAsync(ct);
            foreach (var recording in going)
            {
                recording.DeletedAt = DateTimeOffset.UtcNow;
            }

            await db.SaveChangesAsync(ct);
        }

        foreach (var id in createdIds)
        {
            // Deleting a cave stamps its entrances with it; asking again for an entrance that
            // is already gone stamps nothing, which is why order does not matter here.
            await writer.SoftDeleteAsync(id, ct);
        }

        // The pictures themselves are left alone — they were uploaded, not created here, and
        // an undo that deleted somebody's photographs would be a far larger action than the one
        // they asked for. Only the hanging comes down.
        var attachmentIds = allItems.SelectMany(i => ImportBatchAttachments.Read(i.AttachmentIds)).ToList();
        if (attachmentIds.Count > 0)
        {
            var going = await db.Attachments.AsNoTracking()
                .Where(a => attachmentIds.Contains(a.Id))
                .ToListAsync(ct);
            RecordRemoval(going, userId);
            await db.Attachments.Where(a => attachmentIds.Contains(a.Id)).ExecuteDeleteAsync(ct);
        }

        // Candidates accepted from a search of the ground go back to the list, to be decided again.
        if (batch.Source == ImportSource.TerrainSearch)
        {
            await TerrainSearches.TerrainCandidateDecisions.ReopenAsync(db, batch.Id, createdIds, ct);
        }

        batch.RevertedAt = DateTimeOffset.UtcNow;
        batch.RevertedByUserId = userId;
        await db.SaveChangesAsync(ct);

        foreach (var caveId in caves.Where(c => !createdIds.Contains(c)))
        {
            await writer.SyncCaveMirrorAsync(caveId, ct);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return items.Count;
    }

    /// <summary>
    /// History rows for rows an undo removes by statement. A statement goes past the change tracker
    /// and with it past the history, so without these the timeline of a trip or a cave would never
    /// show that an undo took a position or a picture off it. Saved with the undo's next save, and
    /// stamped with the undo's change set there like every other row.
    /// </summary>
    private void RecordRemoval<T>(IEnumerable<T> going, Guid userId)
        where T : class, IAuditable
    {
        db.Set<AuditEntry>().AddRange(going.Select(row => new AuditEntry
        {
            UserId = userId,
            Action = AuditActions.Deleted,
            EntityType = typeof(T).Name,
            EntityId = row.AuditId,
            RootEntityType = (row as IAuditChild)?.RootEntityType,
            RootEntityId = (row as IAuditChild)?.RootEntityId,
        }));
    }

    // ---------- one candidate ----------

    private async Task<ImportBatchItem?> ApplyAsync(
        Geofile geofile,
        CandidateSummary candidate,
        ImportDecision decision,
        ImportOptions options,
        Taxonomies taxonomies,
        IReadOnlyList<long> tagIds,
        AccessContext ctx,
        HashSet<Guid> touchedCaves,
        CancellationToken ct)
    {
        if (decision.Action == ImportDecisionAction.Skip)
        {
            return null;
        }

        var item = new ImportBatchItem
        {
            SourceFeatureId = candidate.SourceId,
            RuleId = candidate.RuleId,
            RuleName = candidate.RuleName,
            Action = decision.Action,
            SourceProperties = candidate.SourceProperties,
        };

        if (decision.Action == ImportDecisionAction.Attach)
        {
            // Nothing is created: the batch records that this position was seen and recognised
            // as something already in the registry, which is what stops the next import of the
            // same file wondering about it again.
            var targetId = decision.AttachToFeatureId
                ?? throw new ImportCommitException(
                    "import.attach_target_missing", "Recognising a candidate needs the object it is.");

            // Checked here rather than left to the line's foreign key: an object removed since
            // the review was saved would otherwise fail the whole confirmation at its save, and
            // every retry of it, instead of this one row. One the caller may not read answers
            // the same as one that is gone, so the refusal says nothing about what exists.
            var target = await db.Features.FirstOrDefaultAsync(f => f.Id == targetId, ct);
            if (target is null || !(await access.DecideAsync(ctx, AccessAction.Read, target, ct)).Allowed)
            {
                throw new ImportCommitException(
                    "import.attach_target_not_found", "The object this row was recognised as is not there.");
            }

            item.AttachedToFeatureId = targetId;
            return item;
        }

        var kind = decision.Kind
            ?? candidate.ProposedKind
            ?? throw new ImportCommitException(
                "import.kind_missing", "Nothing said what this candidate should become.");

        var keepElevation = KeepsElevation(options, decision);
        var geometry = await GeometryOfAsync(
                geofile.Id, candidate.SourceId, keepElevation, candidate.SourceElevation, ct)
            ?? throw new ImportCommitException(
                "import.geometry_missing", "The row no longer carries a readable geometry.");

        var name = decision.Name ?? candidate.ProposedName ?? candidate.SourceName;
        RequireFits(name, FeatureNameMaxLength, "name");
        if (kind is ImportTargetKind.Cave or ImportTargetKind.CaveEntrance)
        {
            RequireFits(candidate.SourceCode, CaveCodeMaxLength, "identification code");
        }

        var altitude = AltitudeOf(keepElevation, candidate, geometry);

        item.FeatureId = kind switch
        {
            ImportTargetKind.Cave => await CreateCaveAsync(
                candidate, decision, options, taxonomies, geometry, name, altitude, ctx, touchedCaves, ct),
            ImportTargetKind.CaveEntrance => await CreateEntranceAsync(
                candidate, decision, options, taxonomies, geometry, name, altitude, ctx, touchedCaves, ct),
            _ => await CreateSurfaceFeatureAsync(candidate, decision, options, taxonomies, geometry, name, ctx, ct),
        };

        foreach (var tagId in tagIds)
        {
            db.Taggings.Add(new Tagging { TagId = tagId, FeatureId = item.FeatureId.Value, AddedBy = ctx.UserId });
        }

        return item;
    }

    private async Task<Guid> CreateCaveAsync(
        CandidateSummary candidate,
        ImportDecision decision,
        ImportOptions options,
        Taxonomies taxonomies,
        Geometry geometry,
        string? name,
        decimal? altitude,
        AccessContext ctx,
        HashSet<Guid> touchedCaves,
        CancellationToken ct,
        long? entranceTypeId = null)
    {
        RequireCreate(ctx, options);
        var point = AsPoint(geometry);

        // Everything that can refuse the row is decided before the writer is asked for anything.
        // The confirmation saves once, at the end, so whatever a refused row had already added
        // would be saved with the rest — a cave on no batch line, which the undo cannot reach.
        var caveTypeId = taxonomies.CaveType(decision.CaveTypeCode ?? candidate.ProposedCaveTypeCode);
        var firstEntranceTypeId = entranceTypeId ?? taxonomies.EntranceType(DefaultEntranceTypeCode);

        var feature = new Feature
        {
            Name = name,
            Description = candidate.SourceDescription,
            Geom = point,
            OwnerUserId = ctx.UserId,
            CavingGroupId = options.CavingGroupId,
            Visibility = options.Visibility,
            LocationProtected = options.LocationProtected,
        };
        var cave = new Cave
        {
            CaveTypeId = caveTypeId,
            IdentificationCode = candidate.SourceCode,
            Altitude = altitude,
        };
        feature.Cave = cave;
        await writer.CreateCaveAsync(feature, cave, [], ct);

        // A cave whose only geometry is the cache of a main entrance it does not have would not
        // draw at all. An imported waypoint is a position first, so the cave it becomes gets
        // that position as its first entrance — which is also where the altitude belongs.
        var entranceFeature = new Feature { Geom = point };
        var entrance = new CaveEntrance
        {
            CaveFeatureId = feature.Id,
            EntranceTypeId = firstEntranceTypeId,
            IsMain = true,
            Altitude = altitude,
            PositionQuality = PositionQuality.Unknown,
        };
        await writer.CreateEntranceAsync(entranceFeature, entrance, ct);
        touchedCaves.Add(feature.Id);

        return feature.Id;
    }

    private async Task<Guid> CreateEntranceAsync(
        CandidateSummary candidate,
        ImportDecision decision,
        ImportOptions options,
        Taxonomies taxonomies,
        Geometry geometry,
        string? name,
        decimal? altitude,
        AccessContext ctx,
        HashSet<Guid> touchedCaves,
        CancellationToken ct)
    {
        var point = AsPoint(geometry);
        var entranceTypeId = taxonomies.EntranceType(
            decision.EntranceTypeCode ?? candidate.ProposedEntranceTypeCode ?? DefaultEntranceTypeCode);

        if (decision.AttachToFeatureId is { } caveId)
        {
            // A second entrance of a cave already in the registry. Authorised against that
            // cave, not against the import: adding to somebody else's cave is a write on it.
            // A cave the caller may not read is answered exactly as one that is not there, and
            // neither answer names anything: two different refusals, or a refusal quoting the
            // cave's name, would let anybody with an import learn which ids are caves and what
            // they are called.
            var cave = await db.Features.FirstOrDefaultAsync(f => f.Id == caveId && f.Kind == FeatureKind.Cave, ct);
            if (cave is null || !(await access.DecideAsync(ctx, AccessAction.Read, cave, ct)).Allowed)
            {
                throw new ImportCommitException("import.cave_not_found", "The chosen cave is not there.");
            }

            if (!(await access.DecideAsync(ctx, AccessAction.Write, cave, ct)).Allowed)
            {
                throw new ImportCommitException(
                    "import.cave_forbidden", "You may not add an entrance to the chosen cave.");
            }

            var entranceFeature = new Feature
            {
                Name = name,
                Description = candidate.SourceDescription,
                Geom = point,
            };
            var entrance = new CaveEntrance
            {
                CaveFeatureId = caveId,
                EntranceTypeId = entranceTypeId,
                Altitude = altitude,
                PositionQuality = PositionQuality.Unknown,
            };
            await writer.CreateEntranceAsync(entranceFeature, entrance, ct);
            touchedCaves.Add(caveId);
            return entranceFeature.Id;
        }

        // An entrance with no cave named is a cave nobody has entered into the registry yet.
        // Creating the cave around it keeps the structure honest — an entrance without a cave
        // has nowhere to live — and the reviewer can move it under the right cave afterwards.
        // The entrance keeps the type the rule or the reviewer gave it.
        return await CreateCaveAsync(
            candidate, decision, options, taxonomies, geometry, name, altitude, ctx, touchedCaves, ct,
            entranceTypeId);
    }

    private async Task<Guid> CreateSurfaceFeatureAsync(
        CandidateSummary candidate,
        ImportDecision decision,
        ImportOptions options,
        Taxonomies taxonomies,
        Geometry geometry,
        string? name,
        AccessContext ctx,
        CancellationToken ct)
    {
        RequireCreate(ctx, options);
        var code = decision.FeatureTypeCode ?? candidate.ProposedFeatureTypeCode;
        var featureTypeId = taxonomies.FeatureType(code);

        var feature = new Feature
        {
            Name = name,
            Description = candidate.SourceDescription,
            FeatureTypeId = featureTypeId,
            Geom = geometry,
            OwnerUserId = ctx.UserId,
            CavingGroupId = options.CavingGroupId,
            Visibility = options.Visibility,
            LocationProtected = options.LocationProtected,
        };

        // An outline that becomes a geological unit takes its rock class from the mapped column.
        // A value nothing matched leaves the unit unclassified rather than refusing it: the
        // outline is still mapped ground, and the per-lithology split lists it as such.
        if (string.Equals(code, FeatureTypeSeeds.GeologicalUnit, StringComparison.OrdinalIgnoreCase)
            && LithologyImport.Resolve(candidate.SourceLithology, options.Mapping.LithologyValues).Code is { } lithology)
        {
            feature.Properties = System.Text.Json.JsonSerializer.Serialize(
                new Dictionary<string, string> { [Lithology.PropertyKey] = lithology });
        }

        await writer.CreateGenericAsync(feature, [], ct);
        return feature.Id;
    }

    private void RequireCreate(AccessContext ctx, ImportOptions options)
    {
        if (!CreateRules.MayCreate(ctx, AccessDomain.Features, options.CavingGroupId))
        {
            throw new ImportCommitException(CreateRules.ForbiddenCode, "You may not create features here.");
        }
    }

    // ---------- geometry ----------

    /// <summary>
    /// Whether this candidate keeps the altitude its row carries. The import's policy decides
    /// unless the row answers for itself; under the per-candidate policy nothing is kept until
    /// a row says so, because that is what choosing "decide per candidate" means.
    /// </summary>
    private static bool KeepsElevation(ImportOptions options, ImportDecision decision) =>
        decision.KeepElevation ?? options.Elevation == ImportElevationPolicy.Keep;

    private async Task<Geometry?> GeometryOfAsync(
        Guid geofileId, long sourceId, bool keepElevation, double? mappedElevation, CancellationToken ct)
    {
        var geometry = await db.GeofileFeatures.AsNoTracking()
            .Where(f => f.GeofileId == geofileId && f.Id == sourceId)
            .Select(f => f.Geom)
            .FirstOrDefaultAsync(ct);
        if (geometry is null)
        {
            return null;
        }

        geometry = ImportCandidateService.SinglePartOf(geometry);
        geometry.SRID = 4326;
        return geometry is Point point ? WithElevation(point, keepElevation, mappedElevation) : geometry;
    }

    /// <summary>
    /// The point as stored: Z carries the altitude when this candidate keeps one, and the point
    /// is flat when it does not. GPS altitude is the least reliable of the three numbers a
    /// handheld reports, so leaving it empty is a real answer rather than a way of losing data —
    /// and the file is the only place an altitude can come from.
    /// </summary>
    private static Point WithElevation(Point point, bool keepElevation, double? mappedElevation)
    {
        if (!keepElevation)
        {
            return new Point(new Coordinate(point.X, point.Y)) { SRID = 4326 };
        }

        var z = mappedElevation ?? (double.IsNaN(point.Coordinate.Z) ? null : point.Coordinate.Z);
        return z is null
            ? new Point(new Coordinate(point.X, point.Y)) { SRID = 4326 }
            : new Point(new CoordinateZ(point.X, point.Y, z.Value)) { SRID = 4326 };
    }

    private static decimal? AltitudeOf(bool keepElevation, CandidateSummary candidate, Geometry geometry)
    {
        if (!keepElevation)
        {
            return null;
        }

        var z = candidate.SourceElevation
            ?? (geometry.Coordinate is { } c && !double.IsNaN(c.Z) ? c.Z : null);
        return z is null ? null : (decimal)z;
    }

    private static Point AsPoint(Geometry geometry) =>
        geometry as Point
        ?? throw new ImportCommitException(
            "import.geometry_not_point", "A cave or an entrance is a position, so its candidate must be a point.");

    // ---------- taxonomy codes ----------

    /// <summary>
    /// The taxonomy rows a commit needs, read once. Rules name kinds by code because a code is
    /// what survives being sent to another installation; the identities they resolve to are
    /// local, and a code that resolves to nothing is a rule written against a taxonomy this
    /// installation does not have.
    /// </summary>
    private sealed record Taxonomies(
        IReadOnlyDictionary<string, long> CaveTypes,
        IReadOnlyDictionary<string, long> EntranceTypes,
        IReadOnlyDictionary<string, long> FeatureTypes)
    {
        public static async Task<Taxonomies> LoadAsync(SilexGisDbContext db, CancellationToken ct) => new(
            await db.CaveTypes.AsNoTracking().ToDictionaryAsync(t => t.Code, t => t.Id, StringComparer.OrdinalIgnoreCase, ct),
            await db.EntranceTypes.AsNoTracking().ToDictionaryAsync(t => t.Code, t => t.Id, StringComparer.OrdinalIgnoreCase, ct),
            await db.FeatureTypes.AsNoTracking()
                .Where(t => t.BoundKind == FeatureKind.Generic)
                .ToDictionaryAsync(t => t.Code, t => t.Id, StringComparer.OrdinalIgnoreCase, ct));

        public long CaveType(string? code) => Resolve(CaveTypes, code ?? DefaultCaveTypeCode, "cave type");

        public long EntranceType(string? code) =>
            Resolve(EntranceTypes, code ?? DefaultEntranceTypeCode, "entrance type");

        public long FeatureType(string? code) => code is null
            ? throw new ImportCommitException(
                "import.feature_type_missing", "A surface feature needs a kind, and no rule named one.")
            : Resolve(FeatureTypes, code, "feature type");

        private static long Resolve(IReadOnlyDictionary<string, long> map, string code, string what) =>
            map.TryGetValue(code, out var id)
                ? id
                : throw new ImportCommitException(
                    "import.type_unknown", $"This installation has no {what} called '{code}'.");
    }
}
