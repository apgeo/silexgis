// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.GitAccess;

namespace SilexGis.Domain.Tests;

public class GitAccountRulesTests
{
    [Theory]
    [InlineData("ion-popescu")]
    [InlineData("abc")]
    [InlineData("a1b")]
    [InlineData("caver-2026")]
    [InlineData("a234567890123456789012345678901234567890")]
    public void Names_of_letters_digits_and_single_hyphens_are_accepted(string name) =>
        GitAccountRules.UsernameValid(name).ShouldBeTrue();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("Ion")]
    [InlineData("-ion")]
    [InlineData("ion-")]
    [InlineData("io--n")]
    [InlineData("ion.popescu")]
    [InlineData("ion_popescu")]
    [InlineData("ion popescu")]
    [InlineData("ștefan")]
    [InlineData("a.git")]
    [InlineData("a2345678901234567890123456789012345678901")]
    public void Names_the_server_could_refuse_or_read_otherwise_are_refused(string? name) =>
        GitAccountRules.UsernameValid(name).ShouldBeFalse();

    [Theory]
    [InlineData("admin")]
    [InlineData("api")]
    [InlineData("explore")]
    [InlineData("login")]
    [InlineData("user")]
    [InlineData("org")]
    [InlineData("assets")]
    [InlineData("new")]
    [InlineData("silexgis-service")]
    public void Names_the_server_keeps_for_its_own_pages_or_that_pass_for_the_installation_are_refused(string name) =>
        GitAccountRules.UsernameValid(name).ShouldBeFalse();

    [Fact]
    public void The_installations_own_service_account_and_organisation_are_refused_whatever_they_are_called()
    {
        GitAccountRules.UsernameValid("club-git", ["club-git", "club-org"]).ShouldBeFalse();
        GitAccountRules.UsernameValid("club-org", ["club-git", "club-org"]).ShouldBeFalse();
        GitAccountRules.UsernameValid("club-member", ["club-git", "club-org"]).ShouldBeTrue();
    }

    [Theory]
    [InlineData("Ion Popescu", "ion-popescu")]
    [InlineData("Ștefan Țară", "stefan-tara")]
    [InlineData("  Ana-Maria  O'Neil ", "ana-maria-o-neil")]
    [InlineData("Bob 2", "bob-2")]
    public void A_name_is_proposed_from_a_display_name_without_accents_and_in_lower_case(string display, string proposed) =>
        GitAccountRules.ProposeUsername(display).ShouldBe(proposed);

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("Al")]
    [InlineData("Админ")]
    [InlineData("Admin")]
    public void Nothing_is_proposed_when_nothing_usable_is_left_or_the_result_is_reserved(string? display) =>
        GitAccountRules.ProposeUsername(display).ShouldBeNull();

    [Fact]
    public void A_proposed_name_is_cut_to_the_longest_an_account_may_have_and_never_ends_on_a_hyphen()
    {
        var proposed = GitAccountRules.ProposeUsername(new string('a', 39) + " b c");

        proposed.ShouldNotBeNull();
        proposed.Length.ShouldBeLessThanOrEqualTo(GitAccountRules.UsernameMaxLength);
        proposed.ShouldNotEndWith("-");
        GitAccountRules.UsernameValid(proposed).ShouldBeTrue();
    }

    [Theory]
    [InlineData("cave-survey", true)]
    [InlineData("pestera-1", true)]
    [InlineData("api", true)]
    [InlineData("new", true)]
    [InlineData("a2345678901234567890123456789012345678901234567890123456789", true)]
    [InlineData("a23456789012345678901234567890123456789012345678901234567890", true)]
    [InlineData("a234567890123456789012345678901234567890123456789012345678901", false)]
    [InlineData("ab", false)]
    [InlineData("Cave", false)]
    [InlineData("x.git", false)]
    [InlineData(".git", false)]
    [InlineData("-x", false)]
    [InlineData("a--b", false)]
    [InlineData(null, false)]
    public void A_repository_name_takes_the_same_characters_as_an_accounts_up_to_sixty(string? name, bool valid) =>
        GitAccountRules.RepositoryNameValid(name).ShouldBe(valid);

    [Fact]
    public void A_repository_name_is_proposed_from_the_links_name()
    {
        GitAccountRules.ProposeRepositoryName("Peștera Mare – 2026").ShouldBe("pestera-mare-2026");
        GitAccountRules.ProposeRepositoryName("??").ShouldBeNull();
    }
}
