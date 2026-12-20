// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Json;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Planning;

/// <summary>A template version was asked to do what its state does not allow.</summary>
/// <param name="code">The stable code the refusal is answered with.</param>
public sealed class PipelineTemplateStateException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// The installation's templates as rows: read into the catalogue a definition is resolved against,
/// and written — and the one place that refuses to write a version that is no longer a draft.
/// </summary>
/// <remarks>
/// <para>
/// A published version never changes and is never deleted: SilexGIS cannot know which
/// repositories' files name it, and a build run again must resolve it to what it resolved to
/// before. Every write of a version's document, its publication and its deletion go through here,
/// and each asks the version's state first.
/// </para>
/// <para>
/// A definition is never trusted before it is validated, so the catalogue for one is made from
/// what its <c>extends</c> says only when that is a reference of the right form; anything else gives
/// the shipped templates, and the validation then refuses the document. A plan costs at most one
/// query for its template.
/// </para>
/// </remarks>
public sealed class PipelineTemplateStore(SilexGisDbContext db, IOptions<PipelineOptions> options)
{
    /// <summary>
    /// What this server allows a definition resolved against its catalogue: its most targets, and
    /// whether it places a map sheet by the survey's extent. Every path that saves or builds a
    /// definition checks it within these, so none can store what a build would refuse.
    /// </summary>
    public PipelineFileLimits Limits => PipelineFileLimits.ForServer(options.Value.EffectiveMaxTargets);

    public const string NotFoundCode = "pipeline_template.not_found";
    public const string NotDraftCode = "pipeline_template.not_draft";
    public const string IsDraftCode = "pipeline_template.is_draft";

    /// <summary>A link newly chose a retired version.</summary>
    public const string RetiredCode = "pipeline_template.retired";

    /// <summary>The answers about a link's template: <c>current</c>, <c>newer</c>, <c>retired</c>, <c>missing</c>.</summary>
    public const string Current = "current";
    public const string Newer = "newer";
    public const string Retired = "retired";
    public const string Missing = "missing";

    /// <summary>The catalogue <paramref name="root"/> is to be resolved against: the shipped templates, and the one row its <c>extends</c> names.</summary>
    public async Task<TemplateCatalogue> CatalogueForAsync(JsonObject root, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (root["extends"] is not JsonValue value || !value.TryGetValue<string>(out var reference)
            || !PipelineTemplates.TryParseReference(reference, out var name, out var version)
            || PipelineTemplates.NamespaceOf(name) != PipelineTemplates.LocalNamespace)
        {
            return TemplateCatalogue.BuiltInOnly;
        }

        var row = await db.PipelineTemplates.AsNoTracking()
            .Where(t => t.Name == name && t.Version == version && t.State != PipelineTemplateState.Draft)
            .FirstOrDefaultAsync(ct);
        return row is null ? TemplateCatalogue.BuiltInOnly : TemplateCatalogue.BuiltInOnly.With([ToTemplate(row)]);
    }

    /// <summary>The version of <paramref name="reference"/>, shipped or kept; null when there is none, or it is a draft.</summary>
    public async Task<PipelineTemplate?> ResolvableAsync(string reference, CancellationToken ct) =>
        (await CatalogueForAsync(new JsonObject { ["extends"] = reference }, ct)).Find(reference, PipelineDefinition.TherionProjectKind);

    /// <summary>A row as the template it is read into.</summary>
    public static PipelineTemplate ToTemplate(PipelineTemplateVersion row) =>
        new(row.Name, row.Version, row.Kind, row.Title, row.InputsSchema, row.Body, row.Description, row.Example, BuiltIn: false, row.State);

    /// <summary>The template check of a document as it would be stored under this name and version; nothing is written.</summary>
    public static IReadOnlyList<PipelineProblem> Check(string name, int version, JsonObject document) =>
        PipelineTemplateRules.Check(Shaped(document, name, version));

    /// <summary>
    /// A new draft of <paramref name="name"/> at <paramref name="version"/> from a template document;
    /// null, with the problems, when the document fails the template check and nothing is added.
    /// </summary>
    public (PipelineTemplateVersion? Row, IReadOnlyList<PipelineProblem> Problems) AddDraft(
        string name, int version, JsonObject document, string? copiedFrom, Guid createdBy)
    {
        var shaped = Shaped(document, name, version);
        var problems = PipelineTemplateRules.Check(shaped);
        if (problems.Count > 0)
        {
            return (null, problems);
        }

        var row = new PipelineTemplateVersion
        {
            Name = name,
            Version = version,
            Kind = shaped["kind"]!.GetValue<string>(),
            Title = shaped["title"]!.GetValue<string>(),
            ContentHash = "",
            CopiedFrom = copiedFrom,
            CreatedBy = createdBy,
        };
        Fill(row, shaped);
        db.PipelineTemplates.Add(row);
        return (row, []);
    }

    /// <summary>
    /// Rewrites a draft's document. Refused for any version that is not a draft — the guard that
    /// keeps a published version as it was published. Answers the template check's problems, in
    /// which case nothing is written.
    /// </summary>
    public IReadOnlyList<PipelineProblem> WriteDraft(PipelineTemplateVersion row, JsonObject document)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.State != PipelineTemplateState.Draft)
        {
            throw new PipelineTemplateStateException(NotDraftCode, "Only a draft is edited; a published version never changes. Make a new version instead.");
        }

        var shaped = Shaped(document, row.Name, row.Version);
        var problems = PipelineTemplateRules.Check(shaped);
        if (problems.Count == 0)
        {
            Fill(row, shaped);
        }

        return problems;
    }

    /// <summary>Publishes a draft: from now on it resolves, and is never written again.</summary>
    public static void Publish(PipelineTemplateVersion row, DateTimeOffset now)
    {
        if (row.State != PipelineTemplateState.Draft)
        {
            throw new PipelineTemplateStateException(NotDraftCode, "Only a draft is published.");
        }

        row.State = PipelineTemplateState.Published;
        row.PublishedAt = now;
    }

    /// <summary>Retires a published version, or brings a retired one back. Its document is untouched.</summary>
    public static void SetRetired(PipelineTemplateVersion row, bool retired, DateTimeOffset now)
    {
        if (row.State == PipelineTemplateState.Draft)
        {
            throw new PipelineTemplateStateException(IsDraftCode, "A draft is not retired; delete it, or publish it first.");
        }

        row.State = retired ? PipelineTemplateState.Retired : PipelineTemplateState.Published;
        row.RetiredAt = retired ? row.RetiredAt ?? now : null;
    }

    /// <summary>Deletes a draft. A version that was ever published is kept for good.</summary>
    public void Delete(PipelineTemplateVersion row)
    {
        if (row.State != PipelineTemplateState.Draft)
        {
            throw new PipelineTemplateStateException(NotDraftCode, "Only a draft is deleted; a published version may be named by a repository's file.");
        }

        db.PipelineTemplates.Remove(row);
    }

    /// <summary>
    /// What a link is told about the template it uses, by reference: <c>current</c>; <c>newer</c>
    /// when a later version of that name is published; <c>retired</c>; <c>missing</c> when the
    /// reference resolves to nothing, which the routes never let happen but a restored database could.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, string>> StatesAsync(
        SilexGisDbContext db, IEnumerable<string> references, CancellationToken ct)
    {
        var parsed = references.Distinct(StringComparer.Ordinal)
            .Select(r => (Reference: r, Ok: PipelineTemplates.TryParseReference(r, out var name, out var version), Name: name, Version: version))
            .ToList();
        var localNames = parsed.Where(p => p.Ok && PipelineTemplates.NamespaceOf(p.Name) == PipelineTemplates.LocalNamespace)
            .Select(p => p.Name).Distinct().ToList();
        var rows = localNames.Count == 0
            ? []
            : await db.PipelineTemplates.AsNoTracking()
                .Where(t => localNames.Contains(t.Name) && t.State != PipelineTemplateState.Draft)
                .Select(t => new { t.Name, t.Version, t.State })
                .ToListAsync(ct);
        var known = rows.Select(r => (r.Name, r.Version, r.State))
            .Concat(PipelineTemplates.BuiltIn.Select(t => (t.Name, t.Version, t.State)))
            .ToList();
        var states = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (reference, ok, name, version) in parsed)
        {
            var found = ok ? known.Where(k => k.Name == name && k.Version == version).Select(k => (PipelineTemplateState?)k.State).FirstOrDefault() : null;
            states[reference] = found switch
            {
                null => Missing,
                PipelineTemplateState.Retired => Retired,
                _ when known.Any(k => k.Name == name && k.Version > version && k.State == PipelineTemplateState.Published) => Newer,
                _ => Current,
            };
        }

        return states;
    }

    /// <summary>The canonical hash of what a version resolves by: its kind, its inputs schema and its body.</summary>
    public static string ContentHash(string kind, string inputsSchema, string body) =>
        CanonicalJson.Hash(new JsonObject
        {
            ["kind"] = kind,
            ["inputs"] = JsonNode.Parse(inputsSchema),
            ["body"] = JsonNode.Parse(body),
        }.ToJsonString());

    /// <summary>The document with the name and version the row has, whatever the document said; the schema and the kind filled when it gave none.</summary>
    private static JsonObject Shaped(JsonObject document, string name, int version)
    {
        var shaped = document.DeepClone().AsObject();
        shaped.TryAdd("schema", PipelineTemplates.DocumentSchema);
        shaped.TryAdd("kind", PipelineDefinition.TherionProjectKind);
        shaped["name"] = name;
        shaped["version"] = version;
        return shaped;
    }

    private static void Fill(PipelineTemplateVersion row, JsonObject document)
    {
        row.Kind = document["kind"]!.GetValue<string>();
        row.Title = document["title"]!.GetValue<string>();
        row.Description = document["description"] is JsonValue d && d.TryGetValue<string>(out var text) ? text : null;
        row.InputsSchema = AsWritten(document["inputs"]!);
        row.Body = AsWritten(document["body"]!);
        row.Example = AsWritten(document["example"]!);
        row.ContentHash = ContentHash(row.Kind, row.InputsSchema, row.Body);
    }

    /// <summary>
    /// The value in the order the author wrote it, without whitespace. Not the canonical form, which
    /// sorts keys: an inputs schema's properties are asked in the order they were written. Two
    /// versions are compared by <see cref="ContentHash"/>, which canonicalises.
    /// </summary>
    private static string AsWritten(JsonNode node) => node.ToJsonString();
}
