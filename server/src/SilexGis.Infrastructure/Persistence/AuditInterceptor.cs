// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite.Geometries;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Geo;

namespace SilexGis.Infrastructure.Persistence;

/// <summary>
/// Writes audit_log rows for creates/updates/deletes of <see cref="IAuditable"/> entities.
/// Update entries carry a { prop: { old, new } } diff as jsonb.
/// <para>
/// Feature aggregates audit as ONE row: the supertype row and its subtype row share the
/// id and are edited together, so their entries are merged under the kind-qualified type
/// name ("Feature:Cave", …, see <see cref="FeatureAudit"/>). Property names cannot
/// collide inside a merged row — one id has exactly one kind.
/// </para>
/// <para>
/// Every audit row added in a save — the ones written here and the ones a feature adds itself (an
/// export, a permission change) — carries the client address of the request that caused it, when
/// there is one.
/// </para>
/// <para>
/// Every one of them also names the logical action that wrote it — its change set, its source and
/// the import batch it belongs to — from the unit of work's <see cref="IChangeContext"/>. Stamped
/// here, over every added row, rather than by each writer, so that no write path can forget it:
/// the soft-delete, restore and purge rows a feature adds by hand get it the same way.
/// </para>
/// <para>
/// An edit of a feature's own shape that is too large to record as text (the history keeps a
/// summary of it instead) also keeps both full shapes beside the row, in
/// <see cref="AuditGeometryValue"/>, so that a restore can put the shape back exactly.
/// Centerlines are left out: they are rebuilt from their survey files, and they are the large ones.
/// </para>
/// </summary>
public sealed class AuditInterceptor(ICurrentUser currentUser, IRequestOrigin origin) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData, InterceptionResult<int> result)
    {
        // Nothing in it waits when told not to, so the task is finished by the time it is handed back.
        RecordAsync(eventData.Context, wait: false, CancellationToken.None).GetAwaiter().GetResult();
        return base.SavingChanges(eventData, result);
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await RecordAsync(eventData.Context, wait: true, cancellationToken);
        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    /// <summary>
    /// Writes the history rows of a save. The context compares every row it holds with what it read
    /// once, here at the start, and not again each time its rows are listed below: on a context that
    /// holds thousands, that comparison is most of what a save costs. What changes in between is
    /// written through the entries, which notice it themselves.
    /// </summary>
    private async Task RecordAsync(DbContext? context, bool wait, CancellationToken ct)
    {
        if (context is null)
        {
            return;
        }

        var tracker = context.ChangeTracker;
        var detects = tracker.AutoDetectChangesEnabled;
        if (detects)
        {
            tracker.DetectChanges();
        }

        tracker.AutoDetectChangesEnabled = false;
        try
        {
            await PrepareAsync(context, wait, ct);
            Apply(context);
        }
        finally
        {
            tracker.AutoDetectChangesEnabled = detects;
        }
    }

    /// <summary>
    /// What the rows need from the database before they can be written: the numbers of rows about to
    /// be created, and what goes by cascade with the ones about to be deleted.
    /// </summary>
    private static async Task PrepareAsync(DbContext context, bool wait, CancellationToken ct)
    {
        await NumberNewRowsAsync(context, wait, ct);

        var removed = new List<CascadeHistory.Root>();
        foreach (var entry in context.ChangeTracker.Entries().Where(e => e.State == EntityState.Deleted))
        {
            if (entry.Metadata.FindPrimaryKey()?.Properties is not [var key]
                || entry.Property(key).CurrentValue is not { } id)
            {
                continue;
            }

            // A kind the history does not follow of its own accord (an account) still answers for
            // what went with it.
            var kind = entry.Entity is IAuditable followed ? FeatureKindOf(followed) : null;
            removed.Add(new CascadeHistory.Root(
                entry.Metadata,
                id,
                kind is null ? entry.Metadata.ClrType.Name : FeatureAudit.TypeName(kind.Value),
                (entry.Entity as IAuditable)?.AuditId ?? Convert.ToString(id, CultureInfo.InvariantCulture)!));
        }

        if (removed.Count > 0)
        {
            await CascadeHistory.StageAsync(context, removed, wait, ct);
        }
    }

    /// <summary>
    /// Gives new rows whose number the database hands out that number now. Left to the insert it
    /// would be known only after the history row naming it was written, which would then say 0.
    /// </summary>
    private static async Task NumberNewRowsAsync(DbContext context, bool wait, CancellationToken ct)
    {
        var unnumbered = context.ChangeTracker.Entries<IAuditable>()
            .Where(e => e.State == EntityState.Added
                && e.Metadata.FindPrimaryKey()?.Properties is [var key]
                && key.ClrType == typeof(long)
                && e.Property(key).IsTemporary)
            .GroupBy(e => e.Metadata)
            .ToList();
        foreach (var rows in unnumbered)
        {
            var key = rows.Key.FindPrimaryKey()!.Properties[0];
            var store = StoreObjectIdentifier.Table(rows.Key.GetTableName()!, rows.Key.GetSchema());
            var table = context.GetService<ISqlGenerationHelper>().DelimitIdentifier(store.Name, store.Schema);
            var ids = await ChangeHistorySql.NextIdsAsync(context, table, key.GetColumnName(store)!, rows.Count(), wait, ct);
            foreach (var (entry, id) in rows.Zip(ids))
            {
                var number = entry.Property(key);
                number.CurrentValue = id;
                number.IsTemporary = false;
            }
        }
    }

    private sealed record PendingEntry(
        string Action,
        string EntityType,
        string EntityId,
        string? RootEntityType,
        string? RootEntityId,
        Dictionary<string, Dictionary<string, object?>> Changes,
        Dictionary<string, GeometryPair> Geometries,
        bool FeatureWorld);

    /// <summary>Both sides of a geometry whose diff could only record a summary.</summary>
    private sealed record GeometryPair(Geometry? Old, Geometry? New);

    private static readonly string CenterlineType = FeatureAudit.TypeName(FeatureKind.Centerline);

    private void Apply(DbContext context)
    {
        var change = ChangeContextOf(context);
        var pending = new List<PendingEntry>();
        foreach (var entry in context.ChangeTracker.Entries<IAuditable>())
        {
            var action = entry.State switch
            {
                EntityState.Added => AuditActions.Created,
                EntityState.Modified => AuditActions.Updated,
                EntityState.Deleted => AuditActions.Deleted,
                _ => null,
            };

            if (action is null)
            {
                continue;
            }

            var kind = FeatureKindOf(entry.Entity);
            var geometries = new Dictionary<string, GeometryPair>();
            pending.Add(new PendingEntry(
                action,
                kind is null ? entry.Metadata.ClrType.Name : FeatureAudit.TypeName(kind.Value),
                entry.Entity.AuditId,
                (entry.Entity as IAuditChild)?.RootEntityType,
                (entry.Entity as IAuditChild)?.RootEntityId,
                CollectChanges(entry, action, geometries),
                geometries,
                kind is not null));
        }

        var entries = new List<AuditEntry>();
        // Merge the feature world by entity id: a supertype row and its subtype row edited
        // in one save become one audit row. Created/Deleted wins over Updated (creating a
        // cave adds both rows; the event is one creation).
        foreach (var group in pending.Where(p => p.FeatureWorld).GroupBy(p => p.EntityId))
        {
            var parts = group.ToList();
            var head = parts.Find(p => p.Action != AuditActions.Updated) ?? parts[0];
            var changes = parts.SelectMany(p => p.Changes)
                .GroupBy(kv => kv.Key)
                .ToDictionary(g => g.Key, g => g.First().Value);
            var geometries = parts.SelectMany(p => p.Geometries)
                .GroupBy(kv => kv.Key)
                .ToDictionary(g => g.Key, g => g.First().Value);
            var row = ToRow(head with { Changes = changes }, change);
            entries.Add(row);
            AddPreImages(context, row, head with { Geometries = geometries });
        }

        entries.AddRange(pending.Where(p => !p.FeatureWorld).Select(p => ToRow(p, change)));

        if (entries.Count > 0)
        {
            context.Set<AuditEntry>().AddRange(entries);
        }

        var address = origin.ClientAddress;
        foreach (var added in context.ChangeTracker.Entries<AuditEntry>())
        {
            if (added.State != EntityState.Added)
            {
                continue;
            }

            var row = added.Entity;
            row.Ip ??= address;

            // A row a writer added by hand without naming who acted is the request's caller's, as
            // the rows written here are; outside a request the context's acting user fills it below.
            row.UserId ??= currentUser.UserId;

            // A writer that already named the action (or the user) keeps its answer; the context
            // fills in what it left empty.
            if (change is not null)
            {
                row.ChangeSetId ??= change.ChangeSetId;
                row.Source ??= change.Source;
                row.ImportBatchId ??= change.ImportBatchId;
                row.UserId ??= change.ActingUserId;
                if (row.ChangeSetId is { } written)
                {
                    change.Wrote(written);
                }
            }
        }
    }

    // The interceptor is one instance shared by every context, while the change context belongs to
    // one unit of work, so it is read from the services the context itself was created in rather
    // than taken in the constructor. Null for a context created by hand outside dependency
    // injection, whose rows are then written without attribution rather than with a wrong one.
    private static IChangeContext? ChangeContextOf(DbContext context) =>
        context.GetService<IDbContextOptions>()
            .FindExtension<CoreOptionsExtension>()
            ?.ApplicationServiceProvider
            ?.GetService<IChangeContext>();

    // Only an edit's pre-image is ever put back (a creation has no "before", and a hard delete's
    // snapshot is not restored from), so only update rows keep shapes; the new side is kept too,
    // because undoing an upload compares the current shape with what the upload wrote.
    private static void AddPreImages(DbContext context, AuditEntry row, PendingEntry p)
    {
        if (p.Action != AuditActions.Updated || p.EntityType == CenterlineType || p.Geometries.Count == 0)
        {
            return;
        }

        context.Set<AuditGeometryValue>().AddRange(p.Geometries.Select(g => new AuditGeometryValue
        {
            AuditEntry = row,
            Property = g.Key,
            OldWkb = g.Value.Old is null ? null : AuditGeometry.PreImage(g.Value.Old),
            NewWkb = g.Value.New is null ? null : AuditGeometry.PreImage(g.Value.New),
        }));
    }

    private AuditEntry ToRow(PendingEntry p, IChangeContext? change) => new()
    {
        UserId = currentUser.UserId ?? change?.ActingUserId,
        Action = p.Action,
        EntityType = p.EntityType,
        EntityId = p.EntityId,
        RootEntityType = p.RootEntityType,
        RootEntityId = p.RootEntityId,
        Changes = p.Changes.Count == 0 ? null : JsonSerializer.Serialize(p.Changes),
    };

    // The subtype tables' kind-qualified audit identity. The kind is static per CLR type —
    // the composite FK guarantees a subtype row can only sit on a feature of its kind.
    private static FeatureKind? FeatureKindOf(IAuditable entity) => entity switch
    {
        Feature f => f.Kind,
        Cave => FeatureKind.Cave,
        CaveEntrance => FeatureKind.CaveEntrance,
        Centerline => FeatureKind.Centerline,
        _ => null,
    };

    // Update rows carry the modified props; created/deleted rows snapshot the whole entity so
    // "attachment added" / "entrance deleted" events are informative and delete forensics
    // survive. Skipped: primary keys (the audit row's EntityId already) and shadow properties
    // (computed search vectors, ltree paths, the subtype kind FK — store bookkeeping, not
    // domain change).
    //
    // An updated geometry whose diff records a summary on either side is also handed back in
    // geometries, with both full shapes, for the pre-image kept beside the row.
    private static Dictionary<string, Dictionary<string, object?>> CollectChanges(
        Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry,
        string action,
        Dictionary<string, GeometryPair> geometries)
    {
        var scalars = entry.Properties.Where(p => !p.Metadata.IsPrimaryKey() && !p.Metadata.IsShadowProperty());
        return action switch
        {
            AuditActions.Updated => scalars.Where(p => p.IsModified)
                .ToDictionary(p => p.Metadata.Name, p =>
                {
                    var pair = Pair(p.OriginalValue, p.CurrentValue);
                    if (pair["old"] is Dictionary<string, object?> || pair["new"] is Dictionary<string, object?>)
                    {
                        geometries[p.Metadata.Name] = new GeometryPair(
                            p.OriginalValue as Geometry, p.CurrentValue as Geometry);
                    }

                    return pair;
                }),
            AuditActions.Created => scalars.Where(p => p.CurrentValue is not null)
                .ToDictionary(p => p.Metadata.Name, p => Pair(null, p.CurrentValue)),
            AuditActions.Deleted => scalars.Where(p => p.OriginalValue is not null)
                .ToDictionary(p => p.Metadata.Name, p => Pair(p.OriginalValue, null)),
            _ => [],
        };
    }

    private static Dictionary<string, object?> Pair(object? oldValue, object? newValue) =>
        new() { ["old"] = Plain(oldValue), ["new"] = Plain(newValue) };

    // Geometry (and anything else STJ can't represent) is stored as text in the diff — or, past
    // a few kilobytes of text, as a position-free summary (AuditGeometry says why). Enums
    // are stored as their camelCase name — matching how the API serializes them everywhere
    // else — so the history UI shows "private → public", not "0 → 3". A list of ids, numbers,
    // names or enum values is stored as its values joined by commas (each one the way it would
    // be stored on its own), so "3,5 → 3,5,8" rather than the list's CLR type name on both sides.
    // Only lists of such plain values: a byte array is a hash or a blob that has no place in a
    // readable diff, and a list of objects (recorded points, loops) may carry positions.
    private static object? Plain(object? value) => value switch
    {
        null => null,
        Geometry geometry => AuditGeometry.Record(geometry),
        Enum e => JsonNamingPolicy.CamelCase.ConvertName(e.ToString()),
        string or bool or Guid or DateTimeOffset or DateOnly => value,
        _ when value.GetType().IsPrimitive || value is decimal => value,
        System.Collections.IEnumerable items when ListOfPlainValues(value.GetType()) =>
            string.Join(',', items.Cast<object?>().Select(i => Convert.ToString(Plain(i), CultureInfo.InvariantCulture))),
        _ => value.ToString(),
    };

    private static bool ListOfPlainValues(Type type)
    {
        var element = type.IsArray
            ? type.GetElementType()
            : type.GetInterfaces().Concat([type])
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                ?.GetGenericArguments()[0];
        if (element is null)
        {
            return false;
        }

        element = Nullable.GetUnderlyingType(element) ?? element;
        return element.IsEnum
            || (element.IsPrimitive && element != typeof(byte) && element != typeof(sbyte))
            || element == typeof(decimal) || element == typeof(string) || element == typeof(Guid);
    }
}

/// <summary>
/// No signed-in caller: the default for work with no request behind it, such as seeding. The web
/// host replaces it with the request's caller.
/// </summary>
public sealed class AnonymousCurrentUser : ICurrentUser
{
    public Guid? UserId => null;
}

/// <summary>No request behind the work, so no address: the default outside the web host.</summary>
public sealed class NoRequestOrigin : IRequestOrigin
{
    public System.Net.IPAddress? ClientAddress => null;
}
