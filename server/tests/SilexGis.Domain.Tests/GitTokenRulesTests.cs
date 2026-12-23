// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.GitAccess;

namespace SilexGis.Domain.Tests;

public class GitTokenRulesTests
{
    [Theory]
    [InlineData("laptop", true)]
    [InlineData("Telefon — TopoDroid", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    [InlineData("tab\there", false)]
    public void A_label_is_any_non_blank_text_without_control_characters(string? label, bool valid) =>
        GitTokenRules.LabelValid(label).ShouldBe(valid);

    [Fact]
    public void A_label_is_at_most_a_hundred_characters()
    {
        GitTokenRules.LabelValid(new string('x', 100)).ShouldBeTrue();
        GitTokenRules.LabelValid(new string('x', 101)).ShouldBeFalse();
    }

    [Fact]
    public void The_lifetimes_offered_are_cut_by_the_installations_ceiling()
    {
        GitTokenRules.Offered(365).ShouldBe([30, 90, 365]);
        GitTokenRules.Offered(100).ShouldBe([30, 90]);
        GitTokenRules.Offered(7).ShouldBe([7]);
    }

    [Fact]
    public void A_request_gets_the_default_when_it_names_no_lifetime_and_only_an_offered_one_otherwise()
    {
        GitTokenRules.ResolveDays(null, 365, 365).ShouldBe(365);
        GitTokenRules.ResolveDays(null, 365, 90).ShouldBe(90);
        GitTokenRules.ResolveDays(30, 365, 365).ShouldBe(30);
        GitTokenRules.ResolveDays(365, 365, 90).ShouldBeNull();
        GitTokenRules.ResolveDays(45, 365, 365).ShouldBeNull();
        GitTokenRules.ResolveDays(0, 365, 365).ShouldBeNull();
        GitTokenRules.ResolveDays(-30, 365, 365).ShouldBeNull();
    }

    [Fact]
    public void A_person_may_hold_up_to_the_cap_of_tokens_that_are_not_revoked()
    {
        GitTokenRules.UnderCap(9, 10).ShouldBeTrue();
        GitTokenRules.UnderCap(10, 10).ShouldBeFalse();
        GitTokenRules.UnderCap(0, 0).ShouldBeFalse();
    }

    [Fact]
    public void A_token_is_named_after_its_row_and_the_name_leads_back_to_it()
    {
        var id = Guid.CreateVersion7();
        var name = GitTokenRules.RemoteName(id);

        name.ShouldBe("silexgis-" + id.ToString("D"));
        GitTokenRules.RowOf(name).ShouldBe(id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("laptop")]
    [InlineData("silexgis-")]
    [InlineData("silexgis-not-a-guid")]
    [InlineData("SILEXGIS-0193c2a4-0000-7000-8000-000000000000")]
    [InlineData("other-0193c2a4-0000-7000-8000-000000000000")]
    public void A_name_silexgis_never_gives_leads_to_no_row(string? name) =>
        GitTokenRules.RowOf(name).ShouldBeNull();
}
