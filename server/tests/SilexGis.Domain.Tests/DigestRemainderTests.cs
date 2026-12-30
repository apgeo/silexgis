// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Messaging;

namespace SilexGis.Domain.Tests;

/// <summary>What a daily summary says about the events it does not list.</summary>
public class DigestRemainderTests
{
    [Theory]
    [InlineData("en", 1, "and 1 more")]
    [InlineData("en", 20, "and 20 more")]
    [InlineData("ro", 1, "și încă o noutate")]
    [InlineData("ro", 2, "și încă 2 noutăți")]
    [InlineData("ro-RO", 19, "și încă 19 noutăți")]
    [InlineData("ro", 20, "și încă 20 de noutăți")]
    [InlineData("ro", 100, "și încă 100 de noutăți")]
    [InlineData("ro", 101, "și încă 101 noutăți")]
    [InlineData("de", 3, "and 3 more")]
    public void What_a_summary_does_not_list_is_counted_in_the_reader_s_language(string locale, int more, string expected)
    {
        var line = DigestRemainder.Line(locale, more, "https://example.org/notifications");
        line.ShouldStartWith(expected + " ");
        line.ShouldEndWith("https://example.org/notifications");
    }
}
