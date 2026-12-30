// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Permissions;

/// <summary>
/// The permission area's answer to the settings page: the checks that adding a trustee and taking
/// one out run, asked for every group the list of groups new accounts join gains or loses.
/// </summary>
public sealed class DefaultMembershipBound(SilexGisDbContext db) : IDefaultMembershipBound
{
    public const string UnknownCode = "settings.default_group_unknown";
    public const string ImplicitCode = "settings.default_group_implicit";
    public const string NotYoursCode = "settings.default_group_not_yours";
    public const string FullAdministratorsCode = "settings.default_group_full_administrators";

    public async Task<ProblemHttpResult?> RefuseAsync(
        AccessContext caller,
        IReadOnlyCollection<string> current,
        IReadOnlyCollection<string> requested,
        CancellationToken ct)
    {
        // Before anything else, and for everybody: neither of the two protected groups is one an
        // account is put in by a list.
        if (requested.Contains(SeededPermissionGroups.FullAdministratorsSlug))
        {
            return ApiProblems.Conflict(
                FullAdministratorsCode, "New accounts cannot be made full administrators by a setting.");
        }

        if (requested.Contains(SeededPermissionGroups.AllUsersSlug))
        {
            return ApiProblems.BadRequest(
                ImplicitCode, "Every account is a member of this permission group already.");
        }

        var named = current.Concat(requested).Distinct().ToList();
        var groups = await db.PermissionGroups.AsNoTracking()
            .Where(g => named.Contains(g.Slug))
            .ToDictionaryAsync(g => g.Slug, g => g.Id, StringComparer.Ordinal, ct);

        // A name of no group does nothing at every registration, silently, until somebody makes a
        // group of that name and every new account starts joining it.
        if (requested.Any(slug => !groups.ContainsKey(slug)))
        {
            return ApiProblems.BadRequest(UnknownCode, "One of the names is not a permission group.");
        }

        foreach (var added in requested.Except(current))
        {
            if (!PermissionGroupEndpoints.Holds(caller, AccessAction.Write, groups[added]))
            {
                return ApiProblems.Forbidden(NotYoursCode);
            }

            if (await PermissionGroupEndpoints.ExceedsOwnRightsAsync(db, caller, groups[added], exempt: null, ct))
            {
                return ApiProblems.Forbidden(AccessEntryRules.ExceedsOwnRightsCode);
            }
        }

        foreach (var slug in current.Except(requested))
        {
            // A name of no group is taken off by anybody who may save the section: nobody was
            // joined to anything by it.
            if (!groups.TryGetValue(slug, out var removed))
            {
                continue;
            }

            if (!PermissionGroupEndpoints.Holds(caller, AccessAction.Write, removed))
            {
                return ApiProblems.Forbidden(NotYoursCode);
            }

            // The accounts made from here on would no longer be held by the group's refusals.
            var denies = await db.AccessEntries.AsNoTracking()
                .Where(e => e.PermissionGroupId == removed && e.Effect == AccessEffect.Deny)
                .ToListAsync(ct);
            if (await AccessEntryMapping.RejectRemovalsAsync(db, caller, denies, ct) is { } refused)
            {
                return refused;
            }
        }

        return null;
    }
}
