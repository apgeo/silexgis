// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Infrastructure.Pipelines.Planning;

/// <summary>What checking a pipeline definition without building it tells.</summary>
/// <param name="Valid">Whether a build would accept it.</param>
/// <param name="Problems">Why not, in file order; empty when it is valid.</param>
/// <param name="Template">The template it resolved through, as name@version; null when it is invalid or names none.</param>
/// <param name="TemplateState">That template's state.</param>
/// <param name="Targets">What it builds, resolved; empty when it is invalid.</param>
/// <param name="Warnings">What is worth knowing about a valid definition; never a reason to refuse it.</param>
public sealed record PipelineCheck(
    bool Valid,
    IReadOnlyList<PipelineProblem> Problems,
    string? Template,
    PipelineTemplateState? TemplateState,
    IReadOnlyList<PipelineTarget> Targets,
    IReadOnlyList<PipelineProblem> Warnings)
{
    /// <summary>The definition itself, resolved; null when it is invalid.</summary>
    public PipelineFileDefinition? Definition { get; init; }
}

/// <summary>
/// A definition checked as a build would check it, and what that tells somebody who has not built
/// it yet: the validation route answers it, and so does the command-line checker, from this one
/// place.
/// </summary>
/// <remarks>
/// The answer repeats the definition it was given, resolved — its template, its targets — and
/// nothing else; problem sentences are the validator's, which quote at most a key or an id.
/// </remarks>
public static class PipelineFileCheck
{
    /// <summary>The definition extends a retired version: it still builds, and is no longer offered.</summary>
    public const string TemplateRetiredCode = "pipeline.template_retired";

    /// <summary>The definition extends an installation's own template, which other installations do not have.</summary>
    public const string TemplateLocalCode = "pipeline.template_local";

    /// <summary>Checks <paramref name="root"/> against <paramref name="catalogue"/>, with the widest limits a server may set.</summary>
    public static PipelineCheck Check(
        JsonObject root, FilePositions? positions, IReadOnlyDictionary<string, string>? plain, TemplateCatalogue catalogue) =>
        Check(root, positions, plain, catalogue, PipelineFileLimits.Widest);

    /// <summary>Checks <paramref name="root"/> against <paramref name="catalogue"/>, within a server's <paramref name="limits"/>.</summary>
    public static PipelineCheck Check(
        JsonObject root, FilePositions? positions, IReadOnlyDictionary<string, string>? plain, TemplateCatalogue catalogue, PipelineFileLimits limits)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(limits);
        var result = PipelineFileValidator.Validate(root, positions, plain, catalogue, limits);
        if (result.Definition is not { } definition)
        {
            return Refused(result.Problems);
        }

        var template = definition.Template is { } reference ? catalogue.Find(reference, definition.Kind) : null;
        var warnings = new List<PipelineProblem>();
        if (template is not null)
        {
            var at = positions?.Find("/extends");
            if (template.State == PipelineTemplateState.Retired)
            {
                warnings.Add(new PipelineProblem(
                    TemplateRetiredCode,
                    $"The template {template.Reference} is retired: it still builds where it is named, and is no longer offered.",
                    at?.Line,
                    at?.Column,
                    "/extends"));
            }

            if (!template.BuiltIn && PipelineTemplates.NamespaceOf(template.Name) == PipelineTemplates.LocalNamespace)
            {
                warnings.Add(new PipelineProblem(
                    TemplateLocalCode,
                    $"The template {template.Reference} is an installation's own: only installations that have this template build this file.",
                    at?.Line,
                    at?.Column,
                    "/extends"));
            }
        }

        return new PipelineCheck(true, [], definition.Template, template?.State, definition.Targets, warnings) { Definition = definition };
    }

    /// <summary>A definition refused, for <paramref name="problems"/>.</summary>
    public static PipelineCheck Refused(IReadOnlyList<PipelineProblem> problems) => new(false, problems, null, null, [], []);

    /// <summary>A definition refused, for one problem.</summary>
    public static PipelineCheck Refused(PipelineProblem problem) => Refused([problem]);

    /// <summary>A template's state as the answers name it: <c>draft</c>, <c>published</c>, <c>retired</c>.</summary>
    public static string? StateName(PipelineTemplateState? state) => state switch
    {
        PipelineTemplateState.Draft => "draft",
        PipelineTemplateState.Published => "published",
        PipelineTemplateState.Retired => "retired",
        _ => null,
    };
}
