// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Data;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>
/// The HTML list of continuations: rows as a compile of an invented project wrote them, values that
/// carry markup and pieces of a row, and the limits. Every text and name is invented.
/// </summary>
public sealed class TherionContinuationListTests
{
    private const string Head =
        "<html>\n<head>\n<title>list.html</title>\n</head>\n<body>\n<table>\n"
        + "<tr><th align=\"left\">Comment</th><th align=\"right\">Explored</th><th align=\"left\">Survey</th><th align=\"right\">Station</th></tr>\n";

    private const string Foot = "</table>\n</body>\n</html>\n";

    private static string Line(string text, string explored, string survey, string station) =>
        $"<tr id=\"\"><td align=\"left\">{text}</td><td align=\"right\">{explored}</td><td align=\"left\">{survey}</td><td align=\"right\">{station}</td></tr>\n";

    private static ContinuationListResult Parse(string html, ContinuationListLimits? limits = null)
    {
        using var file = new MemoryStream(Encoding.UTF8.GetBytes(html));
        return TherionContinuationList.Parse(file, limits ?? ContinuationListLimits.Default);
    }

    [Fact]
    public void A_list_as_the_compiler_writes_it_is_read_row_by_row()
    {
        var list = Parse(Head
            + Line("Tight <b>&amp;</b> draught<br>two lines 'ș' tab\tx", "8.0", "Upper", "2")
            + Line("&nbsp;", "&nbsp;", "Upper", "1")
            + Line("Up the chimney", "&nbsp;", "upper.north.invented", "2")
            + Line("No station near", "&nbsp;", "Upper", "&nbsp;")
            + Foot);

        list.Code.ShouldBeNull();
        list.Unreadable.ShouldBe(0);
        list.Rows.ShouldBe(
        [
            new ContinuationRow("Tight & draught two lines 'ș' tab x", 8.0m, "Upper", "2"),
            new ContinuationRow("Up the chimney", null, "upper.north.invented", "2"),
            new ContinuationRow("No station near", null, "Upper", ""),
        ]);
    }

    [Fact]
    public void A_text_that_holds_a_piece_of_a_row_stays_one_row_and_loses_its_markup()
    {
        var list = Parse(Head
            + Line("Tight </td><tr>", "&nbsp;", "Upper", "1")
            + Line("Fake</td><td align=\"right\">1.0</td><td align=\"left\">Other</td><td align=\"right\">9</td></tr>", "2.5", "Upper", "3")
            + Line("<script>alert(1)</script> a &lt;b&gt; 3 < 4 > 2", "&nbsp;", "Upper", "4")
            + Foot);

        list.Rows.Select(r => (r.Survey, r.Station)).ShouldBe([("Upper", "1"), ("Upper", "3"), ("Upper", "4")]);
        list.Rows[0].Text.ShouldBe("Tight");
        list.Rows[1].ExploredM.ShouldBe(2.5m);
        list.Rows[2].Text.ShouldBe("alert(1) a <b> 3 < 4 > 2");
    }

    [Fact]
    public void Characters_that_would_change_how_a_text_reads_are_dropped()
    {
        var list = Parse(Head + Line("up\u202Eright\u0007 now&#8238;", "&nbsp;", "Upper", "1") + Foot);

        list.Rows.ShouldHaveSingleItem().Text.ShouldBe("up right now");
    }

    [Theory]
    [InlineData("<tr id=\"\"><td align=\"left\">cut short")]
    [InlineData("<tr id=\"\"><td align=\"left\">x</td><td align=\"right\">3</td></tr>")]
    [InlineData("<tr id=\"\"><td align=\"left\">x</td><td align=\"right\">far</td><td align=\"left\">Upper</td><td align=\"right\">3</td></tr>")]
    [InlineData("<tr id=\"\"><td align=\"left\">x</td><td align=\"right\">-1</td><td align=\"left\">Upper</td><td align=\"right\">3</td></tr>")]
    [InlineData("<tr id=\"\"><td align=\"left\">x</td><td align=\"right\">99999999999999999999999999999999</td><td align=\"left\">Upper</td><td align=\"right\">3</td></tr>")]
    public void A_line_that_cannot_be_taken_apart_is_counted_and_the_rest_is_read(string line)
    {
        var list = Parse(Head + line + "\n" + Line("After it", "&nbsp;", "Upper", "1") + Foot);

        list.Unreadable.ShouldBe(1);
        list.Rows.ShouldHaveSingleItem().Text.ShouldBe("After it");
    }

    [Fact]
    public void A_long_text_is_cut_and_never_in_the_middle_of_a_character()
    {
        var limits = ContinuationListLimits.Default with { MaxTextLength = 4 };

        Parse(Head + Line("abc\U0001F987d", "&nbsp;", "Upper", "1") + Foot, limits).Rows.ShouldHaveSingleItem().Text.ShouldBe("abc");
    }

    [Fact]
    public void A_file_past_a_limit_is_refused_whole()
    {
        var html = Head + Line("a", "&nbsp;", "Upper", "1") + Line("b", "&nbsp;", "Upper", "1") + Foot;

        Parse(html, ContinuationListLimits.Default with { MaxRows = 1 }).ShouldSatisfyAllConditions(
            l => l.Code.ShouldBe(DataOutCodes.Data.DrawnTooLarge),
            l => l.Rows.ShouldBeEmpty());
        Parse(html, ContinuationListLimits.Default with { MaxBytes = 100 }).Code.ShouldBe(DataOutCodes.Data.DrawnTooLarge);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html><body><table><tr><th>Survey</th></tr></table></body></html>")]
    [InlineData("PK\u0003\u0004")]
    public void A_file_with_no_such_table_is_refused(string html) =>
        Parse(html).Code.ShouldBe(DataOutCodes.Data.DrawnUnreadable);

    [Fact]
    public void Markup_that_never_closes_is_read_in_a_moment()
    {
        var html = Head + Line(new string('<', 1) + string.Concat(Enumerable.Repeat("a<", 1_000_000)), "&nbsp;", "Upper", "1") + Foot;
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Parse(html).Rows.Count.ShouldBe(1);

        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5));
    }
}
