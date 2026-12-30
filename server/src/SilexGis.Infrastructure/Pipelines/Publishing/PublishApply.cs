// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>How an apply ended: applied, or failed with a code; and the staged files no row took, to delete once it has committed.</summary>
public sealed record ApplyOutcome(bool Applied, string? FailedCode, IReadOnlyList<StagedFile> Unused);

/// <summary>
/// Applies a publication in one transaction: the link locked, the publisher asked again, every
/// slot's thing locked by its writer, the plan made a third time from the facts as they are under
/// those locks — and that plan applied, each write under a savepoint of its own.
/// </summary>
/// <remarks>
/// <para>
/// What changed since the files were staged is never an error. An action whose file was not
/// staged for it as it now stands, or that needs a power nobody agreed to, is withheld as changed
/// meanwhile; a writer's own refusal of a state the planner knows — busy, gone — rolls back to its
/// savepoint and is withheld with its code; a document whose head moved under this same
/// transaction is written again once from the new head. Anything else fails the apply, and the
/// transaction takes everything with it: Live, the slots and the things stay as they were.
/// </para>
/// <para>
/// Every live slot of the targets published is tended whatever its action's outcome, the record's
/// figures are written, the slots, the output rows, the result and the stage move, and what follows
/// a publication is queued — all in the same transaction, so nothing of it is seen unless it commits.
/// </para>
/// </remarks>
public sealed class PublishApply(
    SilexGisDbContext db,
    PublishFactsReader factsReader,
    PublisherFitness fitness,
    IPublishedVersionWriter versions,
    ICaveRecordWriter records,
    PublicationFollowUps followUps,
    IChangeContext changes,
    TimeProvider clock)
{
    private const string WriteSavepoint = "publish_slot_write";
    private const string NotHeadCode = "file.not_head";

    public async Task<ApplyOutcome> ApplyAsync(
        PipelinePublication publication,
        StagedRelease staging,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(staging);
        var files = staging.Outputs;
        ArgumentNullException.ThrowIfNull(publication);
        ArgumentNullException.ThrowIfNull(files);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PipelineStoreSql.LockProjectAsync(db, publication.PipelineProjectId, ct);
        await db.Entry(publication).ReloadAsync(ct);
        var project = await db.PipelineProjects.FirstOrDefaultAsync(p => p.Id == publication.PipelineProjectId, ct);
        if (project is null || publication.Status != PipelinePublicationStatus.Applying)
        {
            // Ended by another runner meanwhile: what its row still lists is no row's, applied or
            // failed alike, and is handed back to be deleted — the caller clears the list after.
            var ended = publication.Status is PipelinePublicationStatus.Applied or PipelinePublicationStatus.Failed;
            return new ApplyOutcome(
                publication.Status == PipelinePublicationStatus.Applied,
                publication.ErrorCode,
                ended ? PublicationStaged.Read(publication) : []);
        }

        var release = await db.PipelineReleases.AsNoTracking().FirstAsync(r => r.Id == publication.PipelineReleaseId, ct);
        var read = await ReleaseManifests.LoadAsync(db, release, ct);
        var staged = PublicationStaged.Read(publication);

        // The publisher is asked once more, under the lock: what was true when the button was
        // pressed, or when the job started, is not relied on.
        if (publication.PublishedBy is not { } publisherId)
        {
            return await FailAsync(transaction, publication, PublishCodes.PublisherGone, staged, ct);
        }

        // Every history row the publication writes names whoever it is for, whether a person pressed
        // the button or it runs automatically in their name.
        changes.ActFor(publisherId);

        // Under the lock the mode route and the settings route take too: an automatic publication
        // whose mode was switched off or changed hands since it was decided is not applied.
        var automatic = publication.Mode == PipelinePublicationMode.Automatic;
        if (automatic && !AutoPublishRules.StillAutomaticAs(
                project.PublishMode, project.AutoPublishBy, project.AutoPublishPowers, publication.PublishedBy, publication.Acknowledged))
        {
            return await FailAsync(transaction, publication, PublishCodes.DefinitionChanged, staged, ct);
        }

        var verdict = await fitness.CheckAsync(publisherId, project, release, publication.Targets, ct);
        if (PublisherFitness.CodeOf(verdict) is { } unfit)
        {
            return await FailAsync(transaction, publication, unfit, staged, ct);
        }

        var publisher = await AccessContextResolver.ResolveAsync(db, publisherId, ct);
        var facts = await factsReader.ReadAsync(
            project, read.Manifest, publication.Targets, publisher, automatic, forUpdate: true, ct);
        var ask = new PublishAsk(
            publication.Targets,
            publication.Kind == PipelinePublicationKind.Rollback,
            publication.Acknowledged.ToHashSet(StringComparer.Ordinal),
            read.CaveRecord,
            files.Keys.ToHashSet());
        var plan = PublishPlanner.Plan(read.Manifest, facts, ask);
        if (plan.Refusal is { } refusal)
        {
            return await FailAsync(transaction, publication, refusal, staged, ct);
        }

        // The standing agreement's limits, on the plan that is applied: what a person did since the
        // job's own look is not applied over by an agreement that could not have given it.
        if (automatic && AutoPublishRules.StandingRefusal(plan, ask.Acknowledged, facts.Settings.PublishedAutomaticallySinceSwitch) is { } standing)
        {
            if (await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == project.CaveFeatureId, ct) is { } linkCave)
            {
                await followUps.PauseAsync(project, standing, linkCave, ct);
            }

            return await FailAsync(transaction, publication, standing, staged, ct);
        }

        // One survey version per cave the publication writes to, made before the writers that file under it.
        var caves = new Dictionary<Guid, Feature>();
        foreach (var caveId in plan.Actions.Select(a => a.CaveId).Concat(plan.CaveRecord.Select(c => (Guid?)c.CaveId)).OfType<Guid>().Distinct())
        {
            caves[caveId] = await db.Features.FirstAsync(f => f.Id == caveId, ct);
        }

        var writtenCaves = plan.Actions.Where(a => a.Kind is PublishActionKind.Create or PublishActionKind.Update).Select(a => a.CaveId!.Value)
            .Concat(plan.CaveRecord.Where(c => c.WithheldCode is null).Select(c => c.CaveId))
            .Distinct()
            .ToList();
        Guid? archiveCave = null;
        if (read.Manifest.ArchiveOnly && writtenCaves.Count == 0)
        {
            // A release of sources alone is its version under the link's own cave: made by its first
            // publication, found again by every later one, and never taken back for writing nothing.
            caves[project.CaveFeatureId] = await db.Features.FirstAsync(f => f.Id == project.CaveFeatureId, ct);
            writtenCaves.Add(project.CaveFeatureId);
            archiveCave = project.CaveFeatureId;
        }

        var made = new Dictionary<Guid, PublishedVersion>();
        foreach (var caveId in writtenCaves)
        {
            var targetId = caveId == project.CaveFeatureId
                ? null
                : plan.Actions.Where(a => a.CaveId == caveId).Select(a => a.TargetId)
                    .Concat(plan.CaveRecord.Where(c => c.CaveId == caveId).Select(c => c.TargetId)).First();
            made[caveId] = await versions.MakeAsync(project, release, publication, targetId, caves[caveId], publisher, staging.Sources, ct);
        }

        await db.SaveChangesAsync(ct);

        // Models first, then the rest, each in the manifest's order.
        var applied = plan.Actions.Select(a => new AppliedAction(a)).ToList();
        var slots = await db.PipelineSlots
            .Where(s => s.PipelineProjectId == project.Id && s.RetiredAt == null)
            .ToListAsync(ct);
        var order = Enumerable.Range(0, applied.Count)
            .OrderBy(i => applied[i].Action.Role == PipelineSlotRole.Model ? 0 : 1)
            .ThenBy(i => i)
            .ToList();
        foreach (var i in order)
        {
            var action = applied[i].Action;
            if (action.Kind is not (PublishActionKind.Create or PublishActionKind.Update))
            {
                applied[i] = applied[i] with { EntityId = EntityOf(slots.FirstOrDefault(s => s.Id == action.SlotId)) };
                continue;
            }

            var writer = factsReader.WriterOf(action.Role);
            if (writer is null)
            {
                applied[i] = new AppliedAction(Withheld(action, PublishCodes.CreateForbidden));
                continue;
            }

            var slot = action.SlotId is { } slotId ? slots.FirstOrDefault(s => s.Id == slotId) : null;
            var output = read.Outputs.First(o => o.TargetId == action.TargetId && o.OutputId == action.OutputId && o.Sha256 == action.Sha256);
            var version = made[action.CaveId!.Value];
            var key = new StagedFor(action.TargetId, action.OutputId, action.Role, action.Kind, action.Sha256!);
            var write = new SlotWrite(
                publication, release, output, [files[key]],
                action.Kind == PublishActionKind.Update ? slot : null,
                caves[action.CaveId!.Value], version.Survey, version.Version, publisher, action.Kind);

            var (written, refusedCode) = await WriteAsync(transaction, writer, write, ct);
            if (written is null)
            {
                applied[i] = new AppliedAction(Withheld(action, refusedCode!), EntityOf(slot));
                continue;
            }

            slot ??= NewSlot(project, action, slots);
            SetEntity(slot, action.Role, written.EntityId);
            slot.LastReleaseId = release.Id;
            slot.LastSha256 = action.Sha256;
            slot.LastPublicationId = publication.Id;
            applied[i] = new AppliedAction(action with { SlotId = slot.Id }, written.EntityId, written.StoredFileId, written.Notes);
            await db.SaveChangesAsync(ct);
        }

        var record = new List<CaveRecordChange>(plan.CaveRecord.Where(c => c.WithheldCode is not null));
        foreach (var cave in plan.CaveRecord.Where(c => c.WithheldCode is null).GroupBy(c => c.CaveId))
        {
            record.AddRange(await records.WriteAsync(cave.Key, [.. cave], publisher, ct));
        }

        // The caves something was written to: an output applied, or a figure of the record changed.
        var wroteTo = applied
            .Where(a => a.Action.Kind is PublishActionKind.Create or PublishActionKind.Update && a.Action.CaveId is not null)
            .Select(a => a.Action.CaveId!.Value)
            .Concat(record.Where(c => c.WithheldCode is null).Select(c => c.CaveId))
            .Distinct()
            .ToList();

        // A cave every write to was refused keeps no version of this publication. Taken back before
        // the slots are tended, so no thing of the cave is moved onto a version that is then gone.
        foreach (var caveId in made.Keys.Where(c => c != archiveCave && !wroteTo.Contains(c)).ToList())
        {
            await versions.WithdrawAsync(made[caveId], ct);
            made.Remove(caveId);
        }

        Guid[] covered = [.. release.CoveredCaves.Union(publication.CoveredCaves)];

        // Whatever each action's outcome, what must hold of every thing the targets' slots name.
        foreach (var slot in slots.Where(s => publication.Targets.Contains(s.TargetId, StringComparer.Ordinal) && caves.ContainsKey(s.CaveFeatureId)))
        {
            if (factsReader.WriterOf(slot.Role) is not { } writer || EntityOf(slot) is null)
            {
                continue;
            }

            var notes = await writer.TendAsync(
                slot, caves[slot.CaveFeatureId], covered, made.GetValueOrDefault(slot.CaveFeatureId)?.Version, publisher, ct);
            var at = applied.FindIndex(a => a.Action.SlotId == slot.Id);
            if (at >= 0)
            {
                applied[at] = applied[at] with { Notes = Merge(applied[at].Notes, notes) };
            }

        }

        // A thing that holds this release's file byte for byte: "latest" for it answers this release.
        foreach (var same in applied.Where(a => a.Action.Kind == PublishActionKind.Unchanged))
        {
            if (slots.FirstOrDefault(s => s.Id == same.Action.SlotId) is { } slot)
            {
                slot.LastReleaseId = release.Id;
                slot.LastSha256 = same.Action.Sha256;
                slot.LastPublicationId = publication.Id;
            }
        }

        var planned = plan.CaveRecord.ToList();
        var (result, rows) = PublicationResult.Build(
            publication.Id, read.Manifest, publication.Targets, applied, [.. record.OrderBy(c => planned.IndexOf(Original(plan, c)))]);
        db.PipelinePublicationOutputs.AddRange(rows);
        publication.Result = result.ToJson();

        var stage = await db.PipelineStages.FirstOrDefaultAsync(
            s => s.PipelineProjectId == project.Id && s.Name == publication.Stage, ct);
        if (stage is null)
        {
            stage = new PipelineStage { PipelineProjectId = project.Id, Name = publication.Stage, CaveFeatureId = project.CaveFeatureId };
            db.PipelineStages.Add(stage);
        }
        else
        {
            publication.PreviousReleaseId = stage.PipelineReleaseId;
        }

        stage.PipelineReleaseId = release.Id;
        stage.PipelinePublicationId = publication.Id;

        var taken = applied
            .Where(a => a.Action.Kind is PublishActionKind.Create or PublishActionKind.Update)
            .Select(a => new StagedFor(a.Action.TargetId, a.Action.OutputId, a.Action.Role, a.Action.Kind, a.Action.Sha256!))
            .ToHashSet();
        // A source is taken when a row of this transaction names its file: a version taken back, or one
        // found already made, leaves it to be deleted with the rest.
        var sourcePaths = staged.Where(s => s.Source is not null).Select(s => s.Path).ToList();
        if (sourcePaths.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        var filed = sourcePaths.Count == 0
            ? []
            : (await db.StoredFiles.Where(f => sourcePaths.Contains(f.StoragePath)).Select(f => f.StoragePath).ToListAsync(ct)).ToHashSet();
        var unused = staged.Where(s => s.Source is null ? !taken.Contains(s.Key) : !filed.Contains(s.Path)).ToList();
        publication.Status = PipelinePublicationStatus.Applied;
        publication.FinishedAt = clock.GetUtcNow();
        publication.Staged = PublicationStaged.Write(unused);
        if (publication.Mode == PipelinePublicationMode.Manual)
        {
            project.PublishPausedCode = null;
            project.PublishPausedSince = null;
        }

        await followUps.QueueAsync(publication, wroteTo, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new ApplyOutcome(true, null, unused);
    }

    /// <summary>
    /// One write under a savepoint: what it made, or the code it was withheld with. Everything the
    /// apply did before is saved first, so what the change tracker holds when a write is refused is
    /// that write's alone, and goes with its savepoint.
    /// </summary>
    private async Task<(SlotWritten? Written, string? Code)> WriteAsync(
        IDbContextTransaction transaction, ISlotWriter writer, SlotWrite write, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            await db.SaveChangesAsync(ct);
            await transaction.CreateSavepointAsync(WriteSavepoint, ct);
            try
            {
                var written = await writer.WriteAsync(write, ct);
                await db.SaveChangesAsync(ct);
                await transaction.ReleaseSavepointAsync(WriteSavepoint, ct);
                return (written, null);
            }
            catch (SlotRefused refused)
            {
                await UndoAsync(transaction, ct);
                return (null, refused.Code);
            }
            catch (DocumentWriteException e) when (e.Code == NotHeadCode)
            {
                // A revision added by another write of this same transaction: once more from the new head.
                await UndoAsync(transaction, ct);
                if (attempt > 0)
                {
                    return (null, PublishCodes.ChangedMeanwhile);
                }
            }
        }
    }

    private async Task UndoAsync(IDbContextTransaction transaction, CancellationToken ct)
    {
        await transaction.RollbackToSavepointAsync(WriteSavepoint, ct);
        foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State != EntityState.Unchanged).ToList())
        {
            if (entry.State == EntityState.Added)
            {
                entry.State = EntityState.Detached;
            }
            else
            {
                await entry.ReloadAsync(ct);
            }
        }
    }

    private async Task<ApplyOutcome> FailAsync(
        IDbContextTransaction transaction, PipelinePublication publication, string code, IReadOnlyList<StagedFile> staged, CancellationToken ct)
    {
        publication.Status = PipelinePublicationStatus.Failed;
        publication.ErrorCode = code;
        publication.FinishedAt = clock.GetUtcNow();
        await followUps.FailedAsync(publication, ct);

        // The staged files stay listed until they are deleted, after the commit.
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new ApplyOutcome(false, code, staged);
    }

    /// <summary>A new slot of the link for <paramref name="action"/>'s output, in its cave, added and listed with the others.</summary>
    private PipelineSlot NewSlot(PipelineProject project, PublishAction action, List<PipelineSlot> slots)
    {
        var slot = new PipelineSlot
        {
            PipelineProjectId = project.Id,
            TargetId = action.TargetId,
            OutputId = action.OutputId,
            Role = action.Role,
            CaveFeatureId = action.CaveId!.Value,
        };
        db.PipelineSlots.Add(slot);
        slots.Add(slot);
        return slot;
    }

    private static PublishAction Withheld(PublishAction action, string code) =>
        action with { Kind = PublishActionKind.Withheld, Code = code, ChangedByHand = false };

    private static CaveRecordChange Original(PublishPlan plan, CaveRecordChange written) =>
        plan.CaveRecord.FirstOrDefault(c => c.TargetId == written.TargetId && c.CaveId == written.CaveId && c.Field == written.Field) ?? written;

    private static Guid? EntityOf(PipelineSlot? slot) => slot?.Role switch
    {
        PipelineSlotRole.Model => slot.SurveyModelId,
        PipelineSlotRole.Document => slot.DocumentId,
        PipelineSlotRole.MapSheet => slot.GeoreferencedMapId,
        PipelineSlotRole.VectorLayer => slot.GeofileId,
        _ => null,
    };

    private static void SetEntity(PipelineSlot slot, PipelineSlotRole role, Guid entityId)
    {
        slot.SurveyModelId = role == PipelineSlotRole.Model ? entityId : null;
        slot.DocumentId = role == PipelineSlotRole.Document ? entityId : null;
        slot.GeoreferencedMapId = role == PipelineSlotRole.MapSheet ? entityId : null;
        slot.GeofileId = role == PipelineSlotRole.VectorLayer ? entityId : null;
    }

    private static SlotNotes Merge(SlotNotes? written, SlotNotes tended) => written is null
        ? tended
        : new SlotNotes(
            written.Narrowed || tended.Narrowed,
            written.Detached || tended.Detached,
            Math.Max(written.AttachedElsewhere, tended.AttachedElsewhere),
            written.TieRestored || tended.TieRestored,
            written.AdoptedFromVersion ?? tended.AdoptedFromVersion);
}
