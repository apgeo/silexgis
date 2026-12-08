// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Json.Schema;
using SilexGis.Domain;

namespace SilexGis.Infrastructure.Metadata;

/// <summary>
/// JSON Schema validation of typed property bags (JsonSchema.Net) — feature properties and
/// document metadata alike. Fails closed: a malformed stored schema or malformed property
/// document reports as an error rather than passing silently, so a write is refused with a
/// diagnosable message instead of storing data nobody validated.
/// </summary>
public sealed class JsonSchemaPropertiesValidator : ITypedPropertiesValidator
{
    private static readonly EvaluationOptions Options = new() { OutputFormat = OutputFormat.List };

    /// <summary>
    /// Build options with a registry of this call's own. Built with the library's defaults, every
    /// schema registers itself, under an address made up for it, in one registry the whole process
    /// shares: a plain dictionary, so two requests validating at the same moment can corrupt it — and
    /// once corrupted every later validation in the process throws, until it restarts — and one that
    /// grows with every schema ever read. A stored schema refers to nothing outside itself, so a
    /// registry of its own loses nothing.
    /// </summary>
    private static BuildOptions Isolated() => new() { SchemaRegistry = new SchemaRegistry() };

    public IReadOnlyList<string> Validate(string schemaJson, string propertiesJson)
    {
        JsonSchema schema;
        try
        {
            schema = JsonSchema.FromText(schemaJson, Isolated());
        }
        // The library refuses a keyword whose value it cannot build with an exception of its own,
        // not with a JSON or argument error, so it is named here too: missing it turned a stored or
        // submitted schema like {"type":"nonsense"} into a server error instead of an answer.
        catch (Exception e) when (e is JsonException or ArgumentException or JsonSchemaException)
        {
            return [$"schema: the kind's properties schema is not valid JSON Schema ({e.Message})"];
        }

        JsonDocument properties;
        try
        {
            properties = JsonDocument.Parse(propertiesJson);
        }
        catch (JsonException e)
        {
            return [$"properties: not valid JSON ({e.Message})"];
        }

        using (properties)
        {
            var result = schema.Evaluate(properties.RootElement, Options);
            if (result.IsValid)
            {
                return [];
            }

            var errors = (result.Details ?? [])
                .Where(d => d.Errors is { Count: > 0 })
                .SelectMany(d => d.Errors!.Select(e => $"{Location(d)}: {e.Value}"))
                .Distinct()
                .ToList();
            return errors.Count > 0 ? errors : ["properties do not conform to the kind's schema"];
        }
    }

    public IReadOnlyList<string> ValidateSchema(string schemaJson)
    {
        JsonSchema schema;
        try
        {
            schema = JsonSchema.FromText(schemaJson, Isolated());
        }
        catch (Exception e) when (e is JsonException or ArgumentException or JsonSchemaException)
        {
            return [$"schema: not valid JSON Schema ({e.Message})"];
        }

        // A schema that parses can still be unusable — a keyword whose value has the wrong
        // shape only fails when something is evaluated against it. Evaluating the empty
        // object is the cheapest way to reach that, and its own conformance is irrelevant:
        // only a schema that cannot be evaluated at all is rejected here.
        try
        {
            using var probe = JsonDocument.Parse("{}");
            schema.Evaluate(probe.RootElement, Options);
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException or JsonSchemaException)
        {
            return [$"schema: cannot be evaluated ({e.Message})"];
        }

        return [];
    }

    private static string Location(EvaluationResults detail)
    {
        var location = detail.InstanceLocation.ToString();
        return location.Length == 0 ? "/" : location;
    }
}
