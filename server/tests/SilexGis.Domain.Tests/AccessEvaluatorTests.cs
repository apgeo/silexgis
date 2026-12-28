// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Tests;

/// <summary>
/// The precedence walk: three specificity levels, deny beats allow within a level, the
/// first matching level decides, built-ins (ownership, read-time visibility over the
/// ancestor chain) only when no entry matched, Full Administrators above everything,
/// default deny beneath everything. These facts are the design — the EF and SQL twins
/// are pinned against this evaluator by the parity suite.
/// </summary>
public class AccessEvaluatorTests
{
    private static readonly Guid CallerId = Guid.CreateVersion7();
    private static readonly Guid OtherId = Guid.CreateVersion7();
    private static readonly Guid GroupId = Guid.CreateVersion7();
    private static readonly Guid RowId = Guid.CreateVersion7();
    private static readonly Guid AreaId = Guid.CreateVersion7();
    private static readonly Guid SetId = Guid.CreateVersion7();

    private static long nextEntryId = 1;

    private static AccessEntrySnapshot Entry(
        AccessEffect effect,
        AccessAction actions,
        AccessScopeKind scope,
        AccessDomain domain = AccessDomain.Features,
        Guid? scopeFeatureId = null,
        Guid? scopeId = null,
        FeatureKind? kind = null,
        long? typeId = null) => new(
        nextEntryId++, PermissionGroupId: Guid.CreateVersion7(), SubjectKind: null, SubjectId: null,
        effect, domain, actions, scope, scopeFeatureId, scopeId, kind, typeId);

    private static AccessContext Context(
        params AccessEntrySnapshot[] entries) => new(CallerId, false, [GroupId], entries);

    private static AccessContext FullAdmin() => new(CallerId, true, [], []);

    /// <summary>A feature row owned by someone else, under the area, in the set.</summary>
    private static AccessTargetFacts Row(
        Guid? owner = null,
        Guid? cavingGroupId = null,
        Visibility visibility = Visibility.Private,
        FeatureKind kind = FeatureKind.Cave,
        long? typeId = null,
        Guid[]? setIds = null,
        VisibilityFact[]? ancestors = null) => new()
    {
        ObjectId = RowId,
        OwnerUserId = owner ?? OtherId,
        CavingGroupId = cavingGroupId,
        AncestorIds = [RowId, AreaId],
        FeatureKind = kind,
        FeatureTypeId = typeId,
        FeatureSetIds = setIds ?? [],
        VisibilityChain =
        [
            new VisibilityFact(visibility, cavingGroupId),
            .. ancestors ?? [],
        ],
    };

    private static AccessDecision Decide(
        AccessContext? ctx, AccessTargetFacts? facts, AccessAction action = AccessAction.Read) =>
        AccessEvaluator.Decide(ctx, AccessDomain.Features, action, facts);

    // ---------- the walk itself ----------

    [Fact]
    public void Anonymous_is_denied_before_any_rule()
    {
        var decision = Decide(null, Row(visibility: Visibility.Public));
        decision.Allowed.ShouldBeFalse();
        decision.Source.ShouldBe(AccessDecisionSource.Anonymous);
    }

    [Fact]
    public void Full_administrators_are_unreachable_by_deny()
    {
        // Even a direct object-level deny cannot reach them: the membership
        // short-circuit decides before any entry is consulted.
        var decision = AccessEvaluator.Decide(
            new AccessContext(CallerId, true, [],
                [Entry(AccessEffect.Deny, AccessAction.Read, AccessScopeKind.Object, scopeFeatureId: RowId)]),
            AccessDomain.Features, AccessAction.Read, Row());
        decision.Allowed.ShouldBeTrue();
        decision.Source.ShouldBe(AccessDecisionSource.FullAdministrators);
    }

    [Fact]
    public void Object_allow_beats_subtree_deny()
    {
        // "Deny the whole subtree, but allow this one cave": the object-level allow
        // decides before the collection-level deny is even consulted.
        var ctx = Context(
            Entry(AccessEffect.Deny, AccessAction.Read, AccessScopeKind.Subtree, scopeFeatureId: AreaId),
            Entry(AccessEffect.Allow, AccessAction.Read, AccessScopeKind.Object, scopeFeatureId: RowId));

        var decision = Decide(ctx, Row());
        decision.Allowed.ShouldBeTrue();
        decision.Level.ShouldBe(AccessLevel.Object);
    }

    [Fact]
    public void Subtree_deny_beats_global_allow()
    {
        var ctx = Context(
            Entry(AccessEffect.Allow, AccessAction.Read, AccessScopeKind.All),
            Entry(AccessEffect.Deny, AccessAction.Read, AccessScopeKind.Subtree, scopeFeatureId: AreaId));

        var decision = Decide(ctx, Row());
        decision.Allowed.ShouldBeFalse();
        decision.Level.ShouldBe(AccessLevel.Collection);
    }

    [Fact]
    public void Feature_set_entries_sit_at_the_collection_level()
    {
        var setAllow = Context(
            Entry(AccessEffect.Allow, AccessAction.Read, AccessScopeKind.FeatureSet, scopeId: SetId));
        Decide(setAllow, Row(setIds: [SetId])).Allowed.ShouldBeTrue();
        Decide(setAllow, Row(setIds: [])).Allowed.ShouldBeFalse();

        // A set deny at the collection level beats a global allow, and ties with a
        // subtree allow at the same level resolve to deny.
        var ctx = Context(
            Entry(AccessEffect.Allow, AccessAction.Read, AccessScopeKind.All),
            Entry(AccessEffect.Allow, AccessAction.Read, AccessScopeKind.Subtree, scopeFeatureId: AreaId),
            Entry(AccessEffect.Deny, AccessAction.Read, AccessScopeKind.FeatureSet, scopeId: SetId));
        var decision = Decide(ctx, Row(setIds: [SetId]));
        decision.Allowed.ShouldBeFalse();
        decision.Level.ShouldBe(AccessLevel.Collection);
    }

    [Fact]
    public void Deny_beats_allow_within_a_level()
    {
        var ctx = Context(
            Entry(AccessEffect.Allow, AccessAction.Read, AccessScopeKind.All),
            Entry(AccessEffect.Deny, AccessAction.Read, AccessScopeKind.CavingGroup, scopeId: GroupId));

        // Both entries live at the Global level; the deny wins there.
        var decision = Decide(ctx, Row(cavingGroupId: GroupId));
        decision.Allowed.ShouldBeFalse();
        decision.Level.ShouldBe(AccessLevel.Global);

        // On a row outside the group only the allow matches.
        Decide(ctx, Row()).Allowed.ShouldBeTrue();
    }

    [Fact]
    public void Deny_beats_ownership_and_visibility()
    {
        var ctx = Context(Entry(AccessEffect.Deny, AccessAction.Read, AccessScopeKind.All));

        // An owner can be locked out of their own, publicly visible object; Full
        // Administrators are the recovery path.
        Decide(ctx, Row(owner: CallerId, visibility: Visibility.Public)).Allowed.ShouldBeFalse();
    }

    /// <summary>Every single action but Read, which the rule below speaks about.</summary>
    public static TheoryData<AccessAction> EveryOtherAction =>
        [.. Enum.GetValues<AccessAction>().Where(a => a is not (AccessAction.None or AccessAction.Read))];

    [Theory]
    [MemberData(nameof(EveryOtherAction))]
    public void What_a_deny_of_read_withholds_is_withheld_for_every_other_action(AccessAction action)
    {
        // An editor's role: every action over every feature. The deny carries Read alone, which
        // is what the permissions dialog writes for a new rule.
        var everything = AccessActions.Everything;
        AccessEntrySnapshot[] denies =
        [
            Entry(AccessEffect.Deny, AccessAction.Read, AccessScopeKind.Object, scopeFeatureId: RowId),
            Entry(AccessEffect.Deny, AccessAction.Read, AccessScopeKind.Subtree, scopeFeatureId: AreaId),
        ];
        foreach (var deny in denies)
        {
            var ctx = Context(Entry(AccessEffect.Allow, everything, AccessScopeKind.All), deny);
            var refused = Decide(ctx, Row(), action);
            refused.Allowed.ShouldBeFalse();
            refused.DecidingEntries.ShouldBe([deny]);

            // Neither being the owner nor holding the action by a narrower rule of its own opens it.
            Decide(ctx, Row(owner: CallerId), action).Allowed.ShouldBeFalse();
        }

        Decide(
                Context(
                    Entry(AccessEffect.Deny, AccessAction.Read, AccessScopeKind.Subtree, scopeFeatureId: AreaId),
                    Entry(AccessEffect.Allow, action, AccessScopeKind.Object, scopeFeatureId: RowId)),
                Row(),
                action)
            .Allowed.ShouldBeFalse("an allow of one action does not make a row the caller may not see theirs to act on");
    }

    [Theory]
    [MemberData(nameof(EveryOtherAction))]
    public void Only_a_deny_that_decides_read_withholds_the_other_actions(AccessAction action)
    {
        // No Read right at all is not a deny: a role that may add without reading keeps working.
        Decide(Context(Entry(AccessEffect.Allow, action, AccessScopeKind.All)), Row(), action).Allowed.ShouldBeTrue();

        // An allow of Read on the row outranks the wider deny, so the other actions are decided by
        // their own entries, as if the deny were not there.
        var keepsThePart = Context(
            Entry(AccessEffect.Allow, AccessActions.Everything, AccessScopeKind.All),
            Entry(AccessEffect.Deny, AccessAction.Read, AccessScopeKind.Subtree, scopeFeatureId: AreaId),
            Entry(AccessEffect.Allow, AccessAction.Read, AccessScopeKind.Object, scopeFeatureId: RowId));
        Decide(keepsThePart, Row(), action).Allowed.ShouldBeTrue();

        // A question about the domain, not about a row, has nothing withheld.
        AccessEvaluator.Decide(
                Context(
                    Entry(AccessEffect.Allow, action, AccessScopeKind.All),
                    Entry(AccessEffect.Deny, AccessAction.Read, AccessScopeKind.All)),
                AccessDomain.Features,
                action,
                null)
            .Allowed.ShouldBeTrue();
    }

    [Fact]
    public void Membership_path_never_affects_weight()
    {
        // The same rule as a direct entry and as a ruleset entry: identical outcome —
        // only scope specificity and effect matter.
        var direct = new AccessEntrySnapshot(
            1, null, AccessSubjectKind.User, CallerId, AccessEffect.Allow, AccessDomain.Features,
            AccessAction.Read, AccessScopeKind.All, null, null, null, null);
        var viaRuleset = Entry(AccessEffect.Allow, AccessAction.Read, AccessScopeKind.All);

        Decide(Context(direct), Row()).Allowed
            .ShouldBe(Decide(Context(viaRuleset), Row()).Allowed);
    }

    // ---------- built-ins ----------

    [Fact]
    public void Ownership_grants_any_action_when_no_entry_matched()
    {
        var decision = Decide(Context(), Row(owner: CallerId), AccessAction.Delete);
        decision.Allowed.ShouldBeTrue();
        decision.Source.ShouldBe(AccessDecisionSource.Ownership);
    }

    [Fact]
    public void Visibility_admits_read_only()
    {
        var facts = Row(visibility: Visibility.Authenticated);
        Decide(Context(), facts, AccessAction.Read).Allowed.ShouldBeTrue();
        Decide(Context(), facts, AccessAction.Write).Allowed.ShouldBeFalse();
        Decide(Context(), facts, AccessAction.Create).Allowed.ShouldBeFalse();
        Decide(Context(), facts, AccessAction.Execute).Allowed.ShouldBeFalse();
    }

    [Fact]
    public void Visibility_cascades_over_the_ancestor_chain()
    {
        // A private entrance row under an authenticated cave is readable — the D1d
        // read-time cascade; the same row with a fully private chain is not.
        var inherited = Row(
            visibility: Visibility.Private,
            ancestors: [new VisibilityFact(Visibility.Authenticated, null)]);
        Decide(Context(), inherited).Allowed.ShouldBeTrue();
        Decide(Context(), inherited).Source.ShouldBe(AccessDecisionSource.Visibility);

        Decide(Context(), Row(visibility: Visibility.Private)).Allowed.ShouldBeFalse();
    }

    [Fact]
    public void Caving_group_visibility_admits_members_of_that_links_group()
    {
        var mine = Row(
            visibility: Visibility.Private,
            ancestors: [new VisibilityFact(Visibility.CavingGroup, GroupId)]);
        Decide(Context(), mine).Allowed.ShouldBeTrue();

        var foreign = Row(
            visibility: Visibility.Private,
            ancestors: [new VisibilityFact(Visibility.CavingGroup, OtherId)]);
        Decide(Context(), foreign).Allowed.ShouldBeFalse();
    }

    /// <summary>
    /// A row marked "caving group" that names no group is an unfinished record: the cascade does
    /// not pass through it, so neither it nor what sits inside it is read through a public area
    /// above. Its owner still reads it, and a row below with a visibility of its own still
    /// admits by that.
    /// </summary>
    [Fact]
    public void The_cascade_stops_at_a_caving_group_row_that_names_no_group()
    {
        var publicArea = new VisibilityFact(Visibility.Public, null);
        var unnamed = new VisibilityFact(Visibility.CavingGroup, null);

        // The positive case beside it: a private row under the same public area is read.
        Decide(Context(), Row(visibility: Visibility.Private, ancestors: [publicArea])).Allowed.ShouldBeTrue();

        Decide(Context(), Row(visibility: Visibility.CavingGroup, ancestors: [publicArea])).Allowed.ShouldBeFalse();
        Decide(Context(), Row(visibility: Visibility.Private, ancestors: [unnamed, publicArea])).Allowed.ShouldBeFalse();
        Decide(Context(), Row(visibility: Visibility.Public, ancestors: [unnamed, publicArea])).Allowed.ShouldBeTrue();
        Decide(Context(), Row(owner: CallerId, visibility: Visibility.CavingGroup, ancestors: [publicArea])).Allowed.ShouldBeTrue();
    }

    /// <summary>
    /// An unnamed caving-group row stops only the ancestors it lies inside. An entrance of a
    /// public cave that sits in an unnamed area is still read through its cave, and a private
    /// cave filed both in a public area and in an unnamed one beside it is still read through
    /// the public area — neither path passes through the unnamed row. The same unnamed area
    /// inside the public area does stop that area's admission.
    /// </summary>
    [Fact]
    public void An_unnamed_caving_group_row_stops_only_the_ancestors_it_lies_inside()
    {
        var publicAreaId = Guid.CreateVersion7();
        var unnamedId = Guid.CreateVersion7();
        var caveId = Guid.CreateVersion7();
        var entranceId = Guid.CreateVersion7();

        // A public cave inside an unnamed area; its private entrance reads through the cave.
        var unnamedRoot = new VisibilityFact(Visibility.CavingGroup, null, unnamedId, [unnamedId]);
        var publicCave = new VisibilityFact(Visibility.Public, null, caveId, [caveId, unnamedId]);
        var entrance = new AccessTargetFacts
        {
            ObjectId = entranceId,
            OwnerUserId = OtherId,
            AncestorIds = [entranceId, caveId, unnamedId],
            FeatureKind = FeatureKind.CaveEntrance,
            VisibilityChain =
            [
                new VisibilityFact(Visibility.Private, null, entranceId, [entranceId, caveId, unnamedId]),
                publicCave,
                unnamedRoot,
            ],
        };
        Decide(Context(), entrance).Allowed.ShouldBeTrue();

        // A private cave under a public area and, beside it, an unnamed area: read through the
        // public area, which the unnamed one is not inside.
        var publicArea = new VisibilityFact(Visibility.Public, null, publicAreaId, [publicAreaId]);
        AccessTargetFacts Cave(VisibilityFact unnamedParent) => new()
        {
            ObjectId = caveId,
            OwnerUserId = OtherId,
            AncestorIds = [caveId, publicAreaId, unnamedId],
            FeatureKind = FeatureKind.Cave,
            VisibilityChain =
            [
                new VisibilityFact(Visibility.Private, null, caveId, [caveId, publicAreaId, unnamedId]),
                publicArea,
                unnamedParent,
            ],
        };
        Decide(Context(), Cave(unnamedRoot)).Allowed.ShouldBeTrue();

        // The unnamed area inside the public area: the public area admits nothing below it.
        var unnamedInsidePublic = new VisibilityFact(
            Visibility.CavingGroup, null, unnamedId, [unnamedId, publicAreaId]);
        Decide(Context(), Cave(unnamedInsidePublic)).Allowed.ShouldBeFalse();
    }

    // ---------- a denied ancestor lends no audience ----------

    private static readonly Guid RegionId = Guid.CreateVersion7();
    private static readonly Guid CaveId = Guid.CreateVersion7();
    private const long CaveTypeId = 7;

    /// <summary>One ancestor of a private entrance, with the facts a rule about it is matched against.</summary>
    private static VisibilityFact Above(
        Guid id, Visibility visibility, Guid[] ancestors, FeatureKind kind = FeatureKind.Generic,
        Guid? owner = null, Guid? cavingGroupId = null, long? typeId = null, Guid[]? setIds = null) =>
        new(visibility, cavingGroupId, id, ancestors, new AccessTargetFacts
        {
            ObjectId = id,
            OwnerUserId = owner ?? OtherId,
            CavingGroupId = cavingGroupId,
            AncestorIds = ancestors,
            FeatureKind = kind,
            FeatureTypeId = typeId,
            FeatureSetIds = setIds ?? [],
        });

    /// <summary>An entrance in a cave everybody signed in may read: private itself unless said otherwise.</summary>
    private static AccessTargetFacts EntranceOf(
        VisibilityFact cave, VisibilityFact? region = null, Guid? owner = null, Visibility own = Visibility.Private)
    {
        Guid[] ancestors = [RowId, cave.Id, .. region is { } r ? new[] { r.Id } : []];
        return new AccessTargetFacts
        {
            ObjectId = RowId,
            OwnerUserId = owner ?? OtherId,
            AncestorIds = ancestors,
            FeatureKind = FeatureKind.CaveEntrance,
            VisibilityChain =
            [
                new VisibilityFact(own, null, RowId, ancestors),
                cave,
                .. region is { } above ? new[] { above } : [],
            ],
        };
    }

    private static VisibilityFact OpenCave(Guid? owner = null) => Above(
        CaveId, Visibility.Authenticated, [CaveId], FeatureKind.Cave, owner, GroupId, CaveTypeId, [SetId]);

    /// <summary>A deny of Read that names the cave by every scope that can name it and not its entrance.</summary>
    public static TheoryData<AccessScopeKind, bool, bool> DeniesOfTheCaveAlone => new()
    {
        { AccessScopeKind.Object, false, false },
        { AccessScopeKind.FeatureSet, false, false },
        { AccessScopeKind.CavingGroup, false, false },
        { AccessScopeKind.All, true, false },
        { AccessScopeKind.All, false, true },
        { AccessScopeKind.Own, false, false },
        { AccessScopeKind.Own, true, false },
        { AccessScopeKind.Own, false, true },
    };

    private static AccessEntrySnapshot DenyTheCave(AccessScopeKind scope, bool byKind, bool byType, AccessAction action) =>
        Entry(AccessEffect.Deny, action, scope,
            scopeFeatureId: scope == AccessScopeKind.Object ? CaveId : null,
            scopeId: scope switch
            {
                AccessScopeKind.FeatureSet => SetId,
                AccessScopeKind.CavingGroup => GroupId,
                _ => null,
            },
            kind: byKind ? FeatureKind.Cave : null,
            typeId: byType ? CaveTypeId : null);

    /// <summary>
    /// What is inside a row denied to the caller is not read through that row's audience, whichever
    /// scope the deny was written at.
    /// </summary>
    [Theory]
    [MemberData(nameof(DeniesOfTheCaveAlone))]
    public void A_row_denied_to_the_caller_lends_no_audience_to_what_is_inside_it(
        AccessScopeKind scope, bool byKind, bool byType)
    {
        var entrance = EntranceOf(OpenCave(owner: scope == AccessScopeKind.Own ? CallerId : null));
        Decide(Context(), entrance).Allowed.ShouldBeTrue("the cave's audience, with no rule about the cave");

        var ctx = Context(DenyTheCave(scope, byKind, byType, AccessAction.Read));
        Decide(ctx, entrance).Allowed.ShouldBeFalse();
        Decide(ctx, entrance).Source.ShouldBe(AccessDecisionSource.DefaultDeny);

        // A deny of something else says nothing about reading, and nobody else's rule is his.
        Decide(Context(DenyTheCave(scope, byKind, byType, AccessAction.Write)), entrance).Allowed.ShouldBeTrue();
        ctx.For(AccessDomain.Features, AccessAction.Read).CanDenyARowAndNotWhatIsUnderIt.ShouldBeTrue("the filters ask too");
    }

    /// <summary>Everything the caller holds on the entrance itself is asked before the cave's audience is.</summary>
    [Fact]
    public void What_the_caller_holds_on_the_row_itself_outlives_the_deny_above_it()
    {
        var deny = DenyTheCave(AccessScopeKind.FeatureSet, false, false, AccessAction.Read);

        Decide(Context(deny), EntranceOf(OpenCave(), owner: CallerId)).Source.ShouldBe(AccessDecisionSource.Ownership);
        Decide(Context(deny), EntranceOf(OpenCave(), own: Visibility.Authenticated)).Source
            .ShouldBe(AccessDecisionSource.Visibility);
        Decide(Context(deny, Entry(AccessEffect.Allow, AccessAction.Read, AccessScopeKind.Object, scopeFeatureId: RowId)),
            EntranceOf(OpenCave())).Level.ShouldBe(AccessLevel.Object);
        Decide(Context(deny, Entry(AccessEffect.Allow, AccessAction.Read, AccessScopeKind.All)),
            EntranceOf(OpenCave())).Level.ShouldBe(AccessLevel.Global);
        Decide(new AccessContext(CallerId, true, [], [deny]), EntranceOf(OpenCave())).Allowed.ShouldBeTrue();
    }

    /// <summary>Whether the cave is denied is the ordinary walk about the cave: a rule nearer it wins.</summary>
    [Fact]
    public void A_more_specific_allow_on_the_denied_row_makes_it_lend_its_audience_again()
    {
        var denySet = DenyTheCave(AccessScopeKind.FeatureSet, false, false, AccessAction.Read);
        var allowCave = Entry(AccessEffect.Allow, AccessAction.Read, AccessScopeKind.Object, scopeFeatureId: CaveId);

        Decide(Context(denySet), EntranceOf(OpenCave())).Allowed.ShouldBeFalse();
        Decide(Context(denySet, allowCave), EntranceOf(OpenCave())).Allowed.ShouldBeTrue();
    }

    /// <summary>
    /// The cascade does not pass through a denied row: an open region above a denied cave does not
    /// admit to the cave's entrance, while a region denied beside or above an open cave takes
    /// nothing from the cave's own audience.
    /// </summary>
    [Fact]
    public void A_denied_row_stops_only_the_ancestors_it_lies_inside()
    {
        var region = Above(RegionId, Visibility.Authenticated, [RegionId]);
        var privateCave = Above(CaveId, Visibility.Private, [CaveId, RegionId], FeatureKind.Cave, setIds: [SetId]);
        var openCave = Above(CaveId, Visibility.Authenticated, [CaveId, RegionId], FeatureKind.Cave, setIds: [SetId]);
        var caveBeside = Above(CaveId, Visibility.Private, [CaveId], FeatureKind.Cave, setIds: [SetId]);
        var denyCave = DenyTheCave(AccessScopeKind.FeatureSet, false, false, AccessAction.Read);
        var denyRegion = Entry(AccessEffect.Deny, AccessAction.Read, AccessScopeKind.Object, scopeFeatureId: RegionId);

        Decide(Context(), EntranceOf(privateCave, region)).Allowed.ShouldBeTrue("read through the region");
        Decide(Context(denyCave), EntranceOf(privateCave, region)).Allowed.ShouldBeFalse();
        Decide(Context(denyRegion), EntranceOf(privateCave, region)).Allowed.ShouldBeFalse();

        Decide(Context(denyRegion), EntranceOf(openCave, region)).Allowed.ShouldBeTrue("the cave lends its own");
        Decide(Context(denyCave), EntranceOf(caveBeside, region)).Allowed
            .ShouldBeTrue("the entrance is also filed in the region itself, not only through the cave");
    }

    /// <summary>
    /// A deny that reaches what lies beneath has already refused it, so the filters are not made to
    /// ask about ancestors for the denies written most: one on a cave, on a subtree, on everything.
    /// </summary>
    [Fact]
    public void The_filters_ask_about_ancestors_only_for_a_deny_that_leaves_them_something_to_decide()
    {
        var onCave = Entry(AccessEffect.Deny, AccessAction.Read, AccessScopeKind.Object, scopeFeatureId: CaveId)
            with { ScopeFeatureIsCave = true };
        AccessEntrySnapshot[] reaching =
        [
            onCave,
            Entry(AccessEffect.Deny, AccessAction.Read, AccessScopeKind.Subtree, scopeFeatureId: AreaId),
            Entry(AccessEffect.Deny, AccessAction.Read, AccessScopeKind.All),
            Entry(AccessEffect.Allow, AccessAction.Read, AccessScopeKind.FeatureSet, scopeId: SetId),
        ];
        foreach (var entry in reaching)
        {
            Context(entry).For(AccessDomain.Features, AccessAction.Read)
                .CanDenyARowAndNotWhatIsUnderIt.ShouldBeFalse($"{entry.Effect} {entry.ScopeKind}");
        }
    }

    [Fact]
    public void Default_is_deny()
    {
        var decision = Decide(Context(), Row());
        decision.Allowed.ShouldBeFalse();
        decision.Source.ShouldBe(AccessDecisionSource.DefaultDeny);
    }

    // ---------- narrowing conjunctions (the D-v2-7 rule) ----------

    [Fact]
    public void Own_and_kind_never_widens_to_all_and_kind()
    {
        var ctx = Context(Entry(
            AccessEffect.Allow, AccessAction.Write, AccessScopeKind.Own, kind: FeatureKind.Cave));

        // Own row of the right kind: the entry matches. Someone else's row of the right
        // kind: the conjunction fails — the narrowing rides its scope, it is not a
        // second fact that could pair with "all".
        var ownCave = Decide(ctx, Row(owner: CallerId, kind: FeatureKind.Cave), AccessAction.Write);
        ownCave.Allowed.ShouldBeTrue();
        ownCave.Source.ShouldBe(AccessDecisionSource.Entries);
        Decide(ctx, Row(owner: OtherId, kind: FeatureKind.Cave), AccessAction.Write).Allowed.ShouldBeFalse();

        // An own row of another kind is still writable — via the ownership BUILT-IN,
        // not the entry: the narrowed entry contributes nothing there.
        var ownOther = Decide(ctx, Row(owner: CallerId, kind: FeatureKind.CaveEntrance), AccessAction.Write);
        ownOther.Allowed.ShouldBeTrue();
        ownOther.Source.ShouldBe(AccessDecisionSource.Ownership);
    }

    [Fact]
    public void Kind_narrowed_all_matches_rows_of_that_kind_only()
    {
        var ctx = Context(Entry(
            AccessEffect.Deny, AccessAction.Read, AccessScopeKind.All, kind: FeatureKind.CaveEntrance));

        Decide(ctx, Row(kind: FeatureKind.CaveEntrance, visibility: Visibility.Public)).Allowed.ShouldBeFalse();
        Decide(ctx, Row(kind: FeatureKind.Cave, visibility: Visibility.Public)).Allowed.ShouldBeTrue();

        // A narrowed entry speaks about rows: it never matches a target-less check.
        Decide(ctx, null).Source.ShouldBe(AccessDecisionSource.DefaultDeny);
    }

    [Fact]
    public void Type_narrowing_matches_the_data_level_kind()
    {
        var ctx = Context(Entry(
            AccessEffect.Allow, AccessAction.Read, AccessScopeKind.All, typeId: 42));

        Decide(ctx, Row(typeId: 42)).Allowed.ShouldBeTrue();
        Decide(ctx, Row(typeId: 7)).Allowed.ShouldBeFalse();
        Decide(ctx, Row(typeId: null)).Allowed.ShouldBeFalse();
    }

    // ---------- Create against the target context ----------

    [Fact]
    public void Create_evaluates_against_the_parent_and_binding_context()
    {
        var subtree = Context(Entry(
            AccessEffect.Allow, AccessAction.Create, AccessScopeKind.Subtree, scopeFeatureId: AreaId));
        var underArea = AccessTargetFacts.ForCreate(OtherId, [RowId, AreaId], null);
        var elsewhere = AccessTargetFacts.ForCreate(OtherId, [Guid.CreateVersion7()], null);

        Decide(subtree, underArea, AccessAction.Create).Allowed.ShouldBeTrue();
        Decide(subtree, elsewhere, AccessAction.Create).Allowed.ShouldBeFalse();

        var groupScoped = Context(Entry(
            AccessEffect.Allow, AccessAction.Create, AccessScopeKind.CavingGroup, scopeId: GroupId));
        Decide(groupScoped, AccessTargetFacts.ForCreate(null, [], GroupId), AccessAction.Create)
            .Allowed.ShouldBeTrue();
        Decide(groupScoped, AccessTargetFacts.ForCreate(null, [], null), AccessAction.Create)
            .Allowed.ShouldBeFalse();
    }

    [Fact]
    public void Create_under_your_own_feature_rides_the_ownership_built_in()
    {
        var underMine = AccessTargetFacts.ForCreate(CallerId, [AreaId], null);
        var decision = Decide(Context(), underMine, AccessAction.Create);
        decision.Allowed.ShouldBeTrue();
        decision.Source.ShouldBe(AccessDecisionSource.Ownership);

        // Root-level create with no parent and no binding sees Global entries only —
        // and with none, the default deny.
        Decide(Context(), AccessTargetFacts.ForCreate(null, [], null), AccessAction.Create)
            .Allowed.ShouldBeFalse();
    }

    // ---------- explainability ----------

    [Fact]
    public void The_decision_names_its_deciding_entries_and_level()
    {
        var subtreeDeny = Entry(
            AccessEffect.Deny, AccessAction.Read, AccessScopeKind.Subtree, scopeFeatureId: AreaId);
        var globalAllow = Entry(AccessEffect.Allow, AccessAction.Read, AccessScopeKind.All);
        var decision = Decide(Context(globalAllow, subtreeDeny), Row());

        decision.Allowed.ShouldBeFalse();
        decision.Source.ShouldBe(AccessDecisionSource.Entries);
        decision.Level.ShouldBe(AccessLevel.Collection);
        decision.DecidingEntries.ShouldHaveSingleItem().EntryId.ShouldBe(subtreeDeny.EntryId);
    }

    // ---------- the flattened form stays faithful ----------

    [Fact]
    public void Flattening_keeps_the_narrowed_conjunctions_apart()
    {
        var entries = new[]
        {
            Entry(AccessEffect.Allow, AccessAction.Read, AccessScopeKind.Own, kind: FeatureKind.Cave),
            Entry(AccessEffect.Deny, AccessAction.Read, AccessScopeKind.All, typeId: 42),
            Entry(AccessEffect.Allow, AccessAction.Write, AccessScopeKind.CavingGroup, scopeId: GroupId),
        };

        var read = AccessFilterSet.Build(entries, AccessDomain.Features, AccessAction.Read);
        read.AllowOwnKinds.ShouldBe([(short)FeatureKind.Cave]);
        read.AllowAllKinds.ShouldBeEmpty();
        read.AllowOwn.ShouldBeFalse(); // the narrowed entry must NOT set the unnarrowed flag
        read.DenyAllTypeIds.ShouldBe([42L]);
        read.AllowCavingGroupIds.ShouldBeEmpty(); // Write-only entry contributes nothing to Read

        var write = AccessFilterSet.Build(entries, AccessDomain.Features, AccessAction.Write);
        write.AllowCavingGroupIds.ShouldBe([GroupId]);
        write.IsEmpty.ShouldBeFalse();

        AccessFilterSet.Build(entries, AccessDomain.TripLogs, AccessAction.Read).IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void Object_scope_anchors_on_the_domains_own_column()
    {
        var featureEntry = Entry(
            AccessEffect.Allow, AccessAction.Read, AccessScopeKind.Object, scopeFeatureId: RowId);
        var tripEntry = Entry(
            AccessEffect.Allow, AccessAction.Read, AccessScopeKind.Object,
            domain: AccessDomain.TripLogs, scopeId: RowId);

        AccessFilterSet.Build([featureEntry], AccessDomain.Features, AccessAction.Read)
            .AllowObjectIds.ShouldBe([RowId]);
        AccessFilterSet.Build([tripEntry], AccessDomain.TripLogs, AccessAction.Read)
            .AllowObjectIds.ShouldBe([RowId]);
    }

    [Fact]
    public void An_entry_that_gives_share_on_a_cave_gives_nothing_on_a_link()
    {
        var onCave = Entry(AccessEffect.Allow, AccessAction.Share, AccessScopeKind.Object, scopeFeatureId: RowId);
        var overCaves = Entry(AccessEffect.Allow, AccessAction.Share, AccessScopeKind.All);
        var link = new AccessTargetFacts
        {
            ObjectId = Guid.CreateVersion7(),
            OwnerUserId = OtherId,
            AncestorIds = [RowId, AreaId],
            VisibilityChain = [new VisibilityFact(Visibility.Private, null)],
        };

        AccessEvaluator.Decide(Context(onCave, overCaves), AccessDomain.PipelineProjects, AccessAction.Share, link)
            .Allowed.ShouldBeFalse();
        // The same entries decide on the cave itself.
        Decide(Context(onCave, overCaves), Row(), AccessAction.Share).Allowed.ShouldBeTrue();
    }
}
