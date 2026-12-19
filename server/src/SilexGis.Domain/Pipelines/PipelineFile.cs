// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SilexGis.Domain.Json;

namespace SilexGis.Domain.Pipelines;

/// <summary>One output of a target: the id it is known by, and the export of the catalogue it is.</summary>
/// <param name="Id">The output's id: the one the file gave it, else its catalogue name.</param>
/// <param name="Export">A catalogue name (<see cref="Surveys.SurveyOutputs.Catalogue"/>).</param>
public sealed record PipelineOutput(string Id, string Export);

/// <summary>One target of a resolved definition: one Therion configuration and what is taken from it.</summary>
/// <param name="Id">The target's id.</param>
/// <param name="Thconfig">The Therion configuration, relative to the repository's root, in normal form.</param>
/// <param name="Scale">The drawings' scale as 1 to this; null for the installation's default.</param>
/// <param name="Outputs">What Therion is asked to export; null for the installation's defaults.</param>
public sealed record PipelineTarget(string Id, string Thconfig, int? Scale, IReadOnlyList<PipelineOutput>? Outputs)
{
    /// <summary>
    /// Whether every commit is compiled and made a version, even one that changes nothing the
    /// build reads: for a repository whose files a program outside Therion changes. Left out of the
    /// definition's hash while false, so a definition that does not ask keeps the hash it had.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool EveryCommit { get; init; }

    /// <summary>The target as the planner takes it.</summary>
    public PlannerTarget ToPlannerTarget() => new(
        Id,
        Thconfig,
        Scale,
        Outputs?.Select(o => o.Export).ToList(),
        Outputs?.ToDictionary(o => o.Export, o => o.Id, StringComparer.Ordinal),
        EveryCommit);
}

/// <summary>
/// A definition resolved: its template's body with the inputs put in and the file's own sections
/// laid over it, every path in normal form and every export a catalogue name. A run is planned from
/// this and nothing else, whichever source it came from.
/// </summary>
/// <param name="Version">The format's version.</param>
/// <param name="Kind">The kind of project.</param>
/// <param name="Template">The template it was resolved through, as name@version; null for none.</param>
/// <param name="Targets">What to build.</param>
public sealed record PipelineFileDefinition(int Version, string Kind, string? Template, IReadOnlyList<PipelineTarget> Targets)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The run's definition hash: the canonical JSON hash of the resolved definition, before the
    /// installation's defaults are put in. The layout, comments and key order of a file do not
    /// change it; any value, and a template's body, do.
    /// </summary>
    public string Hash() => CanonicalJson.Hash(JsonSerializer.SerializeToElement(this, Json));
}

/// <summary>Where a node of a pipeline file starts, counted from 1: its value, and its key when it is a mapping's member.</summary>
public sealed record FilePosition(int Line, int Column, int? KeyLine = null, int? KeyColumn = null);

/// <summary>The position of every node of a pipeline file, by its JSON pointer.</summary>
public sealed class FilePositions
{
    private readonly Dictionary<string, FilePosition> byPointer = new(StringComparer.Ordinal);

    public int Count => byPointer.Count;

    public void Set(string pointer, FilePosition position) => byPointer[pointer] = position;

    public FilePosition? Find(string pointer) => byPointer.GetValueOrDefault(pointer);

    /// <summary>The position of the node at <paramref name="pointer"/>, or of the nearest node above it the file has.</summary>
    public FilePosition? Nearest(string pointer)
    {
        var at = pointer;
        while (true)
        {
            if (byPointer.TryGetValue(at, out var found))
            {
                return found;
            }

            if (at.Length == 0)
            {
                return null;
            }

            at = JsonPointers.Parent(at);
        }
    }
}

/// <summary>JSON pointers (RFC 6901), as far as the pipeline file needs them.</summary>
public static class JsonPointers
{
    public static string Append(string pointer, string segment) =>
        pointer + "/" + segment.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

    public static string Append(string pointer, int index) => pointer + "/" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The pointer's segments, unescaped.</summary>
    public static IReadOnlyList<string> Segments(string pointer) =>
        pointer.Length == 0
            ? []
            : pointer[1..].Split('/').Select(s => s.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)).ToList();

    public static string Parent(string pointer)
    {
        var slash = pointer.LastIndexOf('/');
        return slash <= 0 ? "" : pointer[..slash];
    }

    /// <summary>The last segment, unescaped; empty for the root.</summary>
    public static string Last(string pointer) => Segments(pointer) is { Count: > 0 } segments ? segments[^1] : "";
}

/// <summary>
/// The pipeline file, version 1: its codes, and the table from an <c>export</c> to the catalogue.
/// </summary>
/// <remarks>
/// The file can ask only for what the catalogue has; it cannot write a Therion <c>export</c>
/// command of its own. Every combination outside the table is refused rather than guessed at.
/// </remarks>
public static class PipelineFile
{
    public const string FileName = PipelineDefinition.FileName;

    /// <summary>
    /// The largest pipeline file read, in bytes: the fetch stores no larger one and the reader reads
    /// no larger one, so a file between two different caps can never be taken for a store failure.
    /// </summary>
    public const int MaxBytes = 262_144;

    /// <summary>The versions of the file this installation reads.</summary>
    public static readonly IReadOnlyList<int> Versions = [1];

    public const string NotRegular = "pipeline.file_not_regular";
    public const string TooLarge = "pipeline.file_too_large";
    public const string Encoding = "pipeline.file_encoding";
    public const string Syntax = "pipeline.file_syntax";
    public const string MultipleDocuments = "pipeline.file_multiple_documents";
    public const string Directive = "pipeline.file_directive";
    public const string NotAMapping = "pipeline.file_not_a_mapping";
    public const string Anchor = "pipeline.file_anchor";
    public const string Alias = "pipeline.file_alias";
    public const string Tag = "pipeline.file_tag";
    public const string MergeKey = "pipeline.file_merge_key";
    public const string DuplicateKey = "pipeline.file_duplicate_key";
    public const string ComplexKey = "pipeline.file_complex_key";
    public const string TooDeep = "pipeline.file_too_deep";
    public const string ScalarTooLong = "pipeline.file_scalar_too_long";
    public const string NumberRange = "pipeline.file_number_range";
    public const string Schema = "pipeline.file_schema";
    public const string VersionUnsupported = "pipeline.file_version_unsupported";
    public const string KindUnsupported = "pipeline.file_kind_unsupported";
    public const string FeatureUnsupported = "pipeline.file_feature_unsupported";
    public const string PathRefused = "pipeline.file_path";
    public const string IdDuplicate = "pipeline.file_id_duplicate";
    public const string ExportUnknown = "pipeline.file_export_unknown";
    public const string ExportDuplicate = "pipeline.file_export_duplicate";
    public const string InputsWithoutTemplate = "pipeline.file_inputs_without_template";
    public const string TemplateUnknown = "pipeline.template_unknown";
    public const string TemplateInputsInvalid = "pipeline.template_inputs_invalid";

    /// <summary>The most problems one definition is answered with.</summary>
    public const int MaxProblems = 50;

    /// <summary>The longest a key or an id is quoted in a problem's sentence.</summary>
    public const int MaxQuoted = 40;

    /// <summary>
    /// The catalogue name of an export, or null when the combination is not one SilexGIS makes (a
    /// map without a projection, a model with one, a map in a model's format).
    /// </summary>
    public static string? ExportName(string? type, string? format, string? projection) =>
        (type, format, projection) switch
        {
            ("model", "loch", null) => "lox",
            ("model", "survex", null) => "3d",
            ("model", "kml", null) => "kml",
            ("model", "dxf", null) => "dxf",
            ("model", "esri", null) => "shp",
            ("map", "pdf", "plan") => "plan-pdf",
            ("map", "pdf", "extended") => "extended-pdf",
            ("map", "svg", "plan") => "plan-svg",
            ("map", "svg", "extended") => "extended-svg",
            ("database", "sql", null) => "sql",
            ("database", "csv", null) => "csv",
            ("survey-list", "html", null) => "survey-list-html",
            ("continuation-list", "html", null) => "continuation-list-html",
            _ => null,
        };

    /// <summary>The value as a whole number, however the node holds it; null when it is not one.</summary>
    public static long? WholeNumber(JsonNode? node)
    {
        if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.Number)
        {
            return null;
        }

        using var document = JsonDocument.Parse(value.ToJsonString());
        return document.RootElement.TryGetInt64(out var whole) ? whole : null;
    }

    /// <summary>
    /// A key or an id as a problem's sentence may quote it: clipped, and with anything that is not a
    /// printable character replaced, so a sentence never carries more of somebody's file than a name.
    /// </summary>
    /// <remarks>
    /// Replaced: controls, format characters (the bidirectional overrides and isolates, zero-width
    /// characters, a byte-order mark), surrogates, private-use and unassigned characters, and the
    /// line and paragraph separators — anything that could reorder, hide or break the sentence it is
    /// quoted in when that is shown.
    /// </remarks>
    public static string Quote(string text)
    {
        var builder = new StringBuilder(Math.Min(text.Length, MaxQuoted) + 1);
        foreach (var c in text.Take(MaxQuoted))
        {
            builder.Append(Printable(c) ? c : '?');
        }

        if (text.Length > MaxQuoted)
        {
            builder.Append('…');
        }

        return builder.ToString();
    }

    private static bool Printable(char c) =>
        char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate
            or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator);
}
