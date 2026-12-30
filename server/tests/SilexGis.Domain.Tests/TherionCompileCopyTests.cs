// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Tests;

/// <summary>
/// The copy of an uploaded survey the compiler reads. The survey text is shaped like TopoDroid's
/// own Therion export (its default options: sketches and fix written as comments), with invented
/// stations and an invented position.
/// </summary>
public class TherionCompileCopyTests
{
    private const string TopoDroidDefault = """
        encoding utf-8
        survey inventata -title "inventata"
          centerline
            cs long-lat
            # fix 0 24.000000 46.000000 500 # 5.0
            date 2026.10.25
            # team Test A.; Test B.
            0 1 5.20 30.0 -10.0
          endcenterline

          # input "inventata-1p.th2"
          # input "inventata-1s.th2"

          # map m1p -projection plan
          #   inventata-1p
          # endmap
          # map m1s -projection extended
          #   inventata-1s
          # endmap

        endsurvey
        """;

    [Fact]
    public void Sketches_that_were_uploaded_are_read_and_drawn_and_the_commented_fix_made_live()
    {
        var copy = TherionCompileCopy.ForCompile(TopoDroidDefault, ["inventata-1p.th2", "inventata-1s.th2"]);

        copy.SketchesDrawn.ShouldBe(["inventata-1p.th2", "inventata-1s.th2"]);
        copy.FixUncommented.ShouldBeTrue();
        var lines = copy.Text.Split('\n').Select(l => l.Trim()).ToList();
        lines.ShouldContain("input \"inventata-1p.th2\"");
        lines.ShouldContain("input \"inventata-1s.th2\"");
        lines.ShouldContain("map m1p -projection plan");
        lines.ShouldContain("inventata-1p");
        lines.ShouldContain("map m1s -projection extended");
        lines.Count(l => l == "endmap").ShouldBe(2);
        lines.ShouldContain("fix 0 24.000000 46.000000 500 # 5.0");

        // Only those lines: the party stays a comment, as TopoDroid wrote it.
        lines.ShouldContain("# team Test A.; Test B.");
    }

    /// <summary>
    /// Lines a few megabytes long and files that are one line repeated, as nobody writes them and
    /// anybody may send them: each cost hours once.
    /// </summary>
    private static readonly Dictionary<string, Func<string>> Endless = new()
    {
        ["a map without a projection"] = () => "# map " + new string('a', Length),
        ["a map of nothing but blanks"] = () => "# map a" + new string(' ', Length),
        ["a map that nearly has a projection, over and over"] = () => "# map a " + Many("-projection ") + "\u0001",
        ["an input that never ends"] = () => "# input " + new string(' ', Length) + "a b",
        ["a quoted input with no last quote"] = () => "# input \"" + new string('a', Length),
        ["blanks before a comment"] = () => new string(' ', Length) + "a",
        ["blanks after a comment's sign"] = () => "#" + new string(' ', Length) + "a b",
        ["a fixed point of one long number"] = () => "cs long-lat\n# fix 1 " + new string('1', Length),
        ["a fixed point of points"] = () => "cs long-lat\n# fix 1 1" + new string('.', Length) + " a",
        ["fixed points before the system they are in"] = () => Many("# fix 1 2 3\n") + "cs long-lat\n",
        ["a line that goes on for ever"] = () => Many("a\\\n"),
        ["a line that goes on over empty lines"] = () => Many("\\\n"),
        ["maps without an end"] = () => Many("# map a -projection plan\n# a\n"),
        ["a scrap with one option over and over"] = () => "scrap s " + Many("xsketch "),
        ["pictures over and over"] = () => Many("bitmap b\n"),
    };

    private const int Length = 4 * 1024 * 1024;

    /// <summary>
    /// How long all five readings of one such text may take together. Their cost grows with the length:
    /// from two to four million letters it doubles, and the slowest of these texts then take 8 to 10
    /// seconds of processor time and 3 to 6 seconds by the clock. Were it to grow with the square, the
    /// quickest of the ways it could (every map looking for its end to the end of the file) would take
    /// about 570 seconds, joining lines by copying them over 2,000. Two minutes are twenty times
    /// the one and a fifth of the other, so a machine busy with other work does not fail the test (20
    /// seconds were passed on one with three times as much to run as it had processors), and a cost that
    /// is not in proportion still does.
    /// </summary>
    private static readonly TimeSpan InProportion = TimeSpan.FromMinutes(2);

    public static TheoryData<string> EndlessNames() => [.. Endless.Keys];

    private static string Many(string line) => string.Concat(Enumerable.Repeat(line, Length / line.Length));

    [Theory]
    [MemberData(nameof(EndlessNames))]
    public async Task No_line_and_no_repetition_of_lines_takes_longer_than_its_length_explains(string what)
    {
        var text = Endless[what]();

        // Beside the test, which would otherwise wait for as long as it takes.
        await Task.Run(() =>
        {
            TherionCompileCopy.ForCompile(text, ["a-1p.th2"]);
            TherionCompileCopy.WithSketches(text, ["a-1p.th2"]);
            TherionCompileCopy.CommentedFixes(text);
            TherionCompileCopy.SwallowedLines(text);
            TherionCompileCopy.UnsafeReferences("a.th", text, ["a.th", "a-1p.th2"]);
        }).WaitAsync(InProportion).ShouldNotThrowAsync(what);
    }

    [Fact]
    public void A_fixed_point_is_made_live_only_under_a_system_named_before_it()
    {
        TherionCompileCopy.ForCompile("# fix 1 24.1 46.2 500\n# cs long-lat\ncs long-lat\n# fix 2 24.3 46.4 600\n# fix 3 24.5 46.6 700\n", [])
            .Text.ShouldBe("# fix 1 24.1 46.2 500\n# cs long-lat\ncs long-lat\nfix 2 24.3 46.4 600\n# fix 3 24.5 46.6 700\n");
        TherionCompileCopy.ForCompile("# fix 1 24.1 46.2 500\ncs long-lat\n", []).FixUncommented.ShouldBeFalse();
    }

    [Theory]
    [InlineData("inp\\\nut /etc/hostname", 1)]
    [InlineData("input\\\n/etc/hostname", 1)]
    [InlineData("1 2 3\ninput \\\n  \\\n  /etc/hostname\n4 5 6", 2)]
    [InlineData("a \\\\\n\ninput /etc/hostname", 3)]
    [InlineData("a \\\\\ninput \\\n  /etc/hostname\ninput /etc/passwd", 4)]
    [InlineData("inp\\\nut\\\n /etc/hostname\n", 1)]
    [InlineData("foo \\ # c\ninput /etc/hostname\n", 2)]
    [InlineData("comment\nfoo \\ # c\ninput /etc/hostname\nendcomment\n", 3)]
    [InlineData("inp\\\u00e9\nut /etc/hostname\n", 1)]
    [InlineData("inp\\ \u00e9 \u2003\u0219\nut /etc/hostname\n", 1)]
    [InlineData("inp\\\r\r\nut /etc/hostname\n", 1)]
    [InlineData("inp\\\u0001\u001f\nut /etc/hostname\n", 1)]
    [InlineData("\u0001input /etc/hostname\n", 1)]
    [InlineData("input\u0001/etc/hostname\n", 1)]
    [InlineData("foo\0 \\\ninput /etc/hostname\n", 2)]
    [InlineData("inp\\\0 # c\nut /etc/hostname\n", 1)]
    [InlineData("input [/etc/hostname]\n", 1)]
    [InlineData("a#b \\\n\ninput /etc/hostname\n", 3)]
    public void A_command_written_over_several_lines_is_read_with_and_without_a_blank_between_them(string text, int line) =>
        TherionCompileCopy.UnsafeReferences("a.th", text, ["a.th"]).ShouldBe([new TherionUnsafeReference("a.th", line, "input")]);

    [Theory]
    [InlineData("scrap a -sk\\\netch\\\n /etc/hostname 0 0\n", 1)]
    [InlineData("scrap a -sk\\\u00e9\netch /etc/hostname 0 0\n", 1)]
    [InlineData("scrap a\u0001-sketch\u0001/etc/hostname 0 0\n", 1)]
    [InlineData("scrap a \"-sketch\"[/etc/hostname] 0 0\n", 1)]
    public void A_drawings_image_is_found_however_its_line_is_written(string text, int line) =>
        TherionCompileCopy.UnsafeReferences("a.th2", text, ["a.th", "a.th2"]).ShouldBe([new TherionUnsafeReference("a.th2", line, "-sketch")]);

    [Theory]
    [InlineData("survey a\nendsurvey\ninp\\", 3)]
    [InlineData("survey a\nendsurvey\n  inp\\ \u00e9\r", 3)]
    [InlineData("a \\\nb \\\nc\\", 3)]
    [InlineData("# a note \\", 1)]
    [InlineData("a b\\\0", 1)]
    public void A_file_that_ends_before_its_last_line_does_is_refused(string text, int line) =>
        TherionCompileCopy.UnsafeReferences("a.th2", text, ["a.th", "a.th2"])
            .ShouldBe([new TherionUnsafeReference("a.th2", line, TherionCompileCopy.UnfinishedLine)]);

    [Theory]
    [InlineData("inp\\\n")]
    [InlineData("inp\\\n  ")]
    [InlineData("a b\\ # c")]
    public void A_file_whose_last_line_ends_with_it_is_not_refused(string text) =>
        TherionCompileCopy.UnsafeReferences("a.th2", text, ["a.th", "a.th2"]).ShouldBeEmpty();

    [Fact]
    public void A_line_that_belongs_to_the_one_above_it_is_not_made_live()
    {
        const string held = """
            survey a -title \
              # input "a-1p.th2"
              cs long-lat
              1 2 3 \
              # fix 0 24.1 46.1 500
              # map m -projection plan
              #   a-1p
              # endmap \
              4 5 6
            endsurvey
            """;
        var copy = TherionCompileCopy.ForCompile(held, ["a-1p.th2"]);
        copy.Text.ShouldBe(held.Replace("\r\n", "\n", StringComparison.Ordinal));
        copy.SketchesDrawn.ShouldBeEmpty();
        copy.FixUncommented.ShouldBeFalse();
        TherionCompileCopy.WithSketches(held, ["a-1p.th2"]).ShouldBe(held);
    }

    [Theory]
    [InlineData("cs long-lat \\ # c\n# fix 0 24.1 46.1 500\n", true)]
    [InlineData("c\\\ns long-lat\n# fix 0 24.1 46.1 500\n", true)]
    [InlineData("cs long-lat\nfi\\\nx 1 24.1 46.1 500\n# fix 0 24.1 46.1 500\n", false)]
    public void Whether_a_fix_is_made_live_goes_by_the_lines_the_compiler_puts_together(string text, bool live) =>
        TherionCompileCopy.ForCompile(text, []).FixUncommented.ShouldBe(live);

    [Fact]
    public void A_sketch_that_did_not_come_keeps_its_input_and_its_map_commented()
    {
        var copy = TherionCompileCopy.ForCompile(TopoDroidDefault, ["inventata-1p.th2"]);

        copy.SketchesDrawn.ShouldBe(["inventata-1p.th2"]);
        var lines = copy.Text.Split('\n').Select(l => l.Trim()).ToList();
        lines.ShouldContain("input \"inventata-1p.th2\"");
        lines.ShouldContain("# input \"inventata-1s.th2\"");
        lines.ShouldContain("map m1p -projection plan");
        lines.ShouldContain("# map m1s -projection extended");
        lines.ShouldContain("#   inventata-1s");
    }

    [Fact]
    public void Without_sketches_the_survey_compiles_as_its_centreline()
    {
        var copy = TherionCompileCopy.ForCompile(TopoDroidDefault, []);

        copy.SketchesDrawn.ShouldBeEmpty();
        copy.Text.ShouldNotContain("\n  input ");
        copy.Text.ShouldNotContain("\n  map ");
        copy.FixUncommented.ShouldBeTrue();
    }

    [Fact]
    public void Uncommented_map_commands_are_left_as_they_are()
    {
        var uncommented = TopoDroidDefault
            .Replace("# input", "input", StringComparison.Ordinal)
            .Replace("# map", "map", StringComparison.Ordinal)
            .Replace("#   inventata", "  inventata", StringComparison.Ordinal)
            .Replace("# endmap", "endmap", StringComparison.Ordinal);

        var copy = TherionCompileCopy.ForCompile(uncommented, ["inventata-1p.th2", "inventata-1s.th2"]);

        copy.SketchesDrawn.ShouldBe(["inventata-1p.th2", "inventata-1s.th2"]);
        copy.Text.ShouldBe(uncommented.Replace("# fix", "fix", StringComparison.Ordinal).Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public void A_live_fix_is_never_doubled_and_no_fix_is_made_live_without_a_coordinate_system()
    {
        var georeferenced = TopoDroidDefault.Replace("# fix 0", "fix 0", StringComparison.Ordinal)
            + "\n# fix 1 24.1 46.1 510\n";
        TherionCompileCopy.ForCompile(georeferenced, []).FixUncommented.ShouldBeFalse();
        TherionCompileCopy.ForCompile(georeferenced, []).Text.ShouldContain("# fix 1 24.1 46.1 510");

        var local = TopoDroidDefault.Replace("cs long-lat", "# cs long-lat", StringComparison.Ordinal);
        var copy = TherionCompileCopy.ForCompile(local, []);
        copy.FixUncommented.ShouldBeFalse();
        copy.Text.ShouldContain("# fix 0 24.000000 46.000000 500");
    }

    [Fact]
    public void The_comma_below_letters_are_written_as_cedillas_in_the_copy()
    {
        TherionCompileCopy.Normalise("Peștera Țarina ȘȚ ă â î").ShouldBe("Peştera Ţarina ŞŢ ă â î");
        TherionCompileCopy.ForCompile("survey a -title \"Peștera\"\nendsurvey", []).Text
            .ShouldBe("survey a -title \"Peştera\"\nendsurvey");
    }

    [Fact]
    public void A_file_reading_only_the_uploads_own_files_by_bare_name_passes()
    {
        var copy = TherionCompileCopy.ForCompile(TopoDroidDefault, ["inventata-1p.th2", "inventata-1s.th2"]);

        TherionCompileCopy.UnsafeReferences(
                "inventata.th", copy.Text, ["inventata.th", "inventata-1p.th2", "inventata-1s.th2"])
            .ShouldBeEmpty();
        TherionCompileCopy.UnsafeReferences("a.th", "input b\ninput \"c\"", ["a.th", "b.th", "c.th2"]).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("input /etc/hostname", "input")]
    [InlineData("input \"/etc/hostname\"", "input")]
    [InlineData("input ../other/inventata-1p.th2", "input")]
    [InlineData("input sub/inventata-1p.th2", "input")]
    [InlineData("input C:inventata-1p.th2", "input")]
    [InlineData("input ..", "input")]
    [InlineData("input not-uploaded.th2", "input")]
    [InlineData("input", "input")]
    [InlineData("  SOURCE elsewhere.th", "source")]
    [InlineData("import /data/cave.3d -surveys use", "import")]
    [InlineData("load /etc/passwd", "load")]
    [InlineData("include /etc/passwd", "include")]
    [InlineData("scrap s1 -projection plan -sketch /etc/shadow 0 0", "-sketch")]
    [InlineData("  bitmap /srv/server-side.jpg [0 0 360000 5042000 100 100 360100 5042100]", "bitmap")]
    [InlineData("\tInPuT\t/etc/hostname", "input")]
    [InlineData("inp\\\nut /etc/hostname", "input")]
    [InlineData("input \\\n/etc/hostname", "input")]
    [InlineData("code tex-map", "code")]
    public void A_file_naming_anything_else_is_refused_by_line_and_command(string line, string command)
    {
        var refused = TherionCompileCopy.UnsafeReferences(
            "inventata.th", "encoding utf-8\n" + line + "\n", ["inventata.th", "inventata-1p.th2"]);

        refused.ShouldBe([new TherionUnsafeReference("inventata.th", 2, command)]);
    }

    [Fact]
    public void A_lone_carriage_return_ends_a_line_for_the_check()
    {
        // Read as one line, the second command would hide behind the first one's harmless name.
        TherionCompileCopy.UnsafeReferences(
                "inventata.th", "encoding utf-8\rinput inventata-1p.th2\rinput /etc/hostname\r", ["inventata.th", "inventata-1p.th2"])
            .ShouldBe([new TherionUnsafeReference("inventata.th", 3, "input")]);
    }

    [Fact]
    public void A_surface_textured_by_an_image_sent_with_the_upload_passes()
    {
        TherionCompileCopy.UnsafeReferences(
                "inventata.th",
                "surface\n  bitmap orto.jpg [0 0 360000 5042000 100 100 360100 5042100]\nendsurface\n",
                ["inventata.th", "orto.jpg"])
            .ShouldBeEmpty();
    }

    [Theory]
    [InlineData("fundal.png")]
    [InlineData("Peștera Mică, nu.jpg", false)]
    [InlineData("Peștera Mică 2-a_v1.JPG")]
    [InlineData("e\u0301tage.tif")]
    [InlineData("a$b.png", false)]
    [InlineData("a`b`.png", false)]
    [InlineData("a;b.png", false)]
    [InlineData("a&b.png", false)]
    [InlineData("a'b.png", false)]
    [InlineData("a (1).png", false)]
    [InlineData("a{b}.png", false)]
    [InlineData("a%b.png", false)]
    [InlineData("a\u00a0b.png", false)]
    public void A_picture_is_read_only_by_a_plain_name_and_the_refusal_says_which(string name, bool plain = true)
    {
        foreach (var (line, by) in new[]
                 {
                     ($"scrap s1 -sketch \"{name}\" 0 0", "-sketch"),
                     ($"bitmap \"{name}\" [0 0 1 1 2 2 3 3]", "bitmap"),
                 })
        {
            TherionCompileCopy.UnsafeReferences("a.th2", line, ["a.th2", name])
                .ShouldBe(plain ? [] : [new TherionUnsafeReference("a.th2", 1, by, name)]);
        }

        // A survey or a drawing may have any name it was sent under: it goes no further than the compiler.
        TherionCompileCopy.UnsafeReferences("a.th", $"input \"{name}.th2\"", ["a.th", name + ".th2"]).ShouldBeEmpty();
    }

    [Fact]
    public void What_was_sent_is_no_picture_unless_its_ending_says_so() =>
        TherionCompileCopy.UnsafeReferences("a.th2", "scrap s1 -sketch b.th2 0 0\nendscrap\nbitmap b 1", ["a.th2", "b.th2"])
            .ShouldBe([new TherionUnsafeReference("a.th2", 1, "-sketch"), new TherionUnsafeReference("a.th2", 3, "bitmap")]);

    [Theory]
    [InlineData("scrap s1 +sketch /etc/hostname 0 0", "-sketch")]
    [InlineData("scrap s1 -scale 1 xSketch /etc/hostname 0 0", "-sketch")]
    [InlineData("revise s1 _sketch /etc/hostname 0 0", "-sketch")]
    [InlineData("surface -bitmap /etc/hostname 1", "bitmap")]
    [InlineData("surface s xbitmap /etc/hostname 1", "bitmap")]
    [InlineData("revise s -bitmap /etc/hostname 1", "bitmap")]
    public void An_option_that_reads_a_picture_is_found_whatever_letter_it_begins_with(string line, string by) =>
        TherionCompileCopy.UnsafeReferences("a.th", line, ["a.th"]).ShouldBe([new TherionUnsafeReference("a.th", 1, by)]);

    [Fact]
    public void A_word_that_only_looks_like_such_an_option_is_left_alone() =>
        TherionCompileCopy.UnsafeReferences(
                "a.th", "scrap asketch -scale 1\nrevise asketch -title b\nsurvey asketch\nteam asketch\nmap a -sketches on", ["a.th"])
            .ShouldBeEmpty();

    [Fact]
    public void Commented_reads_are_not_read_by_the_compiler_and_are_not_refused()
    {
        TherionCompileCopy.UnsafeReferences(
                "inventata.th", "# input /etc/hostname\nsurvey a # input /etc/passwd\nendsurvey", ["inventata.th"])
            .ShouldBeEmpty();

        // A '#' inside quotes is not a comment, so what follows it is still read.
        TherionCompileCopy.UnsafeReferences("inventata.th", "input \"#/etc/hostname\"", ["inventata.th"])
            .ShouldHaveSingleItem().Command.ShouldBe("input");
    }

    [Fact]
    public void A_copy_for_somebodys_project_has_its_sketches_live_and_is_otherwise_the_same_text()
    {
        // Two kinds of line end and no end after the last line: each line keeps its own.
        var text = TopoDroidDefault.Replace("\n", "\r\n", StringComparison.Ordinal).Replace("encoding utf-8\r\n", "encoding utf-8\n", StringComparison.Ordinal);

        var copy = TherionCompileCopy.WithSketches(text, ["inventata-1p.th2"]);

        copy.ShouldBe(text
            .Replace("# input \"inventata-1p.th2\"", "input \"inventata-1p.th2\"", StringComparison.Ordinal)
            .Replace("# map m1p -projection plan\r\n  #   inventata-1p\r\n  # endmap", "map m1p -projection plan\r\n    inventata-1p\r\n  endmap", StringComparison.Ordinal));
        copy.ShouldContain("# fix 0 24.000000");
        TherionCompileCopy.WithSketches(text, []).ShouldBe(text);
    }

    [Fact]
    public void A_position_left_in_a_comment_is_found_by_its_line()
    {
        TherionCompileCopy.CommentedFixes(TopoDroidDefault).ShouldBe([4]);
        TherionCompileCopy.CommentedFixes("survey a\n  centreline\n    fix 0 1 2 3\n  endcentreline\nendsurvey\n").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("  # fix 0 24:12:30.5 46:06:10 500", new[] { 0 })]
    [InlineData("## FIX 0 \"24 12 30\" 46 500", new[] { 0 })]
    [InlineData("# fix 0 24.1 \\\n#   46.1 \\\r\n# 500\n# 501", new[] { 0, 1, 2 })]
    [InlineData("1 2 3\n# fix \\\n# 0 24.1 46.1 500", new[] { 1, 2 })]
    [InlineData("# fix 0 \\\n1 2 3 4 5", new[] { 0 })]
    [InlineData("# fix 1 [24 30 10] [46 6 10] 500", new[] { 0 })]
    [InlineData("comment\nfix 1 24.1 46.1 500\nfix 2 24.1 \\\n  46.1 500\nendcomment\nfix 3 24.1 46.1 500", new[] { 1, 2, 3 })]
    [InlineData("1 2 3\r# fix 1 24.1 46.1 500\r4 5 6\n# fix 2 24.1 46.1 500", new[] { 1, 3 })]
    [InlineData("comment a # fix 1 24.1\nfixed here in 1987\nendcomment", new int[0])]
    [InlineData("# fix this station again\n# fixed 0 1 2 3\n# prefix 0 1\n# the fix 0 was bad\n", new int[0])]
    public void A_position_in_a_comment_is_found_however_it_is_written(string text, int[] lines) =>
        TherionCompileCopy.CommentedFixes(text).ShouldBe(lines);

    [Theory]
    [InlineData("# a note \\\ninput b.th\nequate a b", new[] { "input b.th" })]
    [InlineData("1 2 3 # a note \\ \r\ninput b.th \\\r\nequate a b\r\n4 5 6", new[] { "input b.th \\", "equate a b" })]
    [InlineData("# fix 0 1 \\\n# 2 3\nequate a b", new string[0])]
    [InlineData("# a \\\n# b \\\nequate a b", new[] { "equate a b" })]
    [InlineData("data normal from to \\\n  length # of tape \n1 2 3 \"# \\\n4\"", new string[0])]
    [InlineData("# a note \\\n\nequate a b", new string[0])]
    [InlineData("a \\\u00e9\nequate a b\nc", new[] { "equate a b" })]
    [InlineData("a \\ \t\r\nequate a b", new string[0])]
    [InlineData("1 2 3\r4 5 6\r\n7 8 9", new[] { "4 5 6" })]
    [InlineData("# a note\requate a b\r# c\r\n", new[] { "equate a b" })]
    [InlineData("1 2 3\r\r# c\n4 5 6", new string[0])]
    public void The_lines_a_comment_takes_with_it_are_found(string text, string[] lines) =>
        TherionCompileCopy.SwallowedLines(text).ShouldBe(lines);

    [Theory]
    [InlineData(0, false, 3, SurveyCompileVerdict.Succeeded)]
    [InlineData(0, false, 1, SurveyCompileVerdict.Succeeded)]
    [InlineData(0, false, 0, SurveyCompileVerdict.NothingProduced)]
    [InlineData(0, true, 3, SurveyCompileVerdict.CompilerFailed)]
    [InlineData(1, false, 3, SurveyCompileVerdict.CompilerFailed)]
    [InlineData(-1, false, 0, SurveyCompileVerdict.CompilerFailed)]
    public void A_compile_counts_when_the_compiler_finished_cleanly_and_wrote_something_asked_for(
        int exitCode, bool logSaysFailed, int produced, SurveyCompileVerdict verdict) =>
        SurveyCompileOutcome.Judge(exitCode, logSaysFailed, produced).ShouldBe(verdict);

    [Fact]
    public void The_files_a_survey_names_are_those_the_compiler_opens() =>
        TherionCompileCopy.FilesNamed("input a.th\nINPUT \"b c.th\" # d\n# input e.th\nsource [f.th]\nin\\\nput g.th\nsource\nload h.th i.th\nsource j.th k.th\nimport l.3d\n")
            .ShouldBe(["a.th", "b c.th", "f.th", "g.th", "h.th", "i.th", "j.th", "k.th"]);

    [Fact]
    public void A_compiled_run_says_how_much_came_out_and_whether_it_was_drawn()
    {
        SurveyPipelineNotes.Compiled(3, 4, sketchesDrawn: true).ShouldBe("Compiled: 3 of 4 outputs produced and stored.");
        SurveyPipelineNotes.Compiled(4, 4, sketchesDrawn: false).ShouldContain("centreline only");
    }
}
