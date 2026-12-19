// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Pipelines;

/// <summary>What checking a definition gave: the resolved definition, or why there is none.</summary>
/// <param name="Definition">The definition; null when there are problems.</param>
/// <param name="Problems">What is wrong, in the order found; empty when nothing is.</param>
/// <param name="Document">
/// The document as it was validated, when the whole of it was: every plain scalar the schema wanted
/// as text put back as text. Null when there are problems, and from the rules alone.
/// </param>
public sealed record PipelineFileResult(
    PipelineFileDefinition? Definition, IReadOnlyList<PipelineProblem> Problems, JsonObject? Document = null);

/// <summary>
/// The checks a schema cannot make, on a definition already valid against its schema and with its
/// template resolved: ids unique and free of control characters, every path inside the repository
/// and in normal form, every export one the catalogue has, and no export asked for twice in a
/// target.
/// </summary>
/// <remarks>
/// <para>
/// Problems carry the pointer into the resolved definition; the caller, which knows where each
/// resolved value came from in the file, adds lines and columns.
/// </para>
/// <para>
/// An id holding a control character is refused here whatever the schema's patterns say, so the
/// refusal of <c>"main\n"</c> does not rest on how one regular-expression dialect reads <c>$</c>.
/// A target's outputs are kept in the catalogue's order, the order Therion is asked for them in, so
/// two files listing the same outputs differently make one definition and one hash.
/// </para>
/// </remarks>
public static class PipelineFileRules
{
    public static PipelineFileResult Check(JsonObject resolved, string? template)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        var problems = new List<PipelineProblem>();
        var targets = new List<PipelineTarget>();
        if (resolved["targets"] is not JsonArray targetNodes || targetNodes.Count == 0)
        {
            return new PipelineFileResult(null, [new PipelineProblem(PipelineFile.Schema, "The definition names nothing to build.", Pointer: "/targets")]);
        }

        var targetIds = new HashSet<string>(StringComparer.Ordinal);
        for (var t = 0; t < targetNodes.Count; t++)
        {
            var at = JsonPointers.Append("/targets", t);
            if (targetNodes[t] is not JsonObject target
                || Text(target["id"]) is not { } id
                || Text(target["thconfig"]) is not { } thconfigText)
            {
                problems.Add(new PipelineProblem(PipelineFile.Schema, $"Target {t + 1} lacks an id or a Therion configuration.", Pointer: at));
                continue;
            }

            if (HasControl(id))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.Schema, $"The id of target {t + 1} holds a control character.", Pointer: JsonPointers.Append(at, "id")));
                continue;
            }

            if (!targetIds.Add(id))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.IdDuplicate, $"Two targets have the id '{PipelineFile.Quote(id)}'.", Pointer: JsonPointers.Append(at, "id")));
            }

            var thconfig = PipelineDefinition.RelativePath(thconfigText);
            if (thconfig is null)
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.PathRefused,
                    $"The Therion configuration of target '{PipelineFile.Quote(id)}' is not a relative path inside the repository.",
                    Pointer: JsonPointers.Append(at, "thconfig")));
            }

            int? scale = null;
            if (target["scale"] is { } scaleNode)
            {
                if (PipelineFile.WholeNumber(scaleNode) is { } whole and >= PipelineDefinition.MinScale and <= PipelineDefinition.MaxScale)
                {
                    scale = (int)whole;
                }
                else
                {
                    problems.Add(new PipelineProblem(
                        PipelineFile.Schema,
                        $"The scale of target '{PipelineFile.Quote(id)}' is not a whole number from {PipelineDefinition.MinScale} to {PipelineDefinition.MaxScale}.",
                        Pointer: JsonPointers.Append(at, "scale")));
                }
            }

            var outputs = Outputs(target["outputs"], id, JsonPointers.Append(at, "outputs"), problems);
            var everyCommit = false;
            if (target["everyCommit"] is { } everyNode)
            {
                if (everyNode is JsonValue value && value.TryGetValue<bool>(out var every))
                {
                    everyCommit = every;
                }
                else
                {
                    problems.Add(new PipelineProblem(
                        PipelineFile.Schema,
                        $"Whether target '{PipelineFile.Quote(id)}' compiles every commit is not true or false.",
                        Pointer: JsonPointers.Append(at, "everyCommit")));
                }
            }

            if (thconfig is not null)
            {
                targets.Add(new PipelineTarget(id, thconfig, scale, outputs) { EveryCommit = everyCommit });
            }
        }

        return problems.Count > 0
            ? new PipelineFileResult(null, problems)
            : new PipelineFileResult(new PipelineFileDefinition(PipelineDefinition.CurrentVersion, PipelineDefinition.TherionProjectKind, template, targets), []);
    }

    private static List<PipelineOutput>? Outputs(JsonNode? node, string targetId, string at, List<PipelineProblem> problems)
    {
        if (node is null)
        {
            return null;
        }

        if (node is not JsonArray items)
        {
            problems.Add(new PipelineProblem(PipelineFile.Schema, $"The outputs of target '{PipelineFile.Quote(targetId)}' are not a list.", Pointer: at));
            return null;
        }

        var outputs = new List<PipelineOutput>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var exports = new HashSet<string>(StringComparer.Ordinal);
        for (var o = 0; o < items.Count; o++)
        {
            var itemAt = JsonPointers.Append(at, o);
            string? id;
            string? export;
            if (Text(items[o]) is { } shortName)
            {
                id = shortName;
                export = SurveyOutputs.Catalogue.Contains(shortName, StringComparer.Ordinal) ? shortName : null;
                if (export is null)
                {
                    problems.Add(new PipelineProblem(
                        PipelineFile.ExportUnknown,
                        $"Output {o + 1} of target '{PipelineFile.Quote(targetId)}' is not an export this server makes.",
                        Pointer: itemAt));
                    continue;
                }
            }
            else if (items[o] is JsonObject described && Text(described["id"]) is { } describedId)
            {
                if (HasControl(describedId))
                {
                    problems.Add(new PipelineProblem(
                        PipelineFile.Schema,
                        $"The id of output {o + 1} of target '{PipelineFile.Quote(targetId)}' holds a control character.",
                        Pointer: JsonPointers.Append(itemAt, "id")));
                    continue;
                }

                id = describedId;
                var spec = described["export"] as JsonObject;
                export = PipelineFile.ExportName(Text(spec?["type"]), Text(spec?["format"]), Text(spec?["projection"]));
                if (export is null)
                {
                    problems.Add(new PipelineProblem(
                        PipelineFile.ExportUnknown,
                        $"Output '{PipelineFile.Quote(id)}' of target '{PipelineFile.Quote(targetId)}' asks for an export this server does not make.",
                        Pointer: JsonPointers.Append(itemAt, "export")));
                    continue;
                }
            }
            else
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.Schema, $"Output {o + 1} of target '{PipelineFile.Quote(targetId)}' is neither an export's name nor an output with an id.", Pointer: itemAt));
                continue;
            }

            if (!exports.Add(export))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.ExportDuplicate,
                    $"Target '{PipelineFile.Quote(targetId)}' asks for the export '{export}' twice; Therion would write one file twice.",
                    Pointer: itemAt));
                continue;
            }

            if (!ids.Add(id))
            {
                problems.Add(new PipelineProblem(
                    PipelineFile.IdDuplicate,
                    $"Target '{PipelineFile.Quote(targetId)}' has two outputs with the id '{PipelineFile.Quote(id)}'.",
                    Pointer: itemAt));
                continue;
            }

            outputs.Add(new PipelineOutput(id, export));
        }

        return [.. outputs.OrderBy(output => CatalogueIndex(output.Export))];
    }

    private static int CatalogueIndex(string export)
    {
        for (var i = 0; i < SurveyOutputs.Catalogue.Count; i++)
        {
            if (string.Equals(SurveyOutputs.Catalogue[i], export, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return int.MaxValue;
    }

    private static bool HasControl(string text) => text.Any(char.IsControl);

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
