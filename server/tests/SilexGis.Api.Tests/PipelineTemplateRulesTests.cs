// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Planning;

namespace SilexGis.Api.Tests;

/// <summary>
/// What a template must be to be saved, group by group: its inputs a schema the form can draw, each
/// default fitting its input, a body of sections with whole placeholders, an example that fits, and
/// a body that resolves — with the example and with only its required inputs — to a definition the
/// pipeline file's own validation accepts. Every shipped template passes as it stands.
/// </summary>
/// <remarks>Every template here is invented by the test.</remarks>
public sealed class PipelineTemplateRulesTests
{
    /// <summary>A valid invented template: two inputs, one required, one with a default.</summary>
    internal static JsonObject Valid() => JsonNode.Parse("""
        {
          "schema": "silexgis/pipeline-template@1",
          "name": "local/invented",
          "version": 1,
          "kind": "therion-project",
          "title": "An invented template",
          "inputs": {
            "type": "object",
            "additionalProperties": false,
            "required": ["config"],
            "properties": {
              "config": { "type": "string", "minLength": 1, "maxLength": 200, "title": "Configuration" },
              "scale": { "type": "integer", "minimum": 100, "maximum": 5000, "default": 500, "title": "Scale" }
            }
          },
          "body": { "targets": [ { "id": "main", "thconfig": { "$input": "config" }, "scale": { "$input": "scale" } } ] },
          "example": { "config": "invented/main.thconfig", "scale": 1000 }
        }
        """)!.AsObject();

    private static IReadOnlyList<PipelineProblem> Check(Action<JsonObject> change)
    {
        var document = Valid();
        change(document);
        return PipelineTemplateRules.Check(document);
    }

    public static TheoryData<string> BuiltIn() => [.. PipelineTemplates.BuiltIn.Select(t => t.Reference)];

    [Theory]
    [MemberData(nameof(BuiltIn))]
    public void Every_shipped_template_passes_every_group_as_it_stands(string reference)
    {
        var template = PipelineTemplates.BuiltIn.Single(t => t.Reference == reference);

        PipelineTemplateRules.Check(PipelineTemplates.ToDocument(template)).ShouldBeEmpty();
    }

    [Fact]
    public void An_invented_template_of_every_shape_passes() => PipelineTemplateRules.Check(Valid()).ShouldBeEmpty();

    [Fact]
    public void Group_one_an_inputs_schema_the_form_cannot_draw()
    {
        var problems = Check(d => d["inputs"]!["properties"]!["config"]!["pattern"] = "^a");

        problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineTemplateRules.InputsSchemaCode);
        problems[0].Pointer.ShouldBe("/inputs/properties/config");
    }

    [Fact]
    public void Group_one_a_required_input_that_is_not_declared()
    {
        var problems = Check(d => d["inputs"]!["required"] = new JsonArray("config", "missing"));

        problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineTemplateRules.InputsSchemaCode);
        problems[0].Pointer.ShouldBe("/inputs/required/1");
    }

    [Fact]
    public void Group_one_a_document_that_names_a_template_of_its_own()
    {
        var problems = Check(d => d["extends"] = "silexgis/default@1");

        problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineTemplateRules.DocumentCode);
        problems[0].Pointer.ShouldBe("/extends");
    }

    [Fact]
    public void Group_two_a_default_its_input_does_not_accept()
    {
        var problems = Check(d => d["inputs"]!["properties"]!["scale"]!["default"] = 20);

        problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineTemplateRules.DefaultInvalidCode);
        problems[0].Pointer.ShouldBe("/inputs/properties/scale/default");
    }

    [Theory]
    [InlineData("after-build")]
    [InlineData("scans")]
    public void Group_three_a_section_only_a_file_may_give(string section)
    {
        var problems = Check(d => d["body"]![section] = new JsonArray());

        problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineTemplateRules.BodyCode);
        problems[0].Pointer.ShouldBe("/body/" + section);
    }

    [Fact]
    public void Group_three_a_placeholder_inside_a_text()
    {
        var problems = Check(d => d["body"]!["targets"]![0]!["thconfig"] = "cave/{\"$input\": \"config\"}");

        problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineTemplateRules.BodyCode);
        problems[0].Pointer.ShouldBe("/body/targets/0/thconfig");
    }

    [Fact]
    public void Group_three_a_placeholder_for_an_input_not_declared_or_not_whole()
    {
        Check(d => d["body"]!["targets"]![0]!["scale"] = new JsonObject { ["$input"] = "nowhere" })
            .ShouldHaveSingleItem().Code.ShouldBe(PipelineTemplateRules.BodyCode);
        Check(d => d["body"]!["targets"]![0]!["scale"] = new JsonObject { ["$input"] = "scale", ["also"] = 1 })
            .ShouldHaveSingleItem().Code.ShouldBe(PipelineTemplateRules.BodyCode);
    }

    [Fact]
    public void Group_four_an_example_that_does_not_fit_or_is_missing()
    {
        var problems = Check(d => d["example"]!["scale"] = "large");
        problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineTemplateRules.ExampleInvalidCode);
        problems[0].Pointer.ShouldBe("/example/scale");

        Check(d => d.Remove("example")).ShouldHaveSingleItem().Code.ShouldBe(PipelineTemplateRules.ExampleInvalidCode);
    }

    [Fact]
    public void Group_five_a_body_that_resolves_to_what_a_file_may_not_say()
    {
        // The id is fixed in the body and is not one a file may give: every example resolves badly.
        var problems = Check(d => d["body"]!["targets"]![0]!["id"] = "Main Target");

        problems.ShouldNotBeEmpty();
        problems.ShouldAllBe(p => p.Code == PipelineTemplateRules.ResolvesInvalidCode);
        problems[0].Pointer!.ShouldStartWith("/body/targets/0");
    }

    [Fact]
    public void Group_five_is_also_asked_with_only_the_required_inputs()
    {
        // Without its optional input the body leaves the target's configuration out: only the
        // check with the required inputs alone sees it.
        var problems = Check(d =>
        {
            d["inputs"]!["required"] = new JsonArray("scale");
            d["inputs"]!["properties"]!["scale"]!.AsObject().Remove("default");
        });

        problems.ShouldNotBeEmpty();
        problems.ShouldAllBe(p => p.Code == PipelineTemplateRules.ResolvesInvalidCode);
        problems.ShouldAllBe(p => p.Message.StartsWith("With only its example's required inputs", StringComparison.Ordinal));
    }

    [Fact]
    public void The_first_group_that_finds_anything_ends_the_check()
    {
        var problems = Check(d =>
        {
            d["inputs"]!["properties"]!["config"]!["format"] = "uri";
            d["example"] = new JsonObject { ["config"] = 5 };
        });

        problems.ShouldAllBe(p => p.Code == PipelineTemplateRules.InputsSchemaCode);
    }

    [Fact]
    public void Group_three_an_expansion_in_an_installations_template()
    {
        var problems = Check(d => d["body"]!["targets"]![0]!["outputs"] = new JsonObject { ["$expand"] = "default-2-outputs" });

        problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineTemplateRules.BodyCode);
        problems[0].Pointer.ShouldBe("/body/targets/0/outputs");
    }

    [Fact]
    public void Group_three_an_expansion_named_in_a_text_or_one_silexgis_does_not_have()
    {
        Check(d => d["body"]!["targets"]![0]!["thconfig"] = "{\"$expand\": \"default-2-outputs\"}")
            .ShouldHaveSingleItem().Code.ShouldBe(PipelineTemplateRules.BodyCode);

        var shipped = PipelineTemplates.ToDocument(PipelineTemplates.DefaultV2);
        shipped["body"]!["targets"]![0]!["outputs"] = new JsonObject { ["$expand"] = "everything" };
        PipelineTemplateRules.Check(shipped).ShouldHaveSingleItem().Pointer.ShouldBe("/body/targets/0/outputs");
    }

    [Fact]
    public void A_list_of_records_of_text_is_an_input_the_form_can_draw_and_anything_deeper_is_not()
    {
        static JsonObject Records(JsonObject field) => new()
        {
            ["type"] = "array",
            ["title"] = "Files",
            ["items"] = new JsonObject
            {
                ["type"] = "object",
                ["required"] = new JsonArray("path"),
                ["additionalProperties"] = false,
                ["properties"] = new JsonObject { ["path"] = field },
            },
        };

        Check(d => d["inputs"]!["properties"]!["files"] = Records(new JsonObject { ["type"] = "string", ["title"] = "File", ["maxLength"] = 260 }))
            .ShouldBeEmpty();
        Check(d => d["inputs"]!["properties"]!["files"] = Records(new JsonObject { ["type"] = "integer", ["title"] = "Number" }))
            .ShouldHaveSingleItem().Code.ShouldBe(PipelineTemplateRules.InputsSchemaCode);
        Check(d => d["inputs"]!["properties"]!["files"] = Records(new JsonObject { ["type"] = "array", ["title"] = "Deeper", ["items"] = new JsonObject { ["enum"] = new JsonArray("a") } }))
            .ShouldHaveSingleItem().Code.ShouldBe(PipelineTemplateRules.InputsSchemaCode);
    }
}
