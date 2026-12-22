// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Shouldly;
using SilexGis.Domain.Pipelines.Data;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>The key a survey session keeps between exports: stable over the export's numbers and order, decided by what a session holds.</summary>
public class SurveySessionKeysTests
{
    private static SqlExport Read(string text)
    {
        var result = TherionSqlExport.Parse(new MemoryStream(Encoding.UTF8.GetBytes(text)), SqlExportLimits.Default, default);
        result.Code.ShouldBeNull();
        return result.Export!;
    }

    // Two sessions of one survey on one day, a third on another day, ids and order as one export wrote them.
    private const string First = """
        insert into SURVEY values (1, 0, '', '', NULL);
        insert into SURVEY values (2, 1, 'cave', 'cave', NULL);
        insert into CENTRELINE values (10, 2, 'b', '2026-01-02', NULL, 8.00, 0, 0);
        insert into CENTRELINE values (11, 2, 'a', '2026-01-02', NULL, 3.00, 0, 0);
        insert into CENTRELINE values (12, 2, NULL, '2026-01-05', NULL, 5.00, 0, 0);
        insert into PERSON values (1, 'Ion', 'A.');
        insert into TOPO values (1, 10);
        """;

    // The same survey re-exported: other ids, and every table's statements in another order.
    private const string Again = """
        insert into PERSON values (77, 'Ion', 'A.');
        insert into CENTRELINE values (52, 31, NULL, '2026-01-05', NULL, 5.00, 0, 0);
        insert into TOPO values (77, 50);
        insert into CENTRELINE values (51, 31, 'a', '2026-01-02', NULL, 3.00, 0, 0);
        insert into SURVEY values (31, 30, 'cave', 'cave', NULL);
        insert into CENTRELINE values (50, 31, 'b', '2026-01-02', NULL, 8.00, 0, 0);
        insert into SURVEY values (30, 0, '', '', NULL);
        """;

    private static Dictionary<string, string?> ByTitle(SqlExport export)
    {
        var keys = SurveySessionKeys.For(export);
        return export.Sessions.Select((s, i) => (s.Title ?? "-", keys[i])).ToDictionary(p => p.Item1, p => (string?)p.Item2);
    }

    [Fact]
    public void A_key_is_stable_across_a_re_export_with_other_ids_and_another_statement_order()
    {
        ByTitle(Read(Again)).ShouldBe(ByTitle(Read(First)), ignoreOrder: true);
    }

    [Fact]
    public void A_key_holds_the_path_the_date_and_the_place()
    {
        var keys = ByTitle(Read(First));

        keys["a"].ShouldBe("cave|2026-01-02|1");
        keys["b"].ShouldBe("cave|2026-01-02|2");
        keys["-"].ShouldBe("cave|2026-01-05|1");
        SurveySessionKeys.Of("cave.deep", null, 1).ShouldBe("cave.deep|undated|1");
    }

    [Fact]
    public void A_key_changes_with_the_surveys_path_and_the_date()
    {
        SurveySessionKeys.Of("cave", new DateOnly(2026, 1, 2), 1).ShouldNotBe(SurveySessionKeys.Of("cave.upper", new DateOnly(2026, 1, 2), 1));
        SurveySessionKeys.Of("cave", new DateOnly(2026, 1, 2), 1).ShouldNotBe(SurveySessionKeys.Of("cave", new DateOnly(2026, 1, 3), 1));
    }

    [Fact]
    public void Two_sessions_of_one_survey_and_day_are_ordered_by_length_then_title_then_team_and_never_by_the_files_order()
    {
        const string Sessions = """
            insert into SURVEY values (1, 0, '', '', NULL);
            insert into SURVEY values (2, 1, 'cave', 'cave', NULL);
            insert into PERSON values (1, 'Ion', 'A.');
            insert into PERSON values (2, 'Maria', 'B.');
            {0}
            """;
        string[] rows =
        [
            "insert into CENTRELINE values (10, 2, 'z', '2026-01-02', NULL, 2.00, 0, 0);",
            "insert into CENTRELINE values (11, 2, 'b', '2026-01-02', NULL, 5.00, 0, 0);",
            "insert into CENTRELINE values (12, 2, 'a', '2026-01-02', NULL, 5.00, 0, 0);\ninsert into TOPO values (2, 12);",
            "insert into CENTRELINE values (13, 2, 'a', '2026-01-02', NULL, 5.00, 0, 0);\ninsert into TOPO values (1, 13);",
        ];

        var forwards = Read(string.Format(System.Globalization.CultureInfo.InvariantCulture, Sessions, string.Join("\n", rows)));
        var backwards = Read(string.Format(System.Globalization.CultureInfo.InvariantCulture, Sessions, string.Join("\n", rows.Reverse())));

        static Dictionary<string, string> Keys(SqlExport export)
        {
            var keys = SurveySessionKeys.For(export);
            return export.Sessions.Select((s, i) => ($"{s.Title}/{s.Topo.Count}/{(s.Topo.Count > 0 ? s.Topo[0] : -1)}", keys[i]))
                .ToDictionary(p => p.Item1, p => p.Item2);
        }

        var keys = Keys(forwards);
        keys["z/0/-1"].ShouldEndWith("|1");  // shortest
        keys["a/1/0"].ShouldEndWith("|2");   // same length and title as the next, Ion before Maria
        keys["a/1/1"].ShouldEndWith("|3");
        keys["b/0/-1"].ShouldEndWith("|4");  // same length, later title
        Keys(backwards).ShouldBe(keys, ignoreOrder: true);
    }

    [Fact]
    public void Two_sessions_equal_in_all_three_are_one_key()
    {
        var export = Read("""
            insert into SURVEY values (1, 0, '', '', NULL);
            insert into SURVEY values (2, 1, 'cave', 'cave', NULL);
            insert into CENTRELINE values (10, 2, 'a', '2026-01-02', NULL, 5.00, 0, 0);
            insert into CENTRELINE values (11, 2, 'a', '2026-01-02', NULL, 5.00, 0, 0);
            """);

        SurveySessionKeys.For(export).Distinct().Count().ShouldBe(1);
    }
}
