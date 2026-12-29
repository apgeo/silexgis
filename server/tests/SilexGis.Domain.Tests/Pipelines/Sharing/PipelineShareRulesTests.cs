// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Sharing;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Tests.Pipelines.Sharing;

/// <summary>
/// The rules of a public share that need no database: what opens it, whether it was opened, whether it
/// is still live, whether its caves are the repository's caves now, and its token.
/// </summary>
public class PipelineShareRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid CaveA = Guid.Parse("00000000-0000-7000-8000-00000000a001");
    private static readonly Guid CaveB = Guid.Parse("00000000-0000-7000-8000-00000000b002");
    private static readonly Guid CaveC = Guid.Parse("00000000-0000-7000-8000-00000000c003");

    [Fact]
    public void A_confirmation_stands_for_the_protected_caves_it_named_and_for_no_other()
    {
        PipelineShareRules.ConfirmationNames([], null, []).ShouldBeTrue("nothing to confirm");
        PipelineShareRules.ConfirmationNames([CaveA], null, []).ShouldBeFalse("nobody confirmed anything");
        PipelineShareRules.ConfirmationNames([CaveA], null, [CaveA]).ShouldBeFalse("a cave named with no moment is no confirmation");
        PipelineShareRules.ConfirmationNames([CaveA], Now, []).ShouldBeFalse("a moment with no cave named is none either");
        PipelineShareRules.ConfirmationNames([CaveA], Now, [CaveB]).ShouldBeFalse();
        PipelineShareRules.ConfirmationNames([CaveA, CaveC], Now, [CaveA, CaveB]).ShouldBeFalse("one of them was not named");
        PipelineShareRules.ConfirmationNames([CaveB], Now, [CaveA, CaveB]).ShouldBeTrue("a cave no longer protected is asked for no more");
    }

    [Theory]
    [InlineData(PipelinePublishOutcome.Created, true)]
    [InlineData(PipelinePublishOutcome.Updated, true)]
    [InlineData(PipelinePublishOutcome.Unchanged, true)]
    [InlineData(PipelinePublishOutcome.Download, true)]
    [InlineData(PipelinePublishOutcome.Withheld, false)]
    public void A_withheld_output_was_not_published(PipelinePublishOutcome outcome, bool published) =>
        PipelineShareRules.WasPublished(outcome).ShouldBe(published);

    [Fact]
    public void A_share_is_opened_only_by_a_full_administrators_act()
    {
        PipelineShareRules.AdministratorOpensShares.ShouldBeTrue();
        PipelineShareRules.Opened(null).ShouldBeFalse();
        PipelineShareRules.Opened(Now).ShouldBeTrue();
    }

    [Fact]
    public void A_share_is_live_until_withdrawn_or_ended_and_its_longest_life_is_judged_from_when_it_was_made()
    {
        var made = Now.AddDays(-10);
        PipelineShareRules.Live(null, null, made, 0, Now).ShouldBeTrue("no end date and no longest life");
        PipelineShareRules.Live(Now.AddDays(-1), null, made, 0, Now).ShouldBeFalse("withdrawn");
        PipelineShareRules.Live(null, Now, made, 0, Now).ShouldBeFalse("its end date is now");
        PipelineShareRules.Live(null, Now.AddSeconds(1), made, 0, Now).ShouldBeTrue();
        PipelineShareRules.Live(null, null, made, 11, Now).ShouldBeTrue("eleven days allowed, ten passed");
        PipelineShareRules.Live(null, null, made, 10, Now).ShouldBeFalse("lowered to ten: a share made ten days ago closes");
        PipelineShareRules.Live(null, Now.AddDays(30), made, 5, Now).ShouldBeFalse("the longest life binds an end date set before it was lowered");
        PipelineShareRules.Live(null, null, made, -3, Now).ShouldBeTrue("a negative longest life is none");

        PipelineShareRules.Ended(Now.AddDays(-1), made, 0, Now).ShouldBeTrue();
        PipelineShareRules.Ended(null, made, 10, Now).ShouldBeTrue();
        PipelineShareRules.Ended(null, made, 0, Now).ShouldBeFalse();
        PipelineShareRules.LatestEnd(0, Now).ShouldBeNull();
        PipelineShareRules.LatestEnd(30, Now).ShouldBe(Now.AddDays(30));
    }

    [Fact]
    public void The_caves_are_the_same_only_as_equal_sets()
    {
        PipelineShareRules.SameCaves([CaveA, CaveB], [CaveB, CaveA]).ShouldBeTrue("order aside");
        PipelineShareRules.SameCaves([CaveA, CaveA, CaveB], [CaveB, CaveA]).ShouldBeTrue("a repeated id is one cave");
        PipelineShareRules.SameCaves([CaveA], [CaveA, CaveB]).ShouldBeFalse("unbound from a cave since: a subset is not enough");
        PipelineShareRules.SameCaves([CaveA, CaveB, CaveC], [CaveA, CaveB]).ShouldBeFalse("bound to another cave since");
        PipelineShareRules.SameCaves([CaveA, Guid.Empty], [CaveA]).ShouldBeFalse("a purged binding is a cave that changed");
    }

    [Fact]
    public void A_token_is_the_houses_kind_and_is_stored_as_its_hash()
    {
        var token = PipelineShareRules.NewToken();
        token.Length.ShouldBe(43, "32 random bytes, base64url without padding");
        PipelineShareRules.NewToken().ShouldNotBe(token);
        PipelineShareRules.TokenHash(token).ShouldBe(SurveyUploadPublicLinks.Hash(token), "one token rule for every handed-out address");
        PipelineShareRules.TokenHash(token).ShouldNotContain(token);
        PipelineShareRules.IsPlausible(token).ShouldBeTrue();
        PipelineShareRules.IsPlausible(new string('a', 100)).ShouldBeTrue();
        PipelineShareRules.IsPlausible(new string('a', 101)).ShouldBeFalse();
        PipelineShareRules.IsPlausible("").ShouldBeFalse();
        PipelineShareRules.IsPlausible(null).ShouldBeFalse();
    }

    [Theory]
    [InlineData("main-plan", true)]
    [InlineData("plan2", true)]
    [InlineData("a", true)]
    [InlineData("", false)]
    [InlineData("-plan", false)]
    [InlineData("plan-", false)]
    [InlineData("main--plan", false)]
    [InlineData("Main-plan", false)]
    [InlineData("main/plan", false)]
    [InlineData("main plan", false)]
    [InlineData("plan.pdf", false)]
    public void A_slug_is_lower_case_letters_and_digits_with_single_hyphens(string slug, bool valid) =>
        PipelineShareRules.IsSlug(slug).ShouldBe(valid);

    [Fact]
    public void A_slug_is_at_most_forty_characters_the_width_its_column_has()
    {
        PipelineShareRules.MaxSlugLength.ShouldBe(40);
        PipelineShareRules.IsSlug(new string('a', 40)).ShouldBeTrue();
        PipelineShareRules.IsSlug(new string('a', 41)).ShouldBeFalse();
        PipelineShareRules.IsSlug(null).ShouldBeFalse();
    }

    [Fact]
    public void A_default_slug_is_the_target_and_the_output_joined_while_they_fit()
    {
        PipelineShareRules.DefaultSlug("main", "plan").ShouldBe("main-plan");
        var fits = PipelineShareRules.DefaultSlug(new string('t', 20), new string('o', 19));
        fits.ShouldBe(new string('t', 20) + "-" + new string('o', 19));
    }

    [Fact]
    public void A_default_slug_too_long_to_fit_is_shortened_to_a_slug_of_its_own_for_each_target_and_output()
    {
        var longest = PipelineShareRules.DefaultSlug(new string('t', 40), new string('o', 40));
        longest.Length.ShouldBeLessThanOrEqualTo(PipelineShareRules.MaxSlugLength);
        PipelineShareRules.IsSlug(longest).ShouldBeTrue();
        longest.ShouldStartWith(new string('t', 30));
        PipelineShareRules.DefaultSlug(new string('t', 40), new string('o', 40)).ShouldBe(longest);
        PipelineShareRules.DefaultSlug(new string('t', 40), new string('o', 39) + "p").ShouldNotBe(longest);

        // Cut at a hyphen, the shortened slug still has no hyphen at its end and none doubled.
        var hyphened = PipelineShareRules.DefaultSlug("a-b-c-d-e-f-g-h-i-j-k-l-m-n-o-p", "q-r-s-t-u-v-w-x-y-z");
        PipelineShareRules.IsSlug(hyphened).ShouldBeTrue();
    }

    [Theory]
    [InlineData(PipelineShareStates.ClosedProtected, PipelineShareStates.Closed)]
    [InlineData(PipelineShareStates.ClosedConfirmationLapsed, PipelineShareStates.Closed)]
    [InlineData(PipelineShareStates.ClosedCaveGone, PipelineShareStates.Closed)]
    [InlineData(PipelineShareStates.ClosedCavesChanged, PipelineShareStates.Closed)]
    [InlineData(PipelineShareStates.ClosedAutomatic, PipelineShareStates.ClosedAutomatic)]
    [InlineData(PipelineShareStates.Open, PipelineShareStates.Open)]
    [InlineData(PipelineShareStates.Withdrawn, PipelineShareStates.Withdrawn)]
    [InlineData(PipelineShareStates.WaitingForAdministrator, PipelineShareStates.WaitingForAdministrator)]
    public void Every_closing_by_a_rule_about_its_caves_reads_the_same_to_somebody_who_may_not_see_one(string state, string told) =>
        PipelineShareStates.WithCaveWithheld(state).ShouldBe(told);
}
