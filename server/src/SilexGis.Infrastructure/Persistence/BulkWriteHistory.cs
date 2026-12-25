// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;

namespace SilexGis.Infrastructure.Persistence;

/// <summary>
/// History rows for writes that go straight to the database (<c>ExecuteUpdate</c>,
/// <c>ExecuteDelete</c>), which the change tracker — and so the history interceptor — never sees.
/// </summary>
/// <remarks>
/// <para>
/// Staged on the context, not saved: the caller's own save writes them, with the caller's change
/// set, address and user stamped as on any other row. A caller whose bulk write is the last thing
/// it does saves afterwards.
/// </para>
/// <para>
/// Two shapes. A value moved on a few named rows is recorded on each row, as the interceptor would
/// have (<see cref="Updated"/>). Children removed in bulk with their parent are recorded once, on
/// the parent, as counts (<see cref="ChildrenRemoved"/>): a purge that takes forty attachments with
/// a document is one act, and forty snapshots of rows nobody can restore would bury it.
/// </para>
/// </remarks>
public static class BulkWriteHistory
{
    /// <summary>What a child-removal row's action is.</summary>
    public const string ChildrenRemovedAction = "children_removed";

    /// <summary>One <c>updated</c> row per id, recording that each named value moved.</summary>
    public static void Updated(
        DbContext db,
        string entityType,
        IEnumerable<string> ids,
        IReadOnlyDictionary<string, (object? Old, object? New)> values,
        string? rootEntityType = null,
        string? rootEntityId = null)
    {
        var changes = JsonSerializer.Serialize(values.ToDictionary(
            v => v.Key,
            v => new Dictionary<string, object?> { ["old"] = Plain(v.Value.Old), ["new"] = Plain(v.Value.New) }));
        foreach (var id in ids)
        {
            db.Set<AuditEntry>().Add(new AuditEntry
            {
                Action = AuditActions.Updated,
                EntityType = entityType,
                EntityId = id,
                RootEntityType = rootEntityType,
                RootEntityId = rootEntityId,
                Changes = changes,
            });
        }
    }

    /// <summary>
    /// One <c>deleted</c> row per id, without the snapshot a tracked removal carries: the rows were
    /// never loaded, and what they held is not what the act was about.
    /// </summary>
    public static void Deleted(DbContext db, string entityType, IEnumerable<string> ids)
    {
        foreach (var id in ids)
        {
            db.Set<AuditEntry>().Add(new AuditEntry
            {
                Action = AuditActions.Deleted,
                EntityType = entityType,
                EntityId = id,
            });
        }
    }

    /// <summary>
    /// One row on the parent saying how many of each kind of child went with it. Kinds with a count
    /// of zero are left out; nothing is staged when every count is zero. A second call for the same
    /// parent before the save adds to the row the first one staged: it is still one removal.
    /// </summary>
    public static void ChildrenRemoved(
        DbContext db, string parentType, string parentId, IReadOnlyDictionary<string, int> counts) =>
        ChildrenRemoved(db, parentType, parentId, counts, StagedChildrenRemoved(db));

    /// <summary>The rows of this kind waiting for the save, by the parent they are about.</summary>
    internal static ILookup<(string, string), AuditEntry> StagedChildrenRemoved(DbContext db) =>
        db.ChangeTracker.Entries<AuditEntry>()
            .Where(e => e.State == EntityState.Added && e.Entity.Action == ChildrenRemovedAction)
            .ToLookup(e => (e.Entity.EntityType ?? "", e.Entity.EntityId ?? ""), e => e.Entity);

    internal static void ChildrenRemoved(
        DbContext db,
        string parentType,
        string parentId,
        IReadOnlyDictionary<string, int> counts,
        ILookup<(string, string), AuditEntry> waiting)
    {
        var removed = counts.Where(c => c.Value > 0)
            .ToDictionary(c => c.Key, c => new Dictionary<string, int> { ["old"] = c.Value, ["new"] = 0 });
        if (removed.Count == 0)
        {
            return;
        }

        if (waiting[(parentType, parentId)].FirstOrDefault() is { } staged)
        {
            var together = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, int>>>(staged.Changes!)!;
            foreach (var (kind, count) in removed)
            {
                if (together.TryGetValue(kind, out var already)) already["old"] += count["old"];
                else together[kind] = count;
            }

            staged.Changes = JsonSerializer.Serialize(together);
            return;
        }

        db.Set<AuditEntry>().Add(new AuditEntry
        {
            Action = ChildrenRemovedAction,
            EntityType = parentType,
            EntityId = parentId,
            Changes = JsonSerializer.Serialize(removed),
        });
    }

    // Enums as their camelCase name, as the interceptor records them.
    private static object? Plain(object? value) =>
        value is Enum e ? JsonNamingPolicy.CamelCase.ConvertName(e.ToString()) : value;
}
