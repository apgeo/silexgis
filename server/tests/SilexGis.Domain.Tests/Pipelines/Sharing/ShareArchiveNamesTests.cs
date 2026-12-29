// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines.Sharing;

namespace SilexGis.Domain.Tests.Pipelines.Sharing;

/// <summary>The names inside a share's zip: plain, safe on every system, and no two alike.</summary>
public class ShareArchiveNamesTests
{
    [Theory]
    [InlineData("out/plan.pdf", "plan.pdf")]
    [InlineData("..\\..\\plan.pdf", "plan.pdf")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("C:plan.pdf", "Cplan.pdf")]
    [InlineData("a<b>|\"c?*.pdf", "abc.pdf")]
    [InlineData("line\r\nbreak\u0000.pdf", "linebreak.pdf")]
    [InlineData("plan\u202Efdp.exe", "planfdp.exe")]
    [InlineData("  plan.pdf . ", "plan.pdf")]
    [InlineData("con.pdf", "_con.pdf")]
    [InlineData("LPT1", "_LPT1")]
    [InlineData("console.pdf", "console.pdf")]
    [InlineData("Peștera mică.pdf", "Peștera mică.pdf")]
    [InlineData("folder/", "file")]
    [InlineData("..", "file")]
    [InlineData(null, "file")]
    public void A_name_is_the_last_part_with_nothing_a_system_refuses(string? path, string name) =>
        ShareArchiveNames.Clean(path).ShouldBe(name);

    [Fact]
    public void Two_names_alike_are_numbered_whatever_their_case_or_how_their_letters_are_written() =>
        ShareArchiveNames.Unique(["a/plan.pdf", "b/PLAN.pdf", "plan (2).pdf", "plan.pdf", "ha\u0306.pdf", "h\u0103.pdf"])
            .ShouldBe(["plan.pdf", "PLAN (2).pdf", "plan (2) (2).pdf", "plan (3).pdf", "h\u0103.pdf", "h\u0103 (2).pdf"]);

    [Fact]
    public void No_file_takes_the_name_of_the_text_that_says_what_is_missing() =>
        ShareArchiveNames.Unique(["not-included.TXT"]).ShouldBe(["not-included (2).TXT"]);

    [Fact]
    public void A_long_name_is_cut_and_keeps_its_extension_and_its_number()
    {
        var names = ShareArchiveNames.Unique([new string('a', 300) + ".pdf", new string('a', 300) + ".pdf"]);

        names.ShouldAllBe(n => n.Length == ShareArchiveNames.MaxLength && n.EndsWith(".pdf"));
        names[1].ShouldEndWith(" (2).pdf");
        names[0].ShouldNotBe(names[1]);
    }
}
