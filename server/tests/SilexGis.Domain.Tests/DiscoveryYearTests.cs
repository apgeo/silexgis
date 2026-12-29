// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Features;

namespace SilexGis.Domain.Tests;

public class DiscoveryYearTests
{
    [Theory]
    [InlineData("1952", 1952)]
    [InlineData("  1952 ", 1952)]
    [InlineData("1952-07", 1952)]
    [InlineData("1952-07-14", 1952)]
    [InlineData("14.07.1952", 1952)]
    [InlineData("14/7/1952", 1952)]
    [InlineData("07.1952", 1952)]
    [InlineData("14 July 1952", 1952)]
    [InlineData("July 14, 1952", 1952)]
    [InlineData("14 iulie 1952", 1952)]
    [InlineData("14.VII.1952", 1952)]
    [InlineData("vara 1978", 1978)]
    [InlineData("primăvara 1978", 1978)]
    [InlineData("în anul 1978", 1978)]
    [InlineData("Summer\t1978", 1978)]
    [InlineData("1000", 1000)]
    public void A_text_that_names_one_year_is_read(string text, int year) =>
        DiscoveryYear.Read(text).ShouldBe(year);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    // A decade, in the ways one is written.
    [InlineData("1970s")]
    [InlineData("1970's")]
    [InlineData("the 1970s")]
    [InlineData("anii 1970")]
    [InlineData("anii '70")]
    [InlineData("197x")]
    // Two years, and a span whose second half is short.
    [InlineData("1978-1980")]
    [InlineData("1978-80")]
    [InlineData("1978-")]
    [InlineData("-1978")]
    [InlineData("1978, 1982")]
    // Somebody saying they are not sure.
    [InlineData("1960?")]
    [InlineData("~1960")]
    [InlineData("cca 1960")]
    [InlineData("circa 1960")]
    [InlineData("about 1960")]
    [InlineData("before 1950")]
    [InlineData("înainte de 1950")]
    [InlineData("(1950)")]
    // No year at all, or a number that is not one.
    [InlineData("unknown")]
    [InlineData("July")]
    [InlineData("12.07.52")]
    [InlineData("0952")]
    [InlineData("19520714")]
    [InlineData("3200")]
    [InlineData("1952-00-14")]
    public void Anything_else_is_unknown_rather_than_guessed(string? text) =>
        DiscoveryYear.Read(text).ShouldBeNull();
}
