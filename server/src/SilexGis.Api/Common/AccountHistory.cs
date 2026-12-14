// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Identity;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Common;

/// <summary>
/// Puts an act on an account into the change history: who did it, to which account, and the
/// non-secret values it moved.
/// </summary>
/// <remarks>
/// <para>
/// Staged, not saved. Every caller stages the row before the write that makes the act happen, so
/// the two are saved together and a refused write leaves the row unsaved and discarded with the
/// request — the same arrangement the account's security alerts use. A caller whose write does not
/// save the context saves it after.
/// </para>
/// <para>
/// Values that are credentials (passwords, codes, keys, tokens) are never passed here; the act's
/// name is the record that one changed.
/// </para>
/// </remarks>
public static class AccountHistory
{
    public static void Stage(
        SilexGisDbContext db, Guid? actorId, Guid accountId, string action,
        params (string Name, object? Old, object? New)[] values)
    {
        db.AuditEntries.Add(new AuditEntry
        {
            UserId = actorId,
            Action = action,
            EntityType = nameof(SilexGisUser),
            EntityId = accountId.ToString(),
            Changes = values.Length == 0
                ? null
                : JsonSerializer.Serialize(values.ToDictionary(
                    v => v.Name,
                    v => new Dictionary<string, object?> { ["old"] = v.Old, ["new"] = v.New })),
        });
    }

    /// <summary>True when this save already carries a named act on the account, so a second, more
    /// generic one would only repeat it.</summary>
    public static bool Staged(SilexGisDbContext db, Guid accountId, params string[] actions) =>
        db.ChangeTracker.Entries<AuditEntry>().Any(e =>
            e.State == Microsoft.EntityFrameworkCore.EntityState.Added
            && e.Entity.EntityType == nameof(SilexGisUser)
            && e.Entity.EntityId == accountId.ToString()
            && actions.Contains(e.Entity.Action));
}
