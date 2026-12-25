// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using SilexGis.Domain;
using SilexGis.Domain.Entities;

namespace SilexGis.Infrastructure.Persistence;

/// <summary>
/// Records what the database itself removes with a row. A foreign key that cascades takes the rows
/// beneath it without the change tracker ever holding them, so without this the history would say a
/// record was deleted and nothing of what went with it.
/// </summary>
/// <remarks>
/// <para>
/// One row on the record removed, saying how many of each kind went, as for any other children
/// removed with their parent (<see cref="BulkWriteHistory.ChildrenRemoved"/>), and joined to that
/// row where the caller has already begun one. Only kinds the history follows are counted, at any
/// depth, through tables it does not follow too. A row the context holds is left out: it is being
/// deleted by the save itself, with a row of its own, or it has just been moved elsewhere.
/// </para>
/// <para>
/// Which foreign keys to follow is read off the mapped model once. Counted a moment before the
/// delete; a child somebody adds in between is missed.
/// </para>
/// </remarks>
public static class CascadeHistory
{
    /// <summary>A row about to be removed, and the name the history has it under.</summary>
    internal readonly record struct Root(IEntityType Type, object Key, string AuditType, string AuditId);

    private sealed record Step(
        IEntityType Child, string Table, string ParentColumn, string Key, bool KeyIsWhole, string? CountedAs);

    private static readonly ConditionalWeakTable<IModel, ConcurrentDictionary<IEntityType, IReadOnlyList<Step>>> Steps = [];

    /// <summary>
    /// Stages the row for records about to be removed by a statement, which no save will see. Call it
    /// before the statement.
    /// </summary>
    public static Task StageAsync<T>(DbContext db, IEnumerable<Guid> ids, CancellationToken ct)
        where T : class
    {
        var type = db.Model.FindEntityType(typeof(T))!;
        return StageAsync(db, [.. ids.Select(id => new Root(type, id, typeof(T).Name, id.ToString()))], wait: true, ct);
    }

    internal static async Task StageAsync(DbContext db, IReadOnlyCollection<Root> roots, bool wait, CancellationToken ct)
    {
        var known = Steps.GetOrCreateValue(db.Model);
        var left = new Queue<(IEntityType Type, Dictionary<object, Root> Rows)>();
        foreach (var group in roots.GroupBy(r => r.Type))
        {
            if (StepsFrom(group.Key, db, known).Count == 0) continue;
            left.Enqueue((group.Key, group.DistinctBy(r => r.Key).ToDictionary(r => r.Key)));
        }

        if (left.Count == 0) return;

        var seen = roots.Select(r => (r.Type, r.Key)).ToHashSet();
        foreach (var entry in db.ChangeTracker.Entries())
        {
            if (entry.State != EntityState.Added
                && entry.Metadata.FindPrimaryKey()?.Properties is [var key]
                && entry.Property(key).CurrentValue is { } value)
            {
                seen.Add((entry.Metadata, value));
            }
        }

        var counts = new Dictionary<(string, string), Dictionary<string, int>>();
        while (left.TryDequeue(out var next))
        {
            var parents = ArrayOf(next.Rows.Keys);
            foreach (var step in StepsFrom(next.Type, db, known))
            {
                var beneath = new Dictionary<object, Root>();
                foreach (var (parent, key) in await ChangeHistorySql.ChildrenAsync(
                    db, step.Table, step.ParentColumn, step.Key, parents, wait, ct))
                {
                    if (!seen.Add((step.Child, key))) continue;
                    var root = next.Rows[parent];
                    if (step.KeyIsWhole) beneath[key] = root;
                    if (step.CountedAs is null) continue;

                    var of = (root.AuditType, root.AuditId);
                    if (!counts.TryGetValue(of, out var kinds)) counts[of] = kinds = [];
                    kinds[step.CountedAs] = kinds.GetValueOrDefault(step.CountedAs) + 1;
                }

                if (beneath.Count > 0) left.Enqueue((step.Child, beneath));
            }
        }

        if (counts.Count == 0) return;

        var staged = BulkWriteHistory.StagedChildrenRemoved(db);
        foreach (var ((type, id), kinds) in counts)
        {
            BulkWriteHistory.ChildrenRemoved(db, type, id, kinds, staged);
        }
    }

    // The foreign keys that take rows with this one, kept only where a kind the history follows is
    // at the end of them: most of what cascades is bookkeeping, and asking about it would be waste.
    private static IReadOnlyList<Step> StepsFrom(
        IEntityType type, DbContext db, ConcurrentDictionary<IEntityType, IReadOnlyList<Step>> known) =>
        known.GetOrAdd(type, t =>
        {
            var sql = db.GetService<ISqlGenerationHelper>();
            return
            [
                .. CascadesOf(t)
                    .Where(c => IsCounted(c.Child) || Reaches(c.Child, []))
                    .Select(c =>
                    {
                        var store = StoreObjectIdentifier.Table(c.Child.GetTableName()!, c.Child.GetSchema());
                        var key = c.Child.FindPrimaryKey()!.Properties;
                        return new Step(
                            c.Child,
                            sql.DelimitIdentifier(store.Name, store.Schema),
                            sql.DelimitIdentifier(c.Names.GetColumnName(store)!),
                            // A row known by several columns together is never itself a parent here;
                            // where it sits is enough to tell it from the next one.
                            key is [var one] ? sql.DelimitIdentifier(one.GetColumnName(store)!) : "ctid::text",
                            key.Count == 1,
                            IsCounted(c.Child) ? c.Child.ClrType.Name : null);
                    }),
            ];
        });

    private static IEnumerable<(IEntityType Child, IProperty Names)> CascadesOf(IEntityType type)
    {
        if (type.FindPrimaryKey()?.Properties is not [var key]) yield break;
        foreach (var fk in type.GetReferencingForeignKeys())
        {
            if (fk.DeleteBehavior != DeleteBehavior.Cascade || fk.IsOwnership) continue;

            // A key of several columns (an id with its kind beside it) still names one parent: the
            // column that holds the parent's id is the one to ask by.
            var at = fk.PrincipalKey.Properties.IndexOf(key);
            if (at >= 0 && fk.DeclaringEntityType.GetTableName() is not null)
            {
                yield return (fk.DeclaringEntityType, fk.Properties[at]);
            }
        }
    }

    private static int IndexOf(this IReadOnlyList<IProperty> properties, IProperty wanted)
    {
        for (var i = 0; i < properties.Count; i++)
        {
            if (properties[i] == wanted) return i;
        }

        return -1;
    }

    private static bool Reaches(IEntityType type, HashSet<IEntityType> visited) =>
        visited.Add(type) && CascadesOf(type).Any(c => IsCounted(c.Child) || Reaches(c.Child, visited));

    // A cave's own row is the other half of its feature's, which the history has as one record.
    private static bool IsCounted(IEntityType type) =>
        typeof(IAuditable).IsAssignableFrom(type.ClrType)
        && type.ClrType != typeof(Cave) && type.ClrType != typeof(CaveEntrance) && type.ClrType != typeof(Centerline);

    // The parameter's type comes from the array's, so the keys go back into an array of their own.
    private static Array ArrayOf(ICollection<object> keys)
    {
        var typed = Array.CreateInstance(keys.First().GetType(), keys.Count);
        var i = 0;
        foreach (var key in keys) typed.SetValue(key, i++);
        return typed;
    }
}
