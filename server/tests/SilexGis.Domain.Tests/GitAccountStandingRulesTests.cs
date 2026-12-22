// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.GitAccess;

namespace SilexGis.Domain.Tests;

public sealed class GitAccountStandingRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_deleted_account_is_closed() =>
        GitAccountStandingRules.Of(false, null, Now).ShouldBe(GitAccountStanding.Closed);

    [Fact]
    public void An_account_with_no_lock_or_a_lock_in_the_past_is_open()
    {
        GitAccountStandingRules.Of(true, null, Now).ShouldBe(GitAccountStanding.Open);
        GitAccountStandingRules.Of(true, Now, Now).ShouldBe(GitAccountStanding.Open);
        GitAccountStandingRules.Of(true, Now.AddMinutes(-1), Now).ShouldBe(GitAccountStanding.Open);
    }

    [Theory]
    [InlineData(5 * 60, GitAccountStanding.Suspended)]
    [InlineData(24 * 60 * 60, GitAccountStanding.Suspended)]
    [InlineData(24 * 60 * 60 + 1, GitAccountStanding.Closed)]
    public void The_length_of_a_lock_tells_a_suspension_from_a_closure(int seconds, GitAccountStanding standing) =>
        GitAccountStandingRules.Of(true, Now.AddSeconds(seconds), Now).ShouldBe(standing);

    [Fact]
    public void An_administrators_lock_a_century_away_is_a_closure() =>
        GitAccountStandingRules.Of(true, Now.AddYears(100), Now).ShouldBe(GitAccountStanding.Closed);
}
