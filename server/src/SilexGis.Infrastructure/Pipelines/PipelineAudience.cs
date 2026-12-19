// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines;

/// <summary>
/// Who may be told about a linked repository and its builds, and what the notice points at: the
/// one rule every notice about one is held to — a build that failed, a build refused for want of
/// space, a repository filling its space limit.
/// </summary>
/// <remarks>
/// <para>
/// A repository's builds are measured drawings of its cave, so what is told of them — that the cave
/// has a surveyed model, built from a repository of this name — is the survey's business: the
/// account must be able to see the cave's survey (read on the cave and its exact position open to
/// it), from its own access as it stands when the notice is made.
/// </para>
/// <para>
/// The notice points at the cave as a placed cave, so the inbox decides the same floor again when
/// it is opened: a reader who has lost the exact position since, and still reads the cave, is no
/// longer shown a notice that names its repository. Reading the cave alone is not enough at
/// either moment.
/// </para>
/// </remarks>
public sealed class PipelineAudience(SilexGisDbContext db, IAccessService access, FeatureProtection protection, TimeProvider clock)
{
    /// <summary>What every notice about a linked repository points at: its cave, read with its exact position.</summary>
    public const NotificationTargetKind Target = NotificationTargetKind.PlacedCave;

    /// <summary>
    /// The account's access when it may be told about a repository of <paramref name="cave"/>, for
    /// the caller to ask more of; null when it may not.
    /// </summary>
    public async Task<AccessContext?> MayBeToldAsync(Guid accountId, Feature cave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cave);
        var ctx = await AccessContextResolver.ResolveAsync(db, accountId, ct);
        return await SurveyModelVisibility.VisibleAsync(access, protection, ctx, cave, ct) ? ctx : null;
    }

    /// <summary>Queues one notice about a repository of the cave <paramref name="caveId"/>, pointing at the cave as <see cref="Target"/>.</summary>
    public static void Enqueue(
        SilexGisDbContext db,
        Guid recipientUserId,
        NotificationCategory category,
        string templateKey,
        IReadOnlyDictionary<string, string> placeholders,
        Guid caveId) =>
        NotificationQueue.Enqueue(db, recipientUserId, category, templateKey, placeholders, Target, caveId);

    /// <summary>
    /// The people who look after a link: its owner, and every account that holds the right to
    /// manage its rules and to read it — each only while it may be told about the cave
    /// (<see cref="MayBeToldAsync"/>), and only an account that can sign in. Each once, the owner
    /// first.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The right can arrive by every road a right on a link arrives by — a ruleset the account
    /// belongs to directly or through a caving group, a rule written on the account or on one of
    /// its caving groups, at any reach — and can be taken away by a deny on any of them. Rather
    /// than restate how those combine, every account a rule over links could reach is gathered
    /// first, cheaply, and each is then asked through the evaluator every route asks. What is
    /// gathered is only who might hold the right; whether they do is never decided here.
    /// </para>
    /// <para>
    /// A right held over every link at once — the administrators' groups' rules, full
    /// administration, any rule written for the whole domain — is not counted: it would tell
    /// every administrator about every repository. A repository is its people's to look after:
    /// its owner, and whoever a rule gives the right on this link, on the links of its club, or on
    /// their own. A build refused for want of space tells the full administrators by itself, and
    /// their page lists every repository by the space it takes.
    /// </para>
    /// </remarks>
    public async Task<List<Guid>> ManagersAsync(PipelineProject project, Feature cave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        var entries = db.AccessEntries.AsNoTracking().Where(e =>
            e.Domain == AccessDomain.PipelineProjects
            && e.Effect == AccessEffect.Allow
            && e.ScopeKind != AccessScopeKind.All
            && (e.Actions & AccessAction.ManagePermissions) == AccessAction.ManagePermissions);
        var rulesets = entries.Where(e => e.PermissionGroupId != null).Select(e => e.PermissionGroupId!.Value);
        var rulesetMembers = db.PermissionGroupMembers.AsNoTracking().Where(m => rulesets.Contains(m.PermissionGroupId));
        var directUsers = entries
            .Where(e => e.PermissionGroupId == null && e.SubjectKind == AccessSubjectKind.User && e.SubjectId != null)
            .Select(e => e.SubjectId!.Value);
        var directCavingGroups = entries
            .Where(e => e.PermissionGroupId == null && e.SubjectKind == AccessSubjectKind.CavingGroup && e.SubjectId != null)
            .Select(e => e.SubjectId!.Value);
        var userIds = rulesetMembers.Where(m => m.MemberKind == AccessSubjectKind.User).Select(m => m.MemberId)
            .Concat(directUsers);
        var cavingGroupIds = rulesetMembers.Where(m => m.MemberKind == AccessSubjectKind.CavingGroup).Select(m => m.MemberId)
            .Concat(directCavingGroups);
        var throughCavingGroups =
            from membership in db.CavingGroupMemberships.AsNoTracking()
            where cavingGroupIds.Contains(membership.CavingGroupId)
            join caver in db.Cavers.AsNoTracking() on membership.CaverId equals caver.Id
            where caver.UserId != null
            select caver.UserId!.Value;

        var now = clock.GetUtcNow();
        var owner = project.OwnerUserId;
        var candidates = await db.Users.AsNoTracking()
            .Where(u => (u.LockoutEnd == null || u.LockoutEnd <= now)
                && (u.Id == owner || userIds.Contains(u.Id) || throughCavingGroups.Contains(u.Id)))
            .Select(u => u.Id)
            .ToListAsync(ct);

        const AccessAction Needed = AccessAction.Read | AccessAction.ManagePermissions;
        var recipients = new List<Guid>();
        foreach (var candidate in candidates.OrderBy(id => id != owner).ThenBy(id => id))
        {
            if (await MayBeToldAsync(candidate, cave, ct) is not { } ctx)
            {
                continue;
            }

            if (candidate == owner || (await access.EffectiveAsync(ctx, project, ct) & Needed) == Needed)
            {
                recipients.Add(candidate);
            }
        }

        return recipients;
    }
}
