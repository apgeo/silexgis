// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Auth;

namespace SilexGis.Domain.Tests.Pipelines.Workers;

/// <summary>A build worker's token and the secret of a task it holds.</summary>
public class WorkerTokensTests
{
    [Fact]
    public void A_minted_token_has_its_marker_its_length_and_its_prefix_in_clear()
    {
        var (token, hash, prefix) = WorkerTokens.Mint();

        token.ShouldStartWith("sgw_", Case.Sensitive);
        token.Length.ShouldBe(47);
        prefix.ShouldBe(token[..12]);
        hash.ShouldBe(WorkerTokens.Hash(token));
        hash.Length.ShouldBe(32);
        WorkerTokens.IsPlausible(token).ShouldBeTrue();
    }

    [Fact]
    public void Two_tokens_share_neither_text_nor_hash()
    {
        var one = WorkerTokens.Mint();
        var two = WorkerTokens.Mint();

        two.Token.ShouldNotBe(one.Token);
        two.Hash.ShouldNotBe(one.Hash);
    }

    [Fact]
    public void A_token_of_another_kind_is_not_a_workers_and_a_workers_is_not_a_render_nodes()
    {
        WorkerTokens.IsPlausible(RenderNodeTokens.Mint().Token).ShouldBeFalse();
        RenderNodeTokens.IsPlausible(WorkerTokens.Mint().Token).ShouldBeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("SGW_abcdefgh")]
    [InlineData(" sgw_abcdefgh")]
    public void What_does_not_start_with_the_marker_is_not_looked_up(string? value) =>
        WorkerTokens.IsPlausible(value).ShouldBeFalse();

    [Fact]
    public void A_value_far_longer_than_a_token_is_not_hashed() =>
        WorkerTokens.IsPlausible(WorkerTokens.Marker + new string('a', WorkerTokens.MaxPlausibleLength)).ShouldBeFalse();

    [Fact]
    public void A_leases_secret_is_no_token_and_is_known_by_its_hash()
    {
        var (lease, hash) = WorkerTokens.MintLease();

        lease.Length.ShouldBe(WorkerTokens.LeaseLength);
        hash.ShouldBe(WorkerTokens.Hash(lease));
        WorkerTokens.IsPlausibleLease(lease).ShouldBeTrue();
        WorkerTokens.IsPlausibleLease(lease[1..]).ShouldBeFalse();
        WorkerTokens.IsPlausibleLease(null).ShouldBeFalse();
        WorkerTokens.IsPlausible(lease).ShouldBeFalse();
    }
}
