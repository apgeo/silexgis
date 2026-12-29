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
        RefusedWith(One(new string('a', JoinLimits.Default.LineCharacters + 1) + "\n")).ShouldBe(JoinCodes.LineTooLong);
        RefusedWith(One("survey a\n"), entry: "other.th").ShouldBe(JoinCodes.EntryMissing);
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
