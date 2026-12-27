// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Notifications;

/// <summary>One thing a notification is about.</summary>
public readonly record struct NotificationTarget(NotificationTargetKind Kind, Guid Id);

/// <summary>
/// What a notification is about, decided again at the moment somebody reads it — in the
/// application, or in the copy that leaves it.
/// </summary>
/// <remarks>
/// <para>
/// A producer freezes a rendered name and a path into the notification when it queues it, and by
/// the time the recipient opens their inbox they may have lost the right to open the thing it
/// names — a grant withdrawn, a caving group left, an object made private. Nothing about the
/// stored row moves when that happens, so a list that simply printed what was frozen would hand
/// out a name and a working link to something the reader may no longer see, outside every filter
/// the ordinary read paths apply.
/// </para>
/// <para>
/// The same rule already runs once, in the pass that decides who is told about a protected row at
/// all: nobody is told about something they could not open, decided from their own access as it
/// stands rather than assumed from their being named on the row. This is that rule applied a
/// second time, at the moments it can have gone stale: when the inbox is read, and when a copy
/// is about to be sent. Both ask here, so a mail never says what the inbox would not.
/// </para>
/// <para>
/// In the inbox a row whose target is withheld is still listed, with its category and its date. Dropping it
/// would be its own kind of leak — a reader could tell that something had happened and been taken
/// away by the gap it left — and it would also hide from somebody that they had lost access at
/// all. The outbound copy is simply not sent: a mail that could name nothing would only say to
/// look at the inbox, where the row already is.
/// </para>
/// </remarks>
public static class NotificationReadability
{
    /// <summary>
    /// Of some notifications of one reader, the ones about something this reader may not open
    /// right now: neither their wording nor their link may be shown or sent. A notification that
    /// names nothing is never among them; one that names a kind without an id cannot be checked,
    /// and is.
    /// </summary>
    public static async Task<HashSet<long>> WithheldAsync(
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        AccessContext ctx,
        IReadOnlyCollection<Notification> rows,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var readable = await ReadableAsync(
            db, access, protection, ctx, [.. rows.Select(TargetOf).OfType<NotificationTarget>().Distinct()], ct);
        return
        [
            .. rows
                .Where(row => row.TargetKind is not null
                    && !(TargetOf(row) is { } target && readable.Contains(target)))
                .Select(row => row.Id),
        ];
    }

    /// <summary>What a notification names, or null when it names nothing that can be checked.</summary>
    public static NotificationTarget? TargetOf(Notification row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row is { TargetKind: { } kind, TargetId: { } id } ? new NotificationTarget(kind, id) : null;
    }

    /// <summary>
    /// Which of these targets the reader may open right now. A target that has since been deleted
    /// is absent for the same reason an unreadable one is: neither can be shown, and the list
    /// never tells the two apart, so it can never be used to find out whether something exists.
    /// </summary>
    public static async Task<HashSet<NotificationTarget>> ReadableAsync(
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        AccessContext ctx,
        IReadOnlyCollection<NotificationTarget> targets,
        CancellationToken ct)
    {
        var readable = await ReadableByReadAsync(db, access, protection, ctx, targets, ct);

        // A placed cave is opened by Read and its exact position together: whoever was told of
        // something kept behind the position, and has since lost the position alone, still reads
        // the cave and must not go on reading the notice.
        var placed = readable.Where(t => t.Kind == NotificationTargetKind.PlacedCave).Select(t => t.Id).ToList();
        if (placed.Count > 0)
        {
            var exact = await protection.ExactViewIdsAsync(ctx, placed, ct);
            readable.RemoveWhere(t => t.Kind == NotificationTargetKind.PlacedCave && !exact.Contains(t.Id));
        }

        return readable;
    }

    /// <summary>Which of these targets the reader may read, by Read alone (and the walks of their own).</summary>
    private static async Task<HashSet<NotificationTarget>> ReadableByReadAsync(
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        AccessContext ctx,
        IReadOnlyCollection<NotificationTarget> targets,
        CancellationToken ct)
    {
        var readable = new HashSet<NotificationTarget>();
        if (targets.Count == 0)
        {
            return readable;
        }

        var protectedRows = new List<(NotificationTargetKind Kind, IProtectedEntity Row)>();

        foreach (var group in targets.GroupBy(target => target.Kind))
        {
            var ids = group.Select(target => target.Id).Distinct().ToList();

            // Caving groups are not protected rows: they carry no owner and no audience, and who
            // may read one is held over the domain and narrowed to the group itself. So the
            // question is asked of the pure rule directly, with the group's own id as the target
            // — which is exactly what the caving-group read endpoint does.
            if (group.Key == NotificationTargetKind.CavingGroup)
            {
                var live = await db.CavingGroups.AsNoTracking()
                    .Where(c => ids.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct);
                foreach (var id in live.Where(id => MayReadCavingGroup(ctx, id)))
                {
                    readable.Add(new NotificationTarget(group.Key, id));
                }

                continue;
            }

            // Documents are the one kind here whose read walk has a second band. A document
            // nothing written against it admits is still readable by whoever reaches it through
            // an object its current file hangs on, or by whoever uploaded the revision it
            // serves — that is how a survey filed under a cave reaches the people who cave
            // there, and it is the walk the comment routes themselves take. The generic path
            // below cannot express it: the facts it assembles carry a document's cabinets but
            // never its reach, so a reader admitted only by reach would be told, correctly, and
            // then shown the wording for something they had lost — while the message already in
            // their mailbox still carried a link that works.
            if (group.Key == NotificationTargetKind.Document)
            {
                foreach (var id in await ReadableDocumentsAsync(db, ctx, ids, ct))
                {
                    readable.Add(new NotificationTarget(group.Key, id));
                }

                continue;
            }

            // One query per kind rather than a visibility-filtered listing, because there is no
            // single listing to filter: a page can name several worlds at once.
            protectedRows.AddRange(
                ((await LoadAsync(db, protection, ctx, group.Key, ids, ct)) ?? []).Select(row => (group.Key, row)));
        }

        if (protectedRows.Count == 0)
        {
            return readable;
        }

        if (ctx.IsFullAdmin)
        {
            foreach (var (kind, row) in protectedRows)
            {
                readable.Add(new NotificationTarget(kind, row.Id));
            }

            return readable;
        }

        // The facts of a whole kind in one go rather than a decision at a time. Deciding one row at
        // a time costs two extra queries per feature and one per document, and the page size is the
        // caller's to choose — so a full page of notifications about distinct records would be a
        // thousand round trips in one request. The answers are identical either way; only the
        // number of round trips changes, and this way it stays bounded by the number of kinds a
        // page names rather than by how many rows it lists. Per kind rather than all at once
        // because the facts come back keyed by row id alone, and ids are only unique within a
        // table.
        foreach (var byKind in protectedRows.GroupBy(r => r.Kind))
        {
            var rows = byKind.Select(r => r.Row).ToList();
            var facts = await access.FactsOfManyAsync(rows, ct);
            foreach (var row in rows.Where(row => AccessEvaluator.Decide(
                ctx, AccessDomains.Of(row), AccessAction.Read, facts[row.Id]).Allowed))
            {
                readable.Add(new NotificationTarget(byKind.Key, row.Id));
            }
        }

        return readable;
    }

    /// <summary>
    /// Which of a page's documents this reader may open, decided through the document walk
    /// rather than the short one — so this agrees with the check the producer made when it
    /// chose to queue the message at all.
    /// </summary>
    /// <remarks>
    /// The two facts the walk cannot read off a row are fetched once for the whole page, in the
    /// batch forms that exist for listings, so the cost stays bounded by the page naming
    /// documents at all rather than by how many it names. Deleted documents are absent from the
    /// query and so are never readable, which is what a reader should see once the thing a
    /// message was about has gone.
    /// </remarks>
    private static async Task<IEnumerable<Guid>> ReadableDocumentsAsync(
        SilexGisDbContext db, AccessContext ctx, List<Guid> ids, CancellationToken ct)
    {
        var documents = await db.Documents.AsNoTracking()
            .Where(x => ids.Contains(x.Id)).ToListAsync(ct);
        if (documents.Count == 0)
        {
            return [];
        }

        if (ctx.IsFullAdmin)
        {
            return documents.Select(d => d.Id);
        }

        var live = documents.Select(d => d.Id).ToList();
        var cabinetReach = await DocumentAccessRules.CabinetReachAsync(
            db, ctx, AccessAction.Read, live, ct);
        var reached = await DocumentAccessRules.ReachedByAttachmentAsync(db, ctx, live, ct);

        return documents
            .Where(d => DocumentAccessRules.AllowedByOwnRulesOrAttachment(
                ctx, d, AccessAction.Read, cabinetReach, reached.Contains(d.Id)))
            .Select(d => d.Id)
            .ToList();
    }

    private static bool MayReadCavingGroup(AccessContext ctx, Guid id) =>
        AccessEvaluator.Decide(
            ctx,
            AccessDomain.CavingGroups,
            AccessAction.Read,
            new AccessTargetFacts { ObjectId = id }).Allowed;

    /// <summary>
    /// The rows one kind names, or null for a kind with no arm here. Such a kind is never readable
    /// — the safe direction for a value the vocabulary gains later and this has not been taught
    /// yet — and null rather than an empty list is what lets a test tell "no arm" from "no such
    /// rows". Caving groups and documents are read through their own walks in
    /// <see cref="ReadableAsync"/> and have no arm here by design.
    /// </summary>
    /// <remarks>
    /// A layer or a map tied to a cave is the cave's position by another name, so those two kinds are
    /// loaded through their own rules, for the reader: one tied to a cave the reader may not place is
    /// not loaded, and the notice about it is answered as about something gone, whatever Read on the
    /// row says. That the rows are loaded for a reader, and never bare, is what keeps this public door
    /// from being a way round those rules.
    /// </remarks>
    public static async Task<List<IProtectedEntity>?> LoadAsync(
        SilexGisDbContext db, FeatureProtection protection, AccessContext reader, NotificationTargetKind kind,
        List<Guid> ids, CancellationToken ct) =>
        kind switch
        {
            NotificationTargetKind.Feature or NotificationTargetKind.PlacedCave =>
                [.. await db.Features.AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync(ct)],
            NotificationTargetKind.TripLog =>
                [.. await db.TripLogs.AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync(ct)],
            NotificationTargetKind.Geofile =>
                [.. await GeofileReads.FindManyAsync(db, protection, reader, ids, ct)],
            NotificationTargetKind.GeoreferencedMap =>
                [.. await GeoreferencedMapReads.FindManyAsync(db, protection, reader, ids, ct)],
            NotificationTargetKind.MapView =>
                [.. await db.MapViews.AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync(ct)],
            NotificationTargetKind.Expedition =>
                [.. await db.Expeditions.AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync(ct)],
            NotificationTargetKind.Event =>
                [.. await db.Events.AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync(ct)],
            _ => null,
        };
}
