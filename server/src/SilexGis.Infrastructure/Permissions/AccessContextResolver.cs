// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Permissions;

/// <summary>
/// Builds a user's <see cref="AccessContext"/>: caving groups through their caver row,
/// permission-group reach (direct membership, caving-group-mediated membership, the
/// implicit All Users), the Full Administrators short-circuit, and every access entry
/// reaching them. One home for the resolution so the request accessor and tests cannot
/// drift apart. An account-less caver contributes nothing anywhere here — memberships
/// only reach the context through <c>cavers.user_id</c>.
/// </summary>
public static class AccessContextResolver
{
    /// <summary>
    /// Stands in for "some account, no particular one". Drawn once per process rather than
    /// written down as a constant: ownership is decided by comparing this against a row's owner,
    /// and a fixed value — an all-zero one above all — is the kind that eventually equals a real
    /// column somewhere.
    /// </summary>
    private static readonly Guid NoAccountInParticular = Guid.NewGuid();

    /// <summary>
    /// The context a hypothetical member of one caving group would have — what the rule
    /// editor previews before saving. It carries no user identity on purpose: an answer
    /// that depended on whose account it was would not be an answer about the group.
    /// Rules reaching the group directly, and every ruleset it is a trustee of, apply;
    /// so does All Users, since any such member would hold it.
    /// </summary>
    public static async Task<AccessContext> ResolveForCavingGroupAsync(
        SilexGisDbContext db, Guid cavingGroupId, CancellationToken ct = default)
    {
        var wellKnown = await WellKnownAsync(db, ct);
        var memberOf = await db.PermissionGroupMembers.AsNoTracking()
            .Where(m => m.MemberKind == AccessSubjectKind.CavingGroup && m.MemberId == cavingGroupId)
            .Select(m => m.PermissionGroupId)
            .Distinct()
            .ToListAsync(ct);

        var isFullAdmin = wellKnown.FullAdministratorsId is { } fa && memberOf.Contains(fa);
        var reachable = memberOf.ToHashSet();
        if (wellKnown.AllUsersId is { } allUsers)
        {
            reachable.Add(allUsers);
        }

        var groupIds = reachable.ToArray();
        var entries = await db.AccessEntries.AsNoTracking()
            .Where(e => (e.PermissionGroupId != null && groupIds.Contains(e.PermissionGroupId.Value))
                || (e.SubjectKind == AccessSubjectKind.CavingGroup && e.SubjectId == cavingGroupId))
            .ToListAsync(ct);

        return await ContextAsync(db, Guid.Empty, isFullAdmin, [cavingGroupId], entries, ct);
    }

    /// <summary>
    /// The context every signed-in account has and no account has less of: no personal grant,
    /// no caving group, nothing owned — only what an account holds by virtue of being one.
    /// </summary>
    /// <remarks>
    /// What a copy made for a whole audience may contain. A file built from one person's reading
    /// and then filed where a wider audience reaches it would hand that audience their reading;
    /// built from this one, it holds only what any of them could have obtained alone. It errs
    /// narrow by construction — an entry someone holds can widen their own reading and never this
    /// one — which is the direction an artifact that leaves the system has to err in.
    /// </remarks>
    public static Task<AccessContext> ResolveForAnyAccountAsync(
        SilexGisDbContext db, CancellationToken ct = default) =>
        ResolveAsync(db, NoAccountInParticular, ct);

    public static async Task<AccessContext> ResolveAsync(
        SilexGisDbContext db, Guid userId, CancellationToken ct = default)
    {
        var cavingGroupIds = await (
            from membership in db.CavingGroupMemberships.AsNoTracking()
            join caver in db.Cavers.AsNoTracking() on membership.CaverId equals caver.Id
            where caver.UserId == userId
            select membership.CavingGroupId)
            .Distinct()
            .ToArrayAsync(ct);

        var wellKnown = await WellKnownAsync(db, ct);

        var memberOf = await MembershipRowsOf(db, userId, cavingGroupIds)
            .Select(m => m.PermissionGroupId)
            .Distinct()
            .ToListAsync(ct);

        var isFullAdmin = wellKnown.FullAdministratorsId is { } fa && memberOf.Contains(fa);

        // Every account is an implicit member of All Users — no membership rows exist.
        var reachableGroups = memberOf.ToHashSet();
        if (wellKnown.AllUsersId is { } allUsers)
        {
            reachableGroups.Add(allUsers);
        }

        var groupIds = reachableGroups.ToArray();
        var entries = await db.AccessEntries.AsNoTracking()
            .Where(e => (e.PermissionGroupId != null && groupIds.Contains(e.PermissionGroupId.Value))
                || (e.SubjectKind == AccessSubjectKind.User && e.SubjectId == userId)
                || (e.SubjectKind == AccessSubjectKind.CavingGroup
                    && e.SubjectId != null && cavingGroupIds.Contains(e.SubjectId.Value)))
            .ToListAsync(ct);

        return await ContextAsync(db, userId, isFullAdmin, cavingGroupIds, entries, ct);
    }

    /// <summary>
    /// The context from the caller's resolved facts: the entries as snapshots, and — when a deny
    /// on a cave reaches the caller — the way to find the documents it withholds from them, asked
    /// on the first question about a document and once, so that every decision, list and search of
    /// the request asks the same answer and a request about no document asks nothing. The documents of
    /// the layers the caller is not shown are found the same way, for every caller. A full
    /// administrator is above every deny and is shown every layer, so there is nothing to find for one.
    /// </summary>
    /// <remarks>
    /// The finding runs on <paramref name="db"/>, so a context answers about documents only while
    /// the scope it was resolved in is open — which is how every caller uses one: a context is
    /// resolved per request or per job step and never kept.
    /// </remarks>
    private static async Task<AccessContext> ContextAsync(
        SilexGisDbContext db,
        Guid userId,
        bool isFullAdmin,
        IReadOnlyList<Guid> cavingGroupIds,
        List<AccessEntry> entries,
        CancellationToken ct)
    {
        var snapshots = await SnapshotsAsync(db, entries, ct);

        // Which layers the caller is not shown is asked with the very context being made; the question is
        // about caves, never about documents, so it does not come back here.
        AccessContext? context = null;
        context = new AccessContext(
            userId,
            isFullAdmin,
            cavingGroupIds,
            snapshots,
            isFullAdmin || !snapshots.Any(s => s.ReachesCaveContents)
                ? null
                : () => CaveDeniedDocuments.Resolve(db, snapshots),
            isFullAdmin
                ? null
                : () => GeofileReads.WithheldDocumentIdsAsync(
                    db, new FeatureProtection(db, new AccessService(db)), context!, CancellationToken.None).GetAwaiter().GetResult());
        return context;
    }

    /// <summary>
    /// The entries as the evaluator consumes them, each Object-scope feature deny told whether
    /// the feature it hangs on is a cave — the one fact about an anchor the rule needs, because a
    /// deny on a cave reaches what the cave contains. Asked only when such a deny reaches the
    /// caller, which is rare, so most contexts cost no query here at all. A deleted anchor is still
    /// asked about: a cave in the bin is still the cave its parts belong to.
    /// </summary>
    private static async Task<AccessEntrySnapshot[]> SnapshotsAsync(
        SilexGisDbContext db, List<AccessEntry> entries, CancellationToken ct)
    {
        var anchors = entries
            .Where(e => e is
            {
                Effect: AccessEffect.Deny,
                Domain: AccessDomain.Features,
                ScopeKind: AccessScopeKind.Object,
                ScopeFeatureId: not null,
            })
            .Select(e => e.ScopeFeatureId!.Value)
            .Distinct()
            .ToArray();

        HashSet<Guid> caves = [];
        if (anchors.Length > 0)
        {
            caves = [.. await db.Features.AsNoTracking().IgnoreQueryFilters()
                .Where(f => anchors.Contains(f.Id) && f.Kind == FeatureKind.Cave)
                .Select(f => f.Id)
                .ToListAsync(ct)];
        }

        return
        [
            .. entries.Select(e => e.ScopeFeatureId is { } anchor && caves.Contains(anchor)
                ? e.ToSnapshot() with { ScopeFeatureIsCave = true }
                : e.ToSnapshot()),
        ];
    }

    /// <summary>
    /// The membership rows through which an account sits in permission groups: those naming the
    /// account, and those naming one of the caving groups it belongs to (as the context it
    /// resolves to lists them). Shared so that a screen showing somebody's groups names exactly
    /// the ones their rights are computed from. The implicit All Users group has no rows.
    /// </summary>
    public static IQueryable<PermissionGroupMember> MembershipRowsOf(
        SilexGisDbContext db, Guid userId, Guid[] cavingGroupIds) =>
        db.PermissionGroupMembers.AsNoTracking()
            .Where(m => (m.MemberKind == AccessSubjectKind.User && m.MemberId == userId)
                || (m.MemberKind == AccessSubjectKind.CavingGroup && cavingGroupIds.Contains(m.MemberId)));

    /// <summary>
    /// The two groups the resolver keys on by slug: the escape hatch, whose membership is
    /// the grant, and the implicit one every account holds.
    /// </summary>
    private static async Task<(Guid? FullAdministratorsId, Guid? AllUsersId)> WellKnownAsync(
        SilexGisDbContext db, CancellationToken ct)
    {
        var rows = await db.PermissionGroups.AsNoTracking()
            .Where(g => g.Slug == SeededPermissionGroups.FullAdministratorsSlug
                || g.Slug == SeededPermissionGroups.AllUsersSlug)
            .Select(g => new { g.Id, g.Slug })
            .ToListAsync(ct);
        return (
            rows.FirstOrDefault(g => g.Slug == SeededPermissionGroups.FullAdministratorsSlug)?.Id,
            rows.FirstOrDefault(g => g.Slug == SeededPermissionGroups.AllUsersSlug)?.Id);
    }
}
