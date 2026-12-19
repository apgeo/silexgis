// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Settings;

namespace SilexGis.Infrastructure.Persistence;

/// <summary>
/// Startup seeding of the well-known permission groups. Deliberately create-only: a group
/// that exists is never touched again, because its entries are editable content an operator
/// may have tightened — reseeding must not undo policy. When the groups are created for the
/// first time, existing Identity role holders are mapped onto them (Admin → Full
/// Administrators; Manager → Editors + Caving Group Managers; Editor → Editors; Viewer → All
/// Users only), which is how a pre-redesign database keeps its people's capabilities.
///
/// Each group is seeded once per installation, not once per start. Which shipped groups the
/// installation has already been given is recorded in a settings row, and a group named there
/// is not created again when it is missing: an operator who deletes Editors to take editing away
/// from everybody has made a decision, and a restart or an update must not quietly reverse it
/// and re-enrol every legacy editor. The two protected groups are the exception — they cannot be
/// deleted through the application, the bootstrap administrator's grant hangs off one of them,
/// and so they are put back whenever they are missing. A group shipped by a later release is not
/// in the record yet and is created on the first start that knows it.
///
/// One consequence is worth stating because it is easy to get wrong: adding a resource
/// domain to the lists below changes what a group is created with, and nothing else. On a
/// database whose groups already exist the new domain never arrives here, so a right that
/// moves to a new domain has to be carried over by a data migration — a one-shot act at
/// the moment the domain appears, when no operator policy about it can exist yet.
/// </summary>
public static class PermissionGroupSeeder
{
    /// <summary>Content domains: the trio-carrying rows plus files and tags — what the
    /// Editors and Reviewers seeds range over. Documents belong here because uploading
    /// one is a Create right in their own domain, so leaving them out would create these
    /// groups without the upload they are meant to have.</summary>
    private static readonly AccessDomain[] ContentDomains =
    [
        AccessDomain.Features, AccessDomain.TripLogs, AccessDomain.Geofiles,
        AccessDomain.GeoreferencedMaps, AccessDomain.MapViews, AccessDomain.Files,
        AccessDomain.Documents, AccessDomain.Expeditions, AccessDomain.Checklists,
        AccessDomain.Events, AccessDomain.Tags,
    ];

    /// <summary>Regular admin runs the installation but cannot rewrite the security
    /// model or its secrets — every domain except these three.</summary>
    private static readonly AccessDomain[] AdministratorsExcluded =
    [
        AccessDomain.PermissionGroups, AccessDomain.FeatureSets, AccessDomain.Settings,
    ];

    /// <summary>
    /// Domains whose Administrators entry is an explicit list rather than every action. Over
    /// linked repositories every action would include Share, which is held back for publishing a
    /// build and is to be granted by somebody's choice rather than inherited from a seed, and two
    /// flags the domain does not take; over templates it would include actions that domain does
    /// not take either. The same lists are written by the migration that brought these domains in,
    /// for groups that existed before them.
    /// </summary>
    private static readonly IReadOnlyDictionary<AccessDomain, AccessAction> AdministratorsListed =
        new Dictionary<AccessDomain, AccessAction>
        {
            [AccessDomain.PipelineProjects] = PipelineProjectRules.GrantableActions & ~AccessAction.Share,
            [AccessDomain.PipelineTemplates] =
                AccessAction.Read | AccessAction.Write | AccessAction.Delete | AccessAction.Create,
        };

    public static async Task SeedAsync(SilexGisDbContext db, CancellationToken ct = default)
    {
        var created = new List<string>();
        var record = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == AppSettingSections.SeededPermissionGroups, ct);
        var seeded = ReadRecord(record);

        await EnsureGroupAsync(db, created, seeded, SeededPermissionGroups.FullAdministratorsSlug,
            SeededPermissionGroups.FullAdministratorsName, isProtected: true, entries: _ => [], ct);

        await EnsureGroupAsync(db, created, seeded, SeededPermissionGroups.AllUsersSlug,
            SeededPermissionGroups.AllUsersName, isProtected: true, entries: id =>
            [
                // The baseline authenticated reads every account holds — where today's
                // ungated catalog endpoints live on as editable seed content.
                RulesetEntry(id, AccessDomain.MapLayers, AccessAction.Read),
                RulesetEntry(id, AccessDomain.Tags, AccessAction.Read),
                RulesetEntry(id, AccessDomain.Taxonomies, AccessAction.Read),
                RulesetEntry(id, AccessDomain.Hierarchies, AccessAction.Read),
                RulesetEntry(id, AccessDomain.Cavers, AccessAction.Read),
                // Create keeps the pick-or-create affiliation flow open to everyone.
                RulesetEntry(id, AccessDomain.CavingGroups, AccessAction.Read | AccessAction.Create),
                // A saved map view is the caller's own workspace state, not shared
                // content — everyone could always keep one, and that stays true. It is an
                // ordinary entry, so an installation that disagrees can remove it.
                RulesetEntry(id, AccessDomain.MapViews, AccessAction.Create),
                // Anybody preparing a trip may write down what has to be settled before it
                // sets off, and decide for themselves who else sees that list. Create only:
                // what they may then read is their own rows plus whatever anyone else's
                // audience admits them to, which the visibility walk answers without an
                // entry. It is an ordinary entry, so an installation that disagrees can
                // remove it.
                RulesetEntry(id, AccessDomain.Checklists, AccessAction.Create),
                // Anybody may put a date in the calendar and decide for themselves who else
                // sees it. Create only, for the same reason as the line above: what they may
                // then read is their own rows plus whatever anyone else's audience admits them
                // to, which the visibility walk answers without an entry. It is an ordinary
                // entry, so an installation that disagrees can remove it.
                RulesetEntry(id, AccessDomain.Events, AccessAction.Create),
            ], ct);

        await EnsureGroupAsync(db, created, seeded, SeededPermissionGroups.AdministratorsSlug,
            SeededPermissionGroups.AdministratorsName, isProtected: false, entries: id =>
            [
                .. Enum.GetValues<AccessDomain>()
                    .Where(domain => !AdministratorsExcluded.Contains(domain))
                    .Select(domain => RulesetEntry(id, domain,
                        AdministratorsListed.GetValueOrDefault(domain, AccessActions.Everything))),
            ], ct);

        await EnsureGroupAsync(db, created, seeded, SeededPermissionGroups.CavingGroupManagersSlug,
            SeededPermissionGroups.CavingGroupManagersName, isProtected: false, entries: id =>
            [
                // Trust assumption, stated: roster writes move inherited rights, so this
                // group means being trusted to enroll people into any club.
                RulesetEntry(id, AccessDomain.CavingGroups,
                    AccessAction.Read | AccessAction.Create | AccessAction.Write | AccessAction.ManagePermissions),
                RulesetEntry(id, AccessDomain.Cavers,
                    AccessAction.Read | AccessAction.Create | AccessAction.Write | AccessAction.ManagePermissions),
            ], ct);

        await EnsureGroupAsync(db, created, seeded, SeededPermissionGroups.EditorsSlug,
            SeededPermissionGroups.EditorsName, isProtected: false, entries: id =>
            [
                // Execute keeps geofile import and raster reprocess working for the
                // people who could run them before the redesign.
                .. ContentDomains.Select(domain => RulesetEntry(id, domain,
                    AccessAction.Read | AccessAction.Create | AccessAction.Write
                    | AccessAction.Share | AccessAction.Execute)),
                // Linked repositories are not a content domain: there Create and Share would mean
                // nothing and publishing respectively, so Editors work with every link — see,
                // edit, build, stop, read logs — and unlink, grant and hand over nothing.
                RulesetEntry(id, AccessDomain.PipelineProjects, PipelineProjectRules.StarterActions),
            ], ct);

        await EnsureGroupAsync(db, created, seeded, SeededPermissionGroups.ReviewersSlug,
            SeededPermissionGroups.ReviewersName, isProtected: false, entries: id =>
            [
                // Reads past visibility — an auditing role.
                .. ContentDomains.Select(domain => RulesetEntry(id, domain, AccessAction.Read)),
                RulesetEntry(id, AccessDomain.PipelineProjects, AccessAction.Read),
            ], ct);

        if (created.Count > 0)
        {
            await MapExistingRoleHoldersAsync(db, created, ct);
        }

        var recorded = JsonSerializer.Serialize(seeded.Order(StringComparer.Ordinal).ToArray());
        if (record is null)
        {
            db.AppSettings.Add(new AppSetting { Key = AppSettingSections.SeededPermissionGroups, Value = recorded });
        }
        else if (record.Value != recorded)
        {
            record.Value = recorded;
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>The slugs of the shipped groups this installation has been given. A row that
    /// cannot be read counts as naming nothing, which errs towards putting a group back rather
    /// than towards an installation that never receives one.</summary>
    private static HashSet<string> ReadRecord(AppSetting? record)
    {
        if (record is null)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        try
        {
            var slugs = JsonSerializer.Deserialize<string[]>(record.Value) ?? [];
            return new HashSet<string>(slugs, StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    /// <summary>The permission groups a legacy global role maps onto.</summary>
    public static IReadOnlyList<string> GroupSlugsForRole(string role) => role switch
    {
        GlobalRoles.Admin => [SeededPermissionGroups.FullAdministratorsSlug],
        GlobalRoles.Manager => [SeededPermissionGroups.EditorsSlug, SeededPermissionGroups.CavingGroupManagersSlug],
        GlobalRoles.Editor => [SeededPermissionGroups.EditorsSlug],
        _ => [],
    };

    /// <summary>Adds the user to the groups their legacy role maps onto (idempotent).
    /// Test infrastructure that mints role-holding accounts uses this too, so accounts
    /// created after first seed behave like accounts that lived through it.</summary>
    public static Task EnsureRoleMembershipsAsync(
        SilexGisDbContext db, Guid userId, string role, CancellationToken ct = default) =>
        EnsureMembershipsAsync(db, userId, GroupSlugsForRole(role), ct);

    /// <summary>
    /// Adds the user to the permission groups named by slug (idempotent, membership rows
    /// only). Slugs that name no existing group are skipped here — the registration
    /// default is validated and warned about once at startup, not per signup, and a
    /// typo in configuration must never make registration itself fail.
    /// </summary>
    public static async Task EnsureMembershipsAsync(
        SilexGisDbContext db, Guid userId, IReadOnlyList<string> slugs, CancellationToken ct = default)
    {
        if (slugs.Count == 0)
        {
            return;
        }

        var groupIds = await db.PermissionGroups
            .Where(g => slugs.Contains(g.Slug))
            .Select(g => g.Id)
            .ToListAsync(ct);
        var existing = await db.PermissionGroupMembers
            .Where(m => groupIds.Contains(m.PermissionGroupId)
                && m.MemberKind == AccessSubjectKind.User && m.MemberId == userId)
            .Select(m => m.PermissionGroupId)
            .ToListAsync(ct);
        foreach (var groupId in groupIds.Except(existing))
        {
            db.PermissionGroupMembers.Add(new PermissionGroupMember
            {
                PermissionGroupId = groupId,
                MemberKind = AccessSubjectKind.User,
                MemberId = userId,
            });
        }
    }

    private static async Task MapExistingRoleHoldersAsync(
        SilexGisDbContext db, List<string> createdSlugs, CancellationToken ct)
    {
        var assignments = await (
            from userRole in db.UserRoles
            join role in db.Roles on userRole.RoleId equals role.Id
            select new { userRole.UserId, RoleName = role.Name })
            .ToListAsync(ct);

        var groupIdsBySlug = await db.PermissionGroups
            .Where(g => createdSlugs.Contains(g.Slug))
            .ToDictionaryAsync(g => g.Slug, g => g.Id, ct);

        var seen = new HashSet<(Guid GroupId, Guid UserId)>();
        foreach (var assignment in assignments)
        {
            foreach (var slug in GroupSlugsForRole(assignment.RoleName ?? string.Empty))
            {
                // Only groups created in this run: an existing group's membership is
                // operator-owned data the seeder must not append to.
                if (groupIdsBySlug.TryGetValue(slug, out var groupId)
                    && seen.Add((groupId, assignment.UserId)))
                {
                    db.PermissionGroupMembers.Add(new PermissionGroupMember
                    {
                        PermissionGroupId = groupId,
                        MemberKind = AccessSubjectKind.User,
                        MemberId = assignment.UserId,
                    });
                }
            }
        }
    }

    private static async Task EnsureGroupAsync(
        SilexGisDbContext db,
        List<string> created,
        HashSet<string> seeded,
        string slug,
        string name,
        bool isProtected,
        Func<Guid, IEnumerable<AccessEntry>> entries,
        CancellationToken ct)
    {
        // Given once already and gone since: somebody deleted it, and that stands.
        if (!isProtected && seeded.Contains(slug))
        {
            return;
        }

        // Present without being recorded — an installation seeded before the record existed, or
        // one whose settings row was lost: it has been given, so it is recorded and left alone.
        var alreadyThere = await db.PermissionGroups.AnyAsync(g => g.Slug == slug, ct);
        seeded.Add(slug);
        if (alreadyThere)
        {
            return;
        }

        var group = new PermissionGroup
        {
            Name = name,
            Slug = slug,
            IsProtected = isProtected,
            IsSeeded = true,
        };
        db.PermissionGroups.Add(group);
        db.AccessEntries.AddRange(entries(group.Id));
        created.Add(slug);
    }

    private static AccessEntry RulesetEntry(
        Guid permissionGroupId, AccessDomain domain, AccessAction actions) => new()
    {
        PermissionGroupId = permissionGroupId,
        Effect = AccessEffect.Allow,
        Domain = domain,
        Actions = actions,
        ScopeKind = AccessScopeKind.All,
    };
}
