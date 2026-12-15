// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Activity;

namespace SilexGis.Domain.Tests;

public sealed class ActivityLogSettingsTests
{
    [Fact]
    public void A_new_installation_keeps_the_basic_set_and_nothing_about_browsers_or_addresses()
    {
        var s = new ActivityLogSettings().Resolved();
        s.ShouldBe(ActivitySwitchSet.Basic);
        s.SignIns.ShouldBeTrue();
        s.ChangingActions.ShouldBeTrue();
        s.PagesOpened.ShouldBeFalse();
        s.NetworkAddress.ShouldBeFalse();
        s.BrowserDetails.ShouldBeFalse();
        s.AnonymousVisits.ShouldBeFalse();
        s.KeepActionsDays.ShouldBe(365);
        s.Profile().ShouldBe(ActivityLogProfile.Basic);
    }

    [Fact]
    public void Each_profile_adds_to_the_one_below_and_none_sends_rows_out()
    {
        ActivitySwitchSet.Off.Any.ShouldBeFalse();
        foreach (var profile in new[] { ActivityLogProfile.Basic, ActivityLogProfile.Standard, ActivityLogProfile.Full })
        {
            var s = new ActivityLogSettings { Profile = profile }.Resolved();
            s.Profile().ShouldBe(profile);
            s.SendToCollector.ShouldBeFalse();
        }

        ActivitySwitchSet.Standard.PagesOpened.ShouldBeTrue();
        ActivitySwitchSet.Standard.AnonymousVisits.ShouldBeFalse();
        ActivitySwitchSet.Full.AnonymousVisits.ShouldBeTrue();
        ActivitySwitchSet.Full.SearchWords.ShouldBeTrue();
    }

    [Fact]
    public void A_switch_given_overrides_its_profile_and_makes_the_set_custom()
    {
        var s = new ActivityLogSettings { Profile = ActivityLogProfile.Full, SearchWords = false }.Resolved();
        s.SearchWords.ShouldBeFalse();
        s.AnonymousVisits.ShouldBeTrue();
        s.Profile().ShouldBe(ActivityLogProfile.Custom);

        // Days kept and the collector are not what a profile is about.
        new ActivityLogSettings { Profile = ActivityLogProfile.Standard, KeepPagesDays = 30, SendToCollector = true }
            .Resolved().Profile().ShouldBe(ActivityLogProfile.Standard);
    }

    [Fact]
    public void Days_kept_are_held_inside_their_bounds()
    {
        var s = new ActivityLogSettings { KeepErrorsDays = 0, KeepVisitsDays = 100_000 }.Resolved();
        s.KeepErrorsDays.ShouldBe(ActivitySwitchSet.MinKeepDays);
        s.KeepVisitsDays.ShouldBe(ActivitySwitchSet.MaxKeepDays);
    }

    [Fact]
    public void Custom_with_nothing_given_collects_nothing()
    {
        new ActivityLogSettings { Profile = ActivityLogProfile.Custom }.Resolved().Any.ShouldBeFalse();
    }

    [Fact]
    public void Only_switches_beyond_basic_that_concern_people_call_for_a_notice()
    {
        ActivitySwitchSet.Off.KeptBeyondBasic().ShouldBeEmpty();
        ActivitySwitchSet.Basic.KeptBeyondBasic().ShouldBeEmpty();
        (ActivitySwitchSet.Basic with { BackgroundJobs = true }).KeptBeyondBasic().ShouldBeEmpty();
        ActivitySwitchSet.Standard.KeptBeyondBasic().ShouldBe(["pagesOpened", "browserErrors", "sensitiveReads", "networkAddress"]);
        ActivitySwitchSet.Full.KeptBeyondBasic().Count.ShouldBe(7);
        (ActivitySwitchSet.Full with { KeepPagesDays = 30, KeepVisitsDays = 900 }).LongestKeptDays().ShouldBe(900);
    }
}
