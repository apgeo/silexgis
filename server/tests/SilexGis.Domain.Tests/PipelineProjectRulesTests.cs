// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Tests;

public class PipelineProjectRulesTests
{
    [Theory]
    [InlineData(PipelineRight.See, AccessAction.Read)]
    [InlineData(PipelineRight.Edit, AccessAction.Write)]
    [InlineData(PipelineRight.EditSource, AccessAction.Write)]
    [InlineData(PipelineRight.Operate, AccessAction.Execute)]
    [InlineData(PipelineRight.Build, AccessAction.Execute)]
    [InlineData(PipelineRight.Logs, AccessAction.Execute)]
    [InlineData(PipelineRight.Manage, AccessAction.ManagePermissions)]
    [InlineData(PipelineRight.Unlink, AccessAction.Delete)]
    public void Each_right_is_answered_by_one_action_on_the_link(PipelineRight right, AccessAction action) =>
        PipelineProjectRules.ActionFor(right).ShouldBe(action);

    [Fact]
    public void Every_right_has_an_action_and_every_action_but_share_is_asked_by_some_right()
    {
        var asked = Enum.GetValues<PipelineRight>()
            .Select(PipelineProjectRules.ActionFor)
            .Aggregate(AccessAction.None, (all, action) => all | action);

        // Share is taken by the domain and held back for publishing a build: no right asks it yet.
        asked.ShouldBe(PipelineProjectRules.GrantableActions & ~AccessAction.Share);
    }

    [Fact]
    public void Only_building_and_changing_the_source_need_write_on_the_cave()
    {
        // A build writes a survey version of the cave, and a new source decides what every later
        // build writes there; settings, stopping, logs, grants and unlinking change nothing of it.
        Enum.GetValues<PipelineRight>()
            .Where(PipelineProjectRules.NeedsCaveWrite)
            .ShouldBe([PipelineRight.EditSource, PipelineRight.Build], ignoreOrder: true);
    }

    [Fact]
    public void The_domain_takes_neither_create_nor_the_exact_location()
    {
        // Linking is asked of the cave, and a link has no position of its own: an entry carrying
        // either flag over links would store a right that means nothing.
        (PipelineProjectRules.GrantableActions & AccessAction.Create).ShouldBe(AccessAction.None);
        (PipelineProjectRules.GrantableActions & AccessAction.ViewExactLocation).ShouldBe(AccessAction.None);
        PipelineProjectRules.GrantableActions.ShouldBe(
            AccessAction.Read | AccessAction.Write | AccessAction.Execute | AccessAction.Delete
            | AccessAction.ManagePermissions | AccessAction.Share);
    }

    [Fact]
    public void An_owner_holds_every_action_the_domain_takes()
    {
        // Handing a link over is a grant of exactly this, so it is bounded like a grant of all of it.
        PipelineProjectRules.OwnerActions.ShouldBe(PipelineProjectRules.GrantableActions);
    }

    [Fact]
    public void A_starter_entry_works_with_a_link_and_cannot_unlink_grant_or_publish_it()
    {
        PipelineProjectRules.StarterActions.ShouldBe(AccessAction.Read | AccessAction.Write | AccessAction.Execute);
        (PipelineProjectRules.StarterActions & (AccessAction.Share | AccessAction.Delete | AccessAction.ManagePermissions))
            .ShouldBe(AccessAction.None);
        (PipelineProjectRules.StarterActions & ~PipelineProjectRules.GrantableActions).ShouldBe(AccessAction.None);
    }

    [Theory]
    [InlineData(Visibility.Private, Visibility.Private)]
    [InlineData(Visibility.CavingGroup, Visibility.CavingGroup)]
    [InlineData(Visibility.Authenticated, Visibility.Authenticated)]
    [InlineData(Visibility.Public, Visibility.Authenticated)]
    public void A_link_takes_its_caves_audience_and_never_a_public_one(Visibility cave, Visibility link) =>
        PipelineProjectRules.AudienceFromCave(cave).ShouldBe(link);
    [Theory]
    [InlineData(Visibility.Private, null, Visibility.Private, false)]
    [InlineData(Visibility.Private, null, Visibility.Authenticated, false)]
    [InlineData(Visibility.Authenticated, null, Visibility.Authenticated, false)]
    [InlineData(Visibility.Authenticated, null, Visibility.CavingGroup, true)]
    [InlineData(Visibility.CavingGroup, null, Visibility.Private, true)]
    // A public cave still gives its links only the signed-in audience, which is not wider.
    [InlineData(Visibility.Authenticated, null, Visibility.Public, false)]
    public void A_link_is_wider_than_its_cave_when_its_audience_is(
        Visibility link, Guid? linkClub, Visibility cave, bool wider) =>
        PipelineProjectRules.AudienceWiderThanCave(link, linkClub, cave, null).ShouldBe(wider);

    [Fact]
    public void A_link_bound_to_another_club_than_its_caves_is_wider_whatever_its_audience()
    {
        var caveClub = Guid.CreateVersion7();
        var otherClub = Guid.CreateVersion7();

        // A club's entry over links reaches every link bound to that club, private ones included,
        // so the binding alone carries the link to people the cave's audience does not hold.
        PipelineProjectRules.AudienceWiderThanCave(Visibility.Private, otherClub, Visibility.CavingGroup, caveClub)
            .ShouldBeTrue();
        PipelineProjectRules.AudienceWiderThanCave(Visibility.CavingGroup, caveClub, Visibility.CavingGroup, caveClub)
            .ShouldBeFalse();
        PipelineProjectRules.AudienceWiderThanCave(Visibility.Private, otherClub, Visibility.Private, null)
            .ShouldBeTrue();
    }

    [Fact]
    public void A_link_is_governed_by_its_own_domain_with_owner_club_audience_and_object_scopes()
    {
        var link = new PipelineProject { Name = "survey", RepositoryUrl = "", Branch = "" };

        AccessDomains.Of(link).ShouldBe(AccessDomain.PipelineProjects);
        AccessEntryRules.IsTrioDomain(AccessDomain.PipelineProjects).ShouldBeTrue();
        AccessEntryRules.AllowsObjectScope(AccessDomain.PipelineProjects).ShouldBeTrue();
        AccessEntryRules.IsTrioDomain(AccessDomain.PipelineTemplates).ShouldBeFalse();
    }

    [Theory]
    [InlineData(AccessAction.Read, true)]
    [InlineData(AccessAction.Write | AccessAction.Execute, true)]
    [InlineData(AccessAction.ManagePermissions | AccessAction.Delete | AccessAction.Share, true)]
    [InlineData(AccessAction.Create, false)]
    [InlineData(AccessAction.ViewExactLocation, false)]
    [InlineData(AccessAction.Read | AccessAction.Create, false)]
    public void A_rule_over_links_carries_only_the_actions_the_domain_takes(AccessAction actions, bool accepted)
    {
        var entry = new AccessEntrySnapshot(
            1, PermissionGroupId: Guid.CreateVersion7(), SubjectKind: null, SubjectId: null,
            AccessEffect.Allow, AccessDomain.PipelineProjects, actions, AccessScopeKind.All,
            null, null, null, null);

        (AccessEntryRules.Validate(entry) is null).ShouldBe(accepted);
    }

    [Theory]
    [InlineData(AccessAction.Read | AccessAction.Write | AccessAction.Create | AccessAction.Delete, true)]
    [InlineData(AccessAction.Execute, false)]
    [InlineData(AccessAction.Share, false)]
    [InlineData(AccessAction.ManagePermissions, false)]
    [InlineData(AccessAction.ViewExactLocation, false)]
    public void A_rule_over_templates_carries_only_read_write_create_and_delete(AccessAction actions, bool accepted)
    {
        var entry = new AccessEntrySnapshot(
            1, PermissionGroupId: Guid.CreateVersion7(), SubjectKind: null, SubjectId: null,
            AccessEffect.Allow, AccessDomain.PipelineTemplates, actions, AccessScopeKind.All,
            null, null, null, null);

        (AccessEntryRules.Validate(entry) is null).ShouldBe(accepted);
    }
}
