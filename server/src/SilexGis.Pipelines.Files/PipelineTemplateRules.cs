// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Infrastructure.Pipelines.Planning;

/// <summary>
/// What is checked when a template is saved: its document against the template schema, each
/// input's default against its input, its body, its example against its inputs, and — the check
/// that matters — that the body filled with the example, and again with only the example's
/// required inputs, is a definition the pipeline file's own validation accepts.
/// </summary>
/// <remarks>
/// <para>
/// In that order; the first group that finds anything ends the check, since what follows it reads
/// what it checked. At most fifty problems, each with a JSON pointer into the template's document.
/// A draft is saved only when this finds nothing, so a draft is always a valid template and
/// publishing one is a change of its state and nothing else.
/// </para>
/// <para>
/// The template is somebody's typing, read by everybody signed in: a problem's sentence quotes at
/// most an input's name, clipped and cleaned as a file's keys are.
/// </para>
/// </remarks>
public static class PipelineTemplateRules
{
    /// <summary>The answer's code when a template fails the check; its problems carry the codes below.</summary>
    public const string InvalidCode = "pipeline_template.invalid";

    /// <summary>A member of the document itself — its name, title, kind, an unknown member — is not what it must be.</summary>
    public const string DocumentCode = "pipeline_template.document";

    public const string InputsSchemaCode = "pipeline_template.inputs_schema";

    public const string DefaultInvalidCode = "pipeline_template.default_invalid";

    public const string BodyCode = "pipeline_template.body";

    public const string ExampleInvalidCode = "pipeline_template.example_invalid";

    public const string ResolvesInvalidCode = "pipeline_template.resolves_invalid";

    /// <summary>The sections of a definition a template's body may give.</summary>
    /// <remarks>A template is read by every link that extends it: it names no outside address and no cave's scan.</remarks>
    private static readonly HashSet<string> Sections = new(StringComparer.Ordinal)
    {
        "targets", PipelineFileRules.StepsKey, PipelineFileRules.ChecksKey, PipelineFileRules.StagesKey,
    };

    private static readonly EvaluationOptions Options = new() { OutputFormat = OutputFormat.Hierarchical };

    private static readonly Lazy<JsonSchema> MetaSchema = new(() => Build(PipelineTemplateSchema.Document));

    /// <summary>Every problem of the template's document; empty when it may be saved.</summary>
    public static IReadOnlyList<PipelineProblem> Check(JsonObject document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var problems = new List<PipelineProblem>();

        // 1. The document and its inputs schema, against the template schema.
        var placed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (pointer, keyword) in Failures(MetaSchema.Value, document))
        {
            // One problem for each input, and for each other place: an input that breaks several
            // rules is one input the author has to rewrite.
            var problem = SchemaProblem(pointer, keyword);
            if (placed.Add(problem.Pointer ?? ""))
            {
                Add(problems, problem);
            }
        }

        if (problems.Count == 0 && document["inputs"]?["required"] is JsonArray required)
        {
            var declared = document["inputs"]!["properties"] as JsonObject;
            for (var i = 0; i < required.Count; i++)
            {
                if (Text(required[i]) is { } name && declared?.ContainsKey(name) != true)
                {
                    Add(problems, new PipelineProblem(
                        InputsSchemaCode,
                        $"The input '{PipelineFile.Quote(name)}' is required but not declared.",
                        Pointer: JsonPointers.Append("/inputs/required", i)));
                }
            }
        }

        if (problems.Count > 0)
        {
            return problems;
        }

        var inputs = document["inputs"]!.AsObject();
        var properties = inputs["properties"]!.AsObject();

        // 2. Each default against its own input.
        foreach (var (name, declaration) in properties)
        {
            if (declaration is JsonObject input && input.TryGetPropertyValue("default", out var value)
                && Failures(Build(input.ToJsonString()), value).Any())
            {
                Add(problems, new PipelineProblem(
                    DefaultInvalidCode,
                    $"The default of the input '{PipelineFile.Quote(name)}' is not a value the input accepts.",
                    Pointer: JsonPointers.Append(JsonPointers.Append("/inputs/properties", name), "default")));
            }
        }

        if (problems.Count > 0)
        {
            return problems;
        }

        // 3. The body: sections a file may give, and placeholders that name declared inputs, whole.
        var body = document["body"]!.AsObject();
        foreach (var (key, _) in body)
        {
            if (!Sections.Contains(key))
            {
                Add(problems, new PipelineProblem(
                    BodyCode, $"The body gives '{PipelineFile.Quote(key)}', which is not a section a template may give.", Pointer: JsonPointers.Append("/body", key)));
            }
        }

        var mayExpand = string.Equals(
            PipelineTemplates.NamespaceOf(Text(document["name"]) ?? ""), PipelineTemplates.BuiltInNamespace, StringComparison.Ordinal);
        Body(body, "/body", properties, mayExpand, problems);
        if (problems.Count > 0)
        {
            return problems;
        }

        // 4. The example against the inputs.
        if (document["example"] is not JsonObject example)
        {
            Add(problems, new PipelineProblem(ExampleInvalidCode, "A template is saved with an example of its inputs.", Pointer: "/example"));
            return problems;
        }

        var inputsSchema = Build(inputs.ToJsonString());
        foreach (var (pointer, _) in Failures(inputsSchema, example))
        {
            Add(problems, new PipelineProblem(
                ExampleInvalidCode, "The example gives a value its input does not accept, or leaves out a required one.", Pointer: "/example" + pointer));
        }

        if (problems.Count > 0)
        {
            return problems;
        }

        // 5. Filled with the example, and with only its required inputs, the body is a valid definition.
        var template = PipelineTemplates.FromDocument(document.ToJsonString());
        var requiredOnly = new JsonObject();
        foreach (var name in (inputs["required"] as JsonArray ?? []).Select(Text).OfType<string>())
        {
            if (example.TryGetPropertyValue(name, out var value))
            {
                requiredOnly[name] = value?.DeepClone();
            }
        }

        Resolves(template, example, "With its example", problems);
        Resolves(template, requiredOnly, "With only its example's required inputs", problems);
        return problems;
    }

    /// <summary>The body filled with <paramref name="inputs"/>, checked as a file without a template that gives the same sections would be.</summary>
    private static void Resolves(PipelineTemplate template, JsonObject inputs, string with, List<PipelineProblem> problems)
    {
        var resolved = PipelineTemplates.Resolve(template, inputs);
        var definition = new JsonObject
        {
            ["version"] = PipelineDefinition.CurrentVersion,
            ["kind"] = PipelineDefinition.TherionProjectKind,
        };
        foreach (var (key, value) in resolved)
        {
            definition[key] = value?.DeepClone();
        }

        if (!definition.ContainsKey("targets"))
        {
            Add(problems, new PipelineProblem(ResolvesInvalidCode, $"{with}, the body names nothing to build.", Pointer: "/body"));
            return;
        }

        foreach (var problem in PipelineFileValidator.Validate(definition, null, null).Problems)
        {
            Add(problems, new PipelineProblem(ResolvesInvalidCode, $"{with}: {problem.Message}", Pointer: "/body" + (problem.Pointer ?? "")));
        }
    }

    // A template's body is at most a document's size, parsed with the JSON reader's own depth limit.
    private static void Body(JsonNode? node, string pointer, JsonObject declared, bool mayExpand, List<PipelineProblem> problems)
    {
        switch (node)
        {
            case JsonObject members when members.ContainsKey(PipelineTemplates.ExpandKey):
                // An expansion runs code of SilexGIS's own; an installation's template is somebody's
                // typing and stays within whole-value replacement.
                if (!mayExpand)
                {
                    Add(problems, new PipelineProblem(
                        BodyCode, "Only a template shipped with SilexGIS may hold \"$expand\".", Pointer: pointer));
                }
                else if (!PipelineTemplates.IsExpansion(members, out var function) || !PipelineTemplates.Expansions.Contains(function))
                {
                    Add(problems, new PipelineProblem(
                        BodyCode, "An expansion is an object with one member, \"$expand\", naming one SilexGIS has.", Pointer: pointer));
                }

                break;
            case JsonObject members when members.ContainsKey(PipelineTemplates.PlaceholderKey):
                if (members.Count != 1 || Text(members[PipelineTemplates.PlaceholderKey]) is not { } name)
                {
                    Add(problems, new PipelineProblem(
                        BodyCode, "A placeholder is an object with one member, \"$input\", naming an input.", Pointer: pointer));
                }
                else if (!declared.ContainsKey(name))
                {
                    Add(problems, new PipelineProblem(
                        BodyCode, $"The body puts in the input '{PipelineFile.Quote(name)}', which the inputs do not declare.", Pointer: pointer));
                }

                break;
            case JsonObject members:
                foreach (var (key, child) in members)
                {
                    Body(child, JsonPointers.Append(pointer, key), declared, mayExpand, problems);
                }

                break;
            case JsonArray items:
                for (var i = 0; i < items.Count; i++)
                {
                    Body(items[i], JsonPointers.Append(pointer, i), declared, mayExpand, problems);
                }

                break;
            case JsonValue value when Text(value) is { } text
                && (text.Contains(PipelineTemplates.PlaceholderKey, StringComparison.Ordinal) || text.Contains(PipelineTemplates.ExpandKey, StringComparison.Ordinal)):
                Add(problems, new PipelineProblem(
                    BodyCode, "An input's value replaces a whole value; it is never put inside a text.", Pointer: pointer));
                break;
        }
    }

    private static PipelineProblem SchemaProblem(string pointer, string keyword)
    {
        var segments = JsonPointers.Segments(pointer);
        return segments switch
        {
            ["inputs", "properties", var name, ..] => new PipelineProblem(
                InputsSchemaCode,
                $"The input '{PipelineFile.Quote(name)}' is not one the form can draw: {Reason(keyword)}.",
                Pointer: JsonPointers.Append("/inputs/properties", name)),
            ["inputs", ..] => new PipelineProblem(InputsSchemaCode, $"The inputs are not a schema the form can draw: {Reason(keyword)}.", Pointer: pointer),
            ["body", ..] => new PipelineProblem(BodyCode, "The body is not a mapping of sections.", Pointer: pointer),
            ["example", ..] => new PipelineProblem(ExampleInvalidCode, "The example is not a mapping of inputs to values.", Pointer: pointer),
            [var member, ..] => new PipelineProblem(DocumentCode, $"The member '{PipelineFile.Quote(member)}' is not what a template's document holds there: {Reason(keyword)}.", Pointer: "/" + member),
            _ => new PipelineProblem(DocumentCode, $"The document is not a template: {Reason(keyword)}.", Pointer: ""),
        };
    }

    private static string Reason(string keyword) =>
        keyword switch
        {
            "propertyNames" or "additionalProperties" or "pattern" => "it holds a key or a name that is not allowed there",
            "required" => "it lacks a member it must have",
            "type" or "const" or "enum" => "a value is not one allowed there",
            "minLength" or "maxLength" or "minimum" or "maximum" => "a value is out of the range allowed there",
            "minItems" or "maxItems" or "minProperties" or "maxProperties" or "uniqueItems" => "a list or a mapping has too few, too many or repeated members",
            _ => "it does not have the form required there",
        };

    /// <summary>Each place the instance fails the schema, once, with the first keyword that failed there.</summary>
    private static List<(string Pointer, string Keyword)> Failures(JsonSchema schema, JsonNode? instance)
    {
        using var serialised = JsonDocument.Parse(instance?.ToJsonString() ?? "null");
        var result = schema.Evaluate(serialised.RootElement, Options);
        var found = new List<(string, string)>();
        if (result.IsValid)
        {
            return found;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<EvaluationResults>();
        pending.Push(result);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node.IsValid)
            {
                continue;
            }

            if (node.Errors is { Count: > 0 } && seen.Add(node.InstanceLocation.ToString()))
            {
                var keyword = node.Errors.Keys.First();
                found.Add((node.InstanceLocation.ToString(), keyword.Length > 0 ? keyword : JsonPointers.Last(node.EvaluationPath.ToString())));
            }

            var children = node.Details ?? [];
            for (var i = children.Count - 1; i >= 0; i--)
            {
                pending.Push(children[i]);
            }
        }

        return found;
    }

    private static JsonSchema Build(string text) =>
        JsonSchema.FromText(text, new BuildOptions { SchemaRegistry = new SchemaRegistry() });

    private static void Add(List<PipelineProblem> problems, PipelineProblem problem)
    {
        if (problems.Count < PipelineFile.MaxProblems)
        {
            problems.Add(problem);
        }
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
