// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Pipelines;

/// <summary>A template a definition can extend: a body with placeholders, and the schema of the inputs that fill them.</summary>
/// <param name="Name">owner/name.</param>
/// <param name="Version">The template's version; a change of meaning is a new version.</param>
/// <param name="Kind">The kind of project it builds.</param>
/// <param name="Title">What it does, in a line.</param>
/// <param name="InputsSchemaJson">A JSON Schema (2020-12) of the object of inputs it takes.</param>
/// <param name="BodyJson">The definition's sections, with <c>{ "$input": "name" }</c> placeholders.</param>
/// <param name="Description">What it is for, in a paragraph; null for none.</param>
/// <param name="ExampleJson">Inputs it was checked with when it was saved; null for none.</param>
/// <param name="BuiltIn">Shipped with SilexGIS, the same on every installation; otherwise the installation's own.</param>
/// <param name="State">Where the version stands. A built-in is always published.</param>
public sealed record PipelineTemplate(
    string Name,
    int Version,
    string Kind,
    string Title,
    string InputsSchemaJson,
    string BodyJson,
    string? Description = null,
    string? ExampleJson = null,
    bool BuiltIn = false,
    PipelineTemplateState State = PipelineTemplateState.Published)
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
public static partial class PipelineTemplates
{
    public const string PlaceholderKey = "$input";

    /// <summary>The value of a template document's <c>schema</c> member.</summary>
    public const string DocumentSchema = "silexgis/pipeline-template@1";

    /// <summary>The namespace of the templates shipped with SilexGIS; never a stored row's.</summary>
    public const string BuiltInNamespace = "silexgis";

    /// <summary>The namespace of the templates an installation keeps; never a shipped one's.</summary>
    public const string LocalNamespace = "local";

    /// <summary>The highest version a template's name may reach.</summary>
    public const int MaxVersion = 9999;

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
          "description": "Compiles the one Therion configuration named, at the scale given or the installation's own, into the outputs chosen or the installation's default outputs.",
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
                           "title": "Outputs", "description": "Left out: the installation's default outputs." },
              "everyCommit": { "type": "boolean",
                               "title": "Compile every commit",
                               "description": "Compile and make a version of every commit, even one that changes nothing the build reads. Left out: only a commit that changes what it reads." }
            }
          },
          "body": {
            "targets": [
              { "id": "main", "thconfig": { "$input": "thconfig" }, "scale": { "$input": "scale" }, "outputs": { "$input": "outputs" },
                "everyCommit": { "$input": "everyCommit" } }
            ]
          },
          "example": { "thconfig": "cave/main.thconfig", "scale": 500, "outputs": ["lox", "plan-pdf"] }
        }
        """;

    public static PipelineTemplate Default { get; } = FromDocument(DefaultDocument) with { BuiltIn = true };

    public static IReadOnlyList<PipelineTemplate> BuiltIn { get; } = [Default];

    /// <summary>A template from its document; its description and example are read when it has them.</summary>
    public static PipelineTemplate FromDocument(string json)
    {
        var document = JsonNode.Parse(json)!.AsObject();
        return new PipelineTemplate(
            document["name"]!.GetValue<string>(),
            document["version"]!.GetValue<int>(),
            document["kind"]!.GetValue<string>(),
            document["title"]!.GetValue<string>(),
            document["inputs"]!.ToJsonString(),
            document["body"]!.ToJsonString(),
            document["description"] is JsonValue description && description.TryGetValue<string>(out var text) ? text : null,
            document["example"]?.ToJsonString());
    }

    /// <summary>
    /// The template as its document: what Download gives, what a copy starts from, and what the
    /// command-line checker reads.
    /// </summary>
    public static JsonObject ToDocument(PipelineTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        var document = new JsonObject
        {
            ["schema"] = DocumentSchema,
            ["name"] = template.Name,
            ["version"] = template.Version,
            ["kind"] = template.Kind,
            ["title"] = template.Title,
        };
        if (template.Description is not null)
        {
            document["description"] = template.Description;
        }

        document["inputs"] = JsonNode.Parse(template.InputsSchemaJson);
        document["body"] = JsonNode.Parse(template.BodyJson);
        if (template.ExampleJson is not null)
        {
            document["example"] = JsonNode.Parse(template.ExampleJson);
        }

        return document;
    }

    /// <summary>Whether <paramref name="name"/> is a template's name: a namespace and a name, each of the one pattern.</summary>
    public static bool IsName(string? name) => name is not null && NamePattern().IsMatch(name);

    /// <summary>
    /// Splits a reference, <c>namespace/name@version</c>, into the template's name and its version;
    /// false when it is not of that form.
    /// </summary>
    public static bool TryParseReference(string? reference, out string name, out int version)
    {
        name = "";
        version = 0;
        var match = reference is null ? Match.Empty : ReferencePattern().Match(reference);
        if (!match.Success)
        {
            return false;
        }

        name = match.Groups["name"].Value;
        version = int.Parse(match.Groups["version"].Value, System.Globalization.CultureInfo.InvariantCulture);
        return true;
    }

    /// <summary>The namespace of a template's name: the part before the slash.</summary>
    public static string NamespaceOf(string name)
    {
        var slash = name.IndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? "" : name[..slash];
    }

    // The same patterns the pipeline file's schema holds an extends to; \z, because .NET's $ also
    // matches before a final line break.
    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,39}/[a-z][a-z0-9-]{0,39}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^(?<name>[a-z][a-z0-9-]{0,39}/[a-z][a-z0-9-]{0,39})@(?<version>[1-9][0-9]{0,3})\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReferencePattern();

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
