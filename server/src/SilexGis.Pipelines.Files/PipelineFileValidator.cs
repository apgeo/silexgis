// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Checks;
using SilexGis.Domain.Pipelines.Steps;

namespace SilexGis.Infrastructure.Pipelines.Planning;

/// <summary>
/// Checks a pipeline definition — a file read by <see cref="PipelineYamlReader"/>, or a project's
/// stored settings — and resolves it: version and kind first, then the schema, then the template,
/// then the checks a schema cannot make, among them what the server it is checked for allows.
/// Answers the resolved definition, or at most fifty problems in file order.
/// </summary>
/// <remarks>
/// <para>
/// Text fields are always text. A plain scalar the YAML core schema read as a number, a boolean or
/// null, where the schema wants text, is put back as the text it was written as and the document is
/// validated once more: <c>thconfig: 2024</c> is the path "2024", <c>id: true</c> the id "true".
/// Never the other way: <c>scale: "500"</c> stays an error. This works because no place in the
/// schema admits both text and another scalar type.
/// </para>
/// <para>
/// Schema errors are read from the library's hierarchical output, descending only through nodes
/// that failed. The flat list reports the failed branch of every <c>oneOf</c> whose value was valid
/// whenever anything else in the document is wrong; here, for a failed <c>oneOf</c>, only the branch
/// that matches the value's JSON type is reported. Keys, pointers and missing members are taken
/// from the keyword, the locations and the schema, never from the library's messages, which are
/// not this application's sentences.
/// </para>
/// <para>
/// Each schema is built once, with a registry of its own (the shared one is not safe under
/// concurrent builds), and evaluated as often as files come. None of the schemas read here uses a
/// <c>format</c>, and none holds a <c>uniqueItems</c>, whose cost grows with the square of a list's
/// length: a duplicate output is the rules' to refuse, with a code of its own. The reader caps every
/// list long before either would matter.
/// </para>
/// </remarks>
public static class PipelineFileValidator
{
    /// <summary>Keys the design of the pipeline file has and this version does not, by where they may appear.</summary>
    private static readonly HashSet<string> LaterTargetKeys = new(StringComparer.Ordinal) { "needs", "from-thconfig", "publish" };

    private static readonly HashSet<string> LaterOutputKeys = new(StringComparer.Ordinal) { "needs" };

    private static readonly HashSet<string> LaterPublishKeys = new(StringComparer.Ordinal) { "visibility" };

    /// <summary>The words of the design for binding a survey's data without a person, which this version does not do.</summary>
    private static readonly HashSet<string> LaterBindModes = new(StringComparer.Ordinal) { "on", "propose" };

    /// <summary>The design's key for binding a survey's tree, which <c>bind</c> does not have in this version.</summary>
    private const string LaterBindKind = "surveys";

    private static readonly HashSet<string> LaterExportKeys = new(StringComparer.Ordinal) { "encoding" };

    /// <summary>The sections of a definition a file may give over its template's, each replacing the template's whole.</summary>
    private static readonly string[] Sections =
    [
        "targets", PipelineFileRules.StepsKey, PipelineFileRules.ChecksKey, PipelineFileRules.StagesKey,
        PipelineFileRules.AfterBuildKey, PipelineFileRules.AfterPublishKey, PipelineFileRules.ScansKey,
    ];

    /// <summary>The one step that may follow a build or a publication in this version.</summary>
    private const string WebhookStep = "webhook";

    /// <summary>The design's step that told watchers; they are told of every publication anyway.</summary>
    private const string WatchersStep = "notify.watchers";

    private static readonly EvaluationOptions Options = new()
    {
        OutputFormat = OutputFormat.Hierarchical,
    };

    /// <summary>The most schemas kept built at once.</summary>
    /// <remarks>
    /// Any signed-in account can have a definition checked against a template's inputs, and an author
    /// can try one against each new draft, so the texts seen are not a fixed set. Past this many the
    /// cache is emptied and fills again with what is used: building a schema costs a millisecond or
    /// two, a cache that only grows costs the process its memory.
    /// </remarks>
    internal const int MaxBuilt = 256;

    /// <summary>Each schema built, by its text: the file's own and the inputs of the templates used lately.</summary>
    private static readonly ConcurrentDictionary<string, JsonSchema> Built = new(StringComparer.Ordinal);

    /// <summary>Checks and resolves a definition against the templates shipped with SilexGIS only.</summary>
    public static PipelineFileResult Validate(JsonObject root, FilePositions? positions, IReadOnlyDictionary<string, string>? plain) =>
        Validate(root, positions, plain, TemplateCatalogue.BuiltInOnly);

    /// <summary>
    /// Checks and resolves a definition against <paramref name="catalogue"/>: the shipped templates
    /// and whichever of the installation's the caller loaded. On success the result also carries the
    /// document as it was validated — every plain scalar the schema wanted as text put back as text —
    /// which is the form a definition is stored in.
    /// </summary>
    /// <remarks>Held to the widest limits — sixteen targets, both placements — as a check made away from any server is.</remarks>
    public static PipelineFileResult Validate(
        JsonObject root, FilePositions? positions, IReadOnlyDictionary<string, string>? plain, TemplateCatalogue catalogue) =>
        Validate(root, positions, plain, catalogue, PipelineFileLimits.Widest);

    /// <summary>
    /// As <see cref="Validate(JsonObject, FilePositions?, IReadOnlyDictionary{string, string}?, TemplateCatalogue)"/>,
    /// holding the definition to what <paramref name="limits"/> say a server builds: how many targets,
    /// and whether a sheet may be placed by the survey's bounding box.
    /// </summary>
    public static PipelineFileResult Validate(
        JsonObject root, FilePositions? positions, IReadOnlyDictionary<string, string>? plain, TemplateCatalogue catalogue, PipelineFileLimits limits)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(limits);
        var at = positions ?? new FilePositions();
        var problems = new Problems(at);

        // Version and kind first: a file of another version or kind is not read any further, since
        // what its keys mean is not this version's to say.
        if (root.TryGetPropertyValue("version", out var version) && !IsReadVersion(version))
        {
            problems.AddAtValue(
                PipelineFile.VersionUnsupported,
                $"This server reads pipeline files of version {string.Join(", ", PipelineFile.Versions)} only.",
                "/version");
            return problems.Result();
        }

        if (root.TryGetPropertyValue("kind", out var kind) && Text(kind) != PipelineDefinition.TherionProjectKind)
        {
            problems.AddAtValue(PipelineFile.KindUnsupported, $"This server builds only projects of the kind '{PipelineDefinition.TherionProjectKind}'.", "/kind");
            return problems.Result();
        }

        // The schema, with the text rule.
        var (document, schemaErrors) = Evaluate(PipelineSchemas.TherionProjectV1, root, plain);
        var otherSteps = OtherSteps(document);
        foreach (var error in schemaErrors)
        {
            // A step that is not one this version has is answered once, at its kind: what else its
            // item lacks or has is the shape of another step, not a mistake in this one.
            if (otherSteps.FirstOrDefault(step => Within(error.InstancePointer, step)) is { } step
                && error.InstancePointer != JsonPointers.Append(step, "uses"))
            {
                continue;
            }

            FileSchemaProblem(error, document, problems, limits);
        }

        if (problems.Count > 0)
        {
            return problems.Result();
        }

        var file = document.AsObject();

        // The template: the one named, else the default when the file names no targets of its own.
        PipelineTemplate? template = null;
        if (Text(file["extends"]) is { } reference)
        {
            template = catalogue.Find(reference, PipelineDefinition.TherionProjectKind);
            if (template is null)
            {
                problems.AddAtValue(
                    PipelineFile.TemplateUnknown, $"This server has no template '{PipelineFile.Quote(reference)}' for a Therion project.", "/extends");
                return problems.Result();
            }
        }
        else if (!file.ContainsKey("targets"))
        {
            template = PipelineTemplates.Default;
        }

        var origins = new Dictionary<string, string>(StringComparer.Ordinal);
        var validated = file.DeepClone().AsObject();
        JsonObject body;
        if (template is not null)
        {
            var given = file["inputs"] as JsonObject ?? new JsonObject();
            var (inputs, inputErrors) = Evaluate(template.InputsSchemaJson, given, Rebased(plain, "/inputs"));
            var inputsDocument = new JsonObject { ["inputs"] = inputs.DeepClone() };
            foreach (var error in inputErrors)
            {
                TemplateInputProblem(error, inputsDocument, template, problems);
            }

            if (problems.Count > 0)
            {
                return problems.Result();
            }

            if (validated.ContainsKey("inputs"))
            {
                validated["inputs"] = inputs.DeepClone();
            }

            body = PipelineTemplates.Resolve(template, inputs.AsObject(), origins);
        }
        else
        {
            if (file.ContainsKey("inputs"))
            {
                problems.AddAtKey(
                    PipelineFile.InputsWithoutTemplate, "The file gives inputs, but extends no template to give them to.", "/inputs");
                return problems.Result();
            }

            body = new JsonObject();
        }

        // Every section the file gives replaces the template's whole; nothing is merged.
        foreach (var section in Sections)
        {
            if (file[section] is { } own)
            {
                body[section] = own.DeepClone();
                foreach (var key in origins.Keys.Where(k => Within(k, "/" + section)).ToList())
                {
                    origins.Remove(key);
                }
            }
        }

        var checkedDefinition = PipelineFileRules.Check(body, template?.Reference, limits);
        foreach (var problem in checkedDefinition.Problems)
        {
            var pointer = FilePointer(problem.Pointer ?? "", origins);
            problems.AddAtValue(problem.Code, problem.Message, pointer);
        }

        return problems.Count > 0 ? problems.Result() : checkedDefinition with { Document = validated };
    }

    /// <summary>A file's schema error as a problem.</summary>
    private static void FileSchemaProblem(SchemaError error, JsonNode document, Problems problems, PipelineFileLimits limits)
    {
        var pointer = error.InstancePointer;
        if (error.Keyword == "additionalProperties")
        {
            var parent = JsonPointers.Parent(pointer);
            var key = JsonPointers.Last(pointer);
            if (key == LaterBindKind && JsonPointers.Last(parent) == "bind")
            {
                problems.AddAtKey(PipelineFile.FeatureUnsupported, "Binding surveys is not in this version of SilexGIS.", pointer);
                return;
            }

            if (LaterKeys(parent).Contains(key))
            {
                problems.AddAtKey(
                    PipelineFile.FeatureUnsupported,
                    $"The key '{PipelineFile.Quote(key)}' is not in this version of SilexGIS.",
                    pointer);
                return;
            }

            problems.AddAtKey(PipelineFile.Schema, $"The key '{PipelineFile.Quote(key)}' is not part of {Describe(parent)}.", pointer);
            return;
        }

        if (error.Keyword == "maxItems" && pointer == "/targets")
        {
            problems.AddAtValue(
                PipelineFile.TargetsTooMany,
                $"This server builds at most {limits.MaxTargets} targets from one repository.",
                JsonPointers.Append(pointer, limits.MaxTargets));
            return;
        }

        if (error.Keyword == "const" && IsStepKind(pointer))
        {
            problems.AddAtValue(
                PipelineFile.FeatureUnsupported,
                Text(Find(document, pointer)) == WatchersStep
                    ? "Watchers are always told; remove this step."
                    : "Only 'webhook' can follow a build or a publication in this version of SilexGIS.",
                pointer);
            return;
        }

        if (error.Keyword == "const" && JsonPointers.Segments(pointer) is [PipelineFileRules.ChecksKey, var check, "uses"] && IsIndex(check, out _)
            && Text(Find(document, pointer)) is { } asked)
        {
            problems.AddAtValue(
                asked == PipelineChecks.SurveyReport ? PipelineFile.FeatureUnsupported : PipelineFile.CheckUnknown,
                asked == PipelineChecks.SurveyReport
                    ? "The report on the survey's own files is not in this version of SilexGIS."
                    : $"This server makes no check '{PipelineFile.Quote(asked)}'.",
                pointer);
            return;
        }

        if (error.Keyword == "maxItems" && pointer == "/" + PipelineFileRules.StepsKey)
        {
            problems.AddAtValue(
                PipelineFile.StepsTooMany, $"A pipeline file adds at most {ExtraSteps.MaxSteps} steps.", JsonPointers.Append(pointer, ExtraSteps.MaxSteps));
            return;
        }

        if (error.Keyword == "maxItems" && pointer == "/" + PipelineFileRules.ScansKey)
        {
            problems.AddAtValue(
                PipelineFile.ScansTooMany,
                $"A pipeline file names at most {PipelineScan.MaxScans} scans.",
                JsonPointers.Append(pointer, PipelineScan.MaxScans));
            return;
        }

        if (error.Keyword == "pattern" && JsonPointers.Segments(pointer) is [PipelineFileRules.ScansKey, var nth, "scan"] && IsIndex(nth, out var scan))
        {
            problems.AddAtValue(PipelineFile.ScanId, PipelineFileRules.ScanIdSentence(scan), pointer);
            return;
        }

        if (error.Keyword == "const" && JsonPointers.Segments(pointer) is [PipelineFileRules.StepsKey, var added, "uses"] && IsIndex(added, out _)
            && Text(Find(document, pointer)) is { } wanted)
        {
            problems.AddAtValue(PipelineFile.StepUnknown, $"This server has no step '{PipelineFile.Quote(wanted)}'.", pointer);
            return;
        }

        if (error.Keyword == "enum" && JsonPointers.Last(JsonPointers.Parent(pointer)) == "bind"
            && Text(Find(document, pointer)) is { } mode && LaterBindModes.Contains(mode))
        {
            problems.AddAtValue(PipelineFile.FeatureUnsupported, "Binding without review is not in this version of SilexGIS.", pointer);
            return;
        }

        foreach (var sentence in Sentences(error, document))
        {
            problems.AddAtValue(PipelineFile.Schema, sentence, pointer);
        }
    }

    /// <summary>Whether <paramref name="pointer"/> is the <c>uses</c> of a step that follows a build or a publication.</summary>
    private static bool IsStepKind(string pointer) =>
        JsonPointers.Segments(pointer) is [PipelineFileRules.AfterBuildKey or PipelineFileRules.AfterPublishKey, var index, "uses"]
        && IsIndex(index, out _);

    /// <summary>
    /// The steps after a build or a publication, the checks and the added steps whose <c>uses</c> is
    /// text naming one this version does not have.
    /// </summary>
    private static List<string> OtherSteps(JsonNode document)
    {
        var found = new List<string>();
        foreach (var (key, known) in new (string, Func<string, bool>)[]
                 {
                     (PipelineFileRules.AfterBuildKey, uses => uses == WebhookStep),
                     (PipelineFileRules.AfterPublishKey, uses => uses == WebhookStep),
                     (PipelineFileRules.ChecksKey, PipelineChecks.Kinds.ContainsKey),
                     (PipelineFileRules.StepsKey, ExtraSteps.Extensions.ContainsKey),
                 })
        {
            if (document[key] is not JsonArray steps)
            {
                continue;
            }

            for (var i = 0; i < steps.Count; i++)
            {
                if (steps[i] is JsonObject step && Text(step["uses"]) is { } uses && !known(uses))
                {
                    found.Add(JsonPointers.Append("/" + key, i));
                }
            }
        }

        return found;
    }

    /// <summary>An error of the template's inputs as a problem, at the input's place in the file.</summary>
    /// <param name="error">The error, with its pointer into the inputs.</param>
    /// <param name="inputsDocument">The inputs under <c>inputs</c>, made once for every error rather than once each.</param>
    /// <param name="template">The template.</param>
    /// <param name="problems">Where the problem goes.</param>
    private static void TemplateInputProblem(SchemaError error, JsonNode inputsDocument, PipelineTemplate template, Problems problems)
    {
        var pointer = "/inputs" + error.InstancePointer;
        if (error.Keyword == "additionalProperties")
        {
            problems.AddAtKey(
                PipelineFile.TemplateInputsInvalid,
                $"The template {template.Reference} has no input '{PipelineFile.Quote(JsonPointers.Last(error.InstancePointer))}'.",
                pointer);
            return;
        }

        foreach (var sentence in Sentences(error with { InstancePointer = pointer }, inputsDocument))
        {
            problems.AddAtValue(PipelineFile.TemplateInputsInvalid, sentence, pointer);
        }
    }

    /// <summary>The sentence for an error; for missing keys, one per key.</summary>
    private static IEnumerable<string> Sentences(SchemaError error, JsonNode document)
    {
        var where = Describe(error.InstancePointer);
        var schema = error.Schema;
        switch (error.Keyword)
        {
            case "required":
                var present = Find(document, error.InstancePointer) as JsonObject;
                var required = schema?["required"] as JsonArray ?? new JsonArray();
                foreach (var name in required.Select(Text).OfType<string>())
                {
                    if (present is null || !present.ContainsKey(name))
                    {
                        yield return $"{Capital(where)} lacks the key '{PipelineFile.Quote(name)}'.";
                    }
                }

                yield break;
            case "type":
                yield return $"{Capital(where)} must be {Expected(schema?["type"])}.";
                yield break;
            case "const" or "enum":
                yield return $"{Capital(where)} is not one of the values allowed there.";
                yield break;
            case "pattern" when error.EvaluationPath.EndsWith("/propertyNames", StringComparison.Ordinal):
                yield return $"The name of {where} does not have the form a name must have there.";
                yield break;
            case "pattern" or "format":
                yield return $"{Capital(where)} does not have the form required there.";
                yield break;
            case "minLength" or "maxLength":
                yield return $"{Capital(where)} must be from {Number(schema?["minLength"]) ?? "0"} to {Number(schema?["maxLength"]) ?? "any number of"} characters long.";
                yield break;
            case "minimum" or "maximum":
                yield return $"{Capital(where)} must be from {Bound(schema?["minimum"]) ?? "any value"} to {Bound(schema?["maximum"]) ?? "any value"}.";
                yield break;
            case "minItems" or "maxItems":
                yield return $"{Capital(where)} must have from {Number(schema?["minItems"]) ?? "0"} to {Number(schema?["maxItems"]) ?? "any number of"} items.";
                yield break;
            case "maxProperties":
                yield return $"{Capital(where)} has more than {Number(schema?["maxProperties"])} keys.";
                yield break;
            default:
                yield return $"{Capital(where)} does not match the pipeline file's format.";
                yield break;
        }
    }

    /// <summary>
    /// <paramref name="instance"/> against a schema, with the text rule: for every type error that
    /// wanted text at a plain scalar that did not become text, the scalar's source text is put back
    /// and the document validated once more. Answers the document as validated last and its errors.
    /// </summary>
    private static (JsonNode Document, IReadOnlyList<SchemaError> Errors) Evaluate(
        string schemaJson, JsonNode instance, IReadOnlyDictionary<string, string>? plain)
    {
        var schemaDocument = JsonNode.Parse(schemaJson)!;
        var schema = Build(schemaJson);
        var errors = Errors(schema, schemaDocument, instance);
        if (errors.Count == 0 || plain is null || plain.Count == 0)
        {
            return (instance, errors);
        }

        var copy = instance.DeepClone();
        var replaced = false;
        foreach (var error in errors)
        {
            if (error.Keyword == "type" && WantsText(error.Schema?["type"]) && plain.TryGetValue(error.InstancePointer, out var source)
                && Replace(copy, error.InstancePointer, JsonValue.Create(source)))
            {
                replaced = true;
            }
        }

        return replaced ? (copy, Errors(schema, schemaDocument, copy)) : (instance, errors);
    }

    /// <summary>The schema of <paramref name="schemaJson"/>, built once while it is kept.</summary>
    private static JsonSchema Build(string schemaJson)
    {
        if (Built.TryGetValue(schemaJson, out var built))
        {
            return built;
        }

        if (Built.Count >= MaxBuilt)
        {
            Built.Clear();
        }

        return Built.GetOrAdd(schemaJson, text => JsonSchema.FromText(text, new BuildOptions { SchemaRegistry = new SchemaRegistry() }));
    }

    /// <summary>How many schemas are kept built now.</summary>
    internal static int BuiltCount => Built.Count;

    private static List<SchemaError> Errors(JsonSchema schema, JsonNode schemaDocument, JsonNode instance)
    {
        using var serialised = JsonDocument.Parse(instance.ToJsonString());
        var result = schema.Evaluate(serialised.RootElement, Options);
        var errors = new List<SchemaError>();
        if (!result.IsValid)
        {
            // An explicit stack, so a deep document costs a loop and not a deep recursion.
            var pending = new Stack<EvaluationResults>();
            pending.Push(result);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                Take(node, schemaDocument, instance, errors, pending);
            }
        }

        return errors;
    }

    private static void Take(EvaluationResults node, JsonNode schemaDocument, JsonNode instance, List<SchemaError> errors, Stack<EvaluationResults> pending)
    {
        if (node.IsValid)
        {
            return;
        }

        var evaluationPath = node.EvaluationPath.ToString();
        var instancePointer = node.InstanceLocation.ToString();
        var schema = SchemaAt(schemaDocument, node.SchemaLocation);
        var children = node.Details ?? [];
        var branches = children.Where(c => IsOneOfBranch(c.EvaluationPath.ToString())).ToList();
        if (node.Errors is { Count: > 0 })
        {
            foreach (var keyword in node.Errors.Keys)
            {
                var named = keyword.Length > 0 ? keyword : Last(evaluationPath);
                if (named == "oneOf" && branches.Count > 0)
                {
                    continue;
                }

                errors.Add(new SchemaError(named, instancePointer, evaluationPath, schema as JsonObject));
            }
        }

        if (branches.Count > 0 && branches.All(b => !b.IsValid))
        {
            pending.Push(Matching(branches, schemaDocument, Find(instance, instancePointer)));
        }

        for (var i = children.Count - 1; i >= 0; i--)
        {
            if (!children[i].IsValid && !branches.Contains(children[i]))
            {
                pending.Push(children[i]);
            }
        }
    }

    /// <summary>Of the failed branches of a <c>oneOf</c>, the one written for the value's JSON type; else the first that names no type.</summary>
    private static EvaluationResults Matching(IReadOnlyList<EvaluationResults> branches, JsonNode schemaDocument, JsonNode? value)
    {
        var kind = KindOf(value);
        var typed = branches
            .Where(b => SchemaAt(schemaDocument, b.SchemaLocation) is JsonObject declared && declared["type"] is { } type
                && Types(type).Any(t => Matches(t, kind, value)))
            .ToList();

        // Of two branches for a mapping, the one whose required keys the value has: an output that
        // takes a file of the configuration's own exports is told what is wrong with that form,
        // not that it lacks an export.
        if (typed.Count > 1 && value is JsonObject members)
        {
            // Of branches told apart by a fixed value — which check it is — the one the value names.
            foreach (var branch in typed)
            {
                if (SchemaAt(schemaDocument, branch.SchemaLocation)?["properties"] is JsonObject properties
                    && properties.Where(p => p.Value is JsonObject fixedTo && fixedTo["const"] is not null).ToList() is { Count: > 0 } consts
                    && consts.All(p => members.TryGetPropertyValue(p.Key, out var given) && JsonNode.DeepEquals(given, p.Value!["const"])))
                {
                    return branch;
                }
            }

            foreach (var branch in typed)
            {
                if (SchemaAt(schemaDocument, branch.SchemaLocation)?["required"] is JsonArray required
                    && required.Select(Text).OfType<string>().All(members.ContainsKey))
                {
                    return branch;
                }
            }
        }

        if (typed.Count > 0)
        {
            return typed[0];
        }

        return branches.FirstOrDefault(b => SchemaAt(schemaDocument, b.SchemaLocation) is not JsonObject declared || !declared.ContainsKey("type"))
            ?? branches[0];
    }

    private static bool IsOneOfBranch(string evaluationPath)
    {
        var parent = JsonPointers.Parent(evaluationPath);
        return Last(parent) == "oneOf" && int.TryParse(Last(evaluationPath), NumberStyles.None, CultureInfo.InvariantCulture, out _);
    }

    /// <summary>
    /// The schema object a result names. The location's fragment is a pointer into the schema; the
    /// library adds a segment of its own after an <c>items</c>, <c>additionalProperties</c> or
    /// <c>propertyNames</c>, so the walk keeps the deepest node it can reach.
    /// </summary>
    private static JsonNode? SchemaAt(JsonNode schemaDocument, Uri location)
    {
        var text = location.OriginalString;
        var hash = text.IndexOf('#', StringComparison.Ordinal);
        var fragment = hash < 0 ? "" : Uri.UnescapeDataString(text[(hash + 1)..]);
        JsonNode? node = schemaDocument;
        foreach (var segment in JsonPointers.Segments(fragment))
        {
            JsonNode? next = node switch
            {
                JsonObject members when members.TryGetPropertyValue(segment, out var member) => member,
                JsonArray items when int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < items.Count => items[index],
                _ => null,
            };
            if (next is null)
            {
                break;
            }

            node = next;
        }

        return node;
    }

    private static JsonNode? Find(JsonNode? document, string pointer)
    {
        var node = document;
        foreach (var segment in JsonPointers.Segments(pointer))
        {
            node = node switch
            {
                JsonObject members => members[segment],
                JsonArray items when int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < items.Count => items[index],
                _ => null,
            };
        }

        return node;
    }

    private static bool Replace(JsonNode document, string pointer, JsonNode value)
    {
        if (pointer.Length == 0 || Find(document, JsonPointers.Parent(pointer)) is not { } parent)
        {
            return false;
        }

        var last = JsonPointers.Last(pointer);
        switch (parent)
        {
            case JsonObject members when members.ContainsKey(last):
                members[last] = value;
                return true;
            case JsonArray items when int.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < items.Count:
                items[index] = value;
                return true;
            default:
                return false;
        }
    }

    /// <summary>The plain scalars under <paramref name="prefix"/>, by their pointer relative to it.</summary>
    private static Dictionary<string, string>? Rebased(IReadOnlyDictionary<string, string>? plain, string prefix) =>
        plain?.Where(p => p.Key.StartsWith(prefix + "/", StringComparison.Ordinal))
            .ToDictionary(p => p.Key[prefix.Length..], p => p.Value, StringComparer.Ordinal);

    /// <summary>Where in the file a pointer into the resolved definition came from: an input's value, or the file's own section.</summary>
    private static string FilePointer(string resolved, Dictionary<string, string> origins)
    {
        foreach (var (at, input) in origins.OrderByDescending(o => o.Key.Length))
        {
            if (Within(resolved, at))
            {
                // An output a shipped template's expansion made names the input element it came
                // from as a pointer; what lies under it has no counterpart in that element.
                return input.StartsWith('/')
                    ? "/inputs" + input
                    : JsonPointers.Append("/inputs", input) + resolved[at.Length..];
            }
        }

        return resolved;
    }

    private static bool Within(string pointer, string ancestor) =>
        pointer == ancestor || pointer.StartsWith(ancestor + "/", StringComparison.Ordinal);

    private static IReadOnlySet<string> LaterKeys(string parent)
    {
        var segments = JsonPointers.Segments(parent);
        return segments switch
        {
            ["targets", _] => LaterTargetKeys,
            ["targets", _, "outputs", _] => LaterOutputKeys,
            ["targets", _, "outputs", _, "publish"] => LaterPublishKeys,
            ["targets", _, "outputs", _, "export"] => LaterExportKeys,
            _ => new HashSet<string>(),
        };
    }

    /// <summary>A place in the file in words, from its pointer: "'scale' of target 1", "output 2 of target 1".</summary>
    private static string Describe(string pointer)
    {
        var segments = JsonPointers.Segments(pointer);
        if (segments.Count == 0)
        {
            return "the file";
        }

        var words = new List<string>();
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            var previous = i > 0 ? segments[i - 1] : null;
            var next = i + 1 < segments.Count ? segments[i + 1] : null;
            var isIndex = IsIndex(segment, out var index);

            // "targets" followed by an index reads as "target 1" alone; so does "outputs".
            if (!isIndex && segment is "targets" or "outputs" or "checks" or "steps" or "stages" or "scans" && next is not null && IsIndex(next, out _))
            {
                continue;
            }

            words.Add((previous, isIndex) switch
            {
                ("checks", true) => $"check {index + 1}",
                ("steps", true) => $"step {index + 1}",
                ("stages", true) => $"stage {index + 1}",
                ("scans", true) => $"scan {index + 1}",
                ("targets", true) => $"target {index + 1}",
                ("outputs", true) => $"output {index + 1}",
                (_, true) => $"item {index + 1}",
                _ when segment == "export" && previous is not null && IsIndex(previous, out _) => "the export",
                _ when segment == "inputs" && i == 0 => "the inputs",
                _ => $"'{PipelineFile.Quote(segment)}'",
            });
        }

        words.Reverse();
        return string.Join(" of ", words);
    }

    private static bool IsIndex(string segment, out int index) =>
        int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out index);

    private static bool IsReadVersion(JsonNode? version) =>
        PipelineFile.WholeNumber(version) is { } number && PipelineFile.Versions.Any(v => v == number);

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static string Expected(JsonNode? type) =>
        type is null ? "another type" : string.Join(" or ", Types(type).Select(t => t switch
        {
            "string" => "text",
            "integer" => "a whole number",
            "number" => "a number",
            "boolean" => "true or false",
            "array" => "a list",
            "object" => "a mapping of keys to values",
            "null" => "empty",
            _ => t,
        }));

    private static bool WantsText(JsonNode? type) => type is not null && Types(type).Contains("string");

    private static IReadOnlyList<string> Types(JsonNode type) =>
        type switch
        {
            JsonArray many => [.. many.Select(Text).OfType<string>()],
            _ => Text(type) is { } one ? [one] : [],
        };

    private static string KindOf(JsonNode? value) =>
        value switch
        {
            null => "null",
            JsonObject => "object",
            JsonArray => "array",
            JsonValue v => v.GetValueKind() switch
            {
                JsonValueKind.String => "string",
                JsonValueKind.Number => "number",
                JsonValueKind.True or JsonValueKind.False => "boolean",
                _ => "null",
            },
            _ => "null",
        };

    private static bool Matches(string type, string kind, JsonNode? value) =>
        type == kind
        || (type == "integer" && kind == "number" && PipelineFile.WholeNumber(value) is not null)
        || (type == "number" && kind == "number");

    private static string? Number(JsonNode? node) =>
        PipelineFile.WholeNumber(node) is { } number ? number.ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>A bound of a value, which may be a fraction where a length or a count never is.</summary>
    private static string? Bound(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<double>(out var number) ? number.ToString(CultureInfo.InvariantCulture) : null;

    private static string Last(string pointer) => JsonPointers.Last(pointer);

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>One failed keyword: where in the instance, where in the evaluation, and the schema object that holds the keyword.</summary>
    private sealed record SchemaError(string Keyword, string InstancePointer, string EvaluationPath, JsonObject? Schema);

    /// <summary>Problems as they are found, with positions from the file, answered in file order.</summary>
    private sealed class Problems(FilePositions positions)
    {
        private readonly List<PipelineProblem> found = [];

        public int Count => found.Count;

        public void AddAtValue(string code, string message, string pointer)
        {
            var at = positions.Nearest(pointer);
            Add(new PipelineProblem(code, message, at?.Line, at?.Column, pointer));
        }

        /// <summary>A problem with a mapping's member, at its key.</summary>
        public void AddAtKey(string code, string message, string pointer)
        {
            var exact = positions.Find(pointer);
            if (exact is { KeyLine: { } line, KeyColumn: { } column })
            {
                Add(new PipelineProblem(code, message, line, column, pointer));
                return;
            }

            AddAtValue(code, message, pointer);
        }

        public PipelineFileResult Result() =>
            new(null, [.. found
                .Select((p, i) => (Problem: p, Order: i))
                .OrderBy(p => p.Problem.Line ?? int.MaxValue)
                .ThenBy(p => p.Problem.Column ?? int.MaxValue)
                .ThenBy(p => p.Order)
                .Take(PipelineFile.MaxProblems)
                .Select(p => p.Problem)]);

        // Each failed keyword is reported once by the walk and each rule fires once per place, so no
        // problem is found twice and nothing here removes duplicates.
        private void Add(PipelineProblem problem) => found.Add(problem);
    }
}
