// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>
/// What a link's publishing mode takes, and what a standing agreement may give: each row decided
/// from facts alone, with every cave and output invented.
/// </summary>
public class AutoPublishRulesTests
{
    private static readonly Guid Cave = Guid.Parse("00000000-0000-7000-8000-00000000c001");

    private static readonly IReadOnlySet<string> Agreed = new HashSet<string>([PublishPowers.CurrentModel], StringComparer.Ordinal);

    private static PublishPlan Plan(PublishActionKind kind, params PowerAsked[] powers) =>
        new(null, [new PublishAction("main", Cave, "atlas", PipelineSlotRole.Document, kind)], [], powers);

    [Theory]
    [InlineData(PipelinePublishMode.Manual, true, PipelineReleaseOrigin.Approved, AutoPublishGateKind.Wait, null)]
    [InlineData(PipelinePublishMode.AfterApproval, false, PipelineReleaseOrigin.Outside, AutoPublishGateKind.Wait, null)]
    [InlineData(PipelinePublishMode.AfterApproval, false, PipelineReleaseOrigin.Approved, AutoPublishGateKind.Publish, null)]
    [InlineData(PipelinePublishMode.EveryBuild, true, PipelineReleaseOrigin.Outside, AutoPublishGateKind.Publish, null)]
    [InlineData(PipelinePublishMode.EveryBuild, false, PipelineReleaseOrigin.Approved, AutoPublishGateKind.Pause, PublishCodes.ModeNotOffered)]
    public void The_mode_takes_a_release_as_its_origin_and_the_servers_offer_say(
        PipelinePublishMode mode, bool offered, PipelineReleaseOrigin origin, AutoPublishGateKind kind, string? code)
    {
        var gate = AutoPublishRules.ModeGate(mode, offered, origin);

        gate.Kind.ShouldBe(kind);
        gate.Code.ShouldBe(code);
        AutoPublishRules.IsAutomatic(mode).ShouldBe(mode != PipelinePublishMode.Manual);
    }

    [Fact]
    public void A_plan_asking_only_what_was_agreed_and_a_standing_agreement_may_give_is_not_stopped()
    {
        AutoPublishRules.StandingRefusal(Plan(PublishActionKind.Update), Agreed, publishedSinceSwitch: true).ShouldBeNull();
        AutoPublishRules.StandingRefusal(
            Plan(PublishActionKind.Create, new PowerAsked(PublishPowers.CurrentModel, HeldBy.Nobody, StandingMayGive: true)),
            Agreed,
            publishedSinceSwitch: false).ShouldBeNull();
    }

    [Fact]
    public void A_power_nobody_agreed_to_stops_the_plan()
    {
        AutoPublishRules.StandingRefusal(
            Plan(PublishActionKind.Update, new PowerAsked(PublishPowers.CaveRecord, HeldBy.Nobody, StandingMayGive: true)),
            Agreed,
            publishedSinceSwitch: false).ShouldBe(PublishCodes.NewPower);
    }

    [Fact]
    public void A_power_agreed_to_that_a_standing_agreement_may_not_give_stops_the_plan()
    {
        // The current mark held by a model somebody chose: agreed to in general, never given standing.
        AutoPublishRules.StandingRefusal(
            Plan(PublishActionKind.Update, new PowerAsked(PublishPowers.CurrentModel, new HeldBy(Holder.Person), StandingMayGive: false)),
            Agreed,
            publishedSinceSwitch: false).ShouldBe(PublishCodes.NewPower);
    }

    [Fact]
    public void After_the_first_automatic_publication_anything_new_stops_the_plan_whatever_was_agreed()
    {
        AutoPublishRules.StandingRefusal(Plan(PublishActionKind.Create), Agreed, publishedSinceSwitch: true).ShouldBe(PublishCodes.NewPower);
        AutoPublishRules.StandingRefusal(Plan(PublishActionKind.Create), Agreed, publishedSinceSwitch: false).ShouldBeNull();
    }

    [Fact]
    public void A_thing_changed_by_hand_stops_the_plan_whatever_was_agreed()
    {
        var replaced = new PublishPlan(
            null, [new PublishAction("main", Cave, "atlas", PipelineSlotRole.Document, PublishActionKind.Update, ChangedByHand: true)], [], []);

        AutoPublishRules.StandingRefusal(replaced, Agreed, publishedSinceSwitch: false).ShouldBe(PublishCodes.ChangedByHand);
    }

    [Fact]
    public void A_publication_decided_automatic_is_applied_only_while_the_link_still_publishes_so_as_its_account()
    {
        var by = Guid.Parse("00000000-0000-7000-8000-0000000000b1");
        var other = Guid.Parse("00000000-0000-7000-8000-0000000000b2");
        string[] agreed = [PublishPowers.CurrentModel, PublishPowers.CaveRecord];

        AutoPublishRules.StillAutomaticAs(PipelinePublishMode.EveryBuild, by, agreed, by, [PublishPowers.CurrentModel]).ShouldBeTrue();
        AutoPublishRules.StillAutomaticAs(PipelinePublishMode.Manual, by, agreed, by, [PublishPowers.CurrentModel]).ShouldBeFalse();
        AutoPublishRules.StillAutomaticAs(PipelinePublishMode.EveryBuild, other, agreed, by, [PublishPowers.CurrentModel]).ShouldBeFalse();
        // An agreement narrowed since no longer covers what was decided on it.
        AutoPublishRules.StillAutomaticAs(PipelinePublishMode.EveryBuild, by, [PublishPowers.CaveRecord], by, [PublishPowers.CurrentModel]).ShouldBeFalse();
    }
}
