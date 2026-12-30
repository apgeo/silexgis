// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Text;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Infrastructure.Pipelines.Joins;
using Therion.Syntax;

namespace SilexGis.Api.Tests;

/// <summary>
/// What is refused before a repository's or an upload's files are given to a parser that calls itself:
/// a stack that runs out ends the whole process, and no test could report it.
/// </summary>
public sealed class PipelineJoinScanTests : IDisposable
{
    private readonly string root = JoinSurveys.Folder();

    public void Dispose() => Directory.Delete(root, recursive: true);

    private JoinScan Read(IReadOnlyDictionary<string, string> files, string entry = "main.th", JoinLimits? limits = null) =>
        JoinScan.Read(JoinSurveys.Tree(files), entry, root, limits ?? JoinLimits.Default, CancellationToken.None);

    private string RefusedWith(IReadOnlyDictionary<string, string> files, JoinLimits? limits = null, string entry = "main.th") =>
        Should.Throw<JoinRefusal>(() => Read(files, entry, limits)).Code;

    private static Dictionary<string, string> One(string text) => new() { ["main.th"] = text };

    [Theory]
    [InlineData("survey a")]
    [InlineData("SURVEY a")]
    [InlineData("group")]
    [InlineData("centreline")]
    [InlineData("centerline")]
    [InlineData("survey a\ncentreline\ngroup")]
    [InlineData("survey \\\n a")]
    public void Ten_thousand_blocks_inside_each_other_are_refused_and_the_process_goes_on(string opening)
    {
        RefusedWith(One(string.Concat(Enumerable.Repeat(opening + "\n", 10_000)))).ShouldBe(JoinCodes.TooDeep);

        // The same in a configuration, whose own parser hands the lines on.
        RefusedWith(
            new Dictionary<string, string> { ["thconfig"] = "source\n" + string.Concat(Enumerable.Repeat(opening + "\n", 10_000)) + "endsource\n" },
            entry: "thconfig").ShouldBe(JoinCodes.TooDeep);
    }

    [Fact]
    public void Blocks_are_counted_through_the_files_that_open_them()
    {
        var files = new Dictionary<string, string>();
        for (var i = 0; i < 40; i++)
        {
            files[i == 0 ? "main.th" : $"f{i}.th"] =
                string.Concat(Enumerable.Repeat("survey a\n", 20)) + $"input f{i + 1}.th\n" + string.Concat(Enumerable.Repeat("endsurvey\n", 20));
        }

        files["f40.th"] = "survey last\nendsurvey\n";

        RefusedWith(files).ShouldBe(JoinCodes.TooDeep);
    }

    [Fact]
    public void Files_that_each_read_the_next_one_twice_are_refused_in_less_than_a_second()
    {
        var files = new Dictionary<string, string>();
        for (var i = 0; i < 40; i++)
        {
            files[i == 0 ? "main.th" : $"f{i}.th"] = $"input f{i + 1}.th\ninput f{i + 1}.th\n";
        }

        files["f40.th"] = "survey last\nendsurvey\n";
        var watch = Stopwatch.StartNew();

        RefusedWith(files).ShouldBe(JoinCodes.TooManyReads);

        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(1));
    }

    [Theory]
    [InlineData("\"\"\"f{0}.th\"\"\"")]
    [InlineData("\"\"\"f{0}.th\"")]
    [InlineData("\"\"\"f{0}.th")]
    [InlineData("\"\"\"\"\"f{0}.th\"\"\"\"\"")]
    [InlineData("\"\"\"f{0}\"\"\" trailing")]
    public void A_file_named_in_quotes_inside_quotes_is_refused_before_anybody_follows_it(string named)
    {
        // Every file is read once in plain sight and names the next one twice more, for whoever takes
        // the quotes off a second time.
        static string Input(string named, int file) => "input " + named.Replace("{0}", file.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal) + "\n";
        var files = new Dictionary<string, string>
        {
            ["thconfig"] = string.Concat(Enumerable.Range(1, 40).Select(i => $"source f{i}.th\n")),
        };
        for (var i = 1; i <= 40; i++)
        {
            files[$"f{i}.th"] = Input(named, i + 1) + Input(named, i + 1);
        }

        var watch = Stopwatch.StartNew();

        RefusedWith(files, entry: "thconfig").ShouldBe(JoinCodes.OutsideReference);

        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(1));

        // Thousands of them, each inside as many blocks as one file may open.
        files["thconfig"] = string.Concat(Enumerable.Range(1, 3_000).Select(i => $"source f{i}.th\n"));
        for (var i = 1; i <= 3_000; i++)
        {
            files[$"f{i}.th"] = string.Concat(Enumerable.Repeat("group\n", 60)) + Input(named, i + 1) + string.Concat(Enumerable.Repeat("endgroup\n", 60));
        }

        RefusedWith(files, entry: "thconfig").ShouldBe(JoinCodes.OutsideReference);
    }

    [Fact]
    public void What_is_opened_is_what_was_counted_however_the_names_are_quoted()
    {
        string[] quoting =
        [
            "input {0}", "input \"{0}\"", "input \"{0}", "input {0}\"", "input \"\"{0}\"\"", "input \"\"\"{0}\"\"\"", "input  \"{0}\"  # aside",
            "input \"{0}\" more", "input {0} more", "input \" {0}\"", "input \"{0} \"", "input ./{0}", "input \"./{0}\"", "input \\\n  {0}", "INPUT {0}",
            "load {0}", "load \"{0}\"", "source {0}", "centreline\ninput {0}\nendcentreline", "scrap s\ninput {0}\nendscrap",
            "group\ninput \"{0}\"\nendgroup", "survey t\ninput {0}\nendsurvey", "survey\ninput {0}\nendsurvey", "# input {0}", "input {0}\\",
        ];
        string[] naming = ["source {0}", "source \"{0}\"", "source \"\"\"{0}\"\"\"", "source {0} \"{0}\"", "input {0}", "load \"{0}\"", "source\ninput {0}\nendsource"];
        var random = new Random(11);
        var (read, refused, twice) = (0, 0, 0);
        for (var round = 0; round < 1_500; round++)
        {
            // Each file names some of those after it, one of them a drawing and one not there.
            string Line(string[] forms, int file) => forms[random.Next(forms.Length)].Replace(
                "{0}", random.Next(12) switch { 0 => "d.th2", 1 => "gone.th", 2 => "sub.thconfig", _ => $"f{file + random.Next(1, 4)}" + (random.Next(3) == 0 ? "" : ".th") }, StringComparison.Ordinal);
            var files = new Dictionary<string, string>
            {
                ["thconfig"] = string.Concat(Enumerable.Range(0, 3).Select(i => Line(naming, 0) + "\n")),
                ["sub.thconfig"] = "source sub.th\n",
                ["sub.th"] = "group\nendgroup\n",
                ["d.th2"] = "scrap s\nendscrap\n",
            };
            for (var i = 1; i <= 8; i++)
            {
                files[$"f{i}.th"] = string.Concat(Enumerable.Range(0, random.Next(3)).Select(_ => Line(quoting, i) + "\n"));
            }

            JoinScan scan;
            try
            {
                scan = Read(files, "thconfig");
            }
            catch (JoinRefusal refusal)
            {
                refusal.Code.ShouldBe(JoinCodes.OutsideReference);
                refused++;
                continue;
            }

            // Whoever goes through the files opens none the scan did not read, and none more often.
            var everything = string.Join("\n---\n", files.Select(f => f.Key + ":\n" + f.Value));
            var outlined = new JoinOpenings(scan.Openings, CancellationToken.None);
            var outline = JoinOutline.Of(scan, outlined);
            outline.Scopes.Keys.ShouldBeSubsetOf(scan.Sources.Keys, everything);
            outline.Drawings.Select(d => d.Drawing).ShouldBeSubsetOf(scan.Drawings, everything);
            var gone = new JoinOpenings(scan.Openings, CancellationToken.None);
            var opened = JoinRehearsal.Of(scan, scan.Sources.Keys.ToHashSet(StringComparer.Ordinal), gone);
            opened.ShouldBeSubsetOf(scan.Sources.Keys, everything);
            read++;

            // And where every line is one they follow, exactly those, exactly as often.
            if (files.Values.All(f => !f.Contains("scrap s\ninput", StringComparison.Ordinal) && !f.Contains("centreline", StringComparison.Ordinal)
                && !f.Contains("survey\n", StringComparison.Ordinal) && !f.Contains("source\n", StringComparison.Ordinal))
                && files.Where(f => f.Key.EndsWith(".th", StringComparison.Ordinal)).All(f => !f.Value.Contains("sub.", StringComparison.Ordinal) && !f.Value.Contains("source", StringComparison.Ordinal)))
            {
                outline.Scopes.Keys.ShouldBe(scan.Sources.Keys, ignoreOrder: true, everything);
                outline.Drawings.Select(d => d.Drawing).Distinct().ShouldBe(scan.Drawings, ignoreOrder: true, everything);
                opened.ShouldBe(scan.Sources.Keys, ignoreOrder: true, everything);
                outlined.Opened.ShouldBe(scan.Openings, everything);
                twice++;
            }
        }

        // Every way a round can go was gone.
        (read > 200 && refused > 200 && twice > 50).ShouldBeTrue($"{read} read, {refused} refused, {twice} exact");
    }

    [Fact]
    public void A_reader_that_opened_more_than_was_counted_would_be_stopped_at_the_first_file_too_many()
    {
        var scan = Read(JoinSurveys.Project(), "thconfig");
        var files = scan.Sources.Keys.ToHashSet(StringComparer.Ordinal);

        Should.Throw<JoinRefusal>(() => JoinOutline.Of(scan, new JoinOpenings(scan.Openings - 1, CancellationToken.None))).Code.ShouldBe(JoinCodes.TooManyReads);
        Should.Throw<JoinRefusal>(() => JoinRehearsal.Of(scan, files, new JoinOpenings(files.Count - 1, CancellationToken.None))).Code.ShouldBe(JoinCodes.TooManyReads);

        // And one that was given up, at the next file.
        Should.Throw<OperationCanceledException>(() => JoinOutline.Of(scan, new JoinOpenings(scan.Openings, new CancellationToken(canceled: true))));
        Should.Throw<OperationCanceledException>(() => JoinRehearsal.Of(scan, files, new JoinOpenings(scan.Openings, new CancellationToken(canceled: true))));
    }

    [Fact]
    public void Files_that_opened_each_other_without_end_would_be_stopped_before_the_stack_is_used_up()
    {
        string? code = null;
        var openings = new JoinOpenings(long.MaxValue, CancellationToken.None);

        // Whenever a file may be opened, the deepest one there may be can still be parsed.
        var deepest = string.Concat(Enumerable.Repeat("survey a\n", JoinLimits.Default.OpenBlocks)) + string.Concat(Enumerable.Repeat("endsurvey\n", JoinLimits.Default.OpenBlocks));
        void Deeper(int level)
        {
            openings.Open("a.th");
            JoinScan.Parse("/a.th", deepest);
            Deeper(level + 1);
            GC.KeepAlive(level);
        }

        var thread = new Thread(() => code = Should.Throw<JoinRefusal>(() => Deeper(0)).Code, 1024 * 1024);
        thread.Start();
        thread.Join();

        code.ShouldBe(JoinCodes.TooDeep);
    }

    [Fact]
    public void Lines_that_name_files_that_are_not_there_are_counted_with_the_files()
    {
        var limits = new JoinLimits { Reads = 100 };

        Read(One(string.Concat(Enumerable.Range(0, 99).Select(i => $"input gone{i}.th\n"))), limits: limits).Openings.ShouldBe(100);
        RefusedWith(One(string.Concat(Enumerable.Range(0, 100).Select(i => $"input gone{i}.th\n"))), limits).ShouldBe(JoinCodes.TooManyReads);

        // As often as the file that holds them is read.
        RefusedWith(
            new Dictionary<string, string>
            {
                ["main.th"] = "input a.th\ninput a.th\ninput a.th\n",
                ["a.th"] = string.Concat(Enumerable.Range(0, 40).Select(i => $"input gone{i}.th\n")),
            },
            limits).ShouldBe(JoinCodes.TooManyReads);
    }

    [Fact]
    public void Files_that_read_each_other_in_a_circle_are_refused() =>
        RefusedWith(new Dictionary<string, string> { ["main.th"] = "input a.th\n", ["a.th"] = "input main.th\n" }).ShouldBe(JoinCodes.Circle);

    [Theory]
    [InlineData("/etc/hostname")]
    [InlineData("../../outside.th")]
    [InlineData("..\\outside.th")]
    [InlineData("~/outside.th")]
    public void A_line_that_names_a_file_outside_the_side_reads_nothing_and_says_nothing_of_it(string named)
    {
        // A file is really there, one folder above the side's own: were it looked for, it would be found.
        var outside = Path.Combine(root, "..", "outside.th");
        File.WriteAllText(outside, "survey outside\nendsurvey\n");
        try
        {
            var scan = Read(One($"survey a\ninput {named}\ninput \"{named}\"\nendsurvey\n"));

            scan.Sources.Keys.ShouldBe(["main.th"]);
            scan.Drawings.ShouldBeEmpty();

            // Told by its last part alone, just as a file that does not exist is.
            scan.Missing.ShouldAllBe(m => !m.Contains(Path.GetDirectoryName(root)!, StringComparison.Ordinal) && !m.StartsWith('/'));
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public void What_is_too_large_too_long_or_too_much_is_refused_each_with_its_code()
    {
        RefusedWith(One(new string('a', 2000) + "\n"), new JoinLimits { FileBytes = 1000 }).ShouldBe(JoinCodes.TooLarge);
        RefusedWith(new Dictionary<string, string> { ["main.th"] = "input a.th\n", ["a.th"] = new string('#', 900) }, new JoinLimits { SideBytes = 800 })
            .ShouldBe(JoinCodes.TooLarge);

        // Words are counted, and so are the ends of lines with nothing on them, once each however they are written.
        foreach (var end in (string[])["\n", "\r", "\r\n"])
        {
            var blank = string.Concat(Enumerable.Repeat(end, 900));
            RefusedWith(One(blank), new JoinLimits { FileWords = 899 }).ShouldBe(JoinCodes.TooLarge);
            Read(One(blank), limits: new JoinLimits { FileWords = 900, ReadWords = 900 }).Sources.Count.ShouldBe(1);
            RefusedWith(One(blank), new JoinLimits { ReadWords = 899 }).ShouldBe(JoinCodes.TooLarge);
        }

        RefusedWith(One(new string('a', JoinLimits.Default.LineCharacters + 1) + "\n")).ShouldBe(JoinCodes.LineTooLong);
        RefusedWith(One("survey a\n"), entry: "other.th").ShouldBe(JoinCodes.EntryMissing);
    }

    [Fact]
    public void Words_are_counted_as_often_as_their_file_is_read_and_without_reading_it()
    {
        double Count(Dictionary<string, string> files) => JoinWords.Count(JoinSurveys.Tree(files), "main.th", root, JoinLimits.Default, CancellationToken.None).AsRead;

        // Two words and an end of line; "a.th" holds four with its end, twice.
        Count(new Dictionary<string, string> { ["main.th"] = "input a.th\ninput a\ninput a.th2\ninput b.th\n", ["a.th"] = "1 2 3\n", ["a.th2"] = "1 2 3 4\n" }).ShouldBe(12 + 8);
        Count(new Dictionary<string, string> { ["main.th"] = "input a.th\n", ["a.th"] = "input main.th\n" }).ShouldBe(6);

        // Every way a file is brought in counts, and every file a line names.
        Count(new Dictionary<string, string> { ["main.th"] = "load a.th\nsource a.th a.th\n", ["a.th"] = "1 2 3\n" }).ShouldBe(7 + 12);

        var doubled = Enumerable.Range(0, 40).ToDictionary(i => i == 0 ? "main.th" : $"f{i}.th", i => $"input f{i + 1}.th\ninput f{i + 1}.th\n");
        doubled["f40.th"] = "survey last\nendsurvey\n";
        Count(doubled).ShouldBeGreaterThan(1e12);
        Should.Throw<JoinRefusal>(() => JoinWords.Check([(JoinSurveys.Tree(doubled), "main.th")], root, JoinLimits.Default, CancellationToken.None))
            .Code.ShouldBe(JoinCodes.TooManyReads);

        // What this process may take is known and something is left of it.
        JoinWords.MemoryForAReading().ShouldBeGreaterThan(0);
    }

    [Theory]
    [InlineData("utf-8", true)]
    [InlineData("iso8859-2", true)]
    [InlineData("cp1250", true)]
    [InlineData("cp932", false)]
    [InlineData("cp1200", false)]
    public void A_file_is_read_only_in_an_encoding_the_compiler_has(string encoding, bool read)
    {
        var files = One($"encoding {encoding}\nsurvey a\nendsurvey\n");
        if (read)
        {
            Read(files).Sources.Count.ShouldBe(1);
        }
        else
        {
            RefusedWith(files).ShouldBe(JoinCodes.EncodingUnknown);
        }
    }

    [Fact]
    public void A_file_of_two_bytes_a_letter_is_refused()
    {
        foreach (var encoding in new[] { Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes("survey a\nendsurvey\n")];
            Should.Throw<JoinRefusal>(() => JoinScan.Read(JoinTree.Of(new Dictionary<string, byte[]> { ["main.th"] = bytes }), "main.th", root, JoinLimits.Default, CancellationToken.None))
                .Code.ShouldBe(JoinCodes.EncodingUnknown);
        }
    }

    [Fact]
    public void The_lines_of_a_survey_are_measured_before_anything_looks_for_its_drawings_in_them()
    {
        var survey = JoinSurveys.Survey(JoinSurveys.New + "# map " + new string('a', JoinLimits.Default.LineCharacters) + "\n");

        Should.Throw<JoinRefusal>(() => JoinCopy.Drawn(survey, root, JoinLimits.Default)).Code.ShouldBe(JoinCodes.LineTooLong);
        Should.Throw<JoinRefusal>(() => JoinCopy.Drawn(JoinSurveys.Survey(), root, new JoinLimits { FileBytes = 100 })).Code.ShouldBe(JoinCodes.TooLarge);
    }

    [Fact]
    public void A_name_longer_than_is_kept_is_refused_with_its_own_code()
    {
        string Refused(Dictionary<string, string> files) =>
            Should.Throw<JoinRefusal>(() => JoinSide.Read(JoinSurveys.Tree(files), "thconfig", root, JoinLimits.Default, CancellationToken.None)).Code;
        var station = JoinSurveys.Project();
        station["caves/south.th"] = station["caves/south.th"].Replace("1 2 7.0", $"1 {new string('2', 290)} 7.0", StringComparison.Ordinal);
        Refused(station).ShouldBe(JoinCodes.NameTooLong);

        var file = JoinSurveys.Project();
        var path = string.Join('/', Enumerable.Repeat(new string('a', 100), 11)) + "/deep.th";
        file["caves/" + path] = JoinSurveys.South.Replace("south", "deep", StringComparison.Ordinal);
        file["caves/system.th"] = JoinSurveys.System.Replace("  input south.th\n", $"  input south.th\n  input {path}\n", StringComparison.Ordinal);
        Refused(file).ShouldBe(JoinCodes.NameTooLong);
    }

    [Fact]
    public void Four_megabytes_of_opening_words_without_an_end_are_answered_in_seconds()
    {
        var watch = Stopwatch.StartNew();

        foreach (var opening in new[] { "map m\n", "layout l\n", "surface\n", "comment\n", "grade g\n" })
        {
            Should.Throw<JoinRefusal>(() => Read(One(string.Concat(Enumerable.Repeat(opening, 4_000_000 / opening.Length)))));
        }

        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void The_depth_counted_is_the_depth_the_parser_goes_to()
    {
        string[] words =
        [
            "survey a", "endsurvey", "centreline", "centerline", "endcentreline", "endcenterline", "group", "endgroup", "map m", "endmap",
            "layout l", "endlayout", "surface", "endsurface", "comment", "endcomment", "grade g", "endgrade", "scan", "endscan", "scrap s", "endscrap",
            "equate 1 2", "1 2 3 4 5", "input x", "# survey b", "survey \\\n  c", "SURVEY d", "EndSurvey", "source", "endsource", "code tex-map",
            "endcode", "line wall", "endline", "area water", "endarea", "lookup z", "endlookup", "\"survey\" q", "survey", "  group  # endgroup",
        ];
        var random = new Random(20261229);
        var deep = 0;
        for (var i = 0; i < 20_000; i++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(1, 25)).Select(_ => words[random.Next(words.Length)] + "\n"));

            var counted = JoinBlockDepth.OfSurvey(JoinBlockDepth.Heads(new TherionTokenizer().Tokenize("/x/main.th", text)));
            var real = DepthOf(new ThParser().Parse("/x/main.th", text).Value!.Children);

            // Counting one too many refuses a file nobody writes; one too few is what must never happen.
            counted.ShouldBeGreaterThanOrEqualTo(real, text);
            counted.ShouldBeLessThanOrEqualTo(real + 1, text);
            deep = Math.Max(deep, real);
        }

        deep.ShouldBeGreaterThan(5);
    }

    private static int DepthOf(IEnumerable<TherionNode> nodes) => nodes.Select(n => n switch
    {
        SurveyCommand survey => 1 + DepthOf(survey.Children),
        CentrelineCommand centreline => 1 + DepthOf(centreline.Children),
        GroupCommand group => 1 + DepthOf(group.Children),
        _ => 0,
    }).DefaultIfEmpty(0).Max();

    [Fact]
    public void An_ordinary_project_is_read_with_its_drawings_and_without_what_nothing_reads()
    {
        var files = JoinSurveys.Project();
        files["caves/old.th"] = string.Concat(Enumerable.Repeat("survey a\n", 10_000));

        var scan = Read(files, "thconfig");

        scan.Sources.Keys.Order(StringComparer.Ordinal).ShouldBe(["caves/north.th", "caves/south.th", "caves/system.th", "thconfig"]);
        scan.Drawings.ShouldBe(["caves/north.th2"]);
        scan.Missing.ShouldBeEmpty();
    }

    [Fact]
    public void Bytes_that_are_no_text_are_refused_or_read_and_never_end_the_process()
    {
        var random = new Random(7);
        for (var i = 0; i < 200; i++)
        {
            var bytes = new byte[random.Next(1, 4000)];
            random.NextBytes(bytes);
            try
            {
                JoinScan.Read(JoinTree.Of(new Dictionary<string, byte[]> { ["main.th"] = bytes }), "main.th", root, JoinLimits.Default, CancellationToken.None);
            }
            catch (JoinRefusal)
            {
            }
        }

        // A name with letters no file system path is built of.
        Read(One("input \"a\u0000b.th\"\ninput \"" + new string('x', 5000) + ".th\"\n")).Sources.Count.ShouldBe(1);
    }

    [Fact]
    public void The_stations_of_one_side_are_limited()
    {
        var shots = new StringBuilder("survey a\ncentreline\ndata normal from to length compass clino\n");
        for (var i = 0; i < 60; i++)
        {
            shots.Append(System.Globalization.CultureInfo.InvariantCulture, $"{i} {i + 1} 1 0 0\n");
        }

        Should.Throw<JoinRefusal>(() => JoinSide.Read(
                JoinSurveys.Tree(One(shots + "endcentreline\nendsurvey\n")), "main.th", root, new JoinLimits { Stations = 50 }, CancellationToken.None))
            .Code.ShouldBe(JoinCodes.TooManyStations);
    }
}
