// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;

namespace SilexGis.Domain.Pipelines;

/// <summary>A template a definition can extend: a body with placeholders, and the schema of the inputs that fill them.</summary>
/// <param name="Name">owner/name.</param>
/// <param name="Version">The template's version; a change of meaning is a new version.</param>
/// <param name="Kind">The kind of project it builds.</param>
/// <param name="Title">What it does, in a line.</param>
/// <param name="InputsSchemaJson">A JSON Schema (2020-12) of the object of inputs it takes.</param>
/// <param name="BodyJson">The definition's sections, with <c>{ "$input": "name" }</c> placeholders.</param>
public sealed record PipelineTemplate(string Name, int Version, string Kind, string Title, string InputsSchemaJson, string BodyJson)
{
    public string Reference => $"{Name}@{Version}";
}

/// <summary>
/// The templates SilexGIS keeps, and how a template's body is filled from a definition's inputs.
/// </summary>
/// <remarks>
/// A placeholder is an object with exactly one member, <c>$input</c>, naming an input; it is
/// replaced by the input's value whole and is never part of a string, so a value can never be
/// spliced into another. An input not given takes the default its schema declares; with none, the
/// member — or the array element — that held the placeholder is dropped. One level only: a
/// template names no other template.
/// </remarks>
public static class PipelineTemplates
{
    public const string PlaceholderKey = "$input";

    /// <summary>
    /// <c>silexgis/default@1</c>, in the shape a stored template will have: build the one named
    /// Therion configuration, with the repository's own exports switched off and SilexGIS's added.
    /// </summary>
    public const string DefaultDocument = """
        {
          "schema": "silexgis/pipeline-template@1",
          "name": "silexgis/default",
          "version": 1,
          "kind": "therion-project",
          "title": "Build one Therion configuration with SilexGIS's own exports",
          "inputs": {
            "$schema": "https://json-schema.org/draft/2020-12/schema",
            "type": "object",
            "required": ["thconfig"],
            "additionalProperties": false,
            "properties": {
              "thconfig": { "type": "string", "minLength": 1, "maxLength": 260,
                            "title": "Therion configuration file", "description": "Relative to the repository's root." },
              "scale": { "type": "integer", "minimum": 50, "maximum": 100000,
                         "title": "Map scale", "description": "1 : n. Left out: the installation's default." },
              "outputs": { "type": "array", "minItems": 1, "maxItems": 32,
                           "items": { "enum": ["lox", "3d", "plan-pdf", "extended-pdf", "plan-svg", "extended-svg", "kml", "dxf",
                                               "sql", "csv", "survey-list-html", "continuation-list-html", "shp"] },
                           "title": "Outputs", "description": "Left out: the installation's default outputs." }
            }
          },
          "body": {
            "targets": [
              { "id": "main", "thconfig": { "$input": "thconfig" }, "scale": { "$input": "scale" }, "outputs": { "$input": "outputs" } }
            ]
          }
        }
        """;

    public static PipelineTemplate Default { get; } = FromDocument(DefaultDocument);

    public static IReadOnlyList<PipelineTemplate> BuiltIn { get; } = [Default];

    /// <summary>The template of <paramref name="reference"/> (name@version) for a project of <paramref name="kind"/>, or null when there is none.</summary>
    public static PipelineTemplate? Find(string reference, string kind) =>
        BuiltIn.FirstOrDefault(t => string.Equals(t.Reference, reference, StringComparison.Ordinal) && string.Equals(t.Kind, kind, StringComparison.Ordinal));

    /// <summary>A template from its stored document.</summary>
    public static PipelineTemplate FromDocument(string json)
    {
        var document = JsonNode.Parse(json)!.AsObject();
        return new PipelineTemplate(
            document["name"]!.GetValue<string>(),
            document["version"]!.GetValue<int>(),
            document["kind"]!.GetValue<string>(),
            document["title"]!.GetValue<string>(),
            document["inputs"]!.ToJsonString(),
            document["body"]!.ToJsonString());
    }

    /// <summary>The template's body with its inputs put in. Inputs are already valid against <see cref="PipelineTemplate.InputsSchemaJson"/>.</summary>
    public static JsonObject Resolve(PipelineTemplate template, JsonObject inputs) => Resolve(template, inputs, null);

    /// <summary>
    /// As <see cref="Resolve(PipelineTemplate, JsonObject)"/>, recording for every value put in
    /// where it came from: the pointer in the resolved body, and the input's name.
    /// </summary>
    public static JsonObject Resolve(PipelineTemplate template, JsonObject inputs, IDictionary<string, string>? origins)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(inputs);
        var defaults = Defaults(template);
        var body = JsonNode.Parse(template.BodyJson)!.AsObject();
        Fill(body, "", inputs, defaults, origins);
        return body;
    }

    /// <summary>Every input name the template's body has a placeholder for, in the body's order.</summary>
    public static IReadOnlyList<string> Placeholders(PipelineTemplate template)
    {
        var names = new List<string>();
        Collect(JsonNode.Parse(template.BodyJson), names);
        return names;
    }

    /// <summary>The input names the template's schema declares.</summary>
    public static IReadOnlyList<string> DeclaredInputs(PipelineTemplate template) =>
        JsonNode.Parse(template.InputsSchemaJson)?["properties"] is JsonObject properties
            ? [.. properties.Select(p => p.Key)]
            : [];

    private static Dictionary<string, JsonNode?> Defaults(PipelineTemplate template)
    {
        var defaults = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        if (JsonNode.Parse(template.InputsSchemaJson)?["properties"] is JsonObject properties)
        {
            foreach (var (name, schema) in properties)
            {
                if (schema is JsonObject declared && declared.TryGetPropertyValue("default", out var value))
                {
                    defaults[name] = value?.DeepClone();
                }
            }
        }

        return defaults;
    }

    private static bool IsPlaceholder(JsonNode? node, out string name)
    {
        name = "";
        if (node is JsonObject { Count: 1 } single && single[PlaceholderKey] is JsonValue value && value.TryGetValue<string>(out var named))
        {
            name = named;
            return true;
        }

        return false;
    }

    /// <summary>The value a placeholder becomes, or false when the member holding it is to be dropped.</summary>
    private static bool ValueFor(
        string name, JsonObject inputs, Dictionary<string, JsonNode?> defaults, string at, IDictionary<string, string>? origins, out JsonNode? value)
    {
        if (inputs.TryGetPropertyValue(name, out var given))
        {
            value = given?.DeepClone();
            origins?.Add(at, name);
            return true;
        }

        if (defaults.TryGetValue(name, out var fallback))
        {
            value = fallback?.DeepClone();
            return true;
        }

        value = null;
        return false;
    }

    // A template's body is SilexGIS's own and small; recursion over it is bounded by what
    // SilexGIS writes, never by a repository's file.
    private static void Fill(JsonNode node, string pointer, JsonObject inputs, Dictionary<string, JsonNode?> defaults, IDictionary<string, string>? origins)
    {
        switch (node)
        {
            case JsonObject members:
                foreach (var key in members.Select(m => m.Key).ToList())
                {
                    var at = JsonPointers.Append(pointer, key);
                    var child = members[key];
                    if (IsPlaceholder(child, out var name))
                    {
                        if (ValueFor(name, inputs, defaults, at, origins, out var value))
                        {
                            members[key] = value;
                        }
                        else
                        {
                            members.Remove(key);
                        }
                    }
                    else if (child is not null)
                    {
                        Fill(child, at, inputs, defaults, origins);
                    }
                }

                break;
            case JsonArray items:
                var index = 0;
                while (index < items.Count)
                {
                    var at = JsonPointers.Append(pointer, index);
                    var child = items[index];
                    if (IsPlaceholder(child, out var name))
                    {
                        if (ValueFor(name, inputs, defaults, at, origins, out var value))
                        {
                            items[index] = value;
                        }
                        else
                        {
                            items.RemoveAt(index);
                            continue;
                        }
                    }
                    else if (child is not null)
                    {
                        Fill(child, at, inputs, defaults, origins);
                    }

                    index++;
                }

                break;
        }
    }

    private static void Collect(JsonNode? node, List<string> names)
    {
        if (IsPlaceholder(node, out var name))
        {
            names.Add(name);
            return;
        }

        switch (node)
        {
            case JsonObject members:
                foreach (var (_, child) in members)
                {
                    Collect(child, names);
                }

                break;
            case JsonArray items:
                foreach (var child in items)
                {
                    Collect(child, names);
                }

                break;
        }
    }
}
