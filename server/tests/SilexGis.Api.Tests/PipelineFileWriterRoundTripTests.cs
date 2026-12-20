// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json.Nodes;
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Planning;

namespace SilexGis.Api.Tests;

/// <summary>
/// The settings written as a pipeline file read back, through the file's reader and validator, to
/// the definition they were: the same definition hash, so a file committed from a link's settings
/// builds what the settings built.
/// </summary>
/// <remarks>Here and not with the Domain's tests: the reader and the validator are not the Domain's.</remarks>
public sealed class PipelineFileWriterRoundTripTests
{
    private static string HashOf(JsonObject document)
    {
        var result = PipelineFileValidator.Validate(document, null, null);
        result.Problems.ShouldBeEmpty();
        return result.Definition!.Hash();
    }

    private static string HashOfText(string text)
    {
        var read = PipelineYamlReader.Read(Encoding.UTF8.GetBytes(text));
        read.Problem.ShouldBeNull(read.Problem?.Message);
        var result = PipelineFileValidator.Validate(read.Root!, read.Positions, read.PlainScalars);
        result.Problems.ShouldBeEmpty(text);
        return result.Definition!.Hash();
    }

    private static void RoundTrips(JsonObject document)
    {
        var text = PipelineFileWriter.Write(document, "https://docs.example.org/therion-1.json");
        HashOfText(text).ShouldBe(HashOf(document), text);
        HashOfText(PipelineFileWriter.Write(document)).ShouldBe(HashOf(document));
    }

    public static TheoryData<string> BuiltIn() => [.. PipelineTemplates.BuiltIn.Select(t => t.Reference)];

    [Theory]
    [MemberData(nameof(BuiltIn))]
    public void A_shipped_templates_example_reads_back_to_the_same_definition(string reference)
    {
        var template = PipelineTemplates.BuiltIn.Single(t => t.Reference == reference);
        RoundTrips(new JsonObject
        {
            ["version"] = 1,
            ["kind"] = PipelineDefinition.TherionProjectKind,
            ["extends"] = reference,
            ["inputs"] = JsonNode.Parse(template.ExampleJson!),
        });
    }

    [Theory]
    [InlineData("it's \u201cquoted\u201d/main.thconfig")]
    [InlineData("back\\slash/main.thconfig")]
    [InlineData("a # b/main.thconfig")]
    [InlineData("- leading/main.thconfig")]
    [InlineData("no")]
    [InlineData("2024")]
    [InlineData("Peșteră Mare/main.thconfig")]
    public void A_text_comes_back_as_it_went_in(string thconfig)
    {
        RoundTrips(new JsonObject
        {
            ["version"] = 1,
            ["kind"] = PipelineDefinition.TherionProjectKind,
            ["extends"] = PipelineDefinition.DefaultTemplate,
            ["inputs"] = new JsonObject { ["thconfig"] = thconfig, ["scale"] = 750 },
        });
    }

    [Fact]
    public void A_definition_of_its_own_targets_reads_back_to_the_same_definition()
    {
        RoundTrips(JsonNode.Parse("""
            {
              "version": 1, "kind": "therion-project",
              "targets": [ { "id": "main", "thconfig": "therion/main.thconfig", "scale": 250,
                             "outputs": ["lox", { "id": "plan", "export": { "type": "map", "format": "pdf", "projection": "plan" } }] } ]
            }
            """)!.AsObject());
    }

    [Fact]
    public void A_definition_using_every_member_added_for_several_targets_and_publishing_reads_back_to_the_same_definition()
    {
        RoundTrips(JsonNode.Parse("""
            {
              "version": 1, "kind": "therion-project",
              "targets": [
                { "id": "north", "thconfig": "north/main.thconfig", "scale": 500, "everyCommit": true, "ownExports": true,
                  "caveRecord": { "length": "update", "depth": "keep" },
                  "outputs": [
                    { "id": "model", "export": { "type": "model", "format": "loch" }, "publish": { "to": "survey-model", "current": true, "title": "North model" } },
                    { "id": "plan", "export": { "type": "map", "format": "pdf", "projection": "plan" },
                      "publish": { "to": "document", "overlay": { "kind": "map-sheet", "placement": "manual" } } },
                    { "id": "outline", "from-thconfig": "north/outline.kml", "publish": { "to": "vector-layer" } },
                    { "id": "atlas", "from-thconfig": "north/atlas.pdf" } ] },
                { "id": "south", "thconfig": "south/main.thconfig", "outputs": ["lox", "csv"] }
              ]
            }
            """)!.AsObject());

        RoundTrips(new JsonObject
        {
            ["version"] = 1,
            ["kind"] = PipelineDefinition.TherionProjectKind,
            ["extends"] = "silexgis/default@2",
            ["inputs"] = JsonNode.Parse("""
                { "thconfig": "cave/main.thconfig", "ownExports": true, "mapSheet": "manual", "length": "update",
                  "take": [ { "id": "outline", "path": "cave/outline.kml", "to": "vector-layer" }, { "id": "atlas", "path": "cave/atlas.pdf" } ] }
                """),
        });
    }

    [Fact]
    public void Generated_definitions_read_back_to_the_same_definition()
    {
        var outputs = new[] { "lox", "3d", "plan-pdf", "extended-svg", "kml", "csv" };
        var random = new Random(20261218);
        for (var i = 0; i < 40; i++)
        {
            var chosen = outputs.Where(_ => random.Next(2) == 0).Select(o => (JsonNode)o).ToArray();
            var inputs = new JsonObject { ["thconfig"] = $"cave-{i}/sub dir/main.thconfig" };
            if (random.Next(2) == 0)
            {
                inputs["scale"] = random.Next(50, 100_000);
            }

            if (chosen.Length > 0)
            {
                inputs["outputs"] = new JsonArray(chosen);
            }

            RoundTrips(new JsonObject
            {
                ["version"] = 1,
                ["kind"] = PipelineDefinition.TherionProjectKind,
                ["extends"] = PipelineDefinition.DefaultTemplate,
                ["inputs"] = inputs,
            });
        }
    }
}
