// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Audit;

/// <summary>
/// The names of the records a page of the audit trail is about, as its reader may be shown them.
/// </summary>
/// <remarks>
/// <para>
/// The right to read the trail is held over the whole audit domain and says nothing about the
/// records the rows are about: somebody granted the trail may still not be allowed to open a
/// private trip or a hidden cave, and a name is part of what such a record keeps to itself. So
/// each name is read through the same visibility filter its own list uses, under the reader's own
/// access, and a record the reader may not read — or one that is gone — has no name here: the row
/// still says what kind of record it was and its identifier, as it always has.
/// </para>
/// <para>
/// Only the kinds a reader can open a page for are named: features (caves among them), trips,
/// camps, events and documents. A name is never a position, so nothing here bears on where a cave
/// is; a cave whose position is protected but which the reader may read is named as its own list
/// names it.
/// </para>
/// </remarks>
internal static class AuditRecordNames
{
    private const string TripLogType = nameof(TripLog);
    private const string ExpeditionType = nameof(Expedition);
    private const string EventType = nameof(Event);
    private const string DocumentType = nameof(Document);

    /// <summary>The names found, keyed by the row's kind (features under one key) and its identifier.</summary>
    public static async Task<Dictionary<(string Kind, Guid Id), string>> ResolveAsync(
        SilexGisDbContext db, AccessContext ctx, IReadOnlyCollection<AuditEntry> rows, CancellationToken ct)
    {
        var wanted = rows
            .Select(r => (Kind: KindOf(r.EntityType), Id: IdOf(r.EntityId)))
            .Where(k => k.Kind is not null && k.Id is not null)
            .Select(k => (Kind: k.Kind!, Id: k.Id!.Value))
            .Distinct()
            .ToList();

        var names = new Dictionary<(string Kind, Guid Id), string>();
        if (wanted.Count == 0)
        {
            return names;
        }

        Guid[] IdsOf(string kind) => [.. wanted.Where(w => w.Kind == kind).Select(w => w.Id)];

        if (IdsOf(FeatureAudit.RootName) is { Length: > 0 } features)
        {
            var found = await db.Features.AsNoTracking()
                .VisibleTo(ctx, db.Features, db.FeatureSetMembers)
                .Where(f => features.Contains(f.Id) && f.Name != null)
                .Select(f => new { f.Id, Name = f.Name! })
                .ToListAsync(ct);
            found.ForEach(f => names[(FeatureAudit.RootName, f.Id)] = f.Name);
        }

        if (IdsOf(TripLogType) is { Length: > 0 } trips)
        {
            var found = await db.TripLogs.AsNoTracking()
                .VisibleTo(ctx, AccessDomain.TripLogs)
                .Where(t => trips.Contains(t.Id))
                .Select(t => new { t.Id, t.Title })
                .ToListAsync(ct);
            found.ForEach(t => names[(TripLogType, t.Id)] = t.Title);
        }

        if (IdsOf(ExpeditionType) is { Length: > 0 } camps)
        {
            var found = await db.Expeditions.AsNoTracking()
                .VisibleTo(ctx, AccessDomain.Expeditions)
                .Where(e => camps.Contains(e.Id))
                .Select(e => new { e.Id, e.Name })
                .ToListAsync(ct);
            found.ForEach(e => names[(ExpeditionType, e.Id)] = e.Name);
        }

        if (IdsOf(EventType) is { Length: > 0 } events)
        {
            var found = await db.Events.AsNoTracking()
                .VisibleTo(ctx, AccessDomain.Events)
                .Where(e => events.Contains(e.Id))
                .Select(e => new { e.Id, e.Title })
                .ToListAsync(ct);
            found.ForEach(e => names[(EventType, e.Id)] = e.Title);
        }

        if (IdsOf(DocumentType) is { Length: > 0 } documents)
        {
            // A document reached only through what it is attached to is left unnamed rather than
            // resolved through that object here: the trail is not the place to widen a read.
            var found = await db.Documents.AsNoTracking()
                .VisibleTo(ctx, AccessDomain.Documents, null, (db.CabinetDocuments, db.Cabinets))
                .Where(d => documents.Contains(d.Id))
                .Select(d => new { d.Id, d.Title })
                .ToListAsync(ct);
            found.ForEach(d => names[(DocumentType, d.Id)] = d.Title);
        }

        return names;
    }

    /// <summary>The name of one row's record, or null.</summary>
    public static string? Of(Dictionary<(string Kind, Guid Id), string> names, AuditEntry row) =>
        KindOf(row.EntityType) is { } kind && IdOf(row.EntityId) is { } id
            ? names.GetValueOrDefault((kind, id))
            : null;

    private static string? KindOf(string? entityType) => entityType switch
    {
        null => null,
        _ when FeatureAudit.IsFeatureType(entityType) => FeatureAudit.RootName,
        TripLogType or ExpeditionType or EventType or DocumentType => entityType,
        _ => null,
    };

    private static Guid? IdOf(string? entityId) => Guid.TryParse(entityId, out var id) ? id : null;
}
