// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Pipelines;

/// <summary>
/// The templates a definition may name: the ones shipped with SilexGIS, and those of this
/// installation's that the caller has loaded. A lookup only — it evaluates nothing.
/// </summary>
/// <remarks>
/// A draft is never found: it resolves for nobody until it is published, so a definition cannot
/// come to depend on something its author may still change. A retired version is found: retiring
/// hides a version from whoever chooses a template, and never breaks a link or a repository's file
/// that already names it. Only the shipped namespace holds built-ins and only the installation's
/// namespace holds rows, so a row can never stand in for a shipped template of the same name.
/// </remarks>
public sealed class TemplateCatalogue
{
    private readonly IReadOnlyList<PipelineTemplate> templates;

    private TemplateCatalogue(IReadOnlyList<PipelineTemplate> templates) => this.templates = templates;

    /// <summary>The templates shipped with SilexGIS, and nothing else.</summary>
    public static TemplateCatalogue BuiltInOnly { get; } = new(PipelineTemplates.BuiltIn);

    /// <summary>This catalogue with the installation's templates of <paramref name="more"/> added; any other is ignored.</summary>
    public TemplateCatalogue With(IEnumerable<PipelineTemplate> more)
    {
        ArgumentNullException.ThrowIfNull(more);
        var added = more.Where(t => !t.BuiltIn
            && string.Equals(PipelineTemplates.NamespaceOf(t.Name), PipelineTemplates.LocalNamespace, StringComparison.Ordinal));
        return new TemplateCatalogue([.. templates, .. added]);
    }

    /// <summary>The template of <paramref name="reference"/> for a project of <paramref name="kind"/>: published or retired, of that kind; never a draft. Null: unknown.</summary>
    public PipelineTemplate? Find(string reference, string kind) =>
        templates.FirstOrDefault(t => t.State != PipelineTemplateState.Draft
            && string.Equals(t.Reference, reference, StringComparison.Ordinal)
            && string.Equals(t.Kind, kind, StringComparison.Ordinal));
}
