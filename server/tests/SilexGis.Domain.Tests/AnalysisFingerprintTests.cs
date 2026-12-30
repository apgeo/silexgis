// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Geo;

namespace SilexGis.Domain.Tests;

/// <summary>The mark that decides whether a kept result still answers.</summary>
public class AnalysisFingerprintTests
{
    [Fact]
    public void The_same_parts_give_the_same_mark_of_sixty_four_hexadecimal_digits()
    {
        var mark = AnalysisFingerprint.Of("1", "32635", "aa");
        mark.ShouldBe(AnalysisFingerprint.Of("1", "32635", "aa"));
        mark.ShouldMatch("^[0-9a-f]{64}$");
    }

    [Fact]
    public void A_changed_added_or_reordered_part_gives_another_mark()
    {
        var mark = AnalysisFingerprint.Of("a", "b");
        AnalysisFingerprint.Of("a", "c").ShouldNotBe(mark);
        AnalysisFingerprint.Of("a", "b", "").ShouldNotBe(mark);
        AnalysisFingerprint.Of("b", "a").ShouldNotBe(mark);
    }

    /// <summary>Two lists that read the same when written one after the other are still two lists.</summary>
    [Fact]
    public void Parts_do_not_run_into_each_other()
    {
        AnalysisFingerprint.Of("ab", "c").ShouldNotBe(AnalysisFingerprint.Of("a", "bc"));
        AnalysisFingerprint.Of("1:a").ShouldNotBe(AnalysisFingerprint.Of("1", "a"));
    }
}
