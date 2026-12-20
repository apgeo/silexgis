// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Tests;

/// <summary>
/// The decision the entries alone give: what somebody was given, as opposed to what they hold by
/// being the owner, a full administrator, in the audience or reached through an attachment. Each
/// refusal is set beside <see cref="AccessEvaluator.Decide"/>, which allows the same request, so the
/// difference is the one thing tested.
/// </summary>
public class AccessEvaluatorEntriesOnlyTests
{
    private static readonly Guid CallerId = Guid.CreateVersion7();
    private static readonly Guid OtherId = Guid.CreateVersion7();
    private static readonly Guid ClubId = Guid.CreateVersion7();
    private static readonly Guid LinkId = Guid.CreateVersion7();
    private static readonly Guid CaveId = Guid.CreateVersion7();
    private static readonly Guid AreaId = Guid.CreateVersion7();

    private static long nextEntryId = 1;

    private static AccessEntrySnapshot Entry(
        AccessEffect effect,
        AccessScopeKind scope,
        AccessDomain domain = AccessDomain.PipelineProjects,
        AccessAction actions = AccessAction.Share,
        Guid? scopeFeatureId = null,
        Guid? scopeId = null) => new(
        nextEntryId++, PermissionGroupId: Guid.CreateVersion7(), SubjectKind: null, SubjectId: null,
        effect, domain, actions, scope, scopeFeatureId, scopeId, null, null);

    private static AccessContext Caller(params AccessEntrySnapshot[] entries) => new(CallerId, false, [ClubId], entries);

    /// <summary>A link bound to the club, owned by somebody else unless said, seen by every signed-in account.</summary>
    private static AccessTargetFacts Link(Guid? owner = null, bool reachedByAttachment = false) => new()
    {
        ObjectId = LinkId,
        OwnerUserId = owner ?? OtherId,
        CavingGroupId = ClubId,
        VisibilityChain = [new VisibilityFact(Visibility.Authenticated, ClubId)],
        ReachedByAttachment = reachedByAttachment,
    };

    /// <summary>A cave under an area: a row with a chain, for the collection level.</summary>
    private static AccessTargetFacts Cave() => new()
    {
        ObjectId = CaveId,
        OwnerUserId = OtherId,
        AncestorIds = [CaveId, AreaId],
        FeatureKind = FeatureKind.Cave,
        VisibilityChain = [new VisibilityFact(Visibility.Private, null)],
    };

    private static AccessDecision ByEntries(AccessContext? ctx, AccessTargetFacts target, AccessAction action = AccessAction.Share) =>
        AccessEvaluator.DecideByEntries(ctx, AccessDomain.PipelineProjects, action, target);

    private static AccessDecision Decide(AccessContext? ctx, AccessTargetFacts target, AccessAction action = AccessAction.Share) =>
        AccessEvaluator.Decide(ctx, AccessDomain.PipelineProjects, action, target);

    [Fact]
    public void An_owner_without_an_entry_is_refused()
    {
        var ctx = Caller();
        Decide(ctx, Link(owner: CallerId)).Source.ShouldBe(AccessDecisionSource.Ownership);

        var decision = ByEntries(ctx, Link(owner: CallerId));
        decision.Allowed.ShouldBeFalse();
        decision.Source.ShouldBe(AccessDecisionSource.DefaultDeny);
    }

    [Fact]
    public void A_full_administrator_without_an_entry_is_refused()
    {
        var ctx = new AccessContext(CallerId, true, [], []);
        Decide(ctx, Link()).ShouldBe(AccessDecision.FullAdministratorAllow);

        ByEntries(ctx, Link()).Allowed.ShouldBeFalse();
    }

    [Fact]
    public void A_full_administrator_given_an_entry_is_allowed_by_it()
    {
        var ctx = new AccessContext(CallerId, true, [], [Entry(AccessEffect.Allow, AccessScopeKind.Object, scopeId: LinkId)]);

        var decision = ByEntries(ctx, Link());
        decision.Allowed.ShouldBeTrue();
        decision.Source.ShouldBe(AccessDecisionSource.Entries);
    }

    [Fact]
    public void An_allow_from_the_audience_is_refused()
    {
        var ctx = Caller();
        Decide(ctx, Link(), AccessAction.Read).Source.ShouldBe(AccessDecisionSource.Visibility);

        ByEntries(ctx, Link(), AccessAction.Read).Allowed.ShouldBeFalse();
    }

    [Fact]
    public void An_allow_from_an_attachment_is_refused()
    {
        var ctx = Caller();
        Decide(ctx, Link(reachedByAttachment: true)).Source.ShouldBe(AccessDecisionSource.Attachment);

        ByEntries(ctx, Link(reachedByAttachment: true)).Allowed.ShouldBeFalse();
    }

    [Fact]
    public void An_allow_entry_on_the_link_allows_at_the_object_level()
    {
        var decision = ByEntries(Caller(Entry(AccessEffect.Allow, AccessScopeKind.Object, scopeId: LinkId)), Link());

        decision.Allowed.ShouldBeTrue();
        decision.Level.ShouldBe(AccessLevel.Object);
    }

    [Fact]
    public void An_allow_entry_over_a_subtree_allows_at_the_collection_level()
    {
        var entry = Entry(AccessEffect.Allow, AccessScopeKind.Subtree, AccessDomain.Features, scopeFeatureId: AreaId);

        var decision = AccessEvaluator.DecideByEntries(Caller(entry), AccessDomain.Features, AccessAction.Share, Cave());
        decision.Allowed.ShouldBeTrue();
        decision.Level.ShouldBe(AccessLevel.Collection);
    }

    [Theory]
    [InlineData(AccessScopeKind.All)]
    [InlineData(AccessScopeKind.CavingGroup)]
    public void An_allow_entry_over_the_domain_or_the_club_allows_at_the_global_level(AccessScopeKind scope)
    {
        var entry = Entry(AccessEffect.Allow, scope, scopeId: scope == AccessScopeKind.CavingGroup ? ClubId : null);

        var decision = ByEntries(Caller(entry), Link());
        decision.Allowed.ShouldBeTrue();
        decision.Level.ShouldBe(AccessLevel.Global);
    }

    [Fact]
    public void A_deny_at_the_same_level_wins()
    {
        var ctx = Caller(
            Entry(AccessEffect.Allow, AccessScopeKind.Object, scopeId: LinkId),
            Entry(AccessEffect.Deny, AccessScopeKind.Object, scopeId: LinkId));

        var decision = ByEntries(ctx, Link());
        decision.Allowed.ShouldBeFalse();
        decision.Source.ShouldBe(AccessDecisionSource.Entries);
    }

    [Fact]
    public void A_more_specific_level_decides()
    {
        var allowedOnLink = Caller(
            Entry(AccessEffect.Deny, AccessScopeKind.All),
            Entry(AccessEffect.Allow, AccessScopeKind.Object, scopeId: LinkId));
        var deniedOnLink = Caller(
            Entry(AccessEffect.Allow, AccessScopeKind.All),
            Entry(AccessEffect.Deny, AccessScopeKind.Object, scopeId: LinkId));

        ByEntries(allowedOnLink, Link()).Allowed.ShouldBeTrue();
        ByEntries(deniedOnLink, Link()).Allowed.ShouldBeFalse();
    }

    [Fact]
    public void An_entry_of_another_domain_or_another_action_gives_nothing()
    {
        var ctx = Caller(
            Entry(AccessEffect.Allow, AccessScopeKind.All, AccessDomain.Features),
            Entry(AccessEffect.Allow, AccessScopeKind.Object, actions: AccessAction.Read | AccessAction.Write | AccessAction.Execute
                | AccessAction.Delete | AccessAction.ManagePermissions, scopeId: LinkId));

        ByEntries(ctx, Link()).Allowed.ShouldBeFalse();
    }

    [Fact]
    public void An_anonymous_context_is_refused()
    {
        ByEntries(null, Link()).ShouldBe(AccessDecision.AnonymousDeny);
    }
}
