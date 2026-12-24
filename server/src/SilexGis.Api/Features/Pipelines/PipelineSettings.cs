// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;
using SilexGis.Api.Common;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Json;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Planning;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// A link's settings as a save sends them — a document from a form, or the text of a pipeline
/// file — read, checked by the pipeline file's own validation, and made into what is stored.
/// </summary>
/// <remarks>
/// <para>
/// Both ways end in one document of the file's schema and go through the validator a
/// repository's file goes through, with the same templates; the text is read exactly as a build
/// reads the file, with all its refusals and caps. So neither way of saving can store what the other
/// could not, and what a build will make of the settings is known when they are saved.
/// </para>
/// <para>
/// A link takes its sections from a template only when its document names one and gives no section
/// of its own: a section given replaces the template's whole, so a document with both takes nothing
/// from its template. Only then is the template recorded on the link, counted as used, and told
/// about. A retired version may stay where it is used; choosing one anew is refused.
/// </para>
/// </remarks>
internal static class PipelineSettings
{
    /// <summary>
    /// The settings as stored: the canonical document, the template it takes its sections from, and
    /// the definition they make together — which outside addresses it names among the rest.
    /// </summary>
    internal sealed record Settled(string Document, string? Template, PipelineFileDefinition Definition);

    public static async Task<(Settled? Value, ProblemHttpResult? Problem)> ReadAsync(
        PipelineProjectRequest request, string? storedTemplate, PipelineTemplateStore templates, CancellationToken ct)
    {
        JsonObject root;
        FilePositions? positions = null;
        IReadOnlyDictionary<string, string>? plain = null;
        if (request.DefinitionText is { } text)
        {
            var read = PipelineYamlReader.Read(Encoding.UTF8.GetBytes(text));
            if (read.Problem is { } refused)
            {
                return (null, Invalid([refused]));
            }

            root = read.Root!;
            positions = read.Positions;
            plain = read.PlainScalars;
        }
        else
        {
            root = JsonNode.Parse(request.Definition!.Value.GetRawText())!.AsObject();
        }

        var catalogue = await templates.CatalogueForAsync(root, ct);
        var result = PipelineFileValidator.Validate(root, positions, plain, catalogue, templates.Limits);
        if (result.Definition is null || result.Document is not { } document)
        {
            return (null, Invalid(result.Problems));
        }

        var template = TemplateOf(document);
        if (template is not null && !string.Equals(template, storedTemplate, StringComparison.Ordinal)
            && catalogue.Find(template, PipelineDefinition.TherionProjectKind)?.State == PipelineTemplateState.Retired)
        {
            return (null, ApiProblems.UnprocessableContent(
                PipelineTemplateStore.RetiredCode, "That version of the template is retired; choose a version that is offered."));
        }

        using var parsed = JsonDocument.Parse(document.ToJsonString());
        return (new Settled(Encoding.UTF8.GetString(CanonicalJson.Bytes(parsed.RootElement)), template, result.Definition), null);
    }

    /// <summary>The template a stored document takes its sections from: the one it names, when it gives none of its own.</summary>
    public static string? TemplateOf(JsonObject document) =>
        !document.ContainsKey("targets") && document["extends"] is JsonValue extends && extends.TryGetValue<string>(out var reference)
            ? reference
            : null;

    /// <summary>
    /// Whether the settings compile every commit: the template's input when they take a template's
    /// sections, else any of their own targets set so.
    /// </summary>
    public static bool EveryCommit(JsonObject? document) =>
        document is not null
        && (TemplateOf(document) is not null
            ? document["inputs"] is JsonObject inputs && IsTrue(inputs["everyCommit"])
            : document["targets"] is JsonArray targets && targets.Any(t => t is JsonObject target && IsTrue(target["everyCommit"])));

    private static bool IsTrue(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    /// <summary>The settings do not validate: 422, with every problem where the client can show it.</summary>
    public static ProblemHttpResult Invalid(IEnumerable<PipelineProblem> problems) =>
        Problems(PipelineDefinition.InvalidCode, "The settings are not a definition this server can build; the problems say where.", problems);

    /// <summary>A 422 carrying a list of problems, each with its code, sentence, pointer and — for text — line and column.</summary>
    public static ProblemHttpResult Problems(string code, string detail, IEnumerable<PipelineProblem> problems) =>
        TypedResults.Problem(
            detail: detail,
            statusCode: StatusCodes.Status422UnprocessableEntity,
            extensions: new Dictionary<string, object?>
            {
                ["code"] = code,
                ["problems"] = problems.Take(PipelineFile.MaxProblems)
                    .Select(p => new { code = p.Code, message = p.Message, line = p.Line, column = p.Column, pointer = p.Pointer })
                    .ToList(),
            });
}
