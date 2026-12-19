// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Shouldly;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>What the reader takes for a word, where it looks for the file a word names, and the walk over a tree.</summary>
public class MentionReaderTests
{
    private static List<string> Words(string text) => [.. MentionReader.Words(text)];

    private static IReadOnlyCollection<string> Edges(MentionIndex index, string word, string from = "", string config = "") =>
        MentionReader.Resolve(word, from, config, index).Files;

    // ---- words ----

    [Fact]
    public void A_name_with_parentheses_or_a_comma_is_one_word_as_Therion_reads_it()
    {
        var words = Words("input plan(old).th2\nsource a,b.th\n");

        words.ShouldContain("plan(old).th2");
        words.ShouldContain("a,b.th");
    }

    [Fact]
    public void Separators_split_a_word_too_so_a_name_inside_punctuation_is_found()
    {
        var words = Words("\\input{caves/a.tex};x=[b.th],<c.mp>'d.th2'");

        words.ShouldContain("caves/a.tex");
        words.ShouldContain("b.th");
        words.ShouldContain("c.mp");
        words.ShouldContain("d.th2");
        words.ShouldContain("\\input");
    }

    [Fact]
    public void A_quoted_name_with_a_space_is_one_word()
    {
        Words("source \"my cave/main survey.th\"\n").ShouldContain("my cave/main survey.th");
    }

    [Fact]
    public void Three_quoted_names_on_one_line_are_each_a_word()
    {
        var words = Words("x \"one a.th\" \"two b.th\" \"three c.th\"\n");

        words.ShouldContain("one a.th");
        words.ShouldContain("two b.th");
        words.ShouldContain("three c.th");
    }

    [Fact]
    public void A_quote_on_another_line_does_not_close_a_span()
    {
        Words("a \"first\nsecond\" b\n").ShouldNotContain("first\nsecond");
    }

    [Fact]
    public void A_braced_name_with_a_space_is_one_word_and_an_inner_brace_opens_a_new_span()
    {
        Words("\\input{my file.tex}\n").ShouldContain("my file.tex");
        var nested = Words("{outer {inner name.tex} rest}\n");
        nested.ShouldContain("inner name.tex");
        nested.ShouldNotContain("outer {inner name.tex");
    }

    [Fact]
    public void A_name_in_a_comment_counts()
    {
        Words("# the old plan was plan-old.th2\n").ShouldContain("plan-old.th2");
        Words("% \\input{header.tex}\n").ShouldContain("header.tex");
    }

    [Fact]
    public void A_long_word_is_kept_and_only_one_longer_than_any_path_is_dropped()
    {
        var kept = new string('k', 300);
        var dropped = new string('d', 40_000);

        var words = Words($"{kept} {dropped}");

        words.ShouldContain(kept);
        words.ShouldNotContain(dropped);
        words.ShouldAllBe(w => w.Length <= MentionReader.MaxWordLength);
    }

    [Fact]
    public void A_quoted_name_with_a_tab_or_another_control_character_is_a_word_as_Therion_takes_it()
    {
        Words("input \"a\tb.th\" c.th").ShouldContain("a\tb.th");
        Words("input \"a\u0001b.th\" c.th").ShouldContain("a\u0001b.th");
        Words("input \"a\u0001b.th\" c.th").ShouldContain("c.th");
    }

    [Theory]
    [InlineData("input [side passage.th]\n", "side passage.th")]
    [InlineData("input [outer [inner] name.th] x\n", "outer [inner] name.th")]
    [InlineData("input \"side passage.th\n", "side passage.th")]
    [InlineData("input [side passage.th\n", "side passage.th")]
    [InlineData("input \"say \"\"hi\"\".th\"\n", "say \"hi\".th")]
    [InlineData("input [side \\\r\n  passage.th]\n", "side   passage.th")]
    [InlineData("input upper\u3000level.th\n", "upper\u3000level.th")]
    [InlineData("input plan\u00a0b.th\n", "plan\u00a0b.th")]
    public void A_name_as_Therion_splits_its_line_is_a_word(string text, string name) => Words(text).ShouldContain(name);

    [Fact]
    public void A_long_run_of_continued_lines_is_one_line()
    {
        var text = "input [" + string.Concat(Enumerable.Repeat("a\\\n", 20_000)) + "b.th]\n";

        Words(text).ShouldContain(new string('a', 20_000) + "b.th");
    }

    [Fact]
    public void Therion_splits_only_below_U_0021_but_the_other_rules_still_split_at_any_white_space()
    {
        var words = Words("input upper\u3000level.th\n");

        words.ShouldContain("upper\u3000level.th");
        words.ShouldContain("upper");
        words.ShouldContain("level.th");
    }

    [Theory]
    [InlineData("\\input ../../tex/macros.tex% a comment\n", "../../tex/macros.tex")]
    [InlineData("\\input ../../tex/parts/extra\\relax\n", "../../tex/parts/extra")]
    [InlineData("\\input name.tex%\n", "name.tex")]
    public void A_TeX_name_ends_at_a_comment_or_at_the_next_control_sequence(string text, string name) => Words(text).ShouldContain(name);

    [Fact]
    public void A_line_of_quotes_gives_no_more_words_than_it_has_quotes()
    {
        var line = new string('"', 100_000);

        // Each quote closes one empty span and opens the next: nothing quadratic, and nothing kept.
        Words(line).Count.ShouldBeLessThanOrEqualTo(100_000);
        Words("\"a\"\"b\"\"c\"").Where(w => w is "a" or "b" or "c").Distinct().Count().ShouldBe(3);
    }

    [Theory]
    [InlineData("./a.th", "a.th")]
    [InlineData("././caves\\x.th", "caves/x.th")]
    [InlineData("..\\b.th", "../b.th")]
    [InlineData("./", null)]
    [InlineData("../..", null)]
    [InlineData(".", null)]
    public void A_word_is_normalised_as_a_path(string word, string? path) =>
        MentionReader.Normalise(word).ShouldBe(path);

    // ---- resolving ----

    private static readonly MentionIndex Tree = new([
        "main.thconfig",
        "header.tex",
        "caves/demo/demo.th",
        "caves/demo/plan.th2",
        "caves/demo/plan.TH2",
        "caves/demo/symbols.mp",
        "maps/fonts.mf",
        "caves/demo/only-here.th",
        "caves/shared.th",
        "caves/other/demo.th",
        "maps/a.tex",
        "maps/images/one.png",
        "maps/images/deep/two.png",
        "lib/demo/z.th",
        "only-at-root.th",
        "config/only-beside-config.th",
        "config/demo.thconfig",
    ]);

    [Fact]
    public void The_mentioning_files_directory_finds_what_only_it_can()
    {
        Edges(Tree, "only-here.th", from: "caves/demo").ShouldBe(["caves/demo/only-here.th"]);
        Edges(Tree, "only-here.th").ShouldBeEmpty();
    }

    [Fact]
    public void The_root_finds_what_only_it_can()
    {
        Edges(Tree, "only-at-root.th", from: "caves/demo", config: "config").ShouldBe(["only-at-root.th"]);
    }

    [Fact]
    public void The_configurations_directory_finds_what_only_it_can()
    {
        Edges(Tree, "only-beside-config.th", from: "caves/demo", config: "config").ShouldBe(["config/only-beside-config.th"]);
        Edges(Tree, "only-beside-config.th", from: "caves/demo").ShouldBeEmpty();
    }

    [Fact]
    public void A_word_that_resolves_from_two_directories_is_an_edge_to_both_files()
    {
        Edges(Tree, "demo.th", from: "caves/demo", config: "caves/other")
            .ShouldBe(["caves/demo/demo.th", "caves/other/demo.th"], ignoreOrder: true);
    }

    [Theory]
    [InlineData("caves/demo/demo", "caves/demo/demo.th")]
    [InlineData("caves/demo/symbols", "caves/demo/symbols.mp")]
    [InlineData("maps/a", "maps/a.tex")]
    [InlineData("config/demo", "config/demo.thconfig")]
    [InlineData("maps/fonts", "maps/fonts.mf")]
    public void A_name_written_without_its_extension_is_found_with_each_one(string word, string file) =>
        Edges(Tree, word).ShouldContain(file);

    [Fact]
    public void A_name_without_extension_finds_the_two_drawings_that_differ_only_in_case()
    {
        Edges(Tree, "caves/demo/plan").ShouldBe(["caves/demo/plan.th2", "caves/demo/plan.TH2"], ignoreOrder: true);
    }

    [Fact]
    public void Dot_dot_inside_the_repository_is_followed()
    {
        Edges(Tree, "../shared.th", from: "caves/demo").ShouldContain("caves/shared.th");
    }

    [Fact]
    public void A_case_difference_is_a_match_and_two_files_that_differ_only_in_case_both_match()
    {
        Edges(Tree, "CAVES/DEMO/DEMO.TH").ShouldBe(["caves/demo/demo.th"]);
        Edges(Tree, "caves/demo/plan.th2").ShouldBe(["caves/demo/plan.th2", "caves/demo/plan.TH2"], ignoreOrder: true);
    }

    [Fact]
    public void A_directory_takes_every_file_under_it()
    {
        Edges(Tree, "maps/images").ShouldBe(["maps/images/one.png", "maps/images/deep/two.png"], ignoreOrder: true);
        Edges(Tree, "images", from: "maps").ShouldBe(["maps/images/one.png", "maps/images/deep/two.png"], ignoreOrder: true);
    }

    [Fact]
    public void A_backslash_is_a_separator()
    {
        Edges(Tree, "caves\\demo\\demo.th").ShouldBe(["caves/demo/demo.th"]);
    }

    [Fact]
    public void A_word_through_the_compiles_own_directory_takes_every_file_of_its_name_and_is_counted_outside()
    {
        var found = MentionReader.Resolve("../project/caves/shared.th", "", "", Tree);

        found.Files.ShouldBe(["caves/shared.th"]);
        found.Outside.ShouldBeTrue();
        found.Absolute.ShouldBeFalse();
    }

    [Fact]
    public void A_tex_input_two_levels_up_takes_every_file_of_its_name()
    {
        var found = MentionReader.Resolve("../../maps/a.tex", "", "", Tree);

        found.Files.ShouldBe(["maps/a.tex"]);
        found.Outside.ShouldBeTrue();
    }

    [Fact]
    public void A_word_that_climbs_out_of_one_directory_only_still_takes_every_file_of_its_name()
    {
        // Inside from the drawings' folder, out from the root: both the file it resolves to and every
        // file of its name are edges, since which of them the compile reads is not known.
        var found = MentionReader.Resolve("../demo/demo.th", "caves/other", "", Tree);

        found.Files.ShouldBe(["caves/demo/demo.th", "caves/other/demo.th"], ignoreOrder: true);
        found.Outside.ShouldBeTrue();
    }

    [Theory]
    [InlineData("/srv/silexgis/work/project/caves/shared.th")]
    [InlineData("C:\\work\\project\\caves\\shared.th")]
    public void An_absolute_word_takes_every_file_of_its_name_and_is_counted_absolute(string word)
    {
        var found = MentionReader.Resolve(word, "", "", Tree);

        found.Files.ShouldBe(["caves/shared.th"]);
        found.Absolute.ShouldBeTrue();
        found.Outside.ShouldBeFalse();
    }

    [Fact]
    public void A_word_that_leaves_and_names_a_directory_takes_every_directory_of_that_name()
    {
        MentionReader.Resolve("../../demo", "", "", Tree).Files.ShouldBe(
            [
                "caves/demo/demo.th", "caves/demo/plan.th2", "caves/demo/plan.TH2", "caves/demo/symbols.mp", "caves/demo/only-here.th",
                "lib/demo/z.th", "caves/other/demo.th", "config/demo.thconfig",
            ],
            ignoreOrder: true);
    }

    [Fact]
    public void A_word_of_dots_and_slashes_names_nothing_not_even_the_root()
    {
        Edges(Tree, "./").ShouldBeEmpty();
        Edges(Tree, "caves/..").ShouldBeEmpty();
    }

    // ---- the walk ----

    private static MentionReading Walk(
        Dictionary<string, string> texts, string configuration = "main.thconfig", MentionBudget? budget = null,
        IReadOnlySet<string>? binary = null, IReadOnlySet<string>? tooLarge = null, IReadOnlySet<string>? unreadable = null,
        Func<string, byte[]>? bytes = null, List<string>? read = null)
    {
        var all = texts.Keys.Concat(binary ?? new HashSet<string>()).Concat(tooLarge ?? new HashSet<string>()).Concat(unreadable ?? new HashSet<string>());
        return MentionReader.Walk(
            new MentionIndex(all.Distinct()),
            configuration,
            path =>
            {
                read?.Add(path);
                if (binary?.Contains(path) == true)
                {
                    return new MentionFile(MentionFileKind.Binary);
                }

                if (tooLarge?.Contains(path) == true)
                {
                    return new MentionFile(MentionFileKind.TooLarge);
                }

                if (unreadable?.Contains(path) == true)
                {
                    return new MentionFile(MentionFileKind.Unreadable);
                }

                return new MentionFile(MentionFileKind.Text, bytes?.Invoke(path) ?? Encoding.UTF8.GetBytes(texts[path]));
            },
            budget ?? MentionBudget.Default,
            CancellationToken.None);
    }

    [Fact]
    public void The_walk_follows_mentions_three_deep_and_lists_nothing_unmentioned_in_ordinal_order()
    {
        var reading = Walk(new()
        {
            ["main.thconfig"] = "source caves/Cave.th\n",
            ["caves/Cave.th"] = "input parts/b.th\n",
            ["caves/parts/b.th"] = "input deep/a\n",
            ["caves/parts/deep/a.th"] = "survey a\nendsurvey\n",
            ["unmentioned.th"] = "survey x\nendsurvey\n",
        });

        reading.Complete.ShouldBeTrue();
        reading.Reason.ShouldBeNull();
        reading.Files.ShouldBe(["caves/Cave.th", "caves/parts/b.th", "caves/parts/deep/a.th", "main.thconfig"]);
        reading.TextFilesRead.ShouldBe(4);
    }

    [Fact]
    public void A_top_level_therion_ini_is_listed_though_nothing_mentions_it()
    {
        Walk(new() { ["main.thconfig"] = "source a.th\n", ["a.th"] = "", ["therion.ini"] = "language en\n" })
            .Files.ShouldContain("therion.ini");
        Walk(new() { ["main.thconfig"] = "source a.th\n", ["a.th"] = "", ["sub/therion.ini"] = "language en\n" })
            .Files.ShouldNotContain("sub/therion.ini");
    }

    [Fact]
    public void A_name_in_a_data_file_is_looked_for_from_the_directory_of_a_nested_configuration_that_sources()
    {
        // Therion adds the directory of every configuration with a source line to the search path its
        // data files' names are tried along: data/main.th's extra.th is cfg/extra.th.
        var reading = Walk(
            new()
            {
                ["thconfig"] = "encoding utf-8\ninput cfg/all.thconfig\n",
                ["cfg/all.thconfig"] = "source ../data/main.th\n",
                ["data/main.th"] = "survey main\n  input extra.th\nendsurvey\n",
                ["cfg/extra.th"] = "survey extra\nendsurvey\n",
                ["elsewhere/extra.th"] = "survey other\nendsurvey\n",
            },
            configuration: "thconfig");

        reading.Complete.ShouldBeTrue();
        reading.Files.ShouldBe(["cfg/all.thconfig", "cfg/extra.th", "data/main.th", "thconfig"]);
    }

    [Fact]
    public void A_name_in_a_text_read_before_a_sourcing_directory_was_found_is_tried_from_it_without_reading_the_text_again()
    {
        // a.th is read before deep/x/cfg.thconfig, whose source line makes deep/x a place a.th's names
        // are tried from too; the order the walk met them in does not matter.
        var read = new List<string>();
        var reading = Walk(
            new()
            {
                ["thconfig"] = "source a.th\ninput deep/x/cfg.thconfig\n",
                ["a.th"] = "survey a\n  input shared.th\nendsurvey\n",
                ["deep/x/cfg.thconfig"] = "source ../../a.th\n",
                ["deep/x/shared.th"] = "survey shared\nendsurvey\n",
            },
            configuration: "thconfig",
            read: read);

        reading.Complete.ShouldBeTrue();
        reading.Files.ShouldContain("deep/x/shared.th");
        read.Count(p => p == "a.th").ShouldBe(1);
        reading.TextFilesRead.ShouldBe(4);
    }

    [Fact]
    public void A_word_tried_from_a_sourcing_directory_costs_once_more_for_it()
    {
        var reading = Walk(
            new()
            {
                ["conf/main.thconfig"] = "input ../cfg/all.thconfig\n",
                ["cfg/all.thconfig"] = "source ../data/main.th\n",
                ["data/main.th"] = "input extra.th\n",
                ["cfg/extra.th"] = "",
            },
            configuration: "conf/main.thconfig");

        // Two words a text, once each; then, from cfg, the two path words met so far once more each when
        // cfg is found, and extra.th once more when it is met. "input" and "source" name nothing here.
        reading.Complete.ShouldBeTrue();
        reading.WordsTried.ShouldBe(6 + 2 + 1);
    }

    [Theory]
    [InlineData("caves/demo/demo.th", true)]
    [InlineData("elsewhere/DEMO", true)]
    [InlineData("x/images", true)]
    [InlineData("caves/..", true)]
    [InlineData("caves/.", true)]
    [InlineData("anywhere/only-at-root", true)]
    [InlineData("anywhere/FONTS", true)]
    [InlineData("survey", false)]
    [InlineData("12.50", false)]
    [InlineData("caves/nothing-of-that-name.th", false)]
    public void A_word_may_name_something_only_by_a_last_segment_the_tree_has(string path, bool may) => Tree.MayName(path).ShouldBe(may);

    [Fact]
    public void A_top_level_therion_ini_that_sets_a_source_path_ends_the_walk_incomplete()
    {
        var reading = Walk(new()
        {
            ["main.thconfig"] = "source main.th\n",
            ["main.th"] = "survey main\n  input shared.th\nendsurvey\n",
            ["therion.ini"] = "source-path \"liba:libb\"\n",
            ["libb/shared.th"] = "survey shared\nendsurvey\n",
        });

        reading.Complete.ShouldBeFalse();
        reading.Reason.ShouldBe(TherionInputs.SearchPath);
        reading.Files.ShouldBeEmpty();
        Walk(new() { ["main.thconfig"] = "source a.th\n", ["a.th"] = "", ["therion.ini"] = "language en\n" }).Complete.ShouldBeTrue();
        Walk(new() { ["main.thconfig"] = "source a.th\ninput sub/therion.ini\n", ["a.th"] = "", ["sub/therion.ini"] = "source-path lib\n" })
            .Complete.ShouldBeTrue();
    }

    [Theory]
    [InlineData("odd.th")]
    [InlineData("odd.TH2")]
    [InlineData("odd.thconfig")]
    [InlineData("odd.tex")]
    [InlineData("odd.mp")]
    [InlineData("odd.mf")]
    [InlineData("sub/therion.ini")]
    public void A_text_Therion_reads_that_holds_a_zero_byte_ends_the_walk_unreadable(string name)
    {
        var reading = Walk(new() { ["main.thconfig"] = $"source a.th\ninput {name}\n", ["a.th"] = "" }, binary: new HashSet<string> { name });

        reading.Complete.ShouldBeFalse();
        reading.Reason.ShouldBe(TherionInputs.Unreadable);
    }

    [Fact]
    public void A_configuration_or_a_top_level_therion_ini_that_holds_a_zero_byte_ends_the_walk_unreadable()
    {
        Walk(new() { ["thconfig"] = "" }, configuration: "thconfig", binary: new HashSet<string> { "thconfig" })
            .Reason.ShouldBe(TherionInputs.Unreadable);
        Walk(new() { ["main.thconfig"] = "source a.th\n", ["a.th"] = "" }, binary: new HashSet<string> { "therion.ini" })
            .Reason.ShouldBe(TherionInputs.Unreadable);
    }

    [Fact]
    public void A_configuration_that_is_not_in_the_tree_ends_the_walk_incomplete()
    {
        var reading = Walk(new() { ["main.thconfig"] = "source a.th\n", ["a.th"] = "" }, configuration: "missing.thconfig");

        reading.Complete.ShouldBeFalse();
        reading.Reason.ShouldBe(TherionInputs.Unreadable);
        reading.Files.ShouldBeEmpty();
    }

    [Fact]
    public void A_file_that_is_not_text_is_listed_and_never_read_for_words()
    {
        var read = new List<string>();
        var reading = Walk(
            new() { ["main.thconfig"] = "source a.th\n", ["a.th"] = "scrap s -sketch pic.png 0 0\n" },
            binary: new HashSet<string> { "pic.png" },
            read: read);

        reading.Files.ShouldContain("pic.png");
        reading.TextFilesRead.ShouldBe(2);
    }

    [Fact]
    public void A_text_file_too_large_ends_the_walk_incomplete_with_nothing_listed()
    {
        var reading = Walk(new() { ["main.thconfig"] = "source big.th\n" }, tooLarge: new HashSet<string> { "big.th" });

        reading.Complete.ShouldBeFalse();
        reading.Reason.ShouldBe(TherionInputs.TextTooLarge);
        reading.Files.ShouldBeEmpty();
    }

    [Fact]
    public void A_file_that_cannot_be_read_ends_the_walk_incomplete()
    {
        Walk(new() { ["main.thconfig"] = "source odd.th\n" }, unreadable: new HashSet<string> { "odd.th" })
            .Reason.ShouldBe(TherionInputs.Unreadable);
    }

    [Fact]
    public void Text_that_is_not_utf8_ends_the_walk_only_when_a_name_is_not_ascii()
    {
        byte[] Latin(string path) => path == "a.th" ? [0x73, 0x75, 0x72, 0x76, 0x65, 0x79, 0x20, 0xe9, 0x0a] : Encoding.UTF8.GetBytes("source a.th\n");

        Walk(new() { ["main.thconfig"] = "", ["a.th"] = "" }, bytes: Latin).Complete.ShouldBeTrue();
        var reading = Walk(new() { ["main.thconfig"] = "", ["a.th"] = "", ["peșteră.th"] = "" }, bytes: Latin);
        reading.Complete.ShouldBeFalse();
        reading.Reason.ShouldBe(TherionInputs.NamesNotComparable);
    }

    [Fact]
    public void Past_the_budget_of_text_words_or_files_the_walk_ends_incomplete()
    {
        var texts = new Dictionary<string, string> { ["main.thconfig"] = "source a.th\nsource b.th\n", ["a.th"] = "x y z\n", ["b.th"] = "" };

        Walk(texts, budget: new MentionBudget(10, 1000, 100)).Reason.ShouldBe(TherionInputs.Budget);
        Walk(texts, budget: new MentionBudget(1000, 3, 100)).Reason.ShouldBe(TherionInputs.Budget);
        Walk(texts, budget: new MentionBudget(1000, 1000, 2)).Reason.ShouldBe(TherionInputs.Budget);
        Walk(texts, budget: new MentionBudget(1000, 1000, 100)).Complete.ShouldBeTrue();
    }

    [Fact]
    public void A_cancelled_walk_throws()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Should.Throw<OperationCanceledException>(() => MentionReader.Walk(
            new MentionIndex(["main.thconfig"]), "main.thconfig", _ => new MentionFile(MentionFileKind.Text, []), MentionBudget.Default, cancelled.Token));
    }

    [Theory]
    [InlineData(new byte[] { 0x61, 0x62 }, true)]
    [InlineData(new byte[] { 0x61, 0x00, 0x62 }, false)]
    [InlineData(new byte[0], true)]
    public void Text_is_a_start_without_a_zero_byte(byte[] head, bool text) => MentionReader.IsText(head).ShouldBe(text);

    [Fact]
    public void A_zero_byte_past_the_first_eight_kilobytes_does_not_make_a_file_binary()
    {
        var bytes = new byte[MentionReader.TextProbeBytes + 10];
        Array.Fill(bytes, (byte)'a');
        bytes[^1] = 0;

        MentionReader.IsText(bytes).ShouldBeTrue();
    }
}
