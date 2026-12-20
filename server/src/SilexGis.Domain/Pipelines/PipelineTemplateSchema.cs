// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines;

/// <summary>
/// The JSON Schema of a template's document, <c>pipeline-template-1.json</c>: its members, and an
/// inputs schema held to what the form that fills a template's inputs can draw.
/// </summary>
/// <remarks>
/// <para>
/// An input is text (a length, or a choice of up to 64 texts), a whole number or a number (a range),
/// yes or no, a choice of several texts, or a list of records — each record a few named texts, as a
/// list of files to take is a name, a path and where it goes. Each has a title and may have a
/// description and a default. Nothing else is accepted — no references, no combinations, no
/// patterns, no formats, no deeper nesting, no constants — because the form could not draw them and
/// an author would be left with an input nobody can fill.
/// </para>
/// <para>
/// The schema was written to the shipped template, not the other way round: the shipped template
/// carries a <c>$schema</c> at the top of its inputs and a choice of several without
/// <c>uniqueItems</c> or a type for its items, so both are allowed and neither is demanded. A
/// document names no template of its own — one level only — so <c>extends</c> is not a member.
/// </para>
/// <para>
/// Whether <c>required</c> names only declared inputs, whether each default fits its input, and what
/// the body may hold are checked in code beside this schema: a schema cannot say them.
/// </para>
/// </remarks>
public static class PipelineTemplateSchema
{
    /// <summary>The name the schema is published under.</summary>
    public const string Name = "pipeline-template-1.json";

    /// <summary>The most inputs a template may declare.</summary>
    public const int MaxInputs = 32;

    /// <summary>The most texts a choice may offer.</summary>
    public const int MaxChoices = 64;

    public const string Document = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:silexgis:pipeline:template:1",
          "title": "SilexGIS pipeline template, version 1",
          "type": "object",
          "required": ["schema", "name", "version", "kind", "title", "inputs", "body"],
          "additionalProperties": false,
          "properties": {
            "schema": { "const": "silexgis/pipeline-template@1" },
            "name": {
              "type": "string",
              "pattern": "^[a-z][a-z0-9-]{0,39}/[a-z][a-z0-9-]{0,39}(?![\\s\\S])",
              "description": "namespace/name: silexgis for the templates shipped with SilexGIS, local for an installation's own."
            },
            "version": { "type": "integer", "minimum": 1, "maximum": 9999 },
            "kind": { "const": "therion-project" },
            "title": { "type": "string", "minLength": 1, "maxLength": 200 },
            "description": { "type": "string", "maxLength": 2000 },
            "inputs": { "$ref": "#/$defs/inputs" },
            "body": { "type": "object", "description": "The settings' sections, with { \"$input\": \"name\" } where an input's value goes." },
            "example": { "type": "object", "description": "Inputs the template resolves validly with." }
          },
          "$defs": {
            "inputs": {
              "type": "object",
              "required": ["type", "additionalProperties", "properties"],
              "additionalProperties": false,
              "properties": {
                "$schema": { "const": "https://json-schema.org/draft/2020-12/schema" },
                "type": { "const": "object" },
                "additionalProperties": { "const": false },
                "required": {
                  "type": "array", "maxItems": 32, "uniqueItems": true,
                  "items": { "type": "string" }
                },
                "properties": {
                  "type": "object", "minProperties": 1, "maxProperties": 32,
                  "propertyNames": { "pattern": "^[a-z][a-zA-Z0-9-]{0,39}(?![\\s\\S])" },
                  "additionalProperties": { "$ref": "#/$defs/input" }
                }
              }
            },
            "input": {
              "type": "object",
              "required": ["type", "title"],
              "properties": {
                "type": { "enum": ["string", "integer", "number", "boolean", "array"] },
                "title": { "type": "string", "minLength": 1, "maxLength": 80 },
                "description": { "type": "string", "maxLength": 400 }
              },
              "allOf": [
                { "if": { "required": ["type"], "properties": { "type": { "const": "string" } } }, "then": { "$ref": "#/$defs/text" } },
                { "if": { "required": ["type"], "properties": { "type": { "const": "integer" } } }, "then": { "$ref": "#/$defs/whole" } },
                { "if": { "required": ["type"], "properties": { "type": { "const": "number" } } }, "then": { "$ref": "#/$defs/number" } },
                { "if": { "required": ["type"], "properties": { "type": { "const": "boolean" } } }, "then": { "$ref": "#/$defs/yesNo" } },
                { "if": { "required": ["type"], "properties": { "type": { "const": "array" } } }, "then": { "$ref": "#/$defs/several" } }
              ]
            },
            "text": {
              "propertyNames": { "enum": ["type", "title", "description", "default", "minLength", "maxLength", "enum"] },
              "properties": {
                "minLength": { "type": "integer", "minimum": 0, "maximum": 1000 },
                "maxLength": { "type": "integer", "minimum": 1, "maximum": 1000 },
                "enum": { "$ref": "#/$defs/choices" }
              }
            },
            "whole": {
              "propertyNames": { "enum": ["type", "title", "description", "default", "minimum", "maximum"] },
              "properties": {
                "minimum": { "type": "integer" },
                "maximum": { "type": "integer" }
              }
            },
            "number": {
              "propertyNames": { "enum": ["type", "title", "description", "default", "minimum", "maximum"] },
              "properties": {
                "minimum": { "type": "number" },
                "maximum": { "type": "number" }
              }
            },
            "yesNo": {
              "propertyNames": { "enum": ["type", "title", "description", "default"] }
            },
            "several": {
              "required": ["items"],
              "propertyNames": { "enum": ["type", "title", "description", "default", "items", "uniqueItems", "minItems", "maxItems"] },
              "properties": {
                "items": { "oneOf": [ { "$ref": "#/$defs/choice" }, { "$ref": "#/$defs/record" } ] },
                "uniqueItems": { "type": "boolean" },
                "minItems": { "type": "integer", "minimum": 0, "maximum": 64 },
                "maxItems": { "type": "integer", "minimum": 1, "maximum": 64 }
              }
            },
            "choice": {
              "type": "object",
              "required": ["enum"],
              "additionalProperties": false,
              "properties": {
                "type": { "const": "string" },
                "enum": { "$ref": "#/$defs/choices" }
              }
            },
            "record": {
              "type": "object",
              "required": ["type", "properties"],
              "additionalProperties": false,
              "properties": {
                "type": { "const": "object" },
                "additionalProperties": { "const": false },
                "required": { "type": "array", "maxItems": 8, "uniqueItems": true, "items": { "type": "string" } },
                "properties": {
                  "type": "object", "minProperties": 1, "maxProperties": 8,
                  "propertyNames": { "pattern": "^[a-z][a-zA-Z0-9-]{0,39}(?![\\s\\S])" },
                  "additionalProperties": { "$ref": "#/$defs/field" }
                }
              }
            },
            "field": {
              "type": "object",
              "required": ["type", "title"],
              "additionalProperties": false,
              "properties": {
                "type": { "const": "string" },
                "title": { "type": "string", "minLength": 1, "maxLength": 80 },
                "description": { "type": "string", "maxLength": 400 },
                "minLength": { "type": "integer", "minimum": 0, "maximum": 1000 },
                "maxLength": { "type": "integer", "minimum": 1, "maximum": 1000 },
                "enum": { "$ref": "#/$defs/choices" }
              }
            },
            "choices": {
              "type": "array", "minItems": 1, "maxItems": 64, "uniqueItems": true,
              "items": { "type": "string", "maxLength": 1000 }
            }
          }
        }
        """;
}
