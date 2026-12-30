// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Pipelines.Joins;
using Therion.Syntax;

namespace SilexGis.Api.Tests;

/// <summary>
/// The lines a join writes into a project, and everything a check finds in its way, on two small
/// invented surveys: no database and no compiler, only files in and files out.
/// </summary>
public sealed class PipelineJoinCheckerTests : IDisposable
{
    private readonly string root = JoinSurveys.Folder();

    public void Dispose() => Directory.Delete(root, recursive: true);

    private JoinCheckResult Check(
        JoinRequest request, Dictionary<string, string>? project = null, JoinUploadFiles? survey = null, bool caveProtected = false, string entry = "thconfig") =>
        Check(request, JoinSurveys.Tree(project ?? JoinSurveys.Project()), survey, caveProtected, entry);

    private JoinCheckResult Check(JoinRequest request, JoinTree project, JoinUploadFiles? survey = null, bool caveProtected = false, string entry = "thconfig")
    {
        JoinRequestRules.Problems(request).ShouldBeEmpty();
        return JoinChecker.Check(
            new JoinCheckInput(3, request, survey ?? JoinSurveys.Survey(), project, entry, root, caveProtected), JoinLimits.Default, CancellationToken.None);
    }

    private static string[] Codes(JoinCheckResult result) => [.. result.Check.Findings.Select(f => f.Code)];

    private static string TextOf(JoinCheckResult result, string path) =>
        Encoding.UTF8.GetString(result.Files.Single(f => f.Path == path).After);

    /// <summary>The lines a changed file has more than it had, without what is around them.</summary>
    private static string[] AddedTo(JoinCheckResult result, string path)
    {
        var file = result.Files.Single(f => f.Path == path);
        var before = Encoding.UTF8.GetString(file.Before!).Split('\n').ToList();
        return [.. Encoding.UTF8.GetString(file.After).Split('\n').Where(l => !before.Remove(l)).Select(l => l.Trim('\r'))];
    }

    private static JoinRequest Tied(params string[] theirs) => new(Ties: [.. theirs.Select(t => JoinSurveys.Equate(JoinSurveys.Ours("0@branch"), JoinSurveys.Theirs(t)))]);

    [Fact]
    public void One_station_tied_brings_the_survey_in_beside_the_stations_survey_and_ties_it()
    {
        var result = Check(JoinSurveys.Request());

        result.Check.Stopped.ShouldBeFalse(string.Join(", ", result.Check.Findings));
        result.Check.Revision.ShouldBe(3);
        result.Files.Select(f => f.Path).ShouldBe(["caves/branch-1p.th2", "caves/branch.th", "caves/system.th"]);
        AddedTo(result, "caves/system.th").Select(l => l.Trim()).ShouldBe(["input branch.th", "equate 0@branch 4@north"], ignoreOrder: true);
        result.Check.Choices!.Place.ShouldBe(new JoinPlace("caves/system.th", "system"));
        result.Check.Choices.Folder.ShouldBe("caves");
        result.Check.Choices.OwnFixes.ShouldBe(JoinRequest.OwnFixesComment);
        result.Check.Choices.TiePlaces.ShouldBe([new JoinPlace("caves/system.th", "system")]);
        result.Check.Files.Select(f => (f.Path, f.New)).ShouldBe([("caves/branch-1p.th2", true), ("caves/branch.th", true), ("caves/system.th", false)]);

        // Read back by the library's own reader, the two are one survey.
        var joined = JoinSide.Read(JoinSurveys.Tree(JoinSurveys.Project()).With(result.Files.ToDictionary(f => f.Path, f => f.After)), "thconfig", root, JoinLimits.Default, default);
        joined.Stations.Keys.ShouldContain("0@branch.system");
        joined.Snapshot.Equates.ShouldContain(e => e.Stations.Contains("0@branch.system") && e.Stations.Contains("4@north.system"));
    }

    [Fact]
    public void Inside_the_stations_survey_is_only_where_it_is_asked_for()
    {
        var result = Check(JoinSurveys.Request() with { Nest = true });

        result.Check.Stopped.ShouldBeFalse(string.Join(", ", result.Check.Findings));
        result.Check.Choices!.Place.ShouldBe(new JoinPlace("caves/north.th", "north.system"));
        AddedTo(result, "caves/north.th").Select(l => l.Trim()).ShouldBe(["input branch.th", "equate 0@branch 4"], ignoreOrder: true);
    }

    [Fact]
    public void The_copys_drawing_and_map_are_live_and_its_own_position_is_a_comment()
    {
        var copy = TextOf(Check(JoinSurveys.Request()), "caves/branch.th").Split('\n').Select(l => l.Trim()).ToList();

        copy.ShouldContain("input \"branch-1p.th2\"");
        copy.ShouldContain("map branch-plan -projection plan");
        copy.ShouldNotContain("fix 0 24.713596 46.291847 500");
        copy.ShouldContain(l => l.StartsWith('#') && l.Contains("fix 0 24.713596", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_drawings_neither_they_nor_a_line_that_reads_them_come_along()
    {
        var result = Check(JoinSurveys.Request() with { Sketches = false });

        result.Files.Select(f => f.Path).ShouldBe(["caves/branch.th", "caves/system.th"]);
        TextOf(result, "caves/branch.th").Split('\n').Select(l => l.Trim()).ShouldNotContain(l => l.StartsWith("input", StringComparison.Ordinal) || l.StartsWith("map", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("\n", "    fix 0 24.0 \\\n46.0 \\\n  500\n")]
    [InlineData("\r\n", "    fix 0 24.0 \\\n46.0 \\\n  500\n")]
    [InlineData("\n", "    FIX 0 \\\n    24.0 46.0 500\n")]
    [InlineData("\r\n", "    Fix \\\n0 24.0 46.0 500\n")]
    [InlineData("\n", "    cs long-lat\n    fix 0 24.0 46.0 500 # the entrance\n    fix 1 \\\n24.1 46.1 501\n")]
    [InlineData("\n", "    cs lat-long\n    fix 0 46:24.5 24:46.5 500\n")]
    [InlineData("\r\n", "    cs lat-long\n    fix 0 46:46.5 \\\n24:24.5 500\n")]
    [InlineData("\n", "    # fix 0 46:24.5 24:46.5 500\n    fix 1 24.1 46.1 501\n")]
    [InlineData("\n", "    # Fix 0 24.1 \\\n    # 46.1 \\\n    # 501\n")]
    public void No_part_of_a_position_written_over_several_lines_is_left_live(string lineEnd, string fix)
    {
        var text = JoinSurveys.New.Replace("    fix 0 24.713596 46.291847 500\n", fix, StringComparison.Ordinal).Replace("\n", lineEnd, StringComparison.Ordinal);
        foreach (var ownFixes in new[] { JoinRequest.OwnFixesComment, JoinRequest.OwnFixesRemove })
        {
            var result = Check(JoinSurveys.Request() with { OwnFixes = ownFixes }, survey: JoinSurveys.Survey(text));

            result.Check.Stopped.ShouldBeFalse(string.Join(", ", result.Check.Findings));
            var copy = TextOf(result, "caves/branch.th");
            copy.Count(c => c == '\n').ShouldBe(lineEnd == "\r\n" ? copy.Split("\r\n").Length - 1 : copy.Count(c => c == '\n'));
            foreach (var line in copy.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')))
            {
                line.ShouldNotContain("24.");
                line.ShouldNotContain("46.");
                line.ShouldNotStartWith("fix", Case.Insensitive);
                line.ShouldNotBe("500");
            }

            copy.Contains("24.", StringComparison.Ordinal).ShouldBe(ownFixes == JoinRequest.OwnFixesComment);
            copy.Contains("46.", StringComparison.Ordinal).ShouldBe(ownFixes == JoinRequest.OwnFixesComment);
            result.Check.PositionInFiles.ShouldBe(ownFixes == JoinRequest.OwnFixesComment);
            Codes(result).ShouldBe(ownFixes == JoinRequest.OwnFixesComment ? [JoinCodes.PositionInFiles] : []);
        }
    }

    [Fact]
    public void A_station_whose_name_grows_too_long_by_the_join_is_a_finding_of_the_check()
    {
        var name = new string('b', JoinRequestRules.MaxNameLength - 5);
        var survey = JoinSurveys.Survey(JoinSurveys.New.Replace("survey branch", "survey " + name, StringComparison.Ordinal));
        var result = Check(new JoinRequest(Ties: [JoinSurveys.Equate(JoinSurveys.Ours("0@" + name), JoinSurveys.Theirs("4@north.system"))]), survey: survey);

        Codes(result).ShouldContain(JoinCodes.NameTooLong);
        result.Files.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(" # so \\")]
    [InlineData(" \\\u00e9")]
    public void Nothing_is_written_where_the_line_above_would_take_it_with_it(string end)
    {
        // The survey's own lines, one of which the compiler would not read.
        var own = Check(JoinSurveys.Request(), survey: JoinSurveys.Survey(JoinSurveys.New.Replace("    0 1 5.20", "    # the first \\\n    0 1 5.20", StringComparison.Ordinal)));
        Codes(own).ShouldContain(JoinCodes.FileBroken);
        own.Files.ShouldBeEmpty();

        // The project's: a comment of that kind after each of its lines in turn, or a backslash with an
        // accented letter behind it, which the compiler does not count. Where the join's own
        // lines come below it, it is refused; elsewhere what was so before stays so.
        var lines = JoinSurveys.System.Split('\n');
        var refused = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var files = JoinSurveys.Project();
            files["caves/system.th"] = string.Join('\n', lines.Select((l, at) => at == i ? l + end : l));
            var result = Check(JoinSurveys.Request(), project: files);
            refused += Codes(result).Contains(JoinCodes.FileBroken) ? 1 : 0;
            foreach (var file in result.Files.Where(f => f.Before is not null))
            {
                TherionCompileCopy.SwallowedLines(Encoding.UTF8.GetString(file.After))
                    .ShouldNotContain(l => l.Contains("branch", StringComparison.Ordinal), $"line {i}");
            }
        }

        refused.ShouldBeInRange(1, lines.Length - 1);
    }

    [Fact]
    public void A_protected_caves_position_is_taken_out_and_said_to_be_there_when_it_stays()
    {
        var chosen = Check(JoinSurveys.Request(), caveProtected: true);
        chosen.Check.Choices!.OwnFixes.ShouldBe(JoinRequest.OwnFixesRemove);
        TextOf(chosen, "caves/branch.th").ShouldNotContain("24.713596");
        Codes(chosen).ShouldContain(JoinCodes.PositionInFiles);

        // Left as a comment it is as readable as live: said for any cave.
        var commented = Check(JoinSurveys.Request() with { OwnFixes = JoinRequest.OwnFixesComment });
        commented.Check.PositionInFiles.ShouldBeTrue();
        var removed = Check(JoinSurveys.Request() with { OwnFixes = JoinRequest.OwnFixesRemove });
        removed.Check.PositionInFiles.ShouldBeFalse();
        Codes(removed).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("    # fix 0 [24 42 48.9] [46 17 30.6] 500\n", "42 48.9")]
    [InlineData("    comment\n      fix 0 24.713596 \\\n        46.291847 500\n    endcomment\n", "46.291847")]
    [InlineData("    date 2026.10.25\r    # fix 0 24.713596 46.291847 500\n", "24.713596")]
    public void A_position_only_a_person_would_find_is_said_to_be_there_and_goes_with_the_others(string line, string position)
    {
        var text = JoinSurveys.New.Replace("    fix 0 24.713596 46.291847 500\n", line, StringComparison.Ordinal);

        var kept = Check(JoinSurveys.Request() with { OwnFixes = JoinRequest.OwnFixesComment }, survey: JoinSurveys.Survey(text));
        kept.Check.PositionInFiles.ShouldBeTrue(string.Join(", ", kept.Check.Findings));
        TextOf(kept, "caves/branch.th").ShouldContain(position);

        var removed = Check(JoinSurveys.Request() with { OwnFixes = JoinRequest.OwnFixesRemove }, survey: JoinSurveys.Survey(text));
        removed.Check.PositionInFiles.ShouldBeFalse();
        Codes(removed).ShouldBeEmpty();
        var copy = TextOf(removed, "caves/branch.th");
        copy.ShouldNotContain(position);

        // Nothing goes with it: every other line is there, and none has run into the next.
        copy.Split('\n').Count(l => l.Trim() == "date 2026.10.25").ShouldBe(line.Contains("date", StringComparison.Ordinal) ? 2 : 1);
        copy.ShouldContain("\n    data normal from to length compass clino\n    0 1 5.20 30.0 -10.0\n");
    }

    [Fact]
    public void A_line_the_compiler_would_take_for_words_of_another_stops_the_join()
    {
        var own = Check(JoinSurveys.Request(), survey: JoinSurveys.Survey(JoinSurveys.New.Replace("    0 1 5.20 30.0 -10.0\n", "    0 1 5.20 30.0 -10.0\r", StringComparison.Ordinal)));
        Codes(own).ShouldContain(JoinCodes.FileBroken);
        own.Files.ShouldBeEmpty();
    }

    [Fact]
    public void A_position_given_to_a_station_places_the_survey_without_joining_it_and_says_so()
    {
        var fix = new JoinTie(JoinTie.Fix, Station: JoinSurveys.Ours("0@branch"), Cs: "UTM34N", X: "500100.5", Y: "5100100", Z: "812");
        var result = Check(new JoinRequest(Ties: [fix]));

        result.Check.Stopped.ShouldBeFalse(string.Join(", ", result.Check.Findings));
        Codes(result).ShouldBe([JoinCodes.PlacedOnly, JoinCodes.PositionInFiles], ignoreOrder: true);
        TextOf(result, "caves/system.th").ShouldContain(
            "\n  input branch.th\n  centreline\n    cs UTM34N\n    fix 0@branch 500100.5 5100100 812\n  endcentreline\n");

        var both = Check(new JoinRequest(Ties: [fix, .. JoinSurveys.Request().Ties!]));
        both.Check.Stopped.ShouldBeFalse(string.Join(", ", both.Check.Findings));
        Codes(both).ShouldContain(JoinCodes.TwoControls);

        // No finding quotes a number of it.
        both.Check.Findings.ShouldAllBe(f => !(f.Name + f.File + f.Field).Contains("500100", StringComparison.Ordinal));
    }

    [Fact]
    public void Two_ties_in_different_caves_are_each_written_and_the_place_is_the_first_ones()
    {
        var request = new JoinRequest(Ties:
        [
            JoinSurveys.Equate(JoinSurveys.Ours("0@branch"), JoinSurveys.Theirs("4@north.system")),
            JoinSurveys.Equate(JoinSurveys.Ours("2@branch"), JoinSurveys.Theirs("2@south.system")),
        ]);

        var result = Check(request);

        result.Check.Stopped.ShouldBeFalse(string.Join(", ", result.Check.Findings));
        AddedTo(result, "caves/system.th").Select(l => l.Trim()).ShouldBe(["input branch.th", "equate 0@branch 4@north", "equate 2@branch 2@south"], ignoreOrder: true);
    }

    [Fact]
    public void Three_names_of_one_point_are_one_line()
    {
        var result = Check(new JoinRequest(Ties:
            [JoinSurveys.Equate(JoinSurveys.Ours("0@branch"), JoinSurveys.Theirs("4@north.system"), JoinSurveys.Theirs("2@south.system"))]));

        result.Check.Stopped.ShouldBeFalse(string.Join(", ", result.Check.Findings));
        AddedTo(result, "caves/system.th").Count(l => l.Contains("equate", StringComparison.Ordinal)).ShouldBe(1);
    }

    [Fact]
    public void A_station_that_is_not_there_is_not_taken_for_another_with_the_same_last_part()
    {
        // 2@south.system is there; 2@west.system is not, though its last part is found three times.
        var result = Check(Tied("2@west.system"));

        result.Check.Stopped.ShouldBeTrue();
        result.Files.ShouldBeEmpty();
        result.Check.Files.ShouldBeEmpty();
        result.Check.Findings.ShouldContain(f => f.Code == JoinCodes.StationUnknown && f.Field == "ties[0]" && f.Name == "2@west.system");
    }

    [Fact]
    public void A_place_given_is_where_the_survey_is_read_from_and_the_tie_goes_higher_when_it_must()
    {
        var result = Check(new JoinRequest(
            Place: new JoinPlace("caves/south.th", "south.system"), Ties: [JoinSurveys.Equate(JoinSurveys.Ours("0@branch"), JoinSurveys.Theirs("4@north.system"))]));

        result.Check.Stopped.ShouldBeFalse(string.Join(", ", result.Check.Findings));
        AddedTo(result, "caves/south.th").Select(l => l.Trim()).ShouldBe(["input branch.th"]);
        AddedTo(result, "caves/system.th").Select(l => l.Trim()).ShouldBe(["equate 0@branch.south 4@north"]);
        result.Check.Choices!.TiePlaces.ShouldBe([new JoinPlace("caves/system.th", "system")]);

        Codes(Check(JoinSurveys.Request() with { Place = new JoinPlace("caves/south.th", "west.system") })).ShouldContain(JoinCodes.PlaceGone);
        Codes(Check(JoinSurveys.Request() with { Place = new JoinPlace("caves/none.th", "") })).ShouldContain(JoinCodes.PlaceGone);
    }

    [Fact]
    public void The_places_offered_go_from_the_stations_own_survey_outwards()
    {
        var places = Check(JoinSurveys.Request()).Places;

        places.Select(p => (p.File, p.Survey, p.Reason, p.Chosen)).ShouldBe(
        [
            ("caves/north.th", "north.system", JoinPlaceOffer.SurveyItself, false),
            ("caves/system.th", "system", JoinPlaceOffer.HoldsTies, true),
            ("caves/system.th", "", JoinPlaceOffer.Above, false),
        ]);
    }

    [Fact]
    public void Surveys_whose_names_are_not_kept_are_named_as_the_compiler_names_them()
    {
        var project = JoinSurveys.Project();
        project["caves/system.th"] = JoinSurveys.System
            .Replace("input south.th", "input wrapper.th", StringComparison.Ordinal);
        project["caves/wrapper.th"] = """
            survey wrapper -namespace off
              input south.th
              centreline
                data normal from to length compass clino
                w1 w2 3.0 10 0
              endcentreline
              map wrapped-plan -projection plan
              endmap
            endsurvey

            """;
        project["caves/system.th"] = project["caves/system.th"].Replace("equate 3@north 1@south", "equate 3@north 1@south.wrapper", StringComparison.Ordinal);

        // What is written in it belongs to the survey around it; a survey inside it keeps the whole path.
        var side = JoinSide.Read(JoinSurveys.Tree(project), "thconfig", root, JoinLimits.Default, default);
        side.Stations.Keys.ShouldContain("w1@system");
        side.Stations.Keys.ShouldContain("2@south.wrapper.system");
        side.Outline.Surveys.Select(s => s.Name).ShouldContain("south.wrapper.system");
        JoinReader.Maps(side).Select(m => m.Name).ShouldContain("wrapped-plan@system");

        foreach (var station in new[] { "w1@system", "2@south.wrapper.system" })
        {
            var result = Check(Tied(station), project);

            result.Check.Stopped.ShouldBeFalse(string.Join(", ", result.Check.Findings));
            result.Files.Where(f => f.Before is not null).SelectMany(f => AddedTo(result, f.Path))
                .Count(l => l.Contains("equate", StringComparison.Ordinal)).ShouldBe(1);
        }

        // Read into it, a station the new survey keeps in no survey of its own goes up too.
        var bare = JoinSurveys.Survey(JoinSurveys.New
            .Replace("survey branch ", "survey branch -namespace off ", StringComparison.Ordinal)
            .Replace("0 1 5.20", "b0 b1 5.20", StringComparison.Ordinal).Replace("1 2 4.10", "b1 b2 4.10", StringComparison.Ordinal)
            .Replace("fix 0 ", "fix b0 ", StringComparison.Ordinal));
        var up = Check(
            new JoinRequest(
                Place: new JoinPlace("caves/wrapper.th", "wrapper.system"),
                Ties: [JoinSurveys.Equate(JoinSurveys.Ours("b0"), JoinSurveys.Theirs("4@north.system"))]),
            project,
            bare);
        up.Check.Stopped.ShouldBeFalse(string.Join(", ", up.Check.Findings));
    }

    [Fact]
    public void New_files_go_into_a_new_folder_with_a_space_and_letters_of_the_language()
    {
        var result = Check(JoinSurveys.Request() with { Folder = "caves/peșteră nouă" });

        result.Check.Stopped.ShouldBeFalse(string.Join(", ", result.Check.Findings));
        result.Files.Select(f => f.Path).ShouldBe(["caves/peșteră nouă/branch-1p.th2", "caves/peșteră nouă/branch.th", "caves/system.th"]);
        AddedTo(result, "caves/system.th").ShouldContain(l => l.Contains("input \"peșteră nouă/branch.th\"", StringComparison.Ordinal));
    }

    [Fact]
    public void Files_that_would_stand_on_others_are_refused()
    {
        var other = JoinSurveys.Project();
        other["caves/branch.th"] = "survey another\nendsurvey\n";
        Codes(Check(JoinSurveys.Request(), other)).ShouldContain(JoinCodes.FileExists);

        var drawn = JoinSurveys.Project();
        drawn["caves/branch-1p.th2"] = "encoding utf-8\nscrap other\nendscrap\n";
        Codes(Check(JoinSurveys.Request(), drawn)).ShouldContain(JoinCodes.SketchExists);

        var capitals = JoinSurveys.Project();
        capitals["caves/Branch.th"] = "survey another\nendsurvey\n";
        Codes(Check(JoinSurveys.Request(), capitals)).ShouldContain(JoinCodes.FileNameRefused);
        Codes(Check(JoinSurveys.Request() with { Folder = "Caves" })).ShouldContain(JoinCodes.FileNameRefused);
        Codes(Check(JoinSurveys.Request() with { Folder = "README.md" })).ShouldContain(JoinCodes.FileNameRefused);
    }

    [Fact]
    public void A_survey_whose_name_is_taken_there_is_refused()
    {
        var survey = new JoinUploadFiles("new.th", JoinSurveys.Tree(new Dictionary<string, string>
        {
            ["new.th"] = "survey south\n  centreline\n    data normal from to length compass clino\n    7 8 2.0 0 0\n  endcentreline\nendsurvey\n",
        }));

        var result = Check(new JoinRequest(Ties: [JoinSurveys.Equate(JoinSurveys.Ours("7@south"), JoinSurveys.Theirs("4@north.system"))]), survey: survey);

        result.Check.Findings.ShouldContain(f => f.Code == JoinCodes.SurveyNameTaken && f.Name == "south");
    }

    /// <summary>The project with the join of <paramref name="request"/> in it.</summary>
    private Dictionary<string, string> Joined(JoinRequest request)
    {
        var project = JoinSurveys.Project();
        foreach (var file in Check(request).Files)
        {
            project[file.Path] = Encoding.UTF8.GetString(file.After);
        }

        return project;
    }

    [Fact]
    public void A_survey_that_is_there_already_gets_only_the_tie_that_is_missing()
    {
        var project = Joined(JoinSurveys.Request());

        var again = Check(JoinSurveys.Request(), project);
        again.Check.Stopped.ShouldBeTrue();
        Codes(again).ShouldBe([JoinCodes.AlreadyJoined, JoinCodes.InputExists, JoinCodes.TieExists], ignoreOrder: true);

        var more = Check(new JoinRequest(Ties: [JoinSurveys.Equate(JoinSurveys.Ours("2@branch"), JoinSurveys.Theirs("2@south.system"))]), project);
        more.Check.Stopped.ShouldBeFalse(string.Join(", ", more.Check.Findings));
        Codes(more).ShouldContain(JoinCodes.InputExists);
        more.Files.Select(f => f.Path).ShouldBe(["caves/system.th"]);
        AddedTo(more, "caves/system.th").Select(l => l.Trim()).ShouldBe(["equate 2@branch 2@south"]);
    }

    [Fact]
    public void A_file_read_in_two_places_cannot_hold_the_tie()
    {
        var project = JoinSurveys.Project();
        project["thconfig"] = JoinSurveys.Config.Replace("source caves/system.th", "source caves/all.th", StringComparison.Ordinal);
        project["caves/all.th"] = "survey all\n  survey one\n    input system.th\n  endsurvey\n  survey two\n    input system.th\n  endsurvey\nendsurvey\n";

        var result = Check(Tied("4@north.system.one.all"), project);

        result.Check.Stopped.ShouldBeTrue();
        Codes(result).ShouldContain(JoinCodes.ReadTwice);
    }

    [Fact]
    public void A_survey_that_never_ends_is_named_and_nothing_is_written()
    {
        var project = JoinSurveys.Project();
        project["caves/system.th"] = JoinSurveys.System.Replace("endsurvey\n", string.Empty, StringComparison.Ordinal);

        var result = Check(JoinSurveys.Request(), project);

        result.Check.Stopped.ShouldBeTrue();
        result.Check.Findings.ShouldContain(f => f.Code == JoinCodes.FileBroken && f.File == "caves/system.th");
    }

    [Fact]
    public void A_project_of_several_main_surveys_or_none_asks_for_the_place()
    {
        var project = JoinSurveys.Project();
        project["thconfig"] = JoinSurveys.Config + "source caves/other.th\n";
        project["caves/other.th"] = "survey other\nendsurvey\n";

        var asked = Check(JoinSurveys.Request(), project);
        asked.Check.Stopped.ShouldBeFalse(string.Join(", ", asked.Check.Findings));
        asked.Check.Findings.ShouldContain(f => f.Code == JoinCodes.SeveralRoots && f.Level == JoinFindingLevel.SimpleStops);
        Codes(Check(JoinSurveys.Request() with { Place = new JoinPlace("caves/system.th", "system") }, project)).ShouldNotContain(JoinCodes.SeveralRoots);

        var none = new Dictionary<string, string>
        {
            ["thconfig"] = "source all.th\n",
            ["all.th"] = "encoding utf-8\ncentreline\n  data normal from to length compass clino\n  a b 3.0 0 0\nendcentreline\n",
        };
        var flat = Check(Tied("a"), none);
        flat.Check.Stopped.ShouldBeFalse(string.Join(", ", flat.Check.Findings));
        Codes(flat).ShouldContain(JoinCodes.NoRoot);
        AddedTo(flat, "all.th").Select(l => l.Trim()).Where(l => l.Length > 0).ShouldBe(["input branch.th", "equate 0@branch a"], ignoreOrder: true);
    }

    [Fact]
    public void A_part_of_the_survey_that_nothing_ties_stops_the_join()
    {
        var text = JoinSurveys.New.Replace("    1 2 4.10 60.0 0.0\n", "    1 2 4.10 60.0 0.0\n    8 9 3.0 0 0\n", StringComparison.Ordinal);

        var result = Check(JoinSurveys.Request(), survey: JoinSurveys.Survey(text));

        result.Check.Stopped.ShouldBeTrue();
        Codes(result).ShouldContain(JoinCodes.NotConnected);
    }

    [Fact]
    public void Points_with_a_coordinate_system_and_points_with_none_are_not_mixed()
    {
        var text = JoinSurveys.New.Replace("    cs long-lat\n    fix 0 24.713596 46.291847 500\n", "    fix 0 10 20 30\n", StringComparison.Ordinal);

        Codes(Check(JoinSurveys.Request() with { OwnFixes = JoinRequest.OwnFixesKeep }, survey: JoinSurveys.Survey(text))).ShouldContain(JoinCodes.CsMixed);
    }

    [Fact]
    public void Its_own_points_kept_place_it_with_no_tie_and_may_be_said_to_be_in_another_system()
    {
        var kept = Check(new JoinRequest(OwnFixes: JoinRequest.OwnFixesKeep));
        kept.Check.Stopped.ShouldBeFalse(string.Join(", ", kept.Check.Findings));
        Codes(kept).ShouldBe([JoinCodes.PlacedOnly, JoinCodes.PositionInFiles], ignoreOrder: true);
        AddedTo(kept, "caves/system.th").Select(l => l.Trim()).ShouldBe(["input branch.th"]);

        var renamed = Check(new JoinRequest(OwnFixes: JoinRequest.OwnFixesKeep, CoordinateSystem: "UTM34N"));
        var copy = TextOf(renamed, "caves/branch.th");
        copy.ShouldContain("cs UTM34N");
        copy.Split('\n').Select(l => l.Trim()).ShouldNotContain("cs long-lat");
        copy.ShouldContain("fix 0 24.713596 46.291847 500");
    }

    [Fact]
    public void A_declination_is_written_into_each_centreline_with_shots_and_the_old_one_becomes_a_comment()
    {
        var text = JoinSurveys.New.Replace("    date 2026.10.25\n", "    date 2026.10.25\n    declination 3.0 degrees\n", StringComparison.Ordinal);

        var copy = TextOf(Check(JoinSurveys.Request() with { Declination = "4.5" }, survey: JoinSurveys.Survey(text)), "caves/branch.th")
            .Split('\n').Select(l => l.Trim()).ToList();

        copy.Count(l => l == "declination 4.5 degrees").ShouldBe(1);
        copy.ShouldNotContain("declination 3.0 degrees");
        copy.IndexOf("declination 4.5 degrees").ShouldBeLessThan(copy.IndexOf("0 1 5.20 30.0 -10.0"));
    }

    [Fact]
    public void A_map_goes_into_a_map_of_maps_and_nowhere_else()
    {
        JoinRequest Mapped(string into, string map = "branch-plan@branch") => JoinSurveys.Request() with { Maps = [new JoinMap(map, into)] };

        var right = Check(Mapped("all-plan@system"));
        right.Check.Stopped.ShouldBeFalse(string.Join(", ", right.Check.Findings));
        AddedTo(right, "caves/system.th").Select(l => l.Trim()).ShouldContain("branch-plan@branch");

        // One that holds drawings names the map above it, which could take the new one.
        Check(Mapped("north-plan@north.system")).Check.Findings.ShouldContain(f => f.Code == JoinCodes.MapMixed && f.Name == "all-plan@system");
        Codes(Check(Mapped("none@system"))).ShouldContain(JoinCodes.MapUnknown);
        Codes(Check(Mapped("all-plan@system", "none@branch"))).ShouldContain(JoinCodes.MapUnknown);
        Codes(Check(Mapped("all-plan@system") with { Sketches = false })).ShouldContain(JoinCodes.MapUnknown);

        var elevation = JoinSurveys.New.Replace("-projection plan", "-projection extended", StringComparison.Ordinal);
        Codes(Check(Mapped("all-plan@system"), survey: JoinSurveys.Survey(elevation))).ShouldContain(JoinCodes.MapProjection);

        // Joined with its map once, the map is there already.
        var project = Joined(Mapped("all-plan@system"));
        Codes(Check(Mapped("all-plan@system") with { Ties = [JoinSurveys.Equate(JoinSurveys.Ours("2@branch"), JoinSurveys.Theirs("2@south.system"))] }, project))
            .ShouldContain(JoinCodes.MapExists);
    }

    [Theory]
    [InlineData("input /etc/hostname")]
    [InlineData("input ../other.th")]
    [InlineData("input missing.th")]
    public void A_survey_that_reads_a_file_it_did_not_bring_is_refused(string line)
    {
        var text = JoinSurveys.New.Replace("  # map branch-plan", $"  {line}\n  # map branch-plan", StringComparison.Ordinal);

        var result = Check(JoinSurveys.Request(), survey: JoinSurveys.Survey(text));

        result.Check.Stopped.ShouldBeTrue();
        Codes(result).ShouldContain(JoinCodes.OutsideReference);
        result.Files.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("input /etc/hostname\n")]
    [InlineData("scrap b -sk\\\netch /etc/hostname 0 0\nendscrap\n")]
    [InlineData("inp\\")]
    public void A_drawing_that_reads_a_file_it_did_not_bring_or_breaks_off_is_refused(string last)
    {
        var survey = JoinSurveys.Survey();
        survey = survey with { Tree = survey.Tree.With(new Dictionary<string, byte[]> { ["branch-1p.th2"] = Encoding.UTF8.GetBytes(JoinSurveys.NewDrawing + last) }) };

        var result = Check(JoinSurveys.Request(), survey: survey);

        result.Check.Findings.ShouldContain(f => f.Code == JoinCodes.OutsideReference && f.File == "branch-1p.th2");
        result.Files.ShouldBeEmpty();

        // Left behind, it is no matter what it names.
        Check(JoinSurveys.Request() with { Sketches = false }, survey: survey).Check.Stopped.ShouldBeFalse();
    }

    [Fact]
    public void A_picture_with_a_name_that_is_not_accepted_is_named_and_stops_the_join()
    {
        const string picture = "fundal $x.th2";
        var survey = JoinSurveys.Survey();
        survey = survey with
        {
            Tree = survey.Tree.With(new Dictionary<string, byte[]>
            {
                ["branch-1p.th2"] = Encoding.UTF8.GetBytes(JoinSurveys.NewDrawing + $"scrap b -sketch \"{picture}\" 0 0\nendscrap\n"),
                [picture] = "encoding utf-8\n"u8.ToArray(),
            }),
        };

        var result = Check(JoinSurveys.Request(), survey: survey);

        result.Check.Findings.ShouldContain(f => f.Code == JoinCodes.PictureName && f.File == picture);
        result.Files.ShouldBeEmpty();
    }

    [Fact]
    public void A_drawing_the_survey_names_and_did_not_bring_is_a_note()
    {
        var text = JoinSurveys.New.Replace("# input \"branch-1p.th2\"", "input \"branch-1p.th2\"", StringComparison.Ordinal);

        var result = Check(JoinSurveys.Request(), survey: JoinSurveys.Survey(text, withDrawing: false));

        result.Check.Stopped.ShouldBeFalse(string.Join(", ", result.Check.Findings));
        result.Check.Findings.ShouldContain(f => f.Code == JoinCodes.SketchMissing && f.File == "branch-1p.th2");
    }

    [Fact]
    public void A_project_that_lacks_one_of_the_drawings_it_names_can_still_be_joined_to()
    {
        var files = JoinSurveys.Project();
        files.Remove("caves/north.th2").ShouldBeTrue();

        // Its maps are offered, though what the missing one holds is not known.
        var side = JoinSide.Read(JoinSurveys.Tree(files), "thconfig", root, JoinLimits.Default, CancellationToken.None);
        JoinReader.Maps(side).Select(m => m.Name).ShouldContain("north-plan@north.system");

        var result = Check(JoinSurveys.Request(), project: files);

        result.Check.Stopped.ShouldBeFalse(string.Join(", ", result.Check.Findings));
        AddedTo(result, "caves/system.th").Select(l => l.Trim()).ShouldBe(["input branch.th", "equate 0@branch 4@north"], ignoreOrder: true);
    }

    [Fact]
    public void What_there_is_no_memory_for_is_refused_before_it_is_read()
    {
        var input = new JoinCheckInput(3, JoinSurveys.Request(), JoinSurveys.Survey(), JoinSurveys.Tree(JoinSurveys.Project()), "thconfig", root, false);
        string? With(JoinLimits limits)
        {
            try
            {
                return JoinChecker.Check(input, limits, CancellationToken.None).Check.Stopped ? "stopped" : null;
            }
            catch (JoinRefusal refusal)
            {
                return refusal.Code;
            }
        }

        // The words of both sides are counted together, and no reading of either is begun.
        var words = JoinWords.Count(input.Project, "thconfig", root, JoinLimits.Default, CancellationToken.None).AsRead;
        var ours = JoinWords.Count(input.Survey.Tree, "branch.th", root, JoinLimits.Default, CancellationToken.None).AsRead;
        words.ShouldBeGreaterThan(50);
        ours.ShouldBeGreaterThan(20);
        var needed = (long)(words + ours) * JoinWords.BytesPerWord;
        With(JoinLimits.Default with { MemoryBytes = () => needed }).ShouldBeNull();
        With(JoinLimits.Default with { MemoryBytes = () => needed - 1 }).ShouldBe(JoinCodes.NotEnoughMemory);

        // Only what is still missing after tidying up is missing.
        var asked = 0;
        With(JoinLimits.Default with { MemoryBytes = () => asked++ == 0 ? 0 : needed }).ShouldBeNull();
        With(JoinLimits.Default with { ReadWords = (long)(words + ours) }).ShouldBeNull();
        With(JoinLimits.Default with { ReadWords = (long)(words + ours) - 1 }).ShouldBe(JoinCodes.TooLarge);
    }

    [Fact]
    public void A_letter_the_files_encoding_cannot_hold_is_named_and_never_replaced()
    {
        var files = JoinSurveys.Project().ToDictionary(f => f.Key, f => Encoding.UTF8.GetBytes(f.Value));
        files["caves/system.th"] = Encoding.Latin1.GetBytes(JoinSurveys.System.Replace("utf-8", "iso8859-1", StringComparison.Ordinal));

        var result = Check(JoinSurveys.Request() with { Comment = "peșteră" }, JoinTree.Of(files));

        result.Check.Stopped.ShouldBeTrue();
        result.Check.Findings.ShouldContain(f => f.Code == JoinCodes.Encoding && f.File == "caves/system.th" && f.Name == "ș");
    }

    [Theory]
    [InlineData("\r\n", false)]
    [InlineData("\n", true)]
    [InlineData("\r\n", true)]
    public void A_changed_file_keeps_its_line_ends_its_mark_and_every_byte_it_had(string lineEnd, bool mark)
    {
        var text = JoinSurveys.System.Replace("\n", lineEnd, StringComparison.Ordinal).TrimEnd('\r', '\n');
        byte[] original = [.. mark ? Encoding.UTF8.Preamble.ToArray() : [], .. Encoding.UTF8.GetBytes(text)];
        var files = JoinSurveys.Project().ToDictionary(f => f.Key, f => Encoding.UTF8.GetBytes(f.Value));
        files["caves/system.th"] = original;

        var result = Check(JoinSurveys.Request() with { Comment = "From an upload" }, JoinTree.Of(files));

        result.Check.Stopped.ShouldBeFalse(string.Join(", ", result.Check.Findings));
        var changed = result.Files.Single(f => f.Path == "caves/system.th");
        changed.Before.ShouldBe(original);
        changed.After.AsSpan().StartsWith(Encoding.UTF8.Preamble).ShouldBe(mark);
        var after = Encoding.UTF8.GetString(changed.After);
        after.Replace("\r\n", string.Empty, StringComparison.Ordinal).Contains('\n').ShouldBe(lineEnd == "\n");
        after.ShouldEndWith("endsurvey");

        // The lines it had are all there, in their order.
        var left = text.Split(lineEnd).ToList();
        foreach (var line in after.TrimStart('\uFEFF').Split(lineEnd))
        {
            if (left.Count > 0 && left[0] == line)
            {
                left.RemoveAt(0);
            }
        }

        left.ShouldBeEmpty();
    }

    [Fact]
    public void Lines_already_there_are_not_written_by_a_comment_that_looks_like_them()
    {
        var project = JoinSurveys.Project();
        project["caves/system.th"] = JoinSurveys.System.Replace("  input south.th\n", "  input south.th\n  # input branch.th\n  # equate 0@branch 4@north\n", StringComparison.Ordinal);

        var result = Check(JoinSurveys.Request(), project);

        result.Check.Stopped.ShouldBeFalse(string.Join(", ", result.Check.Findings));
        Codes(result).ShouldNotContain(JoinCodes.InputExists);
        Codes(result).ShouldNotContain(JoinCodes.TieExists);
        new ThParser().Parse("/x/system.th", TextOf(result, "caves/system.th")).Value.ShouldNotBeNull();
    }
}
