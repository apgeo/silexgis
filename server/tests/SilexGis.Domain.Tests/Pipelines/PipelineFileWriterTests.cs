// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using Shouldly;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>
/// A link's settings written as a pipeline file: block YAML with every text quoted, in the order a
/// person writes the file, and the schema's public address on top or no schema line at all. That
/// the text reads back to the same definition is held where the reader is, beside the validator.
/// </summary>
public sealed class PipelineFileWriterTests
{
    private static JsonObject Document() => JsonNode.Parse("""
        {
          "targets": [ { "outputs": ["lox", { "export": { "projection": "plan", "format": "pdf", "type": "map" }, "id": "plan" }],
                         "scale": 500, "thconfig": "cave/main.thconfig", "id": "main" } ],
          "kind": "therion-project",
          "version": 1
        }
        """)!.AsObject();

    [Fact]
    public void The_file_is_block_yaml_in_the_order_a_person_writes_it()
    {
        PipelineFileWriter.Write(Document(), null).ShouldBe(
            "version: 1\n"
            + "kind: \"therion-project\"\n"
            + "targets:\n"
            + "  - id: \"main\"\n"
            + "    thconfig: \"cave/main.thconfig\"\n"
            + "    scale: 500\n"
            + "    outputs:\n"
            + "      - \"lox\"\n"
            + "      - id: \"plan\"\n"
            + "        export:\n"
            + "          type: \"map\"\n"
            + "          format: \"pdf\"\n"
            + "          projection: \"plan\"\n");
    }

    [Fact]
    public void No_schema_line_is_written_while_there_is_no_public_address()
    {
        PipelineFileWriter.PublicSchemaAddress.ShouldBeNull();
        PipelineFileWriter.Write(Document()).ShouldNotContain("$schema");
        PipelineFileWriter.Write(Document()).ShouldStartWith("version: 1\n");
    }

    [Fact]
    public void The_schema_line_names_the_address_given_and_no_other()
    {
        var text = PipelineFileWriter.Write(Document(), "https://docs.example.org/pipeline-file/schemas/therion-1.json");

        text.ShouldStartWith("# yaml-language-server: $schema=https://docs.example.org/pipeline-file/schemas/therion-1.json\nversion: 1\n");
        text.Split('\n').Count(l => l.Contains("$schema", StringComparison.Ordinal)).ShouldBe(1);
    }

    [Theory]
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [InlineData("C:\\cave", "\"C:\\\\cave\"")]
    [InlineData("a # b", "\"a # b\"")]
    [InlineData("- list", "\"- list\"")]
    [InlineData("no", "\"no\"")]
    [InlineData("Peșteră", "\"Peșteră\"")]
    [InlineData("tab\there", "\"tab\\u0009here\"")]
    [InlineData("hidden\u202Eright", "\"hidden\\u202eright\"")]
    public void Every_text_is_quoted_with_its_specials_escaped(string value, string written)
    {
        var text = PipelineFileWriter.Write(new JsonObject { ["extends"] = value }, null);

        text.ShouldBe($"extends: {written}\n");
    }

    [Fact]
    public void Empty_inputs_and_keys_that_are_not_plain_names_are_written_so_they_read_back()
    {
        PipelineFileWriter.Write(new JsonObject { ["inputs"] = new JsonObject() }, null).ShouldBe("inputs: {}\n");
        PipelineFileWriter.Write(new JsonObject { ["inputs"] = new JsonObject { ["yes"] = true, ["a b"] = 1 } }, null)
            .ShouldBe("inputs:\n  \"a b\": 1\n  \"yes\": true\n");
    }
}
