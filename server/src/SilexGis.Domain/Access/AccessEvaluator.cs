// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Access;

/// <summary>
/// The effective-access rule, in its authoritative pure form. Three specificity levels
/// (object → collection → global), deny beats allow within a level, the first level
/// containing any matching entry decides and the walk stops; built-ins — ownership, the
/// read-time visibility cascade over the ancestor chain, and reach through an attached
/// object — apply only when no explicit entry matched anywhere; beneath everything, deny;
/// above everything, Full Administrators membership. Membership path never affects
/// weight: whether a rule reaches the caller directly, via a caving group or via a
/// permission group changes nothing — only scope specificity and effect matter.
///
/// A target that an explicit deny of Read withholds is withheld for every other action too:
/// changing, removing or publishing a thing one may not see hands it back by another door —
/// the answer to a write carries it, a link shows it to everybody. Only a deny does this.
/// A caller who merely holds no Read right keeps the actions they do hold, which is how a role
/// that may add without reading works; and where a more specific entry allows Read, the target
/// is not withheld and the other actions are decided by their own entries as ever.
///
/// This rule exists in three synchronized forms that may never diverge: this evaluator,
/// the EF expression twin (<c>AccessQueryExtensions.VisibleTo</c>) and the Dapper
/// fragment twin (<c>AccessSql</c>) — parity tests pin them against a live database.
/// Change them together or not at all. Everything here is flat: subtree matching is an
/// array membership test on the row's ancestor ids, set matching a set-id lookup —
/// nothing recurses.
/// </summary>
public static class AccessEvaluator
{
    /// <summary>
    /// Decides (domain, action) for the caller against a target context — a row's facts,
    /// the Create target facts, or null for a genuinely target-less domain-wide check
    /// (which only unnarrowed Global entries can match). <paramref name="action"/> must
    /// be a single flag.
    /// </summary>
    public static AccessDecision Decide(
        AccessContext? ctx, AccessDomain domain, AccessAction action, AccessTargetFacts? target)
    {
        if (ctx is null)
        {
            return AccessDecision.AnonymousDeny;
        }

        if (ctx.IsFullAdmin)
        {
            return AccessDecision.FullAdministratorAllow;
        }

        if (DecideByLevels(ctx, domain, action, target) is { } byEntries)
        {
            return byEntries;
        }

        // Built-ins — only reachable when NO explicit entry matched: an owner can be
        // locked out of their own object by a deny (Full Administrators are the
        // recovery path), and visibility never overrides a deny.
        if (target?.OwnerUserId is { } owner && owner == ctx.UserId)
        {
            return new AccessDecision(true, AccessDecisionSource.Ownership, null, []);
        }

        if (action == AccessAction.Read && target is not null && VisibilityAdmits(ctx, target))
        {
            return new AccessDecision(true, AccessDecisionSource.Visibility, null, []);
        }

        // Attachment reach, last of the built-ins and the weakest reason of the three: a
        // document is reachable through any one object it is attached to that the caller
        // already holds this action on. It sits here, and only here, so that rules written
        // about the document itself settle the question first — a deny an attachment could
        // talk past would not be a deny — while a document attached to nothing stays
        // reachable through its own rules, its owner and its audience alone.
        if (target?.ReachedByAttachment == true)
        {
            return new AccessDecision(true, AccessDecisionSource.Attachment, null, []);
        }

        return new AccessDecision(false, AccessDecisionSource.DefaultDeny, null, []);
    }

    /// <summary>
    /// The decision the entries alone give: <see cref="Decide"/> with neither the full
    /// administrators' answer before the entries nor the built-ins after them — no ownership,
    /// no audience, no reach through an attachment. An entry of another domain is skipped,
    /// deny wins within a level and the most specific level that matched decides, exactly as
    /// in <see cref="Decide"/>; when no entry matched, the answer is a refusal.
    /// </summary>
    /// <remarks>
    /// For the one right that must be given by somebody rather than held by being someone:
    /// publishing a linked repository's build into its caves. Owning the link, or administering
    /// the installation, makes a person able to give it — to themselves too — and does not by
    /// itself make them the person who decides what a cave shows. Every other question is asked
    /// of <see cref="Decide"/>; this is not a general rule that actions must be given.
    /// </remarks>
    public static AccessDecision DecideByEntries(
        AccessContext? ctx, AccessDomain domain, AccessAction action, AccessTargetFacts? target) =>
        ctx is null
            ? AccessDecision.AnonymousDeny
            : DecideByLevels(ctx, domain, action, target)
                ?? new AccessDecision(false, AccessDecisionSource.DefaultDeny, null, []);

    /// <summary>
    /// The walk over the caller's entries: the first level, object then collection then global,
    /// holding a matching entry of <paramref name="domain"/> decides, a deny winning within it.
    /// Null when no entry matched at any level.
    /// </summary>
    private static AccessDecision? DecideByLevels(
        AccessContext ctx, AccessDomain domain, AccessAction action, AccessTargetFacts? target)
    {
        // A drawing a repository writes, or the file of its layer or sheet, for a caller who may not place every
        // cave it may draw: refused ahead of every rule, one written on the document too. No rule decided
        // it, so there is none to name.
        if (domain == AccessDomain.Documents
            && target?.ObjectId is { } published
            && ctx.DocumentsWithheldAsDrawings.Published.Contains(published))
        {
            return new AccessDecision(false, AccessDecisionSource.Entries, AccessLevel.Object, []);
        }

        // What Read is refused on by an entry is refused whole, by the same entries at the same
        // level (the rule and its reasons are in the summary above). A question about a domain
        // rather than a row has nothing to withhold and is decided by its own entries alone.
        if (action != AccessAction.Read
            && target is not null
            && DecideByLevels(ctx, domain, AccessAction.Read, target) is { Allowed: false } withheld)
        {
            return withheld;
        }

        List<AccessEntrySnapshot>? objectLevel = null, collectionLevel = null, globalLevel = null;
        foreach (var entry in ctx.Entries)
        {
            if (entry.Domain != domain || (entry.Actions & action) == 0)
            {
                continue;
            }

            switch (LevelOf(entry, ctx, target))
            {
                case AccessLevel.Object:
                    (objectLevel ??= []).Add(entry);
                    break;
                case AccessLevel.Collection:
                    (collectionLevel ??= []).Add(entry);
                    break;
                case AccessLevel.Global:
                    (globalLevel ??= []).Add(entry);
                    break;
                default:
                    break;
            }
        }

        if (DecideLevel(objectLevel, AccessLevel.Object) is { } atObject)
        {
            return atObject;
        }

        // A document that belongs only to caves a deny reaching the caller covers is refused at
        // the collection level, by those denies — below a rule written on the document, above
        // everything domain-wide and every built-in (the rule and its reasons: CaveDenyReach).
        if (domain == AccessDomain.Documents
            && target?.ObjectId is { } documentId
            && ctx.WithholdsDocument(documentId, action))
        {
            (collectionLevel ??= []).AddRange(CaveDenyReach.Deciding(ctx, action));
        }

        // So is the file of an uploaded layer or map sheet the caller is not shown, at the same level: no rule
        // decided it, but the cave it is tied to, so there is no entry to name.
        if (domain == AccessDomain.Documents
            && target?.ObjectId is { } uploadedId
            && ctx.DocumentsWithheldAsDrawings.Uploaded.Contains(uploadedId))
        {
            return new AccessDecision(false, AccessDecisionSource.Entries, AccessLevel.Collection, []);
        }

        if (DecideLevel(collectionLevel, AccessLevel.Collection) is { } atCollection)
        {
            return atCollection;
        }

        return DecideLevel(globalLevel, AccessLevel.Global);
    }

    /// <summary>
    /// Whether attachment reach could still change an answer already decided without it.
    /// It can only when nothing decided at all: an entry — or full administration — is the
    /// whole answer in both directions, and the other built-ins have already admitted when
    /// they apply. Resolving reach costs a walk over every attached object in every world,
    /// so callers ask this first and pay only when the question is genuinely still open.
    /// </summary>
    public static bool AttachmentReachCouldDecide(AccessDecision decision) =>
        decision is { Allowed: false, Source: AccessDecisionSource.DefaultDeny };

    /// <summary>
    /// The read-time visibility cascade: a row is visibility-readable when its own row or
    /// any ancestor admits the caller — authenticated/public admit any signed-in caller
    /// (anonymous never reaches this method at all); caving-group visibility admits callers
    /// sharing THAT link's owning caving group.
    /// <para>
    /// A row marked "caving group" that names no group is an unfinished record, and the
    /// cascade does not pass through it: an ancestor's visibility admits nothing at or below
    /// such a row, so the record and what sits inside it stay with the people who may edit it
    /// (its owner and whoever an access entry admits) until a group is named. An unnamed row
    /// stops only the ancestors it lies inside: one the evaluated row also sits under through
    /// another parent, outside the admitting ancestor, stops nothing. A row's own visibility
    /// admits by itself, whatever sits above it. The chain starts with the row's own facts.
    /// </para>
    /// <para>
    /// Nor does it pass through a row an explicit deny of Read keeps from the caller. "This person
    /// may not read this row" cannot leave that row being the very reason they read what is inside
    /// it: a private entrance is shown to others because they may read its cave, and an entrance's
    /// position is the cave's. So a denied ancestor lends nothing at or below itself, exactly as an
    /// unnamed one does, whichever scope the deny was written at — the deny is decided on the
    /// ancestor by the ordinary walk, so a more specific allow on the ancestor makes it lend again.
    /// What the caller holds on the row itself is untouched, having been asked first: a rule about
    /// the row, owning it, and the row's own visibility.
    /// </para>
    /// </summary>
    public static bool VisibilityAdmits(AccessContext ctx, AccessTargetFacts target)
    {
        var chain = target.VisibilityChain;
        if (chain.Count == 0)
        {
            return false;
        }

        if (Admits(ctx, chain[0]))
        {
            return true;
        }

        if (IsUnnamedCavingGroup(chain[0]))
        {
            return false;
        }

        for (var i = 1; i < chain.Count; i++)
        {
            var ancestor = chain[i];
            if (Admits(ctx, ancestor) && !chain.Any(link => LiesBelow(link, ancestor) && StopsTheCascade(ctx, link)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="link"/> is at or below <paramref name="ancestor"/> — on the way from
    /// the evaluated row up to it. Every link of the chain is already an ancestor of the evaluated
    /// row, so it is enough that the admitting row is among the link's own ancestors. A link whose
    /// ancestry is unknown is taken to lie on the way.
    /// </summary>
    private static bool LiesBelow(VisibilityFact link, VisibilityFact ancestor) =>
        link.AncestorIds is null || link.AncestorIds.Contains(ancestor.Id);

    /// <summary>
    /// Whether the cascade does not pass through a row of the chain: one marked "caving group"
    /// without naming one, or one an explicit deny of Read keeps from the caller.
    /// </summary>
    private static bool StopsTheCascade(AccessContext ctx, VisibilityFact link) =>
        IsUnnamedCavingGroup(link)
        || (link.Row is { } row
            && DecideByLevels(ctx, AccessDomain.Features, AccessAction.Read, row) is { Allowed: false });

    /// <summary>
    /// Whether a row is marked "caving group" without naming one — the shape the visibility
    /// cascade does not pass through.
    /// </summary>
    public static bool IsUnnamedCavingGroup(VisibilityFact fact) =>
        fact.Visibility == Visibility.CavingGroup && fact.CavingGroupId is null;

    private static bool Admits(AccessContext ctx, VisibilityFact fact) =>
        fact.Visibility >= Visibility.Authenticated
        || (fact.Visibility == Visibility.CavingGroup
            && fact.CavingGroupId is { } cavingGroupId
            && ctx.CavingGroupIds.Contains(cavingGroupId));

    /// <summary>
    /// The level an entry matches the context at, or null when it does not match.
    /// Kind/type-narrowed entries speak about rows, so they never match a target-less
    /// check; an entry narrows by kind OR type, never both (enforced at write time),
    /// and the narrowing is a conjunction with its scope — own∧kind never widens to
    /// all∧kind.
    /// </summary>
    private static AccessLevel? LevelOf(
        AccessEntrySnapshot entry, AccessContext ctx, AccessTargetFacts? target) => entry.ScopeKind switch
    {
        AccessScopeKind.Object =>
            target?.ObjectId is { } objectId
            && objectId == (entry.Domain == AccessDomain.Features ? entry.ScopeFeatureId : entry.ScopeId)
                ? AccessLevel.Object
                // A deny on a cave reaches what the cave contains, at the level a subtree deny
                // rooted at the cave would (the rule and its reasons: ReachesCaveContents).
                : entry.ReachesCaveContents
                  && target is not null
                  && target.AncestorIds.Contains(entry.ScopeFeatureId!.Value)
                    ? AccessLevel.Collection
                    : null,

        AccessScopeKind.Subtree =>
            target is not null && entry.ScopeFeatureId is { } root && target.AncestorIds.Contains(root)
                ? AccessLevel.Collection
                : null,

        AccessScopeKind.FeatureSet =>
            target is not null && entry.ScopeId is { } setId && target.FeatureSetIds.Contains(setId)
                ? AccessLevel.Collection
                : null,

        // A cabinet entry covers the cabinet and everything filed below it, so the reach
        // is already flattened into the row's facts. Collection, like the other two: a
        // per-document entry still outranks it, and it still outranks a domain-wide one.
        AccessScopeKind.Cabinet =>
            target is not null && entry.ScopeId is { } cabinetId && target.CabinetIds.Contains(cabinetId)
                ? AccessLevel.Collection
                : null,

        AccessScopeKind.CavingGroup =>
            target?.CavingGroupId is { } cavingGroupId && cavingGroupId == entry.ScopeId
                ? AccessLevel.Global
                : null,

        AccessScopeKind.All =>
            MatchesNarrowing(entry, target) ? AccessLevel.Global : null,

        AccessScopeKind.Own =>
            target is not null
            && target.OwnerUserId == ctx.UserId
            && target.OwnerUserId is not null
            && MatchesNarrowing(entry, target)
                ? AccessLevel.Global
                : null,

        _ => null,
    };

    private static bool MatchesNarrowing(AccessEntrySnapshot entry, AccessTargetFacts? target)
    {
        if (entry.FeatureKind is { } kind)
        {
            return target is not null && target.FeatureKind == kind;
        }

        if (entry.FeatureTypeId is { } typeId)
        {
            return target is not null && target.FeatureTypeId == typeId;
        }

        return true;
    }

    private static AccessDecision? DecideLevel(List<AccessEntrySnapshot>? matched, AccessLevel level)
    {
        if (matched is null || matched.Count == 0)
        {
            return null;
        }

        var denies = matched.Where(e => e.Effect == AccessEffect.Deny).ToList();
        return denies.Count > 0
            ? new AccessDecision(false, AccessDecisionSource.Entries, level, denies)
            : new AccessDecision(true, AccessDecisionSource.Entries, level, matched);
    }
}
