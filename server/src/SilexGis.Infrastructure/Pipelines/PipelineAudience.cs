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

    /// <summary>
    /// The account's access when it may be told about <paramref name="project"/>: it may see the
    /// surveys of every cave the link covers, its own cave <paramref name="cave"/> first. Null when
    /// it may not — a person who places one of a link's caves and not another is told nothing of
    /// the link.
    /// </summary>
    public Task<AccessContext?> MayBeToldAsync(Guid accountId, PipelineProject project, Feature cave, CancellationToken ct) =>
        MayBeToldAsync(accountId, project, cave, held: null, ct);

    /// <summary>
    /// <see cref="MayBeToldAsync(Guid, PipelineProject, Feature, CancellationToken)"/> for a notice
    /// about one build or one release: the account must also see the surveys of every cave on the
    /// row's own list, <paramref name="held"/> — a build made while a target was bound to a cave the
    /// account cannot place is not told of after the target is unbound. An id on it that names no
    /// cave any more tells nobody.
    /// </summary>
    public async Task<AccessContext?> MayBeToldAsync(
        Guid accountId, PipelineProject project, Feature cave, IReadOnlyCollection<Guid>? held, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (await MayBeToldAsync(accountId, cave, ct) is not { } ctx)
        {
            return null;
        }

        foreach (var caveId in await PipelineCaves.CoveredAsync(db, project, held, ct))
        {
            if (caveId == cave.Id)
            {
                continue;
            }

            var other = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == caveId, ct);
            if (other is null || !await SurveyModelVisibility.VisibleAsync(access, protection, ctx, other, ct))
            {
                return null;
            }
        }

        return ctx;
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
    /// manage its rules and to read it — each only while it may be told about the link, and only an
    /// account that can sign in. Each once, the owner first.
    /// </summary>
    /// <remarks>
    /// A right held over every link at once — the administrators' groups' rules, full
    /// administration, any rule written for the whole domain — is not counted: it would tell every
    /// administrator about every repository. A repository is its people's to look after: its owner,
    /// and whoever a rule gives the right on this link, on the links of its club, or on their own. A
    /// build refused for want of space tells the full administrators by itself, and their page lists
    /// every repository by the space it takes.
    /// </remarks>
    public Task<List<Guid>> ManagersAsync(PipelineProject project, Feature cave, CancellationToken ct) =>
        HoldersAsync(project, cave, AccessAction.ManagePermissions, byEntriesOnly: false, held: null, ct);

    /// <summary>
    /// The people who may publish a link: every account a rule somebody gave holds Publish through,
    /// and that reads the link — each only while it may be told about the link, and only an account
    /// that can sign in. Owning the link or administering the installation is not holding it.
    /// </summary>
    public Task<List<Guid>> PublishersAsync(PipelineProject project, Feature cave, CancellationToken ct) =>
        PublishersAsync(project, cave, held: null, ct);

    /// <summary>
    /// <see cref="PublishersAsync(PipelineProject, Feature, CancellationToken)"/> for a notice about
    /// one release, each publisher also seeing the surveys of every cave on its own list, <paramref name="held"/>.
    /// </summary>
    public Task<List<Guid>> PublishersAsync(PipelineProject project, Feature cave, IReadOnlyCollection<Guid>? held, CancellationToken ct) =>
        HoldersAsync(project, cave, PipelineProjectRules.ActionFor(PipelineRight.Publish), PipelineProjectRules.PublishNeedsEntry, held, ct);

    /// <summary>
    /// The accounts that hold <paramref name="action"/> on a link and read it, each only while it may
    /// be told about the link (<see cref="MayBeToldAsync(Guid, PipelineProject, Feature, CancellationToken)"/>)
    /// and only an account that can sign in. Each once, in a stable order.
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
    /// <paramref name="byEntriesOnly"/> is for a right that only a rule gives (Publish): the owner is
    /// not counted by owning the link, the evaluator is asked by the rules alone — no full
    /// administration, ownership or audience standing in for one — and <b>a rule written for the
    /// whole domain counts</b>. The natural way for a small club to give Publish is one rule for
    /// every link ("editors may publish repositories"), and every such rule was written by a person:
    /// no shipped rule of the domain carries it. Leaving those rules out would tell nobody that a
    /// release waits on exactly the installations where waiting is new. For every other right a
    /// rule over every link is left out, as <see cref="ManagersAsync"/> says why, and the owner
    /// counts.
    /// </para>
    /// </remarks>
    public async Task<List<Guid>> HoldersAsync(
        PipelineProject project, Feature cave, AccessAction action, bool byEntriesOnly, IReadOnlyCollection<Guid>? held, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        var entries = db.AccessEntries.AsNoTracking().Where(e =>
            e.Domain == AccessDomain.PipelineProjects
            && e.Effect == AccessEffect.Allow
            && (byEntriesOnly || e.ScopeKind != AccessScopeKind.All)
            && (e.Actions & action) == action);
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

        // The All Users ruleset has no member rows: every account belongs to it. A rule written there
        // makes every account that can sign in a candidate, each then asked as any other is. The
        // asking is per account, which an installation run by a club affords for a notice per release.
        var allUsers = db.PermissionGroups.AsNoTracking().Where(g => g.Slug == SeededPermissionGroups.AllUsersSlug).Select(g => g.Id);
        var everybody = await entries.AnyAsync(e => e.PermissionGroupId != null && allUsers.Contains(e.PermissionGroupId.Value), ct);

        var now = clock.GetUtcNow();
        Guid? owner = byEntriesOnly ? null : project.OwnerUserId;
        var candidates = await db.Users.AsNoTracking()
            .Where(u => (u.LockoutEnd == null || u.LockoutEnd <= now)
                && (everybody || u.Id == owner || userIds.Contains(u.Id) || throughCavingGroups.Contains(u.Id)))
            .Select(u => u.Id)
            .ToListAsync(ct);

        var needed = AccessAction.Read | action;
        var recipients = new List<Guid>();
        foreach (var candidate in candidates.OrderBy(id => id != owner).ThenBy(id => id))
        {
            if (await MayBeToldAsync(candidate, project, cave, held, ct) is not { } ctx)
            {
                continue;
            }

            var holds = byEntriesOnly
                ? (await access.DecideByEntriesAsync(ctx, action, project, ct)).Allowed
                    && (await access.DecideAsync(ctx, AccessAction.Read, project, ct)).Allowed
                : candidate == owner || (await access.EffectiveAsync(ctx, project, ct) & needed) == needed;
            if (holds)
            {
                recipients.Add(candidate);
            }
        }

        return recipients;
    }
}
