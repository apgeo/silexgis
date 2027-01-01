// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Documents;


/// <summary>
/// A parsed attachment/tagging target: EITHER any feature (<see cref="EntityType"/> null,
/// <see cref="Id"/> is a feature id) OR a non-feature entity addressed by the polymorphic
/// pair — mirroring the XOR shape the attachment/tagging rows store.
/// </summary>
public readonly record struct AttachmentTarget(AttachedEntityType? EntityType, Guid Id)
{
    public bool IsFeature => EntityType is null;
}


/// <summary>
/// Who may access a stored file: its uploader, a full administrator, or anyone with Read
/// access to at least one object the file is attached to. Attachment targets are either
/// features (real FK) or non-feature entities (polymorphic pair), so readability is
/// resolved per world here — the single home for that mapping. Caving-group targets
/// (club logo, club documents): read = member of that group or Read on the group record
/// per the access walk; write = Write on the group record — membership alone stops
/// implying management, exactly as the roster role does.
/// </summary>
public static class FileAccessRules
{
    public static async Task<bool> CanAccessAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, StoredFile file, CancellationToken ct)
    {
        if (ctx.IsFullAdmin || await DocumentQueries.UploaderOfFileAsync(db, file.Id, ct) == ctx.UserId)
        {
            return true;
        }

        var links = await db.Attachments.AsNoTracking()
            .Where(a => a.FileId == file.Id)
            .Select(a => new { a.FeatureId, a.EntityType, a.EntityId })
            .ToListAsync(ct);

        foreach (var link in links)
        {
            var readable = link.FeatureId is { } featureId
                ? await CanReadFeatureAsync(db, ctx, featureId, ct)
                    && (await UnreachingFeatureLinksAsync(db, ctx, [new FeatureLink(file.Id, featureId)], ct)).Count == 0
                : await CanReadEntityAsync(db, access, ctx, link.EntityType!.Value, link.EntityId!.Value, ct);
            if (readable)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>One file hung on one feature.</summary>
    public readonly record struct FeatureLink(Guid FileId, Guid FeatureId);

    /// <summary>
    /// Of some attachments of files to features, the ones that do not carry their file to this
    /// caller even where the caller reads the feature: a document that draws a survey, hung on a
    /// feature whose exact position the caller may not see, or drawing another cave they may not place.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A survey upload's documents — the plan and elevation the compiler draws, and the exports the
    /// device sends along — are the cave's passages over a grid, so they are a position as surely
    /// as the survey's sources are. The upload hangs them on the cave so its readers find them
    /// there, and the plain reach through an attachment would then hand them to every reader of
    /// the cave, including one the cave's position is kept from. For these documents the
    /// attachment reaches only a caller who may also place the feature exactly: the cave's survey
    /// terms, the same ones every route of the upload itself answers on. A drawing saved out of a
    /// linked repository's build may draw every cave the build covered, so it reaches only a caller
    /// who may read each of them and place it as well: a cave opened to a club does not show that club a
    /// private one beside it. One in the bin is read by nobody meanwhile and asks only for the placing,
    /// and one purged for good is placed by nobody. One a linked repository publishes asks of the caves beside
    /// the one it hangs on what such a document asks anywhere else, which is <see cref="DrawnCaves"/>'s to say: a
    /// private cave that is not protected does not close it. It is decided at every
    /// read, so protecting a cave or making it private later withholds what was hung on it earlier,
    /// whatever audience the document itself was given. (Protecting a cave also narrows that audience to the uploader,
    /// one way — see <see cref="SurveyUploadDocuments.NarrowOnProtectionAsync"/>.)
    /// </para>
    /// <para>
    /// The rule narrows only this reach. A document's own rules — its owner, its entries, its
    /// audience — still decide it first; every other document hung on a protected feature is read
    /// through it as before, with only the pairing withheld. Which documents draw a survey is
    /// decided by <see cref="SurveyUploadDocuments.DrawingASurvey"/>.
    /// </para>
    /// <para>
    /// This is the one place that decides it. Both forms of the file check ask it, the write check
    /// through an attachment asks it too, and so does
    /// every listing that takes reach through an attachment as given because the caller was
    /// authorised for the object the rows hang on.
    /// </para>
    /// </remarks>
    public static async Task<HashSet<FeatureLink>> UnreachingFeatureLinksAsync(
        SilexGisDbContext db, AccessContext ctx, IReadOnlyCollection<FeatureLink> links, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(links);
        if (links.Count == 0 || ctx.IsFullAdmin)
        {
            return [];
        }

        var fileIds = links.Select(l => l.FileId).Distinct().ToList();
        var surveyFiles = await (
                from file in db.StoredFiles.AsNoTracking()
                where fileIds.Contains(file.Id)
                join version in db.DocumentVersions.AsNoTracking() on file.DocumentVersionId equals version.Id
                join document in db.Documents.AsNoTracking().IgnoreQueryFilters().DrawingASurvey(db)
                    on version.DocumentId equals document.Id
                select new { file.Id, DocumentId = document.Id, document.WrittenByRepository, document.BuildCaves })
            .ToDictionaryAsync(f => f.Id, ct);
        if (surveyFiles.Count == 0)
        {
            return [];
        }

        var surveyLinks = links.Where(l => surveyFiles.ContainsKey(l.FileId)).ToList();
        var protection = ProtectionOf(db);
        var published = surveyFiles.Values.Where(f => f.WrittenByRepository)
            .Select(f => new Drawing(f.DocumentId, null, f.BuildCaves, DrawingKind.Document))
            .ToList();
        var open = published.Count == 0 ? [] : (await DrawnCaves.JudgeAsync(db, protection, ctx, published, ct)).Open;
        Guid[] saved = [.. surveyFiles.Values.Where(f => !f.WrittenByRepository).SelectMany(f => f.BuildCaves ?? []).Distinct()];
        var placeable = await protection.ExactViewIdsAsync(ctx, [.. surveyLinks.Select(l => l.FeatureId).Concat(saved).Distinct()], ct);
        var unreadable = await protection.UnreadableIdsAsync(ctx, saved, ct);
        return [.. surveyLinks.Where(l => !placeable.Contains(l.FeatureId) || !Reaches(l.FileId))];

        bool Reaches(Guid fileId)
        {
            var file = surveyFiles[fileId];
            return file.WrittenByRepository
                ? open.Contains(file.DocumentId)
                : (file.BuildCaves ?? []).All(c => placeable.Contains(c) && !unreadable.Contains(c));
        }
    }

    /// <summary>
    /// The same question as <see cref="CanAccessAsync"/>, asked about many files at once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Asking one at a time costs a round trip per file and another per object that file
    /// hangs on, which a listing turns into a query storm — and the answers do not depend on
    /// each other, so the work is the same work done separately. This resolves each world
    /// once for the whole batch instead — which of the named features are readable, which of
    /// the trips, and so on — so the number of queries is set by how many kinds of thing the
    /// files hang on, not by how many files there are.
    /// </para>
    /// <para>
    /// It must answer identically to the one-at-a-time form, and it does so by asking the
    /// same questions rather than by reimplementing them — the feature filter is the one the
    /// single check uses, the walk-governed worlds go through the filter their point check is
    /// pinned to agree with, and the caving-group rule is called outright, since it needs no
    /// storage. A test runs both forms over the same mixed fixture and compares.
    /// </para>
    /// <para>
    /// One difference, and it is in this form's favour: two files naming each other send the
    /// single check recursing until the stack runs out, while this one walks each file once
    /// and settles. Nothing can author that pair anyway — a file is not an accepted
    /// attachment target — so the forms agree on every row the system can actually hold, and
    /// differ only where the other one has no answer to give at all.
    /// </para>
    /// </remarks>
    public static async Task<HashSet<Guid>> ReadableFileIdsAsync(
        SilexGisDbContext db, AccessContext ctx, IReadOnlyCollection<Guid> fileIds, CancellationToken ct)
    {
        var ids = fileIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        if (ctx.IsFullAdmin)
        {
            return [.. ids];
        }

        // A file can name another file as its target, and that one can name a third, so what
        // is really being asked about is a closure rather than a list. It is collected first,
        // in whole rounds: every file in it needs the same handful of world lookups, and doing
        // those once for all of them is the whole point of this form. A file enters the set
        // once and is never revisited, which is also what lets two files naming each other
        // settle here instead of recursing until the stack runs out.
        var closure = new HashSet<Guid>(ids);
        var links = new List<AttachmentLink>();
        var frontier = ids;
        while (frontier.Count > 0)
        {
            var round = await db.Attachments.AsNoTracking()
                .Where(a => frontier.Contains(a.FileId))
                .Select(a => new AttachmentLink(a.FileId, a.FeatureId, a.EntityType, a.EntityId))
                .ToListAsync(ct);
            links.AddRange(round);

            var next = new List<Guid>();
            foreach (var link in round)
            {
                if (link.EntityType == AttachedEntityType.StoredFile && closure.Add(link.EntityId!.Value))
                {
                    next.Add(link.EntityId!.Value);
                }
            }

            frontier = next;
        }

        // Uploading covers the whole closure, not just what was asked about: a file the caller
        // uploaded is a readable step on the way to one that names it.
        var readable = ctx.UserId is { } userId
            ? await DocumentQueries.FileIdsUploadedByAsync(db, userId, [.. closure], ct)
            : [];
        if (links.Count == 0)
        {
            readable.IntersectWith(ids);
            return readable;
        }

        var readableFeatureIds = await ReadableIdsAsync(
            db.Features.AsNoTracking().VisibleTo(ctx, db.Features, db.FeatureSetMembers).Select(f => f.Id),
            [.. links.Where(l => l.FeatureId != null).Select(l => l.FeatureId!.Value)],
            ct);
        var unreachingFeatureLinks = await UnreachingFeatureLinksAsync(
            db,
            ctx,
            [.. links
                .Where(l => l.FeatureId is { } featureId && readableFeatureIds.Contains(featureId))
                .Select(l => new FeatureLink(l.FileId, l.FeatureId!.Value))
                .Distinct()],
            ct);
        var readableTripIds = await ReadableIdsAsync(
            db.TripLogs.AsNoTracking().VisibleTo(ctx, AccessDomain.TripLogs).Select(t => t.Id),
            EntityIdsOf(links, AttachedEntityType.TripLog),
            ct);
        var readableGeofileIds = await ReadableGeofileIdsAsync(db, ctx, EntityIdsOf(links, AttachedEntityType.Geofile), ct);
        var readableMapIds = await ReadableMapIdsAsync(db, ctx, EntityIdsOf(links, AttachedEntityType.GeoreferencedMap), ct);
        var readableViewIds = await ReadableIdsAsync(
            db.MapViews.AsNoTracking().VisibleTo(ctx, AccessDomain.MapViews).Select(v => v.Id),
            EntityIdsOf(links, AttachedEntityType.MapView),
            ct);
        var readableExpeditionIds = await ReadableIdsAsync(
            db.Expeditions.AsNoTracking().VisibleTo(ctx, AccessDomain.Expeditions).Select(e => e.Id),
            EntityIdsOf(links, AttachedEntityType.Expedition),
            ct);

        // A recording reads under the trip domain, and a scan reads as the recording it belongs
        // to: a scan that has been removed, or whose recording has, hangs nothing readable.
        var visibleRecordings = db.TripRecordings.AsNoTracking().VisibleTo(ctx, AccessDomain.TripLogs);
        var readableRecordingIds = await ReadableIdsAsync(
            visibleRecordings.Select(r => r.Id),
            EntityIdsOf(links, AttachedEntityType.TripRecording),
            ct);
        var readableScanIds = await ReadableIdsAsync(
            db.TripRecordingPoints.AsNoTracking()
                .Where(p => p.DeletedAt == null && visibleRecordings.Any(r => r.Id == p.RecordingId))
                .Select(p => p.Id),
            EntityIdsOf(links, AttachedEntityType.TripRecordingPoint),
            ct);

        // Repeated until nothing new turns up, because one file becoming readable can be the
        // reason another one is, and the two can appear in either order. The set only grows
        // and every file can enter it once, so this ends — and it ends on the same answer the
        // one-at-a-time form reaches by recursing, without any of the recursion.
        var groups = links.GroupBy(l => l.FileId).ToList();
        bool grew;
        do
        {
            grew = false;
            foreach (var group in groups)
            {
                if (readable.Contains(group.Key))
                {
                    continue;
                }

                var reachable = group.Any(l => l.FeatureId is { } featureId
                    ? readableFeatureIds.Contains(featureId)
                        && !unreachingFeatureLinks.Contains(new FeatureLink(l.FileId, featureId))
                    : l.EntityType switch
                    {
                        AttachedEntityType.TripLog => readableTripIds.Contains(l.EntityId!.Value),
                        AttachedEntityType.CavingGroup => CanReadCavingGroupTarget(ctx, l.EntityId!.Value),
                        AttachedEntityType.Geofile => readableGeofileIds.Contains(l.EntityId!.Value),
                        AttachedEntityType.GeoreferencedMap => readableMapIds.Contains(l.EntityId!.Value),
                        AttachedEntityType.MapView => readableViewIds.Contains(l.EntityId!.Value),
                        AttachedEntityType.Expedition => readableExpeditionIds.Contains(l.EntityId!.Value),
                        AttachedEntityType.TripRecording => readableRecordingIds.Contains(l.EntityId!.Value),
                        AttachedEntityType.TripRecordingPoint => readableScanIds.Contains(l.EntityId!.Value),
                        AttachedEntityType.StoredFile => readable.Contains(l.EntityId!.Value),
                        _ => false,
                    });
                if (reachable)
                {
                    readable.Add(group.Key);
                    grew = true;
                }
            }
        }
        while (grew);

        readable.IntersectWith(ids);
        return readable;

        static List<Guid> EntityIdsOf(IEnumerable<AttachmentLink> rows, AttachedEntityType wanted) =>
            [.. rows.Where(r => r.EntityType == wanted).Select(r => r.EntityId!.Value).Distinct()];
    }

    /// <summary>One attachment row, reduced to what deciding readability needs.</summary>
    private readonly record struct AttachmentLink(
        Guid FileId, Guid? FeatureId, AttachedEntityType? EntityType, Guid? EntityId);

    /// <summary>Intersects candidate ids with an already-filtered id query (empty → empty, no round trip).</summary>
    private static async Task<HashSet<Guid>> ReadableIdsAsync(
        IQueryable<Guid> visibleIds, IReadOnlyList<Guid> candidates, CancellationToken ct) =>
        candidates.Count == 0
            ? []
            : [.. await visibleIds.Where(id => candidates.Contains(id)).ToListAsync(ct)];

    /// <summary>
    /// Who may modify a file's document (upload a new version, list/delete superseded ones):
    /// a full administrator, the uploader of the version being evaluated, or anyone with Write
    /// on at least one object that version's file is attached to. A shared document is one
    /// document — a new version moves every attachment, so Write on any one attached object
    /// suffices. Evaluate against the file the document currently serves, which is the row
    /// attachments point at.
    /// <para>
    /// Writing through an attachment is held to the same reach as reading through it: a survey
    /// upload's document hung on a feature whose exact position the caller may not see is not
    /// written through that feature either. Rights to edit the cave are not a reason to replace,
    /// rename, re-file or delete a drawing of its passages the caller is not allowed to look at.
    /// </para>
    /// </summary>
    public static async Task<bool> CanWriteFileAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, StoredFile head, CancellationToken ct)
    {
        if (ctx.IsFullAdmin || await DocumentQueries.UploaderOfFileAsync(db, head.Id, ct) == ctx.UserId)
        {
            return true;
        }

        var links = await db.Attachments.AsNoTracking()
            .Where(a => a.FileId == head.Id)
            .Select(a => new { a.FeatureId, a.EntityType, a.EntityId })
            .ToListAsync(ct);

        foreach (var link in links)
        {
            var writable = link.FeatureId is { } featureId
                ? await CanWriteFeatureAsync(db, access, ctx, featureId, ct)
                    && (await UnreachingFeatureLinksAsync(db, ctx, [new FeatureLink(head.Id, featureId)], ct)).Count == 0
                : await CanWriteEntityAsync(db, access, ctx, link.EntityType!.Value, link.EntityId!.Value, ct);
            if (writable)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Read access to a parsed polymorphic target (feature or non-feature).</summary>
    public static Task<bool> CanReadTargetAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, AttachmentTarget target, CancellationToken ct) =>
        target.EntityType is { } entityType
            ? CanReadEntityAsync(db, access, ctx, entityType, target.Id, ct)
            : CanReadFeatureAsync(db, ctx, target.Id, ct);

    /// <summary>Write access to a parsed polymorphic target (feature or non-feature).</summary>
    public static Task<bool> CanWriteTargetAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, AttachmentTarget target, CancellationToken ct) =>
        target.EntityType is { } entityType
            ? CanWriteEntityAsync(db, access, ctx, entityType, target.Id, ct)
            : CanWriteFeatureAsync(db, access, ctx, target.Id, ct);

    /// <summary>
    /// Read access to any feature, whatever its kind — the shared visibility filter.
    /// Soft-deleted features are invisible via the model-level query filter.
    /// </summary>
    public static Task<bool> CanReadFeatureAsync(
        SilexGisDbContext db, AccessContext ctx, Guid featureId, CancellationToken ct) =>
        db.Features.AsNoTracking()
            .VisibleTo(ctx, db.Features, db.FeatureSetMembers)
            .AnyAsync(f => f.Id == featureId, ct);

    /// <summary>Write access to any feature (attach/detach files, tag/untag).</summary>
    public static async Task<bool> CanWriteFeatureAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, Guid featureId, CancellationToken ct)
    {
        var feature = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == featureId, ct);
        return feature is not null
            && (await access.DecideAsync(ctx, AccessAction.Write, feature, ct)).Allowed;
    }

    /// <summary>Read access to a non-feature polymorphic target.</summary>
    public static async Task<bool> CanReadEntityAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx,
        AttachedEntityType entityType, Guid entityId, CancellationToken ct)
    {
        switch (entityType)
        {
            case AttachedEntityType.TripLog:
                return await CanEntityAsync(db, access, ctx, db.TripLogs, entityId, AccessAction.Read, ct);

            case AttachedEntityType.CavingGroup:
                return CanReadCavingGroupTarget(ctx, entityId);

            case AttachedEntityType.Geofile:
                return await CanGeofileAsync(db, access, ctx, entityId, AccessAction.Read, ct);

            case AttachedEntityType.GeoreferencedMap:
                return await CanMapAsync(db, access, ctx, entityId, AccessAction.Read, ct);

            case AttachedEntityType.MapView:
                return await CanEntityAsync(db, access, ctx, db.MapViews, entityId, AccessAction.Read, ct);

            case AttachedEntityType.Expedition:
                return await CanEntityAsync(db, access, ctx, db.Expeditions, entityId, AccessAction.Read, ct);

            // Reading an event's own trail takes the right to read the event and nothing besides,
            // the same question its own routes ask. Without this the answers about an event are
            // recorded against it and reachable through no timeline at all — a trail written and
            // never readable, which looks exactly like a page with nothing on it.
            case AttachedEntityType.Event:
                return await CanEntityAsync(db, access, ctx, db.Events, entityId, AccessAction.Read, ct);

            case AttachedEntityType.TripRecording:
                return await CanEntityAsync(db, access, ctx, db.TripRecordings, entityId, AccessAction.Read, ct);

            case AttachedEntityType.TripRecordingPoint:
                return await CanRecordingOfScanAsync(db, access, ctx, entityId, AccessAction.Read, ct);

            case AttachedEntityType.StoredFile:
                // A file named as a thing of its own — its tags, its history — is the document it
                // belongs to, decided by the document's walk as the file routes decide it. Asked
                // of the uploader and the attachments alone, a rule that keeps the document from
                // somebody would not reach either page.
                return await DocumentQueries.FileSubjectAsync(db, entityId, ct) is { } read
                    && await DocumentAccessRules.CanReadFileAsync(db, access, ctx, read, ct);

            default:
                return false;
        }
    }

    /// <summary>Write access to a non-feature polymorphic target (attach/detach files, tag/untag).</summary>
    public static async Task<bool> CanWriteEntityAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx,
        AttachedEntityType entityType, Guid entityId, CancellationToken ct)
    {
        switch (entityType)
        {
            case AttachedEntityType.TripLog:
                return await CanEntityAsync(db, access, ctx, db.TripLogs, entityId, AccessAction.Write, ct);

            case AttachedEntityType.CavingGroup:
                return HoldsOnCavingGroupRecord(ctx, entityId, AccessAction.Write);

            case AttachedEntityType.Geofile:
                return await CanGeofileAsync(db, access, ctx, entityId, AccessAction.Write, ct);

            case AttachedEntityType.GeoreferencedMap:
                return await CanMapAsync(db, access, ctx, entityId, AccessAction.Write, ct);

            case AttachedEntityType.MapView:
                return await CanEntityAsync(db, access, ctx, db.MapViews, entityId, AccessAction.Write, ct);

            case AttachedEntityType.Expedition:
                return await CanEntityAsync(db, access, ctx, db.Expeditions, entityId, AccessAction.Write, ct);

            // Attaching a document to an event, or tagging one, takes the right to write the
            // event and nothing besides — the same question its own edit route asks. The
            // agenda, the minutes and the course material are what a club actually files against
            // a date, and a reader who may not change the event may not change what it carries.
            case AttachedEntityType.Event:
                return await CanEntityAsync(db, access, ctx, db.Events, entityId, AccessAction.Write, ct);

            case AttachedEntityType.TripRecording:
                return await CanEntityAsync(db, access, ctx, db.TripRecordings, entityId, AccessAction.Write, ct);

            case AttachedEntityType.TripRecordingPoint:
                return await CanRecordingOfScanAsync(db, access, ctx, entityId, AccessAction.Write, ct);

            case AttachedEntityType.StoredFile:
                // Writing a file's tags is writing the document, decided against the file it
                // currently serves (the row attachments/taggings point at) whichever of its files
                // was named.
                return await DocumentQueries.FileSubjectAsync(db, entityId, ct) is { } written
                    && await DocumentAccessRules.CanWriteFileAsync(db, access, ctx, written, ct);

            default:
                return false;
        }
    }

    /// <summary>
    /// Read of a caving-group-attached object (logo, club documents, member-scoped map
    /// layers): membership via the caller's caver, or a grant naming THIS group. One
    /// home for the rule — the map/attachment paths use it too.
    /// </summary>
    /// <remarks>
    /// Deliberately not the plain walk: every account holds domain-wide
    /// <c>CavingGroups · Read</c> so the group directory is browsable, and a club's
    /// documents are not its directory entry. Only a decision anchored on this very
    /// group (an object-scope entry — what the per-group managers seed carries) widens
    /// past membership.
    /// </remarks>
    public static bool CanReadCavingGroupTarget(AccessContext ctx, Guid cavingGroupId) =>
        ctx.CavingGroupIds.Contains(cavingGroupId)
        || HoldsOnCavingGroupRecord(ctx, cavingGroupId, AccessAction.Read);

    /// <summary>
    /// The access walk against a caving-group record itself, counted only when the
    /// decision rests on an entry naming the group (Object level) or on full
    /// administration. Group records carry no owner/visibility trio, so entries alone
    /// decide — the pure evaluator suffices and no storage round-trip is needed.
    /// </summary>
    private static bool HoldsOnCavingGroupRecord(AccessContext ctx, Guid cavingGroupId, AccessAction action)
    {
        var decision = AccessEvaluator.Decide(
            ctx,
            AccessDomain.CavingGroups,
            action,
            new AccessTargetFacts { ObjectId = cavingGroupId });
        return decision.Allowed
            && (decision.Source == AccessDecisionSource.FullAdministrators
                || decision.Level == AccessLevel.Object);
    }

    /// <summary>
    /// A scan inside a recording has no access decision of its own: what may be done to it is what
    /// may be done to the recording it belongs to. A scan that has been removed answers no.
    /// </summary>
    private static async Task<bool> CanRecordingOfScanAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, Guid scanId,
        AccessAction action, CancellationToken ct)
    {
        var recordingId = await db.TripRecordingPoints.AsNoTracking()
            .Where(p => p.Id == scanId && p.DeletedAt == null)
            .Select(p => (Guid?)p.RecordingId)
            .FirstOrDefaultAsync(ct);
        return recordingId is { } id
            && await CanEntityAsync(db, access, ctx, db.TripRecordings, id, action, ct);
    }

    /// <summary>
    /// Read or Write through a geofile. A layer tied to a cave is the cave's outline, so it carries
    /// nothing to a caller who may not see that cave's exact position: not what is attached to it, and
    /// not the right to change what is attached to it — whatever the caller holds on the layer itself.
    /// The one rule is the layer's own (<see cref="Geodata.GeofileReads"/>); it is asked here, at every
    /// read, so a cave protected after a document was hung on its layer withholds that document too.
    /// </summary>
    private static async Task<bool> CanGeofileAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, Guid geofileId, AccessAction action,
        CancellationToken ct)
    {
        var geofile = await Geodata.GeofileReads.FindAsync(
            db, ProtectionOf(db, access), ctx, geofileId, tracked: false, ct);
        return geofile is not null && (await access.DecideAsync(ctx, action, geofile, ct)).Allowed;
    }

    /// <summary>
    /// The batch form of Read through a geofile (<see cref="CanGeofileAsync"/>): of <paramref name="ids"/>,
    /// the layers the caller is shown — readable by the walk and not tied to a cave they may not place.
    /// </summary>
    private static async Task<HashSet<Guid>> ReadableGeofileIdsAsync(
        SilexGisDbContext db, AccessContext ctx, IReadOnlyList<Guid> ids, CancellationToken ct) =>
        ids.Count == 0
            ? []
            : await Geodata.GeofileReads.ShownIdsAsync(
                db, ProtectionOf(db), ctx, ids, ct);

    /// <summary>
    /// Read or Write through a georeferenced map — a raster or a map sheet. A map tied to a cave is drawn
    /// over the cave's ground, so it carries nothing to a caller who may not place that cave: not what is
    /// attached to it, not its tags, not its history, and not the right to change any of them — whatever
    /// the caller holds on the map itself. The one rule is the map's own
    /// (<see cref="Geodata.GeoreferencedMapReads"/>), asked at every read.
    /// </summary>
    private static async Task<bool> CanMapAsync(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, Guid mapId, AccessAction action,
        CancellationToken ct)
    {
        var map = await Geodata.GeoreferencedMapReads.FindAsync(
            db, ProtectionOf(db, access), ctx, mapId, tracked: false, ct);
        return map is not null && (await access.DecideAsync(ctx, action, map, ct)).Allowed;
    }

    /// <summary>The batch form of Read through a map (<see cref="CanMapAsync"/>).</summary>
    private static async Task<HashSet<Guid>> ReadableMapIdsAsync(
        SilexGisDbContext db, AccessContext ctx, IReadOnlyList<Guid> ids, CancellationToken ct) =>
        ids.Count == 0
            ? []
            : await Geodata.GeoreferencedMapReads.ShownIdsAsync(db, ProtectionOf(db), ctx, ids, ct);

    /// <summary>
    /// Who may place what exactly, as the reach rules here ask it — a survey upload's drawing hung on a
    /// feature, and anything hung on a layer or a map tied to a cave. They ask the same question of the
    /// same service, so they read it from here; the static rules have no service of their own unless the
    /// caller hands one in.
    /// </summary>
    private static Permissions.FeatureProtection ProtectionOf(SilexGisDbContext db, IAccessService? access = null) =>
        new(db, access ?? new Permissions.AccessService(db));

    /// <summary>Load-and-check for walk-governed non-feature entities.</summary>
    private static async Task<bool> CanEntityAsync<T>(
        SilexGisDbContext db, IAccessService access, AccessContext ctx, IQueryable<T> set, Guid id,
        AccessAction action, CancellationToken ct)
        where T : class, IProtectedEntity
    {
        var entity = await set.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct);
        return entity is not null
            && (await access.DecideAsync(ctx, action, entity, ct)).Allowed;
    }
}
