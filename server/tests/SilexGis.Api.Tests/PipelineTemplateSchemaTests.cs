// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using Shouldly;
using SilexGis.Infrastructure.Pipelines.Planning;

namespace SilexGis.Api.Tests;

/// <summary>
/// What an input of a template may be: the shapes the form draws, each allowed, and everything the
/// form could not draw, each refused.
/// </summary>
/// <remarks>Here and not with the Domain's tests: holding a document to the schema evaluates it, which the Domain has no package for.</remarks>
public sealed class PipelineTemplateSchemaTests
{
    private static IReadOnlyList<Domain.Pipelines.PipelineProblem> WithInput(string input, string? example = null)
    {
        var document = PipelineTemplateRulesTests.Valid();
        document["inputs"]!["properties"]!["extra"] = JsonNode.Parse(input);
        if (example is not null)
        {
            document["example"]!["extra"] = JsonNode.Parse(example);
        }

        return PipelineTemplateRules.Check(document);
    }

    [Theory]
    [InlineData("""{ "type": "string", "title": "Text", "minLength": 0, "maxLength": 1000 }""")]
    [InlineData("""{ "type": "string", "title": "One of", "enum": ["a", "b"], "default": "a", "description": "Pick one." }""")]
    [InlineData("""{ "type": "integer", "title": "Whole", "minimum": -5, "maximum": 5 }""")]
    [InlineData("""{ "type": "number", "title": "Number", "minimum": 0.5, "maximum": 2.5, "default": 1.5 }""")]
    [InlineData("""{ "type": "boolean", "title": "Yes or no", "default": false }""")]
    [InlineData("""{ "type": "array", "title": "Several", "items": { "enum": ["a", "b"] } }""")]
    [InlineData("""{ "type": "array", "title": "Several", "items": { "type": "string", "enum": ["a", "b"] }, "uniqueItems": true, "minItems": 1, "maxItems": 2 }""")]
    [InlineData("""{ "type": "array", "title": "Records", "maxItems": 16, "items": { "type": "object", "required": ["id"], "additionalProperties": false, "properties": { "id": { "type": "string", "title": "Name", "maxLength": 40 }, "to": { "type": "string", "title": "To", "enum": ["a", "b"] } } } }""")]
    public void Each_shape_the_form_draws_is_allowed(string input) => WithInput(input).ShouldBeEmpty();

    [Theory]
    [InlineData("""{ "type": "string", "title": "T", "pattern": "^a" }""")]
    [InlineData("""{ "type": "string", "title": "T", "format": "uri" }""")]
    [InlineData("""{ "type": "string", "title": "T", "const": "a" }""")]
    [InlineData("""{ "$ref": "#/x", "type": "string", "title": "T" }""")]
    [InlineData("""{ "type": "string", "title": "T", "oneOf": [ { "minLength": 1 } ] }""")]
    [InlineData("""{ "type": "string", "title": "T", "anyOf": [ { "minLength": 1 } ] }""")]
    [InlineData("""{ "type": "string", "title": "T", "allOf": [ { "minLength": 1 } ] }""")]
    [InlineData("""{ "type": "object", "title": "T", "properties": {} }""")]
    [InlineData("""{ "type": "string" }""")]
    [InlineData("""{ "type": "string", "title": "T", "maxLength": 1001 }""")]
    [InlineData("""{ "type": "array", "title": "T", "items": { "type": "integer" } }""")]
    [InlineData("""{ "type": "array", "title": "T" }""")]
    [InlineData("""{ "type": "integer", "title": "T", "multipleOf": 5 }""")]
    [InlineData("""{ "title": "T", "enum": ["a"] }""")]
    [InlineData("""{ "type": "array", "title": "T", "items": { "type": "object", "properties": { "n": { "type": "integer", "title": "N" } } } }""")]
    [InlineData("""{ "type": "array", "title": "T", "items": { "type": "object", "properties": { "n": { "type": "string" } } } }""")]
    [InlineData("""{ "type": "array", "title": "T", "items": { "type": "object", "additionalProperties": true, "properties": { "n": { "type": "string", "title": "N" } } } }""")]
    [InlineData("""{ "type": "array", "title": "T", "items": { "type": "object", "properties": { "n": { "type": "string", "title": "N", "pattern": "a" } } } }""")]
    public void Everything_the_form_could_not_draw_is_refused(string input)
    {
        var problems = WithInput(input);

        problems.ShouldNotBeEmpty();
        problems.ShouldAllBe(p => p.Code == PipelineTemplateRules.InputsSchemaCode && p.Pointer == "/inputs/properties/extra");
    }

    [Fact]
    public void A_schema_line_at_the_top_of_the_inputs_is_allowed_and_nothing_else_is()
    {
        var document = PipelineTemplateRulesTests.Valid();
        document["inputs"]!["$schema"] = "https://json-schema.org/draft/2020-12/schema";
        PipelineTemplateRules.Check(document).ShouldBeEmpty();

        document["inputs"]!["$defs"] = new JsonObject();
        PipelineTemplateRules.Check(document).ShouldHaveSingleItem().Code.ShouldBe(PipelineTemplateRules.InputsSchemaCode);
    }

    [Fact]
    public void The_top_of_the_inputs_is_a_closed_object()
    {
        var document = PipelineTemplateRulesTests.Valid();
        document["inputs"]!.AsObject().Remove("additionalProperties");

        PipelineTemplateRules.Check(document).ShouldHaveSingleItem().Code.ShouldBe(PipelineTemplateRules.InputsSchemaCode);
    }
}
