// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Tests;

/// <summary>
/// A deny written on a cave reaches everything the cave contains: its entrances, centrelines and
/// the features filed inside it, at the collection level, for every action it carries. A deny on
/// any other feature, and an allow on a cave, keep to their own row. The EF and SQL filters carry
/// the rule through the flattened filter set, which is pinned here too.
/// </summary>
public class CaveDenyReachTests
{
    private static readonly Guid CallerId = Guid.CreateVersion7();
    private static readonly Guid OtherId = Guid.CreateVersion7();
    private static readonly Guid AreaId = Guid.CreateVersion7();
    private static readonly Guid CaveId = Guid.CreateVersion7();
    private static readonly Guid EntranceId = Guid.CreateVersion7();

    private static long nextEntryId = 1;

    private static AccessEntrySnapshot OnFeature(
        AccessEffect effect, Guid featureId, bool anchorIsCave, AccessAction actions = AccessAction.Read) => new(
        nextEntryId++, PermissionGroupId: null, AccessSubjectKind.User, CallerId,
        effect, AccessDomain.Features, actions, AccessScopeKind.Object, featureId, null, null, null,
        ScopeFeatureIsCave: anchorIsCave);

    private static AccessEntrySnapshot AllFeatures(AccessEffect effect, AccessAction actions = AccessAction.Read) => new(
        nextEntryId++, PermissionGroupId: Guid.CreateVersion7(), null, null,
        effect, AccessDomain.Features, actions, AccessScopeKind.All, null, null, null, null);

    private static AccessContext Context(params AccessEntrySnapshot[] entries) =>
        new(CallerId, false, [], entries);

    /// <summary>A row everybody signed in may read by its own audience, under the given chain.</summary>
    private static AccessTargetFacts Row(Guid id, FeatureKind kind, params Guid[] ancestors) => new()
    {
        ObjectId = id,
        OwnerUserId = OtherId,
        AncestorIds = [id, .. ancestors],
        FeatureKind = kind,
        VisibilityChain = [new VisibilityFact(Visibility.Authenticated, null)],
    };

    private static AccessTargetFacts Cave => Row(CaveId, FeatureKind.Cave, AreaId);

    private static AccessTargetFacts Entrance => Row(EntranceId, FeatureKind.CaveEntrance, CaveId, AreaId);

    private static AccessDecision Decide(AccessContext ctx, AccessTargetFacts facts, AccessAction action = AccessAction.Read) =>
        AccessEvaluator.Decide(ctx, AccessDomain.Features, action, facts);

    [Fact]
    public void A_deny_on_a_cave_hides_its_entrance_that_its_own_audience_would_admit()
    {
        var ctx = Context(OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true));

        Decide(ctx, Cave).Allowed.ShouldBeFalse();

        var entrance = Decide(ctx, Entrance);
        entrance.Allowed.ShouldBeFalse();
        entrance.Source.ShouldBe(AccessDecisionSource.Entries);
        entrance.Level.ShouldBe(AccessLevel.Collection);
    }

    [Fact]
    public void A_deny_on_a_cave_outranks_a_domain_wide_allow_over_its_contents()
    {
        // An editor's role reads every feature; the deny on the cave is more specific than that.
        var ctx = Context(AllFeatures(AccessEffect.Allow), OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true));

        Decide(ctx, Cave).Allowed.ShouldBeFalse();
        Decide(ctx, Entrance).Allowed.ShouldBeFalse();
        Decide(ctx, Row(Guid.CreateVersion7(), FeatureKind.Generic, EntranceId, CaveId, AreaId))
            .Allowed.ShouldBeFalse("a row filed under an entrance is still inside the cave");
    }

    [Fact]
    public void A_rule_written_on_one_part_of_the_cave_still_decides_that_part()
    {
        var ctx = Context(
            OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true),
            OnFeature(AccessEffect.Allow, EntranceId, anchorIsCave: false));

        Decide(ctx, Entrance).Allowed.ShouldBeTrue();
        Decide(ctx, Entrance).Level.ShouldBe(AccessLevel.Object);
    }

    [Fact]
    public void Every_action_the_deny_carries_reaches_the_contents()
    {
        var ctx = Context(
            AllFeatures(AccessEffect.Allow, AccessAction.Read | AccessAction.Write),
            OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true, AccessAction.Write));

        Decide(ctx, Entrance, AccessAction.Write).Allowed.ShouldBeFalse();
        Decide(ctx, Entrance, AccessAction.Read).Allowed.ShouldBeTrue("only the actions it carries");
    }

    [Fact]
    public void Things_outside_the_cave_are_untouched()
    {
        var ctx = Context(AllFeatures(AccessEffect.Allow), OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true));

        Decide(ctx, Row(AreaId, FeatureKind.Generic)).Allowed.ShouldBeTrue("the area holding the cave");
        Decide(ctx, Row(Guid.CreateVersion7(), FeatureKind.CaveEntrance, Guid.CreateVersion7(), AreaId))
            .Allowed.ShouldBeTrue("another cave's entrance in the same area");
    }

    [Fact]
    public void A_deny_on_any_other_feature_keeps_to_its_own_row()
    {
        var ctx = Context(OnFeature(AccessEffect.Deny, AreaId, anchorIsCave: false));

        Decide(ctx, Row(AreaId, FeatureKind.Generic)).Allowed.ShouldBeFalse();
        Decide(ctx, Cave).Allowed.ShouldBeTrue();
    }

    [Fact]
    public void An_allow_on_a_cave_does_not_reach_its_contents()
    {
        var ctx = Context(AllFeatures(AccessEffect.Deny), OnFeature(AccessEffect.Allow, CaveId, anchorIsCave: true));

        Decide(ctx, Cave).Allowed.ShouldBeTrue();
        Decide(ctx, Entrance).Allowed.ShouldBeFalse();
    }

    [Fact]
    public void A_full_administrator_is_above_the_deny()
    {
        var ctx = new AccessContext(CallerId, true, [], [OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true)]);

        Decide(ctx, Entrance).Allowed.ShouldBeTrue();
        Decide(ctx, Entrance).Source.ShouldBe(AccessDecisionSource.FullAdministrators);
    }

    [Fact]
    public void The_filter_set_carries_the_cave_as_a_subtree_deny_root()
    {
        var onCave = OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true);
        var onArea = OnFeature(AccessEffect.Deny, AreaId, anchorIsCave: false);
        var allowCave = OnFeature(AccessEffect.Allow, CaveId, anchorIsCave: true);

        var set = AccessFilterSet.Build([onCave, onArea, allowCave], AccessDomain.Features, AccessAction.Read);

        set.DenyObjectIds.ShouldBe([CaveId, AreaId], ignoreOrder: true);
        set.DenySubtreeRoots.ShouldBe([CaveId]);
        set.AllowSubtreeRoots.ShouldBeEmpty();

        AccessFilterSet.Build([onCave], AccessDomain.Features, AccessAction.Write)
            .DenySubtreeRoots.ShouldBeEmpty("a Read deny says nothing about Write");
    }

    [Fact]
    public void Only_a_feature_deny_resolved_as_a_cave_reaches()
    {
        OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true).ReachesCaveContents.ShouldBeTrue();
        OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: false).ReachesCaveContents.ShouldBeFalse();
        OnFeature(AccessEffect.Allow, CaveId, anchorIsCave: true).ReachesCaveContents.ShouldBeFalse();
        (OnFeature(AccessEffect.Deny, CaveId, anchorIsCave: true) with { ScopeKind = AccessScopeKind.Subtree })
            .ReachesCaveContents.ShouldBeFalse("a subtree deny already reaches by its scope");
    }
}
