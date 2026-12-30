// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Domain.Settings;
using SilexGis.Domain.Trips;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Trips;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Workers;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Features.History;

public sealed record HistoryEventDto(
    long Id,
    DateTimeOffset At,
    Guid? UserId,
    string? UserName,
    /// <summary>created | updated | deleted | exported (a cave's survey sent to a build machine).</summary>
    string Action,
    /// <summary>Audit type name: "Feature:Cave" | "Feature:CaveEntrance" | "Attachment" | "TripLog" | …</summary>
    string EntityType,
    string EntityId,
    /// <summary>Per-property diff/snapshot with noise and protection-redacted props removed.</summary>
    JsonElement? Changes,
    /// <summary>Names removed by location protection ([] otherwise) — the UI renders "hidden".</summary>
    string[] RedactedProperties,
    /// <summary>
    /// What wrote the change: a web edit, a file import, a phone upload, a restore, an undo, a job…
    /// Null for history written before it was recorded.
    /// </summary>
    ChangeSource? Source,
    /// <summary>Groups every event one logical action wrote (one request, one upload, one undo). Null for older history.</summary>
    Guid? ChangeSetId,
    /// <summary>The import batch (an upload or a file import) the change belongs to, when it belongs to one.</summary>
    Guid? ImportBatchId,
    /// <summary>
    /// For an "exported" event of a cave: the build machine its survey was sent to, once for each
    /// build and machine. Such events are shown only to who may change the cave and see its builds.
    /// </summary>
    HistorySentToDto? SentTo = null);

/// <summary>The machine a file of a cave's survey was sent to, to be built there.</summary>
/// <param name="Machine">Its name then.</param>
/// <param name="AnswersForIt">Who answered for it then; null when that account is gone.</param>
public sealed record HistorySentToDto(string Machine, string? AnswersForIt);

/// <summary>
/// Per-entity change history, derived from the audit trail. A feature's timeline covers its
/// whole containment subtree (an entrance's move shows in its cave's history, a cave's edit in
/// its karst area's) plus the satellites pointing at it; non-feature entities keep the stamped
/// parent pointer. Protection-of-history redaction mirrors the live DTO masking.
/// </summary>
public static class HistoryEndpoints
{
    /// <summary>
    /// Audit type names of the feature world. Matched as a closed set rather than by prefix:
    /// FeatureLink/FeatureShare/FeatureType share the leading word without being feature rows,
    /// and equality keeps the (entity_type, entity_id) index usable.
    /// </summary>
    private static readonly string[] FeatureTypeNames =
        [.. Enum.GetValues<FeatureKind>().Select(FeatureAudit.TypeName)];

    public static RouteGroupBuilder MapHistoryEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/history", ListAsync)
            .WithTags("History")
            .WithSummary("Change history for an entity (features incl. their subtree), optionally only the events of one import batch; protection-redacted, visibility-gated.");
        api.MapPost("/history/restore", HistoryRestoreEndpoint.RestoreAsync)
            .WithValidation<HistoryRestoreRequest>()
            .WithTags("History")
            .WithSummary("Put fields of a feature back to their value before one edit of its history; answers per field.");
        return api;
    }

    private static async Task<Results<Ok<PagedResult<HistoryEventDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        FeatureProtection protection,
        DrawnPointDisclosure points,
        IAppSettingsService settings,
        string? entityType,
        Guid? entityId,
        int? page,
        int? pageSize,
        Guid? importBatchId,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        if (ctx is null || user is null)
        {
            return TypedResults.Unauthorized();
        }

        // Existence of an entity the caller cannot read is never disclosed (404, not 403/400).
        var query = entityType is null || entityId is null
            ? null
            : await TimelineAsync(db, access, ctx, entityType, entityId.Value, ct);
        if (query is null)
        {
            return ApiProblems.NotFound("history.entity_not_found");
        }

        // Narrowed after the timeline is chosen, so the visibility of the entity is decided first
        // and the batch id only picks among events the caller may already read. It lets a screen
        // ask what one upload did to a row without the page being filled by the row's later,
        // unrelated history.
        if (importBatchId is { } batchId)
        {
            query = query.Where(a => a.ImportBatchId == batchId);
        }

        var (p, size) = Paging.Normalize(page, pageSize);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(a => a.Id)
            .Skip(Paging.Offset(p, size)).Take(size)
            .ToListAsync(ct);

        // What a build machine was sent has a record with more in it than a cave's timeline may say:
        // two names are taken out of it, and it is not shown as the row's changes.
        var sent = rows
            .Where(r => r.EntityType == WorkerDownloadAudit.EntityType)
            .Select(r => (r.Id, Served: WorkerDownloadAudit.Parse(r.Changes)))
            .Where(r => r.Served is not null)
            .ToDictionary(r => r.Id, r => r.Served!);

        // Names are resolved after the page materialises rather than joined in: the label a user
        // may be shown under is a rule, not a column, and it lives in one place.
        var labels = await ProfileDirectory.ResolveLabelsAsync(
            db, user, rows.Where(r => r.UserId is not null).Select(r => r.UserId!.Value)
                .Concat(sent.Values.Select(d => d.OperatorUserId).OfType<Guid>()), ct);

        var parsed = rows
            .Select(r => (
                Row: r,
                UserName: r.UserId is { } actor ? labels.GetValueOrDefault(actor) : null,
                Changes: r.EntityType == WorkerDownloadAudit.EntityType ? null : ParseChanges(r.Changes)))
            .ToList();

        // Protection-of-history: one batched lookup drives both redaction inputs. A row's own
        // coordinate fields are governed by the feature the row belongs to, and the feature
        // references inside its diff by their targets — both are hidden under exactly the same
        // rule (the caller may not see that feature's exact location), so one set answers both.
        // Beside it, the references are asked whether their feature may be read at all: a cave
        // nobody protected has no position to withhold and may still be kept from this caller.
        var involved = new HashSet<Guid>();
        var named = new HashSet<Guid>();
        foreach (var (row, _, changes) in parsed)
        {
            if (GoverningFeatureId(row) is { } governing)
            {
                involved.Add(governing);
            }

            named.UnionWith(HistoryProtection.NamedFeatureIds(changes));
        }

        involved.UnionWith(named);
        var hidden = await protection.RedactedLinkTargetIdsAsync(ctx, involved, ct);
        var unreadable = await protection.UnreadableNamedIdsAsync(ctx, named, ct);

        // Whether an attachment row may name what it points at is the association rule's
        // answer, not this page's. It needs one fact the audit row does not carry — whether
        // the document behind the attachment has coordinates of its own — so that is looked
        // up for the attachment rows on this page, and the installation's setting is read
        // once beside it. A document the caller may not read is not named either, as the list
        // of attachments leaves it out: a report of a trip into a cave kept from them hangs on a
        // trip they may read.
        var attached = parsed.Where(x => x.Row.EntityType == nameof(Attachment)).ToList();
        var filesByAttachment = await FilesOfAttachmentsAsync(db, attached, ct);
        var carriesOwnPosition = await GeotaggedFileIdsAsync(db, parsed.Select(x => x.Row), ct);
        var hung = attached
            .Where(x => GoverningFeatureId(x.Row) is not null)
            .SelectMany(x => filesByAttachment[x.Row.EntityId!]
                .Select(file => new FileAccessRules.FeatureLink(file, GoverningFeatureId(x.Row)!.Value)))
            .Distinct()
            .ToList();
        var withheldFiles = await WithheldFileIdsAsync(
            db, ctx, hung, [.. filesByAttachment.SelectMany(x => x.Value)], ct);
        var revealAssociations = (await settings.GetProtectionAsync(ct)).RevealProtectedAssociations;

        // A timeline is always one entity's, so whether this caller may change that entity is
        // one question for the whole page rather than one per row. It matters for rows that
        // carry a part told to a narrower audience than the row itself.
        var mayWriteSubject = await MayWriteSubjectAsync(db, access, ctx, entityType, entityId, ct);

        // A camp's child rows name things governed apart from the camp — the trip a membership row
        // joined, the person a roster row records — and a camp reaches a wider audience than
        // either. Which of them this caller may read is resolved once for the page, by the same
        // questions the camp's own listings ask, so the timeline cannot become the one surface
        // that hands over what the others withhold. The two are asked differently because they
        // are governed differently: a trip is protected in its own right, so the readable ones
        // are picked out by the visibility walk the camp's trip listing uses, while reading
        // people is a right held across the board or not at all — one answer for the page, the
        // same one the live roster demands before it will name anybody.
        var readableMembers = await ReadableMemberTripIdsAsync(
            db, ctx, parsed.Select(x => (x.Row.EntityType, x.Changes)), ct);
        var peopleHidden = !CaverDirectory.MayReadPeople(ctx);

        // The points somebody drew on a trip or a camp are quoted here to whoever is shown them
        // exactly on its page, and to nobody else. Asked of the record as though it holds one:
        // the shape standing now may be a line drawn over the point an earlier change recorded.
        var drawnPointsHidden = entityId is not { } subject
            || await DrawnPointsHiddenAsync(db, points, ctx, entityType, subject, ct);

        // The answers a trip's or an event's own list would show this caller now, which is what its
        // timeline may repeat to somebody who does not run it.
        List<TripInvitation> invitations = mayWriteSubject || !parsed.Any(x => x.Row.EntityType == nameof(TripInvitation))
            ? []
            : await db.TripInvitations.AsNoTracking()
                .Where(x => x.TripLogId == entityId || x.EventId == entityId)
                .ToListAsync(ct);
        invitations.RemoveAll(x => !TripInvitationDisclosure.IsOnTheListFor(x, mayWriteSubject));

        var items = parsed.Select(r =>
        {
            var governing = GoverningFeatureId(r.Row);
            var governingHidden = governing is { } id && hidden.Contains(id);
            var associationHidden = r.Row.EntityType == nameof(Attachment)
                && (AssociationProtection.IsWithheld(
                        new FeatureAssociation(governing, carriesOwnPosition.Contains(r.Row.EntityId!)),
                        exactViewOfTarget: !governingHidden,
                        revealAssociations)
                    || (filesByAttachment.TryGetValue(r.Row.EntityId!, out var files) && files.Any(withheldFiles.Contains)));
            var isInvitation = r.Row.EntityType == nameof(TripInvitation);
            var onTheList = isInvitation ? InvitationOf(r.Row, r.Changes, invitations) : null;
            var (changes, redacted) = HistoryProtection.Redact(
                r.Row.EntityType!, r.Changes, governingHidden, hidden.Contains,
                unreadable.Contains, associationHidden, mayWriteSubject, peopleHidden,
                id => !readableMembers.Contains(id), onTheList, drawnPointsHidden);

            // People answer for themselves, so whoever wrote a change of an invitation is usually
            // the person it is about: where the invitation is withheld, so is the writer.
            var writerHidden = isInvitation && onTheList is null && !mayWriteSubject;
            return new HistoryEventDto(
                r.Row.Id, r.Row.At, writerHidden ? null : r.Row.UserId, writerHidden ? null : r.UserName, r.Row.Action,
                r.Row.EntityType!, r.Row.EntityId!,
                changes is null ? null : JsonSerializer.SerializeToElement(changes),
                [.. redacted],
                r.Row.Source,
                r.Row.ChangeSetId,
                r.Row.ImportBatchId,
                sent.GetValueOrDefault(r.Row.Id) is { } served
                    ? new HistorySentToDto(
                        served.WorkerName, served.OperatorUserId is { } answers ? labels.GetValueOrDefault(answers) : null)
                    : null);
        }).ToList();

        return TypedResults.Ok(new PagedResult<HistoryEventDto>(items, p, size, total));
    }

    /// <summary>
    /// Whether the points drawn on the trip or camp a timeline is about are kept from the caller.
    /// </summary>
    private static async Task<bool> DrawnPointsHiddenAsync(
        SilexGisDbContext db,
        DrawnPointDisclosure points,
        AccessContext ctx,
        string? entityType,
        Guid entityId,
        CancellationToken ct)
    {
        if (!RouteEnums.TryParse<AttachedEntityType>(entityType, out var type))
        {
            return true;
        }

        switch (type)
        {
            case AttachedEntityType.TripLog:
                var tripOwner = await db.TripLogs.AsNoTracking()
                    .Where(x => x.Id == entityId).Select(x => x.OwnerUserId).FirstOrDefaultAsync(ct);
                return (await points.ForTripsAsync(ctx, [new DrawnRecord(entityId, tripOwner, HoldsPoint: true)], ct))
                    .AreCoarse(entityId);
            case AttachedEntityType.Expedition:
                var campOwner = await db.Expeditions.AsNoTracking()
                    .Where(x => x.Id == entityId).Select(x => x.OwnerUserId).FirstOrDefaultAsync(ct);
                return (await points.ForCampsAsync(ctx, [new DrawnRecord(entityId, campOwner, HoldsPoint: true)], ct))
                    .AreCoarse(entityId);
            default:
                return true;
        }
    }

    /// <summary>
    /// Whether the caller may change the entity a timeline is about, by the same check its own write
    /// routes make — asked of trips, club events and camps, and answered "no" for every other, which
    /// is what the redaction reads as "show nothing extra".
    /// </summary>
    private static async Task<bool> MayWriteSubjectAsync(
        SilexGisDbContext db,
        IAccessService access,
        AccessContext ctx,
        string? entityType,
        Guid? entityId,
        CancellationToken ct) =>
        entityId is { } id
        && RouteEnums.TryParse<AttachedEntityType>(entityType, out var type)
        && type is AttachedEntityType.TripLog or AttachedEntityType.Event or AttachedEntityType.Expedition
        && await FileAccessRules.CanWriteEntityAsync(db, access, ctx, type, id, ct);

    /// <summary>
    /// The invitation one history row is about, among those standing on this trip or event, or null
    /// when it is no longer there.
    /// </summary>
    /// <remarks>
    /// Found by its key, and for the row that records its creation by the person it names: that row
    /// is written before the database has numbered the invitation, so it carries no usable key.
    /// </remarks>
    private static TripInvitation? InvitationOf(
        AuditEntry row, JsonObject? changes, IReadOnlyCollection<TripInvitation> standing)
    {
        if (long.TryParse(row.EntityId, out var key) && key > 0)
        {
            return standing.FirstOrDefault(x => x.Id == key);
        }

        return changes?[nameof(TripInvitation.CaverId)]?["new"] is JsonValue value
            && value.TryGetValue<string>(out var text) && Guid.TryParse(text, out var caverId)
                ? standing.FirstOrDefault(x => x.CaverId == caverId)
                : null;
    }

    /// <summary>
    /// Of the trips this page's camp-membership rows name, the ones this caller may read.
    /// </summary>
    /// <remarks>
    /// Asked once for the whole page rather than once per row, and only about the ids those rows
    /// actually name — a timeline holding none of them asks nothing. A trip is protected in its
    /// own right, so the answer comes from the same visibility walk the camp's trip listing uses.
    /// </remarks>
    private static async Task<HashSet<Guid>> ReadableMemberTripIdsAsync(
        SilexGisDbContext db,
        AccessContext ctx,
        IEnumerable<(string? EntityType, JsonObject? Changes)> rows,
        CancellationToken ct)
    {
        var trips = new HashSet<Guid>();
        foreach (var (entityType, changes) in rows)
        {
            if (entityType == nameof(ExpeditionTrip))
            {
                CollectReferencedIds(changes, nameof(ExpeditionTrip.TripLogId), trips);
            }
        }

        if (trips.Count == 0)
        {
            return [];
        }

        var ids = trips.ToList();
        return [.. await db.TripLogs.AsNoTracking()
            .VisibleTo(ctx, AccessDomain.TripLogs)
            .Where(t => ids.Contains(t.Id))
            .Select(t => t.Id)
            .ToListAsync(ct)];
    }

    /// <summary>
    /// The audit rows making up one entity's timeline, or null when the caller may not read
    /// the entity (indistinguishable from "does not exist" by design).
    /// </summary>
    private static async Task<IQueryable<AuditEntry>?> TimelineAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, string entityType, Guid entityId, CancellationToken ct)
    {
        var all = db.AuditEntries.AsNoTracking();
        var rows = all
            .Where(a => a.Action == AuditActions.Created
                || a.Action == AuditActions.Updated
                || a.Action == AuditActions.Deleted)
            // Permission-grant history stays on the admin audit page, not the public timeline.
            .Where(a => a.EntityType != nameof(AccessEntry));

        // Every physical feature is addressed uniformly: the kind lives in the rows, not in the
        // query parameter ("Feature:Cave", "Feature:Generic", …).
        if (string.Equals(entityType, FeatureAudit.RootName, StringComparison.OrdinalIgnoreCase))
        {
            if (!await db.Features.AsNoTracking().VisibleTo(ctx, db.Features, db.FeatureSetMembers).AnyAsync(f => f.Id == entityId, ct))
            {
                return null;
            }

            // Subtree scope resolved from the containment closure at read time instead of from a
            // pointer stamped when the row was written: it covers any depth, and it follows
            // re-parenting immediately (a cave moved under another area takes its history along).
            // Soft-deleted descendants stay in scope — their deletion is precisely the event a
            // timeline exists to show — while descendants the caller may not read contribute
            // nothing, so a private child cannot leak through its parent's timeline.
            var scope = await db.Features.AsNoTracking().IgnoreQueryFilters()
                .VisibleTo(ctx, db.Features, db.FeatureSetMembers)
                .Where(f => db.FeatureAncestors.Any(a => a.AncestorId == entityId && a.FeatureId == f.Id))
                .Select(f => f.Id)
                .ToListAsync(ct);

            // The trail keys entities as text (it spans mixed key types), so the id set crosses
            // the boundary as strings — same format the audit interceptor writes.
            var keys = scope.Select(id => id.ToString()).ToList();
            var changes = rows.Where(a =>
                (a.EntityType != null && FeatureTypeNames.Contains(a.EntityType)
                    && a.EntityId != null && keys.Contains(a.EntityId))
                || (a.RootEntityType == FeatureAudit.RootName
                    && a.RootEntityId != null && keys.Contains(a.RootEntityId)));

            // To which machines a cave's survey was sent is told to whoever may change that cave and
            // see its repository's builds, and a reader is not told that anything was left out.
            var sent = await SentCallerMayBeToldAsync(db, access, ctx, keys, ct);
            return sent.Count == 0 ? changes : changes.Concat(all.Where(a => sent.Contains(a.Id)));
        }

        // A phone's recording and its scans have no timeline here: their rows name the recording's
        // cave and each scan's place, which a reader of the recording (its club) may not be
        // allowed to learn, and no history rule redacts them.
        if (!RouteEnums.TryParse<AttachedEntityType>(entityType, out var type)
            || type is AttachedEntityType.TripRecording or AttachedEntityType.TripRecordingPoint
            || !await FileAccessRules.CanReadEntityAsync(db, access, ctx, type, entityId, ct))
        {
            return null;
        }

        var clr = AttachedEntityTypes.ClrName(type);
        var key = entityId.ToString();
        return rows.Where(a => (a.EntityType == clr && a.EntityId == key)
            || (a.RootEntityType == clr && a.RootEntityId == key));
    }

    /// <summary>
    /// The entries that say which build machine was sent the survey of one of the caves with these
    /// keys, one for each build and machine, as far as the caller may be told: they may change that
    /// cave, and they place it and every other cave of the build exactly.
    /// </summary>
    /// <remarks>
    /// The second half is the rule of the builds themselves: who may not place one of a repository's
    /// caves is told there is no such repository. An entry here says that there is one, so an editor
    /// from whom a protected cave's place is kept is not shown it.
    /// </remarks>
    private static async Task<List<long>> SentCallerMayBeToldAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, List<string> keys, CancellationToken ct)
    {
        // One of its own, for a question only: no protected place is shown by asking, so it is not
        // counted as a look at one.
        var protection = new FeatureProtection(db, access);
        var told = new List<long>();
        var changes = new Dictionary<string, bool>(StringComparer.Ordinal);
        var places = new Dictionary<Guid, bool>();
        foreach (var (id, key, served) in await WorkerDownloadsSql.FirstOfEachBuildAsync(db, keys, ct))
        {
            if (!changes.TryGetValue(key, out var may))
            {
                // Also a cave in the bin: its deletion is on the same timeline.
                var cave = ParseGuid(key) is { } caveId
                    ? await db.Features.AsNoTracking().IgnoreQueryFilters().FirstOrDefaultAsync(f => f.Id == caveId, ct)
                    : null;
                changes[key] = may = cave is not null
                    && (await access.DecideAsync(ctx, AccessAction.Write, cave, ct)).Allowed
                    && await SurveyModelVisibility.VisibleAsync(access, protection, ctx, cave, ct);
            }

            foreach (var other in served.Caves.Where(c => c != ParseGuid(key)))
            {
                if (may && !places.TryGetValue(other, out may))
                {
                    places[other] = may = await PlacesAsync(other);
                }
            }

            if (may)
            {
                told.Add(id);
            }
        }

        return told;

        // One in the bin is placed by nobody, one that is gone for good by a full administrator alone.
        async Task<bool> PlacesAsync(Guid caveId) =>
            await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == caveId, ct) is { } cave
                ? await SurveyModelVisibility.VisibleAsync(access, protection, ctx, cave, ct)
                : ctx.IsFullAdmin && (await PipelineCaves.GoneAsync(db, [caveId], ct)).Count == 1;
    }

    private static JsonObject? ParseChanges(string? json) =>
        string.IsNullOrEmpty(json) ? null : JsonNode.Parse(json) as JsonObject;

    // The feature whose protected ancestry governs a row's own coordinate fields: the feature
    // itself for a feature row, the pointed-at feature for a satellite of one (survey models,
    // attachments, taggings). Null for rows that merely reference a feature — those go through
    // the link-target predicate instead. Unresolvable ids stay null and the row is treated as
    // ungoverned only for its own fields; a missing feature never yields exact view.
    private static Guid? GoverningFeatureId(AuditEntry row) =>
        row.EntityType is { } type && FeatureAudit.IsFeatureType(type) ? ParseGuid(row.EntityId)
        : row.RootEntityType == FeatureAudit.RootName ? ParseGuid(row.RootEntityId)
        : null;

    /// <summary>
    /// The files each attachment row on this page is about, by the row's key: those its diff names,
    /// and the one the attachment holds now, since most rows — an edited caption — name none.
    /// </summary>
    private static async Task<Dictionary<string, HashSet<Guid>>> FilesOfAttachmentsAsync(
        SilexGisDbContext db,
        IReadOnlyCollection<(AuditEntry Row, string? UserName, JsonObject? Changes)> rows,
        CancellationToken ct)
    {
        var files = new Dictionary<string, HashSet<Guid>>();
        foreach (var (row, _, changes) in rows)
        {
            if (!files.TryGetValue(row.EntityId!, out var ids))
            {
                files[row.EntityId!] = ids = [];
            }

            CollectReferencedIds(changes, nameof(Attachment.FileId), ids);
        }

        var attachmentIds = files.Keys.Select(ParseGuid).OfType<Guid>().ToList();
        if (attachmentIds.Count > 0)
        {
            foreach (var standing in await db.Attachments.AsNoTracking()
                         .Where(a => attachmentIds.Contains(a.Id))
                         .Select(a => new { a.Id, a.FileId })
                         .ToListAsync(ct))
            {
                files[standing.Id.ToString()].Add(standing.FileId);
            }
        }

        return files;
    }

    /// <summary>
    /// Of the files these attachment rows are about, the ones the list of the entity's attachments
    /// would leave out for this caller, asked as that list asks: by the document's own rules, with
    /// the reach the attachment gives, and that reach missing where a feature's attachment does not
    /// carry its file to them.
    /// </summary>
    /// <remarks>
    /// The reach is taken as given for a file since taken off, too: the row says what hung here
    /// while it hung, and only a rule about the document withholds that. A file that is gone is not
    /// in the answer — there is nothing left of it to decide by.
    /// </remarks>
    private static async Task<HashSet<Guid>> WithheldFileIdsAsync(
        SilexGisDbContext db,
        AccessContext ctx,
        IReadOnlyCollection<FileAccessRules.FeatureLink> hung,
        HashSet<Guid> fileIds,
        CancellationToken ct)
    {
        if (fileIds.Count == 0 || ctx.IsFullAdmin)
        {
            return [];
        }

        var held = await (from file in db.StoredFiles.AsNoTracking()
                          where fileIds.Contains(file.Id)
                          join version in db.DocumentVersions.AsNoTracking() on file.DocumentVersionId equals version.Id
                          join document in db.Documents.AsNoTracking().IgnoreQueryFilters() on version.DocumentId equals document.Id
                          select new { FileId = file.Id, Document = document })
            .ToListAsync(ct);
        var cabinetReach = await DocumentAccessRules.CabinetReachAsync(
            db, ctx, AccessAction.Read, [.. held.Select(x => x.Document.Id).Distinct()], ct);
        var unreaching = (await FileAccessRules.UnreachingFeatureLinksAsync(db, ctx, hung, ct))
            .Select(l => l.FileId)
            .ToHashSet();
        return
        [
            .. held.Where(x => !DocumentAccessRules.AllowedByOwnRulesOrAttachment(
                    ctx, x.Document, AccessAction.Read, cabinetReach, reachedByAttachment: !unreaching.Contains(x.FileId)))
                .Select(x => x.FileId),
        ];
    }

    /// <summary>Both sides of one id-bearing property in a diff, where they parse as ids.</summary>
    private static void CollectReferencedIds(JsonObject? changes, string property, HashSet<Guid> ids)
    {
        if (changes?[property] is not JsonObject pair)
        {
            return;
        }

        foreach (var side in new[] { pair["old"], pair["new"] })
        {
            if (side is JsonValue value && value.TryGetValue<string>(out var text)
                && Guid.TryParse(text, out var id))
            {
                ids.Add(id);
            }
        }
    }

    /// <summary>
    /// Of the attachment rows on this page, the ids of those whose file carries a capture
    /// point of its own. Resolved from the attachment as it stands now rather than from the
    /// diff, because most rows never mention the file at all — a caption edit does not — and
    /// what matters is the document the pairing would place today.
    /// </summary>
    /// <remarks>
    /// An attachment that no longer exists, or whose file is gone, is reported as carrying a
    /// position. That is the closed direction: the pairing stays withheld, which is where the
    /// timeline was before it could ask this question at all.
    /// </remarks>
    private static async Task<HashSet<string>> GeotaggedFileIdsAsync(
        SilexGisDbContext db, IEnumerable<AuditEntry> rows, CancellationToken ct)
    {
        var attachmentIds = rows
            .Where(r => r.EntityType == nameof(Attachment))
            .Select(r => ParseGuid(r.EntityId))
            .OfType<Guid>()
            .Distinct()
            .ToList();
        if (attachmentIds.Count == 0)
        {
            return [];
        }

        var plain = await db.Attachments.AsNoTracking()
            .Where(a => attachmentIds.Contains(a.Id))
            .Join(db.StoredFiles.AsNoTracking(), a => a.FileId, f => f.Id, (a, f) => new { a.Id, f.Geom })
            .Where(x => x.Geom == null)
            .Select(x => x.Id)
            .ToListAsync(ct);

        var resolved = plain.Select(id => id.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. attachmentIds.Select(id => id.ToString()).Where(id => !resolved.Contains(id))];
    }

    private static Guid? ParseGuid(string? value) => Guid.TryParse(value, out var g) ? g : null;
}
