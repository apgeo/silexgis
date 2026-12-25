// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Data;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>
/// The reader of a repository's SQL export: what it keeps, and how it survives a file somebody
/// wrote to break it. Every export here is text written in the test, in the form the compiler
/// writes, with invented names.
/// </summary>
public class TherionSqlExportTests
{
    // The compiler's form: statements on lines, some led by a space, the root survey unnamed with
    // parent 0, a full name written child first, each survey with an empty centreline of its own.
    private const string Invented = """
        create table SURVEY (ID integer, PARENT_ID integer, NAME varchar(8), FULL_NAME varchar(14), TITLE varchar(29));
        create table STATION (ID integer, NAME varchar(4), SURVEY_ID integer, X real, Y real, Z real);
        insert into SURVEY values (1, 0, '', '', NULL);
         insert into CENTRELINE values (2, 1, NULL, NULL, NULL, 0.00, 0.00, 0.00);
         insert into SURVEY values (18, 1, 'invented', 'invented', 'Invented Cave; it''s a test');
         insert into CENTRELINE values (19, 18, NULL, NULL, NULL, 0.00, 0.00, 0.00);
         insert into SURVEY values (20, 18, 'upper', 'upper.invented', 'Upper gallery');
         insert into CENTRELINE values (22, 20, NULL, '2026-01-02', '2025-12-30', 15.50, 0.00, 0.00);
         insert into PERSON values (1, 'Ion', 'A.');
        insert into TOPO values (1, 22);
         insert into PERSON values (2, 'Maria', 'Ionescu');
        insert into TOPO values (2, 22);
         insert into EXPLO values (1, 22);
         insert into SHOT values (1, 1, 2, 22, 5.000, 90.00, 0.00, 5.000, 90.00, 0.00, 0.000, 0.00, 0.00);
        insert into CENTRELINE values (23, 20, 'second', '2026-01-02', NULL, 2.00, 0.00, 0.00);
         insert into TOPO values (2, 23);
        insert into STATION values (1, '0', 20, 412345.67, 5012345.89, 1234.56);
        insert into STATION_FLAG values(1, 'ent');
        """;

    private static SqlExportResult Read(string text, SqlExportLimits? limits = null, CancellationToken budget = default) =>
        TherionSqlExport.Parse(new MemoryStream(Encoding.UTF8.GetBytes(text)), limits ?? SqlExportLimits.Default, budget);

    private static SqlExport ReadWhole(string text)
    {
        var result = Read(text);
        result.Code.ShouldBeNull();
        return result.Export!;
    }

    [Fact]
    public void The_five_tables_are_read_and_the_ids_joined()
    {
        var export = ReadWhole(Invented);

        export.Surveys.Select(s => s.Path).ShouldBe(["invented", "invented.upper"]);
        export.Surveys.Single(s => s.Path == "invented").Title.ShouldBe("Invented Cave; it's a test");
        export.People.ShouldBe([new SqlPerson("Ion", "A."), new SqlPerson("Maria", "Ionescu")]);
        export.Sessions.Count.ShouldBe(2);
        var first = export.Sessions[0];
        first.SurveyPath.ShouldBe("invented.upper");
        first.SurveyTitle.ShouldBe("Upper gallery");
        first.TopoDate.ShouldBe(new DateOnly(2026, 1, 2));
        first.ExploDate.ShouldBe(new DateOnly(2025, 12, 30));
        first.LengthM.ShouldBe(15.50m);
        first.Topo.ShouldBe([0, 1]);
        first.Explo.ShouldBe([0]);
        export.Sessions[1].Title.ShouldBe("second");
        export.Sessions[1].Topo.ShouldBe([1]);
    }

    [Fact]
    public void A_project_with_no_named_survey_keeps_its_sessions_and_people_on_the_whole_project()
    {
        var export = ReadWhole("""
            insert into SURVEY values (1, 0, '', '', NULL);
            insert into CENTRELINE values (2, 1, NULL, NULL, NULL, 0.00, 0.00, 0.00);
            insert into CENTRELINE values (3, 1, NULL, '2026-01-02', NULL, 15.50, 0.00, 0.00);
            insert into PERSON values (1, 'Ion', 'A.');
            insert into TOPO values (1, 3);
            """);

        export.Surveys.ShouldBeEmpty("the root is no survey anybody named");
        var session = export.Sessions.ShouldHaveSingleItem();
        (session.SurveyPath, session.TopoDate, session.LengthM).ShouldBe(("", new DateOnly(2026, 1, 2), 15.50m));
        session.Topo.ShouldBe([0]);
        SurveySessionKeys.For(export).ShouldBe(["|2026-01-02|1"]);
    }

    [Fact]
    public void A_station_row_with_coordinates_leaves_no_trace_in_the_result()
    {
        var export = ReadWhole(Invented);

        var everything = string.Join("\n", export.Surveys.Select(s => s.ToString())
            .Concat(export.Sessions.Select(s => s.ToString()))
            .Concat(export.People.Select(p => p.ToString())));
        everything.ShouldNotContain("412345");
        everything.ShouldNotContain("5012345");
        everything.ShouldNotContain("1234.56");
        everything.Split([' ', ',', '{', '}', '=', '\n'], StringSplitOptions.RemoveEmptyEntries).ShouldNotContain("ent");
    }

    [Theory]
    [InlineData("insert into STATION values (7, 'x''; insert into PERSON values (9, ''Evil'', ''Person''); --', 20, 1.0, 2.0, 3.0);")]
    [InlineData("insert into SHOT values (9, 1, 2, 22, 'a;\ninsert into PERSON values (9, ''Evil'', ''Person'');\n', 1, 1, 1, 1, 1, 1, 1, 1);")]
    [InlineData("insert into STATION_FLAG values(1, '\n insert into PERSON values (9, ''Evil'', ''Person'');');")]
    [InlineData("insert into SHOT values (9, 1, 2, 22, 'a\n; insert into PERSON values (9, ''Evil'', ''Person''); --\n', 1, 1, 1, 1, 1, 1, 1, 1);")]
    public void A_string_that_holds_an_insert_adds_no_person(string hostile)
    {
        var export = ReadWhole(Invented + "\n" + hostile + "\n");

        export.People.Select(p => p.Given).ShouldNotContain("Evil");
        export.People.Count.ShouldBe(2);
    }

    [Fact]
    public void A_semicolon_and_a_line_break_inside_a_quoted_title_stay_in_the_title()
    {
        var export = ReadWhole("""
            insert into SURVEY values (1, 0, '', '', NULL);
            insert into SURVEY values (2, 1, 'a', 'a', 'One; two
            three');
            """);

        export.Surveys.Single().Title.ShouldBe("One; two\nthree".Replace("\n", "", StringComparison.Ordinal));
    }

    [Fact]
    public void Doubled_quotes_and_null_are_read_as_text_and_nothing()
    {
        var export = ReadWhole("""
            insert into SURVEY values (1, 0, '', '', NULL);
            insert into SURVEY values (2, 1, 'a', 'a', 'it''s ''here''');
            insert into PERSON values (1, NULL, 'Ionescu');
            """);

        export.Surveys.Single().Title.ShouldBe("it's 'here'");
        export.People.Single().ShouldBe(new SqlPerson(null, "Ionescu"));
    }

    [Theory]
    [InlineData("insert into SURVEY values (1, 0, '', '', 'not closed);")]
    [InlineData("insert into SURVEY values (1, 0, '', '');")]
    [InlineData("insert into SURVEY values (1, 0, '', '', NULL, 7);")]
    [InlineData("insert into PERSON values ('one', 'Ion', 'A.');")]
    [InlineData("insert into TOPO values (1);")]
    [InlineData("insert into CENTRELINE values (2, 1, NULL, NULL, NULL, 'long', 0, 0);")]
    [InlineData("insert into PERSON values (1, 'Ion', 'A.') junk;")]
    public void A_malformed_row_refuses_the_whole_file(string bad)
    {
        var result = Read("insert into PERSON values (5, 'Maria', 'Ionescu');\n" + bad);

        result.Export.ShouldBeNull();
        result.Code.ShouldBe(DataOutCodes.Data.ExportUnreadable);
    }

    [Fact]
    public void Invalid_utf8_refuses_the_file()
    {
        var bytes = Encoding.UTF8.GetBytes("insert into PERSON values (1, 'Ion', 'A.');\n")
            .Concat(new byte[] { 0xC3, 0x28 })
            .ToArray();

        TherionSqlExport.Parse(new MemoryStream(bytes), SqlExportLimits.Default, default).Code.ShouldBe(DataOutCodes.Data.ExportUnreadable);
    }

    [Theory]
    [InlineData("insert into PERSON values (1, 'I\0on', 'A.');")]
    [InlineData("insert into STATION values (1, '\0', 20, 1, 2, 3);")]
    [InlineData("\0")]
    public void A_nul_character_anywhere_refuses_the_file(string text) =>
        Read("insert into PERSON values (5, 'Maria', 'Ionescu');\n" + text).Code.ShouldBe(DataOutCodes.Data.ExportUnreadable);

    [Fact]
    public void A_kept_value_longer_than_the_limit_refuses_the_file_and_a_dropped_one_does_not()
    {
        var long1001 = new string('x', 1001);

        Read($"insert into SURVEY values (1, 0, '', '', NULL);\ninsert into SURVEY values (2, 1, 'a', 'a', '{long1001}');")
            .Code.ShouldBe(DataOutCodes.Data.ExportUnreadable);
        Read($"insert into PERSON values (1, 'Ion', 'A.');\ninsert into STATION values (1, '{long1001}', 20, 1, 2, 3);")
            .Code.ShouldBeNull();
    }

    [Theory]
    [InlineData("insert into SURVEY values (2, 1, 'a', 'a', '{0}');", DataOutCodes.Data.ExportUnreadable)]
    [InlineData("insert into STATION values (1, '{0}', 20, 1, 2, 3);", null)]
    [InlineData("insert into SURVEY values (2, 1, 'a', 'a', {1});", DataOutCodes.Data.ExportUnreadable)]
    [InlineData("insert into STATION values (1, 'a', 20, {1}, 2, 3);", null)]
    [InlineData("create table {2} (ID integer);", null)]
    public void A_value_of_many_megabytes_is_judged_without_being_held(string statement, string? code)
    {
        // Sixteen mebibytes of one string, number or word: read through as the value it is, and
        // judged against the limit while it is read, so the reader never builds it.
        const int length = 16 * 1024 * 1024;
        var text = "insert into SURVEY values (1, 0, '', '', NULL);\n"
            + string.Format(System.Globalization.CultureInfo.InvariantCulture, statement, new string('x', length), new string('7', length), new string('w', length));
        var bytes = Encoding.UTF8.GetBytes(text);
        using var stream = new MemoryStream(bytes);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = TherionSqlExport.Parse(stream, SqlExportLimits.Default, CancellationToken.None);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        result.Code.ShouldBe(code);
        allocated.ShouldBeLessThan(2L * 1024 * 1024, "the reader's own buffers and nothing the size of the value");
    }

    [Fact]
    public void A_parent_that_names_no_survey_refuses_the_file()
    {
        Read("insert into SURVEY values (1, 0, '', '', NULL);\ninsert into SURVEY values (2, 99, 'a', 'a', NULL);")
            .Code.ShouldBe(DataOutCodes.Data.ExportUnreadable);
    }

    [Theory]
    [InlineData("SURVEY", "insert into SURVEY values (1, 0, '', '', NULL);\ninsert into SURVEY values (1, 0, 'b', 'b', NULL);")]
    [InlineData("PERSON", "insert into PERSON values (1, 'Ion', 'A.');\ninsert into PERSON values (1, 'Maria', 'B.');")]
    [InlineData("CENTRELINE", "insert into SURVEY values (1, 0, '', '', NULL);\ninsert into CENTRELINE values (2, 1, NULL, NULL, NULL, 1, 0, 0);\ninsert into CENTRELINE values (2, 1, NULL, NULL, NULL, 1, 0, 0);")]
    public void A_repeated_id_refuses_the_file(string table, string text)
    {
        table.ShouldNotBeEmpty();
        Read(text).Code.ShouldBe(DataOutCodes.Data.ExportUnreadable);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_cycle_of_two_surveys_is_refused_in_bounded_time()
    {
        var result = await Task.Run(() => Read(
            "insert into SURVEY values (1, 2, 'a', 'a', NULL);\ninsert into SURVEY values (2, 1, 'b', 'b', NULL);",
            budget: TestContext.Current.CancellationToken));

        result.Code.ShouldBe(DataOutCodes.Data.ExportUnreadable);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_cycle_of_two_hundred_surveys_is_refused_in_bounded_time()
    {
        var text = new StringBuilder();
        for (var i = 1; i <= 200; i++)
        {
            text.Append("insert into SURVEY values (").Append(i).Append(", ").Append(i == 200 ? 1 : i + 1).Append(", 's").Append(i).Append("', 'x', NULL);\n");
        }

        var result = await Task.Run(() => Read(text.ToString(), budget: TestContext.Current.CancellationToken));

        result.Code.ShouldBe(DataOutCodes.Data.ExportUnreadable);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_tree_deeper_than_sixty_four_is_refused_and_one_as_deep_is_read()
    {
        static string Chain(int depth)
        {
            var text = new StringBuilder("insert into SURVEY values (1, 0, 's1', 'x', NULL);\n");
            for (var i = 2; i <= depth; i++)
            {
                text.Append("insert into SURVEY values (").Append(i).Append(", ").Append(i - 1).Append(", 's").Append(i).Append("', 'x', NULL);\n");
            }

            return text.ToString();
        }

        var ct = TestContext.Current.CancellationToken;
        (await Task.Run(() => Read(Chain(65), budget: ct))).Code.ShouldBe(DataOutCodes.Data.ExportUnreadable);
        (await Task.Run(() => Read(Chain(64), budget: ct))).Code.ShouldBeNull();
    }

    [Theory]
    [InlineData("surveys")]
    [InlineData("centrelines")]
    [InlineData("people")]
    [InlineData("team")]
    public void Each_row_limit_refuses_a_file_past_it(string limit)
    {
        var limits = limit switch
        {
            "surveys" => SqlExportLimits.Default with { MaxSurveys = 2 },
            "centrelines" => SqlExportLimits.Default with { MaxCentrelines = 1 },
            "people" => SqlExportLimits.Default with { MaxPeople = 1 },
            _ => SqlExportLimits.Default with { MaxTeamRows = 2 },
        };

        Read(Invented, limits).Code.ShouldBe(DataOutCodes.Data.ExportTooLarge);
    }

    [Fact]
    public void The_file_limit_refuses_a_file_past_it()
    {
        Read(Invented, SqlExportLimits.Default with { MaxBytes = 100 }).Code.ShouldBe(DataOutCodes.Data.ExportTooLarge);
        Read(Invented, SqlExportLimits.Default with { MaxBytes = Encoding.UTF8.GetByteCount(Invented) }).Code.ShouldBeNull();
    }

    [Fact(Timeout = 10_000)]
    public async Task The_budget_cancelled_in_the_middle_refuses_the_file_as_too_slow()
    {
        using var budget = new CancellationTokenSource();
        var stream = new SlowStream(Encoding.UTF8.GetBytes(Invented + string.Concat(Enumerable.Repeat(
            "insert into STATION values (1, 'x', 20, 1.0, 2.0, 3.0);\n", 20_000))), afterBytes: 50_000, budget);

        var result = await Task.Run(() => TherionSqlExport.Parse(stream, SqlExportLimits.Default, budget.Token), TestContext.Current.CancellationToken);

        result.Code.ShouldBe(DataOutCodes.Data.ExportTooSlow);
    }

    [Fact]
    public void Control_characters_and_bidirectional_overrides_are_stripped_from_a_kept_name()
    {
        var export = ReadWhole("insert into PERSON values (1, 'Io‮n\u0007', '​A.⁦');");

        export.People.Single().ShouldBe(new SqlPerson("Ion", "A."));
    }

    [Theory]
    [InlineData("create table SURVEY (ID integer);\ninsert into STATION values (1, 'x', 20, 1, 2, 3);")]
    [InlineData("")]
    public void A_file_with_none_of_the_five_tables_is_empty(string text) =>
        Read(text).Code.ShouldBe(DataOutCodes.Data.ExportEmpty);

    [Fact]
    public void The_tree_is_walked_root_first_whatever_the_full_name_says()
    {
        var export = ReadWhole("""
            insert into SURVEY values (1, 0, '', '', NULL);
            insert into SURVEY values (2, 1, 'cave', 'completely.wrong', NULL);
            insert into SURVEY values (3, 2, 'deep', 'also@wrong', NULL);
            insert into CENTRELINE values (4, 3, NULL, '2026-02-03', NULL, 3.00, 0, 0);
            """);

        export.Sessions.Single().SurveyPath.ShouldBe("cave.deep");
    }

    [Fact]
    public void The_exports_own_numbers_are_not_in_the_result()
    {
        var export = ReadWhole("""
            insert into SURVEY values (90001, 0, '', '', NULL);
            insert into SURVEY values (90002, 90001, 'cave', 'cave', NULL);
            insert into CENTRELINE values (90003, 90002, NULL, NULL, NULL, 3.00, 0, 0);
            insert into PERSON values (90004, 'Ion', 'A.');
            insert into TOPO values (90004, 90003);
            """);

        var text = string.Join("\n", export.Sessions.Select(s => s + string.Join(",", s.Topo)).Concat(export.People.Select(p => p.ToString())));
        text.ShouldNotContain("9000");
        export.Sessions.Single().Topo.ShouldBe([0]);
    }

    [Fact]
    public void A_date_that_is_not_a_calendar_date_and_an_absurd_length_are_kept_as_nothing()
    {
        var export = ReadWhole("""
            insert into SURVEY values (1, 0, '', '', NULL);
            insert into SURVEY values (2, 1, 'cave', 'cave', NULL);
            insert into CENTRELINE values (3, 2, NULL, '2026-13-40', 'soon', -4.00, 99999999.00, 0);
            insert into PERSON values (4, 'Ion', 'A.');
            insert into TOPO values (4, 3);
            """);

        var session = export.Sessions.Single();
        session.TopoDate.ShouldBeNull();
        session.ExploDate.ShouldBeNull();
        session.LengthM.ShouldBeNull();
        session.SurfaceLengthM.ShouldBeNull();
    }

    /// <summary>A stream that cancels the budget once a number of bytes have been read, as a reading past its time would.</summary>
    private sealed class SlowStream(byte[] bytes, int afterBytes, CancellationTokenSource budget) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position >= afterBytes)
            {
                budget.Cancel();
            }

            return base.Read(buffer, offset, Math.Min(count, 4096));
        }
    }
}
