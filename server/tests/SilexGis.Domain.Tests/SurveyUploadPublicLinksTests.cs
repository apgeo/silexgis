// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Tests;

public class SurveyUploadPublicLinksTests
{
    [Fact]
    public void A_link_is_made_only_when_every_condition_holds()
    {
        SurveyUploadPublicLinks.Refusal(SurveyOrigin.TopoDroid, true, true, true, false).ShouldBeNull();
        SurveyUploadPublicLinks.Refusal(SurveyOrigin.TopoDroid, true, true, true, true).ShouldBe(SurveyUploadPublicLinks.ProtectedCave);
        SurveyUploadPublicLinks.Refusal(SurveyOrigin.TopoDroid, true, true, false, false).ShouldBe(SurveyUploadPublicLinks.NoShareRight);
        SurveyUploadPublicLinks.Refusal(SurveyOrigin.TopoDroid, true, false, true, false).ShouldBe(SurveyUploadPublicLinks.AccountOff);
        SurveyUploadPublicLinks.Refusal(SurveyOrigin.TopoDroid, false, true, true, false).ShouldBe(SurveyUploadPublicLinks.InstallationOff);
    }

    [Fact]
    public void The_reason_given_is_the_first_one_a_person_could_act_on()
    {
        SurveyUploadPublicLinks.Refusal(SurveyOrigin.TopoDroid, false, false, false, true).ShouldBe(SurveyUploadPublicLinks.InstallationOff);
        SurveyUploadPublicLinks.Refusal(SurveyOrigin.TopoDroid, true, false, false, true).ShouldBe(SurveyUploadPublicLinks.AccountOff);
        SurveyUploadPublicLinks.Refusal(SurveyOrigin.TopoDroid, true, true, false, true).ShouldBe(SurveyUploadPublicLinks.NoShareRight);
    }

    [Fact]
    public void A_protected_cave_gets_a_link_only_with_the_explicit_acknowledgement()
    {
        SurveyUploadPublicLinks.Refusal(SurveyOrigin.TopoDroid, true, true, true, true, protectedAcknowledged: false)
            .ShouldBe(SurveyUploadPublicLinks.ProtectedCave);
        SurveyUploadPublicLinks.Refusal(SurveyOrigin.TopoDroid, true, true, true, true, protectedAcknowledged: true).ShouldBeNull();

        // The acknowledgement answers the cave's protection only: it never stands in for the
        // installation, the account or the right to share.
        SurveyUploadPublicLinks.Refusal(SurveyOrigin.TopoDroid, false, true, true, true, true).ShouldBe(SurveyUploadPublicLinks.InstallationOff);
        SurveyUploadPublicLinks.Refusal(SurveyOrigin.TopoDroid, true, false, true, true, true).ShouldBe(SurveyUploadPublicLinks.AccountOff);
        SurveyUploadPublicLinks.Refusal(SurveyOrigin.TopoDroid, true, true, false, true, true).ShouldBe(SurveyUploadPublicLinks.NoShareRight);
    }

    [Theory]
    [InlineData(SurveyOrigin.PointCloud)]
    [InlineData(SurveyOrigin.Mandeye)]
    public void A_scan_has_no_public_page_and_no_choice_or_right_gives_it_a_link(SurveyOrigin scan)
    {
        SurveyUploadPublicLinks.HasPublicPage(scan).ShouldBeFalse();
        SurveyUploadPublicLinks.HasPublicPage(SurveyOrigin.TopoDroid).ShouldBeTrue();
        SurveyUploadPublicLinks.HasPublicPage(SurveyOrigin.Therion).ShouldBeTrue();

        SurveyUploadPublicLinks.Refusal(scan, true, true, true, false, true).ShouldBe(SurveyUploadPublicLinks.NoPublicPage);
        // An installation without links says that first; no other reason hides that a scan has no page.
        SurveyUploadPublicLinks.Refusal(scan, false, true, true, false).ShouldBe(SurveyUploadPublicLinks.InstallationOff);
        foreach (var wanted in new bool?[] { true, false, null })
        {
            var decision = SurveyUploadPublicLinks.AtCompletion(
                scan, installationOn: true, accountOn: true, SurveyUploadLinkAudience.Public, wanted, audience: null,
                allowProtected: true, mayShare: true, caveProtected: true);
            decision.Refusal.ShouldBe(SurveyUploadPublicLinks.NoPublicPage);
            decision.ProtectedAcknowledged.ShouldBeFalse();
        }
    }

    [Fact]
    public void At_completion_the_upload_s_own_choice_comes_before_the_account_preference()
    {
        // Silent upload: the preference decides, either way.
        Decide(accountOn: true, wanted: null).Refusal.ShouldBeNull();
        Decide(accountOn: false, wanted: null).Refusal.ShouldBe(SurveyUploadPublicLinks.AccountOff);

        // An upload that says no gets none although the preference says yes, and says why.
        Decide(accountOn: true, wanted: false).Refusal.ShouldBe(SurveyUploadPublicLinks.NotWanted);

        // An upload that asks gets one although the preference says no.
        Decide(accountOn: false, wanted: true).Refusal.ShouldBeNull();

        // Neither can open a link the installation does not make, nor give a share right.
        Decide(installationOn: false, wanted: true).Refusal.ShouldBe(SurveyUploadPublicLinks.InstallationOff);
        Decide(installationOn: false, wanted: false).Refusal.ShouldBe(SurveyUploadPublicLinks.InstallationOff);
        Decide(wanted: true, mayShare: false).Refusal.ShouldBe(SurveyUploadPublicLinks.NoShareRight);
    }

    [Fact]
    public void At_completion_the_audience_is_the_upload_s_else_the_account_default()
    {
        Decide(accountAudience: SurveyUploadLinkAudience.Public, audience: null)
            .Audience.ShouldBe(SurveyUploadLinkAudience.Public);
        Decide(accountAudience: SurveyUploadLinkAudience.Organization, audience: null)
            .Audience.ShouldBe(SurveyUploadLinkAudience.Organization);
        Decide(accountAudience: SurveyUploadLinkAudience.Organization, audience: SurveyUploadLinkAudience.Public)
            .Audience.ShouldBe(SurveyUploadLinkAudience.Public);
        Decide(accountAudience: SurveyUploadLinkAudience.Public, audience: SurveyUploadLinkAudience.Organization)
            .Audience.ShouldBe(SurveyUploadLinkAudience.Organization);
    }

    [Fact]
    public void At_completion_a_protected_cave_is_linked_only_when_the_upload_acknowledged_it()
    {
        var refused = Decide(caveProtected: true, allowProtected: false);
        refused.Refusal.ShouldBe(SurveyUploadPublicLinks.ProtectedCave);
        refused.ProtectedAcknowledged.ShouldBeFalse();

        var acknowledged = Decide(caveProtected: true, allowProtected: true);
        acknowledged.Refusal.ShouldBeNull();
        acknowledged.ProtectedAcknowledged.ShouldBeTrue();

        // An acknowledgement given for a cave that is not protected records nothing: the link is an
        // ordinary one, and closes like one if the cave is protected later.
        var ordinary = Decide(caveProtected: false, allowProtected: true);
        ordinary.Refusal.ShouldBeNull();
        ordinary.ProtectedAcknowledged.ShouldBeFalse();

        // No acknowledgement is recorded on a link that is not made.
        Decide(caveProtected: true, allowProtected: true, mayShare: false).ProtectedAcknowledged.ShouldBeFalse();
        Decide(caveProtected: true, allowProtected: true, wanted: false).ProtectedAcknowledged.ShouldBeFalse();
    }

    [Fact]
    public void An_ordinary_link_closes_when_its_cave_is_protected_and_an_acknowledged_one_does_not()
    {
        SurveyUploadPublicLinks.Opens(caveProtected: false, protectedAcknowledged: false).ShouldBeTrue();
        SurveyUploadPublicLinks.Opens(caveProtected: true, protectedAcknowledged: false).ShouldBeFalse();
        SurveyUploadPublicLinks.Opens(caveProtected: true, protectedAcknowledged: true).ShouldBeTrue();
        SurveyUploadPublicLinks.Opens(caveProtected: false, protectedAcknowledged: true).ShouldBeTrue();
    }

    [Fact]
    public void An_organization_link_admits_only_a_signed_in_caller_and_a_public_one_anybody()
    {
        SurveyUploadPublicLinks.Admits(SurveyUploadLinkAudience.Public, signedIn: false).ShouldBeTrue();
        SurveyUploadPublicLinks.Admits(SurveyUploadLinkAudience.Public, signedIn: true).ShouldBeTrue();
        SurveyUploadPublicLinks.Admits(SurveyUploadLinkAudience.Organization, signedIn: false).ShouldBeFalse();
        SurveyUploadPublicLinks.Admits(SurveyUploadLinkAudience.Organization, signedIn: true).ShouldBeTrue();
    }

    [Fact]
    public void A_token_is_long_random_and_looked_up_only_by_its_hash()
    {
        var token = SurveyUploadPublicLinks.NewToken();
        token.Length.ShouldBe(43);
        SurveyUploadPublicLinks.NewToken().ShouldNotBe(token);
        SurveyUploadPublicLinks.Hash(token).ShouldNotContain(token);
        SurveyUploadPublicLinks.Hash(token).ShouldBe(SurveyUploadPublicLinks.Hash(token));
        SurveyUploadPublicLinks.IsPlausible(token).ShouldBeTrue();
        SurveyUploadPublicLinks.IsPlausible("").ShouldBeFalse();
        SurveyUploadPublicLinks.IsPlausible(null).ShouldBeFalse();
        SurveyUploadPublicLinks.IsPlausible(new string('A', SurveyUploadPublicLinks.MaxTokenLength + 1)).ShouldBeFalse();
        SurveyUploadLinks.PublicPage(token).ShouldBe($"/p/survey/{token}");
    }

    [Fact]
    public void Stage_states_follow_where_the_run_stands()
    {
        States(SurveyUploadStatus.Running, SurveyUploadStage.Compile, compile: true)
            .ShouldBe(["done", "done", "done", "active", "pending", "pending"]);
        States(SurveyUploadStatus.Failed, SurveyUploadStage.Compile, compile: true)
            .ShouldBe(["done", "done", "done", "failed", "pending", "pending"]);
        States(SurveyUploadStatus.Succeeded, SurveyUploadStage.Read, compile: true)
            .ShouldBe(["done", "done", "done", "done", "done", "done"]);
        States(SurveyUploadStatus.Succeeded, SurveyUploadStage.Unpack, compile: false)
            .ShouldBe(["done", "done", "skipped", "skipped", "skipped", "skipped"]);
        States(SurveyUploadStatus.Queued, null, compile: true)
            .ShouldBe(["pending", "pending", "pending", "pending", "pending", "pending"]);
        States(SurveyUploadStatus.Running, null, compile: true)
            .ShouldBe(["active", "pending", "pending", "pending", "pending", "pending"]);
    }

    [Fact]
    public void A_point_clouds_stage_list_is_its_own_runs_not_the_survey_archives()
    {
        SurveyUploadPublicLinks.StageStates(SurveyOrigin.PointCloud, SurveyUploadStatus.Succeeded, SurveyUploadStage.Tile, compile: false)
            .Select(s => s.Stage)
            .ShouldBe([SurveyUploadStage.Archive, SurveyUploadStage.Inspect, SurveyUploadStage.Downsample, SurveyUploadStage.Tile, SurveyUploadStage.Store]);
        // Ended at tiling for want of a worker: everything up to it done, storing never reached;
        // nothing is skipped for not compiling, because no stage of this run compiles.
        States(SurveyUploadStatus.Succeeded, SurveyUploadStage.Tile, compile: false, SurveyOrigin.PointCloud)
            .ShouldBe(["done", "done", "done", "done", "skipped"]);
        States(SurveyUploadStatus.Running, SurveyUploadStage.Inspect, compile: false, SurveyOrigin.PointCloud)
            .ShouldBe(["done", "active", "pending", "pending", "pending"]);
        States(SurveyUploadStatus.Failed, SurveyUploadStage.Inspect, compile: false, SurveyOrigin.PointCloud)
            .ShouldBe(["done", "failed", "pending", "pending", "pending"]);
    }

    [Fact]
    public void A_run_waiting_for_a_step_done_elsewhere_has_done_its_reading_and_nothing_after()
    {
        // Stopped before the odometry, which is done on another computer: archived and inspected,
        // and every later stage still to come rather than skipped.
        States(SurveyUploadStatus.Succeeded, SurveyUploadStage.AwaitingExternal, compile: false, SurveyOrigin.Mandeye)
            .ShouldBe(["done", "done", "pending", "pending", "pending", "pending", "pending", "pending"]);
    }

    private static SurveyUploadLinkDecision Decide(
        bool installationOn = true,
        bool accountOn = true,
        SurveyUploadLinkAudience accountAudience = SurveyUploadLinkAudience.Public,
        bool? wanted = null,
        SurveyUploadLinkAudience? audience = null,
        bool allowProtected = false,
        bool mayShare = true,
        bool caveProtected = false) =>
        SurveyUploadPublicLinks.AtCompletion(
            SurveyOrigin.TopoDroid,
            installationOn, accountOn, accountAudience, wanted, audience, allowProtected, mayShare, caveProtected);

    private static string[] States(
        SurveyUploadStatus status, SurveyUploadStage? stage, bool compile, SurveyOrigin origin = SurveyOrigin.TopoDroid) =>
        [.. SurveyUploadPublicLinks.StageStates(origin, status, stage, compile).Select(s => s.State.ToString().ToLowerInvariant())];
}
