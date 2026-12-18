// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Planning;

namespace SilexGis.Api.Tests;

/// <summary>
/// The pipeline file's YAML: what is accepted, what is refused with which code and where, and that
/// a hostile file is refused within the reader's caps rather than after reading it whole.
/// </summary>
/// <remarks>Every file here is invented by the test.</remarks>
public sealed class PipelineYamlReaderTests
{
    private static PipelineYamlDocument Read(string text) => PipelineYamlReader.Read(Encoding.UTF8.GetBytes(text));

    private static void ShouldRefuse(PipelineYamlDocument read, string code, int? line, int? column)
    {
        var problem = read.Problem.ShouldNotBeNull($"expected {code}");
        problem.Code.ShouldBe(code);
        (problem.Line, problem.Column).ShouldBe((line, column), $"{code}: {problem.Message}");
        read.Root.ShouldBeNull();
        PipelineFailureSentences.Codes.ShouldContain(code);
    }

    private static JsonObject Accepted(string text)
    {
        var read = Read(text);
        read.Problem.ShouldBeNull(read.Problem?.Message);
        return read.Root.ShouldNotBeNull();
    }

    // Marks count from 1: the first character of the file is line 1, column 1.
    [Fact]
    public void Lines_and_columns_count_from_one()
    {
        var read = Read("version: 1\n");

        read.Positions.Find("").ShouldBe(new FilePosition(1, 1));
        read.Positions.Find("/version").ShouldBe(new FilePosition(1, 10, 1, 1));
    }

    [Fact]
    public void Positions_of_nested_values_and_their_keys_are_where_they_start()
    {
        var read = Read("kind: therion-project\ntargets:\n  - id: main\n    scale: 250\n    outputs: [lox, 3d]\n");

        read.Positions.Find("/targets").ShouldBe(new FilePosition(3, 3, 2, 1));
        read.Positions.Find("/targets/0").ShouldBe(new FilePosition(3, 5));
        read.Positions.Find("/targets/0/scale").ShouldBe(new FilePosition(4, 12, 4, 5));
        read.Positions.Find("/targets/0/outputs/1").ShouldBe(new FilePosition(5, 20));
    }

    [Fact]
    public void Block_and_flow_forms_of_one_document_give_the_same_json()
    {
        var block = Accepted("version: 1\nkind: therion-project\ntargets:\n  - id: main\n    thconfig: a/b.thconfig\n    outputs:\n      - lox\n      - id: plan\n        export:\n          type: map\n          format: pdf\n          projection: plan\n");
        var flow = Accepted("{version: 1, kind: therion-project, targets: [{id: main, thconfig: a/b.thconfig, outputs: [lox, {id: plan, export: {type: map, format: pdf, projection: plan}}]}]}");

        block.ToJsonString().ShouldBe(flow.ToJsonString());
        block.ToJsonString().ShouldBe("""{"version":1,"kind":"therion-project","targets":[{"id":"main","thconfig":"a/b.thconfig","outputs":["lox",{"id":"plan","export":{"type":"map","format":"pdf","projection":"plan"}}]}]}""");
    }

    [Fact]
    public void Members_keep_the_files_order()
    {
        Accepted("z: 1\na: 2\nm: 3\n").Select(m => m.Key).ShouldBe(["z", "a", "m"]);
    }

    [Fact]
    public void Comments_quoted_and_block_scalars_and_explicit_document_markers_are_accepted()
    {
        var root = Accepted("# yaml-language-server: $schema=https://gis.example.org/schema.json\n---\na: 'single' # a comment\nb: \"double\"\nc: |\n  literal\n  text\nd: >\n  folded\n  text\n...\n");

        root["a"]!.GetValue<string>().ShouldBe("single");
        root["b"]!.GetValue<string>().ShouldBe("double");
        root["c"]!.GetValue<string>().ShouldBe("literal\ntext\n");
        root["d"]!.GetValue<string>().ShouldBe("folded text\n");
    }

    [Fact]
    public void Only_plain_scalars_are_resolved_and_only_those_that_did_not_become_text_are_listed()
    {
        var read = Read("a: 1\nb: '1'\nc: x\nd: ~\ne: true\nf: 250.0\ng: |\n  12\nh:\n");
        var root = read.Root.ShouldNotBeNull();

        root["a"]!.GetValue<long>().ShouldBe(1);
        root["b"]!.GetValue<string>().ShouldBe("1");
        root["c"]!.GetValue<string>().ShouldBe("x");
        root["d"].ShouldBeNull();
        root.ContainsKey("d").ShouldBeTrue();
        root["e"]!.GetValue<bool>().ShouldBeTrue();
        root["f"]!.GetValue<long>().ShouldBe(250);
        root["g"]!.GetValue<string>().ShouldBe("12\n");
        root["h"].ShouldBeNull();
        read.PlainScalars.ShouldBe(
            new Dictionary<string, string> { ["/a"] = "1", ["/d"] = "~", ["/e"] = "true", ["/f"] = "250.0", ["/h"] = "" }, ignoreOrder: true);
    }

    [Fact]
    public void A_key_is_always_text_whatever_it_looks_like()
    {
        var read = Read("1: a\ntrue: b\nnull: c\n0x10: d\n");

        read.Root.ShouldNotBeNull().Select(m => m.Key).ShouldBe(["1", "true", "null", "0x10"]);
        read.PlainScalars.Keys.ShouldBeEmpty();
    }

    [Fact]
    public void The_key_of_a_single_pair_flow_mapping_is_tracked_as_a_key()
    {
        var read = Read("a: [b: c]\n");

        read.Root.ShouldNotBeNull()["a"]!.ToJsonString().ShouldBe("""[{"b":"c"}]""");

        // What the parser reports for this mapping's start is pinned as it is, not as one might expect.
        read.Positions.Find("/a/0").ShouldBe(new FilePosition(1, 1));
        read.Positions.Find("/a/0/b").ShouldBe(new FilePosition(1, 8, 1, 5));
    }

    [Fact]
    public void An_empty_key_is_tracked_as_a_key()
    {
        var root = Accepted("a: {: v}\n");

        root["a"]!.ToJsonString().ShouldBe("""{"":"v"}""");
    }

    [Fact]
    public void A_byte_order_mark_is_stripped_and_not_made_part_of_the_first_key()
    {
        var read = PipelineYamlReader.Read((byte[])[0xEF, 0xBB, 0xBF, .. "version: 1\n"u8]);

        read.Root.ShouldNotBeNull().Single().Key.ShouldBe("version");
        read.Positions.Find("/version").ShouldBe(new FilePosition(1, 10, 1, 1));
    }

    [Fact]
    public void Carriage_return_line_ends_count_as_one_line_break()
    {
        var read = Read("a: 1\r\nb: 2\r\n");

        read.Root.ShouldNotBeNull()["b"]!.GetValue<long>().ShouldBe(2);
        read.Positions.Find("/b").ShouldBe(new FilePosition(2, 4, 2, 1));
    }

    [Fact]
    public void A_file_of_comments_only_is_not_a_mapping() =>
        ShouldRefuse(Read("# only a comment\n# and another\n"), PipelineFile.NotAMapping, 1, 1);

    [Fact]
    public void An_empty_file_is_not_a_mapping() => ShouldRefuse(Read(""), PipelineFile.NotAMapping, 1, 1);

    // The parser places the empty scalar of a document with no content one column past the start
    // of the line after the marker, where the file has no character; the problem is the file's.
    [Theory]
    [InlineData("---\n")]
    [InlineData("---")]
    [InlineData("# a comment\n---\n")]
    public void A_document_marker_alone_is_not_a_mapping_from_the_files_start(string text) =>
        ShouldRefuse(Read(text), PipelineFile.NotAMapping, 1, 1);

    [Fact]
    public void A_quoted_empty_scalar_at_the_root_is_not_a_mapping_where_it_is() =>
        ShouldRefuse(Read("--- ''\n"), PipelineFile.NotAMapping, 1, 5);

    [Fact]
    public void A_list_at_the_root_is_not_a_mapping() => ShouldRefuse(Read("- a\n- b\n"), PipelineFile.NotAMapping, 1, 1);

    [Fact]
    public void A_scalar_at_the_root_is_not_a_mapping() => ShouldRefuse(Read("just text\n"), PipelineFile.NotAMapping, 1, 1);

    [Fact]
    public void A_second_document_is_refused_where_it_starts() =>
        ShouldRefuse(Read("a: 1\n---\nb: 2\n"), PipelineFile.MultipleDocuments, 2, 1);

    [Theory]
    [InlineData("%YAML 1.2\n---\na: 1\n", 1)]
    [InlineData("%TAG !! tag:yaml.org,2002:\n---\na: 1\n", 1)]
    [InlineData("%FOO bar\n---\na: 1\n", 1)]
    [InlineData("# a comment\n\n%YAML 1.2\n---\na: 1\n", 3)]
    [InlineData("a: 1\r\n%FOO\r\n", 2)]
    [InlineData("\r%FOO bar\r---\ra: 1\r", 2)]
    [InlineData("a: 1\r%YAML 1.2\r", 2)]
    public void A_directive_is_refused_on_the_text_at_its_line_column_one(string text, int line) =>
        ShouldRefuse(Read(text), PipelineFile.Directive, line, 1);

    [Fact]
    public void A_line_starting_with_a_percent_sign_inside_a_scalar_is_refused_too() =>
        ShouldRefuse(Read("a: \"first\n%second\"\n"), PipelineFile.Directive, 2, 1);

    [Theory]
    [InlineData("a: &x 1\n", 1, 4)]
    [InlineData("a: &x\n  b: 1\n", 1, 4)]
    [InlineData("&x a: 1\n", 1, 1)]
    [InlineData("a: [&x 1]\n", 1, 5)]
    public void An_anchor_on_any_node_is_refused(string text, int line, int column) =>
        ShouldRefuse(Read(text), PipelineFile.Anchor, line, column);

    [Fact]
    public void An_alias_is_refused() => ShouldRefuse(Read("a: 1\nb: *x\n"), PipelineFile.Alias, 2, 4);

    [Theory]
    [InlineData("a: !!str 1\n", 1, 4)]
    [InlineData("a: !local 1\n", 1, 4)]
    [InlineData("a: ! 1\n", 1, 4)]
    [InlineData("a: !!map\n  b: 1\n", 1, 4)]
    [InlineData("!!str a: 1\n", 1, 1)]
    public void A_tag_on_any_node_is_refused_the_non_specific_one_too(string text, int line, int column) =>
        ShouldRefuse(Read(text), PipelineFile.Tag, line, column);

    [Theory]
    [InlineData("[a, b]: 1\n", 1, 1)]
    [InlineData("a:\n  ? {b: 1}\n  : 2\n", 2, 5)]
    public void A_key_that_is_a_list_or_a_mapping_is_refused(string text, int line, int column) =>
        ShouldRefuse(Read(text), PipelineFile.ComplexKey, line, column);

    [Fact]
    public void A_key_over_a_hundred_characters_is_refused()
    {
        Accepted(new string('k', 100) + ": 1\n");
        ShouldRefuse(Read("a: 1\n" + new string('k', 101) + ": 1\n"), PipelineFile.ComplexKey, 2, 1);
    }

    [Theory]
    [InlineData("<<: {a: 1}\n", 1, 1)]
    [InlineData("a: 1\n'<<': 2\n", 2, 1)]
    [InlineData("a:\n  \"<<\": 2\n", 2, 3)]
    public void The_merge_key_is_refused_plain_or_quoted(string text, int line, int column) =>
        ShouldRefuse(Read(text), PipelineFile.MergeKey, line, column);

    [Theory]
    [InlineData("a: 1\nb: 2\na: 3\n", 3, 1)]
    [InlineData("a: 1\n'a': 2\n", 2, 1)]
    [InlineData("t:\n  - id: x\n    id: y\n", 3, 5)]
    [InlineData("a: {: 1, : 2}\n", 1, 10)]
    public void The_same_key_twice_in_one_mapping_is_refused(string text, int line, int column) =>
        ShouldRefuse(Read(text), PipelineFile.DuplicateKey, line, column);

    [Fact]
    public void Keys_differing_only_in_letter_case_are_two_keys() =>
        Accepted("a: 1\nA: 2\n").Count.ShouldBe(2);

    [Fact]
    public void Sixteen_levels_are_accepted_and_the_seventeenth_is_refused_where_it_opens()
    {
        // The root mapping is the first level.
        Accepted("a: " + new string('[', 15) + new string(']', 15) + "\n");
        ShouldRefuse(Read("a: " + new string('[', 16) + new string(']', 16) + "\n"), PipelineFile.TooDeep, 1, 19);
    }

    [Fact]
    public void Block_nesting_counts_like_flow_nesting()
    {
        var text = new StringBuilder();
        for (var level = 0; level < 16; level++)
        {
            text.Append(new string(' ', level * 2)).Append('k').Append(level).Append(":\n");
        }

        text.Append(new string(' ', 32)).Append("x: 1\n");
        ShouldRefuse(Read(text.ToString()), PipelineFile.TooDeep, 17, 33);
    }

    /// <summary>A file of exactly <paramref name="nodes"/> nodes: keys each holding a list of at most the cap's items.</summary>
    private static string OfNodes(int nodes)
    {
        // The root is one node; a key and its list are two more than the list's items.
        var text = new StringBuilder();
        var left = nodes - 1;
        for (var key = 0; left > 0; key++)
        {
            var items = Math.Min(PipelineYamlReader.MaxItems, left - 2);
            text.Append('k').Append(key.ToString("D3", System.Globalization.CultureInfo.InvariantCulture)).Append(": [")
                .Append(string.Join(",", Enumerable.Repeat("1", items))).Append("]\n");
            left -= items + 2;
        }

        return text.ToString();
    }

    [Fact]
    public void Five_thousand_nodes_are_accepted_and_one_more_is_refused()
    {
        Accepted(OfNodes(PipelineYamlReader.MaxNodes));

        var text = OfNodes(PipelineYamlReader.MaxNodes + 1);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        ShouldRefuse(Read(text), PipelineFile.TooLarge, lines.Length, lines[^1].LastIndexOf('1') + 1);
    }

    [Fact]
    public void A_list_of_sixty_four_items_is_accepted_and_the_sixty_fifth_item_is_refused_where_it_is()
    {
        Accepted("a: [" + string.Join(", ", Enumerable.Repeat("x", 64)) + "]\n");
        ShouldRefuse(Read("a: [" + string.Join(", ", Enumerable.Repeat("x", 65)) + "]\n"), PipelineFile.TooLarge, 1, 4 + (64 * 3) + 1);

        // A block list the same, and a list of lists counted each on its own.
        ShouldRefuse(Read("a:\n" + string.Concat(Enumerable.Repeat("  - x\n", 65))), PipelineFile.TooLarge, 66, 5);
        Accepted("a: [" + string.Join(", ", Enumerable.Repeat("[" + string.Join(", ", Enumerable.Repeat("x", 64)) + "]", 64)) + "]\n");
    }

    [Fact]
    public void A_scalar_of_sixteen_kibibytes_is_accepted_and_one_byte_more_is_refused()
    {
        Accepted("a: " + new string('x', 16_384) + "\n");
        ShouldRefuse(Read("a: 1\nb: " + new string('x', 16_385) + "\n"), PipelineFile.ScalarTooLong, 2, 4);

        // Counted in bytes, not characters.
        ShouldRefuse(Read("a: " + new string('é', 8_193) + "\n"), PipelineFile.ScalarTooLong, 1, 4);
    }

    [Fact]
    public void A_file_over_the_size_cap_is_refused_before_it_is_read()
    {
        var read = PipelineYamlReader.Read(Encoding.UTF8.GetBytes("a: 1\n" + new string('#', PipelineYamlReader.MaxBytes)));

        read.Problem.ShouldNotBeNull().Code.ShouldBe(PipelineFile.TooLarge);
        read.Events.ShouldBe(0);
    }

    [Theory]
    [InlineData("a: 9007199254740992\n", 1, 4)]
    [InlineData("a: 1\nb: .inf\n", 2, 4)]
    [InlineData("a: [-.Inf]\n", 1, 5)]
    [InlineData("a: .nan\n", 1, 4)]
    [InlineData("a: 1e400\n", 1, 4)]
    public void A_number_outside_what_JSON_holds_exactly_is_refused(string text, int line, int column) =>
        ShouldRefuse(Read(text), PipelineFile.NumberRange, line, column);

    [Fact]
    public void A_quoted_number_outside_the_range_is_text_and_accepted() =>
        Accepted("a: '9007199254740992'\nb: \".inf\"\n")["b"]!.GetValue<string>().ShouldBe(".inf");

    [Theory]
    [InlineData("a: [1, 2\n")]
    [InlineData("a: 'unterminated\n")]
    [InlineData("a: b: c\n")]
    [InlineData("a:\n  - 1\n b: 2\n")]
    public void Anything_the_parser_rejects_is_a_syntax_problem_at_its_mark(string text)
    {
        var problem = Read(text).Problem.ShouldNotBeNull();

        problem.Code.ShouldBe(PipelineFile.Syntax);
        problem.Line.ShouldNotBeNull().ShouldBeGreaterThanOrEqualTo(1);
        problem.Column.ShouldNotBeNull().ShouldBeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public void A_syntax_problem_is_at_the_parsers_mark()
    {
        ShouldRefuse(Read("a: b: c\n"), PipelineFile.Syntax, 1, 5);
    }

    [Fact]
    public void A_tab_indentation_error_is_where_the_parser_says_it_is()
    {
        // The parser reports this one at the start of the file; the test pins what it says.
        ShouldRefuse(Read("a:\n\tb: 1\n"), PipelineFile.Syntax, 1, 1);
    }

    [Fact]
    public void Bytes_that_are_not_UTF_8_are_refused_where_they_are()
    {
        ShouldRefuse(PipelineYamlReader.Read((byte[])[.. "a: 1\nb: x"u8, 0xFF, .. "\n"u8]), PipelineFile.Encoding, 2, 5);

        // An encoded surrogate and an overlong form are not UTF-8 either.
        PipelineYamlReader.Read((byte[])[.. "a: "u8, 0xED, 0xA0, 0x80]).Problem!.Code.ShouldBe(PipelineFile.Encoding);
        PipelineYamlReader.Read((byte[])[.. "a: "u8, 0xC0, 0xAF]).Problem!.Code.ShouldBe(PipelineFile.Encoding);
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x61, 0x00 })]
    [InlineData(new byte[] { 0xFE, 0xFF, 0x00, 0x61 })]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x00, 0x00, 0x61, 0x00, 0x00, 0x00 })]
    [InlineData(new byte[] { 0x00, 0x00, 0xFE, 0xFF, 0x00, 0x00, 0x00, 0x61 })]
    public void A_UTF_16_or_UTF_32_byte_order_mark_is_refused(byte[] file)
    {
        var read = PipelineYamlReader.Read(file);

        ShouldRefuse(read, PipelineFile.Encoding, 1, 1);

        // Refused for its mark, not merely as bytes that are not UTF-8.
        read.Problem!.Message.ShouldContain("UTF-16 or UTF-32");
    }

    [Theory]
    [InlineData("a: x\u2028b: 2\n", 1, 5)]
    [InlineData("a: 'x\u2028y'\n", 1, 6)]
    [InlineData("a: x\u2029\n", 1, 5)]
    [InlineData("a: x\u0085b: 2\n", 1, 5)]
    [InlineData("a: \u0000\n", 1, 4)]
    [InlineData("a: 1\n\uFEFFb: 2\n", 2, 1)]
    [InlineData("a: 1\r\nb: x\u0007\n", 2, 5)]
    [InlineData("a: \"\u001B[31m\"\n", 1, 5)]
    [InlineData("a: \u007F\n", 1, 4)]
    [InlineData("a: \u009F\n", 1, 4)]
    [InlineData("a: \u000B\n", 1, 4)]
    [InlineData("a: \u000C\n", 1, 4)]
    public void A_character_the_reader_refuses_is_refused_with_its_line_and_column(string text, int line, int column) =>
        ShouldRefuse(Read(text), PipelineFile.Encoding, line, column);

    [Fact]
    public void Tab_line_feed_and_carriage_return_are_allowed() =>
        Accepted("a: \"x\ty\"\r\nb: 1\n")["a"]!.GetValue<string>().ShouldBe("x\ty");

    [Fact]
    public void A_second_byte_order_mark_after_the_first_is_refused() =>
        ShouldRefuse(PipelineYamlReader.Read((byte[])[0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, .. "a: 1\n"u8]), PipelineFile.Encoding, 1, 1);

    public static TheoryData<string, string> HostileFiles() => new()
    {
        { "deep flow nesting one past the cap", "a: " + new string('[', 17) + new string(']', 17) },
        { "130,000 opening brackets", "a: " + new string('[', 130_000) },
        { "130,000 opening braces", "a: " + string.Concat(Enumerable.Repeat("{b: ", 60_000)) },
        { "a 256 KiB scalar", "a: " + new string('x', PipelineYamlReader.MaxBytes - 3) },
        { "ten thousand empty keys", "{" + string.Concat(Enumerable.Repeat(": 1, ", 10_000)) + "}" },
        { "ten thousand keys", string.Concat(Enumerable.Range(0, 10_000).Select(i => $"k{i}: 1\n")) },
        { "ten thousand list items", "a:\n" + string.Concat(Enumerable.Repeat("  - x\n", 10_000)) },
        { "an unterminated double quote", "a: \"" + new string('x', 200_000) },
        { "an unterminated single quote", "a: '" + new string('x', 200_000) },
        { "an unterminated flow list", "a: [" + string.Concat(Enumerable.Repeat("x, ", 60_000)) },
        { "billion laughs with anchors", "a: &a [lol, lol, lol, lol, lol, lol, lol, lol, lol]\nb: &b [*a, *a, *a, *a, *a, *a, *a, *a, *a]\nc: &c [*b, *b, *b, *b, *b, *b, *b, *b, *b]\nd: [*c, *c, *c, *c, *c, *c, *c, *c, *c]\n" },
        { "billion laughs with aliases only", "a: [*a, *a, *a, *a, *a, *a, *a, *a, *a]\n" },
        { "five thousand template outputs", "version: 1\nkind: therion-project\ninputs: { thconfig: a, outputs: [" + string.Join(", ", Enumerable.Range(0, 4_985).Select(i => $"x{i}")) + "] }\n" },
        { "five thousand target outputs", "version: 1\nkind: therion-project\ntargets:\n  - id: main\n    thconfig: a\n    outputs: [" + string.Join(", ", Enumerable.Range(0, 4_980).Select(i => $"bad{i}")) + "]\n" },
    };

    [Theory]
    [MemberData(nameof(HostileFiles))]
    public void A_hostile_file_of_the_allowed_size_is_refused_within_the_caps(string name, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        bytes.Length.ShouldBeLessThanOrEqualTo(PipelineYamlReader.MaxBytes, name);

        var clock = Stopwatch.StartNew();
        var read = PipelineYamlReader.Read(bytes);
        clock.Stop();

        read.Problem.ShouldNotBeNull(name);
        read.Root.ShouldBeNull();

        // The walk stops at the refusal: never more events than the node cap and a few for the
        // stream, document and collection ends. The time bound is a backstop, not the measure.
        read.Events.ShouldBeLessThanOrEqualTo(PipelineYamlReader.MaxNodes + 8, name);
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5), name);
    }

    [Fact]
    public void Deep_nesting_is_refused_after_a_few_events_and_not_after_reading_every_bracket()
    {
        var read = Read("a: " + new string('[', 130_000));

        read.Problem.ShouldNotBeNull().Code.ShouldBe(PipelineFile.TooDeep);
        read.Events.ShouldBeLessThanOrEqualTo(PipelineYamlReader.MaxDepth + 6);
    }

    [Fact]
    public void Ten_thousand_keys_are_refused_at_the_node_cap()
    {
        var read = Read(string.Concat(Enumerable.Range(0, 10_000).Select(i => $"k{i}: 1\n")));

        read.Problem.ShouldNotBeNull().Code.ShouldBe(PipelineFile.TooLarge);
        read.Events.ShouldBeLessThanOrEqualTo(PipelineYamlReader.MaxNodes + 3);
    }
}
