// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Infrastructure.Pipelines.Steps;

namespace SilexGis.Api.Tests;

/// <summary>The table of a survey's closed loops, written from a log whose names anybody may have chosen.</summary>
/// <remarks>Every log and station here is invented.</remarks>
public sealed class PipelineExtraStepTests
{
    private static string Log(params string[] loops) =>
        "therion 6.3.4 (2025-04-08)\n##### loop errors #####\nREL-ERR ABS-ERR TOTAL-L STS X-ERROR Y-ERROR Z-ERROR STATIONS\n"
        + string.Concat(loops.Select(l => l + "\n")) + "##### end of loop errors #####\n";

    private static string[] Rows(string log) =>
        [.. SurveyLoopsStep.Table("main", log).ShouldNotBeNull().Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Skip(1)];

    [Fact]
    public void The_worst_loop_is_first()
    {
        var rows = Rows(Log("  1.00%  0.1m  10.0m  3  0.1m  0.0m  0.0m [1@a - 2@a]", "  9.00%  0.9m  10.0m  3  0.9m  0.0m  0.0m [5@a - 6@a]"));

        rows.Select(r => r.Split(',')[^1]).ShouldBe(["\"5@a - 6@a\"", "\"1@a - 2@a\""]);
    }

    [Theory]
    [InlineData("=HYPERLINK(1)", "\"'=HYPERLINK(1)\"")]
    [InlineData("+1", "\"'+1\"")]
    [InlineData("-1", "\"'-1\"")]
    [InlineData("@a", "\"'@a\"")]
    [InlineData("a\"b", "\"a\"\"b\"")]
    public void A_station_named_as_a_formula_is_written_as_text(string station, string field)
    {
        Rows(Log($"  1.00%  0.1m  10.0m  3  0.1m  0.0m  0.0m [{station}]")).ShouldHaveSingleItem().ShouldEndWith("," + field);
    }

    [Fact]
    public void A_survey_of_no_loops_has_a_table_of_none_and_what_is_no_log_has_no_table()
    {
        SurveyLoopsStep.Table("main", Log()).ShouldBe(SurveyLoopsStep.Header + "\r\n");
        SurveyLoopsStep.Table("main", "not a log").ShouldBeNull();
    }
}
