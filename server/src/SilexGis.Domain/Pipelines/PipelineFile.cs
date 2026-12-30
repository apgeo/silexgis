// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SilexGis.Domain.Json;

namespace SilexGis.Domain.Pipelines;

/// <summary>
/// One output of a target: the id it is known by, and either the export of the catalogue it is or
/// the file of the configuration's own exports it takes; and what publishing it does, when the
/// file says.
/// </summary>
/// <param name="Id">The output's id: the one the file gave it, else its catalogue name.</param>
/// <param name="Export">A catalogue name (<see cref="Surveys.SurveyOutputs.Catalogue"/>); null for a taken file.</param>
/// <remarks>
/// Each member added after the first form of the file is left out of the definition's hash while it
/// has its default, so a definition that uses none of them keeps the hash it had.
/// </remarks>
public sealed record PipelineOutput(
    string Id,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Export)
{
    /// <summary>
    /// The file the configuration's own exports write that this output takes, relative to the
    /// repository's root, in normal form; null for an export of the catalogue.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? FromThconfig { get; init; }

    /// <summary>What publishing the output does, as the file says it; null when the file does not say.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PipelineOutputPublish? Publish { get; init; }

    /// <summary>Whether the output is a file of the configuration's own exports rather than an export of the catalogue.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Taken => FromThconfig is not null;
}

/// <summary>What publishing one output does, as the file says it: the <c>publish</c> of an output.</summary>
/// <param name="To">Where it goes: <c>none</c>, <c>survey-model</c>, <c>document</c>, <c>vector-layer</c> or <c>data</c>.</param>
/// <param name="Title">The name of what is made; null for the one made from the link's name and the output's.</param>
/// <param name="Current">For a model: whether it asks for the cave's current mark; null when the file does not say.</param>
/// <param name="Overlay">For a plan in PDF: how it is also laid on the map as a sheet; null for not.</param>
public sealed record PipelineOutputPublish(
    string To,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Title = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    bool? Current = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    PipelineOverlay? Overlay = null)
{
    /// <summary>
    /// For an output read as data: which kinds of what the survey says are read for people to bind;
    /// null when the file does not say, which reads all four. Left out of the definition's hash while
    /// null.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PipelineDataBind? Bind { get; init; }
}

/// <summary>
/// What is read from a survey published as data, by kind: <c>review</c> reads it for people to bind,
/// <c>off</c> does not read it. Each kind the file leaves out is <c>review</c>.
/// </summary>
public sealed record PipelineDataBind(
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Persons = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Sessions = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Entrances = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Leads = null)
{
    public const string Review = "review";

    public const string Off = "off";

    /// <summary>Every kind read.</summary>
    public static PipelineDataBind All { get; } = new(Review, Review, Review, Review);

    /// <summary>Each kind the file left out filled in as read.</summary>
    public PipelineDataBind Resolved() => new(Persons ?? Review, Sessions ?? Review, Entrances ?? Review, Leads ?? Review);

    /// <summary>The kinds read, by their names in the file: persons, sessions, entrances, leads.</summary>
    public IReadOnlyList<string> Kinds()
    {
        var resolved = Resolved();
        return
        [
            .. new (string Kind, string? Value)[]
            {
                ("persons", resolved.Persons), ("sessions", resolved.Sessions), ("entrances", resolved.Entrances), ("leads", resolved.Leads),
            }.Where(k => k.Value == Review).Select(k => k.Kind),
        ];
    }
}

/// <summary>A plan also laid on the map: as a map sheet, placed by hand or by the survey's bounding box.</summary>
/// <param name="Kind">What it becomes: <c>map-sheet</c>.</param>
/// <param name="Placement"><c>manual</c> or <c>bbox</c>; null when the file does not say, which is by hand.</param>
public sealed record PipelineOverlay(
    string Kind,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Placement = null);

/// <summary>Whether publishing writes the survey's length and depth into the cave's record: <c>keep</c> or <c>update</c> each.</summary>
public sealed record PipelineCaveRecord(
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Length = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Depth = null)
{
    public const string Keep = "keep";

    public const string Update = "update";
}

/// <summary>One target of a resolved definition: one Therion configuration and what is taken from it.</summary>
/// <param name="Id">The target's id.</param>
/// <param name="Thconfig">The Therion configuration, relative to the repository's root, in normal form.</param>
/// <param name="Scale">The drawings' scale as 1 to this; null for the installation's default.</param>
/// <param name="Outputs">What Therion is asked to export, and what is taken of its own exports; null for the installation's defaults.</param>
public sealed record PipelineTarget(string Id, string Thconfig, int? Scale, IReadOnlyList<PipelineOutput>? Outputs)
{
    /// <summary>
    /// Whether every commit is compiled and made a version, even one that changes nothing the
    /// build reads: for a repository whose files a program outside Therion changes. Left out of the
    /// definition's hash while false, so a definition that does not ask keeps the hash it had.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool EveryCommit { get; init; }

    /// <summary>
    /// Whether the configuration's own <c>export</c> commands are kept rather than turned into
    /// comments. Left out of the definition's hash while false.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool OwnExports { get; init; }

    /// <summary>Whether publishing writes the survey's figures into the cave's record; null when the file does not say, which keeps both.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PipelineCaveRecord? CaveRecord { get; init; }

    /// <summary>The target as the planner takes it.</summary>
    public PlannerTarget ToPlannerTarget() => new(
        Id,
        Thconfig,
        Scale,
        Outputs?.Where(o => o.Export is not null).Select(o => o.Export!).ToList(),
        Outputs?.Where(o => o.Export is not null).ToDictionary(o => o.Export!, o => o.Id, StringComparer.Ordinal),
        EveryCommit)
    {
        OwnExports = OwnExports,
        Take = Outputs?.Where(o => o.FromThconfig is not null).Select(o => new PlannerTake(o.Id, o.FromThconfig!)).ToList() is { Count: > 0 } taken
            ? taken
            : Array.Empty<PlannerTake>(),
        Publish = Outputs?.ToDictionary(o => o.Id, Publishing.PublishDefaults.For, StringComparer.Ordinal),
        CaveRecord = CaveRecord,
    };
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
    /// The keys of the outside addresses told after every build of the link's own branch
    /// (<c>after-build</c>), in the file's order. Never in the hash: whom a build is told to is no
    /// parameter of anything built, so naming an address re-compiles nothing and records no release.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> AfterBuild { get; init; } = [];

    /// <summary>The keys of the outside addresses told after every applied publication (<c>after-publish</c>); never in the hash.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> AfterPublish { get; init; } = [];

    /// <summary>
    /// The scans each release's survey is measured against, in the file's order. Never in the hash,
    /// as the addresses above are not: a scan changes nothing a build makes, so naming one compiles
    /// nothing again.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<PipelineScan> Scans { get; init; } = [];

    /// <summary>
    /// What each build is checked for before its release may be published by itself, in the file's
    /// order; null for a definition with none, which keeps the hash it had.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Checks.PipelineCheck>? Checks { get; init; }

    /// <summary>The steps added after the compiles, in an order they can run in; null for none, which keeps the hash there was.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Steps.PipelineExtraStep>? Steps { get; init; }

    /// <summary>The stages between a build and what the cave shows, in the file's order; null for none, which keeps the hash there was.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Stages.PipelineStageRule>? Stages { get; init; }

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

    /// <summary>More targets than this server builds from one repository.</summary>
    public const string TargetsTooMany = "pipeline.file_targets_too_many";

    /// <summary>A target takes a file its own exports write, and does not keep them.</summary>
    public const string OwnExportsRequired = "pipeline.file_own_exports_required";

    /// <summary>A taken file is not of a kind a build takes.</summary>
    public const string TakeExtension = "pipeline.file_take_extension";

    /// <summary>An output asked to be published as something it cannot become.</summary>
    public const string PublishMismatch = "pipeline.file_publish_mismatch";

    /// <summary>Something other than a plan in PDF asked to be laid on the map.</summary>
    public const string OverlayNotPlan = "pipeline.file_overlay_not_plan";

    /// <summary>A sheet asked to be placed in a way this server does not place sheets.</summary>
    public const string PlacementUnsupported = Geo.GeoreferencedMapPlacementSupport.UnsupportedCode;

    /// <summary>Two outputs of a target ask to be the cave's current model of one kind.</summary>
    public const string CurrentTwice = "pipeline.file_current_twice";

    /// <summary>One outside address named twice in the steps that follow a build, or in those that follow a publication.</summary>
    public const string EndpointTwice = "pipeline.file_endpoint_twice";

    /// <summary>Two outputs of a target ask to be read as its survey's data.</summary>
    public const string DataTwice = "pipeline.file_data_twice";

    /// <summary>Something names a target the definition does not have.</summary>
    public const string TargetUnknown = "pipeline.file_target_unknown";

    /// <summary>A check this server does not make.</summary>
    public const string CheckUnknown = "pipeline.file_check_unknown";

    /// <summary>One check asked for twice of the same target.</summary>
    public const string CheckTwice = "pipeline.file_check_twice";

    /// <summary>A step this server does not have.</summary>
    public const string StepUnknown = "pipeline.file_step_unknown";

    /// <summary>More steps than a definition may add.</summary>
    public const string StepsTooMany = "pipeline.file_steps_too_many";

    /// <summary>A step does not say which of several targets it belongs to.</summary>
    public const string StepTargetNeeded = "pipeline.file_step_target_needed";

    /// <summary>A step is to be given an output its target does not have.</summary>
    public const string StepOutputUnknown = "pipeline.file_step_output_unknown";

    /// <summary>A step or a stage needs one the definition does not have.</summary>
    public const string NeedsUnknown = "pipeline.file_needs_unknown";

    /// <summary>Steps or stages that need one another in a circle.</summary>
    public const string NeedsCycle = "pipeline.file_needs_cycle";

    /// <summary>What a scan is named by is not the id of one.</summary>
    public const string ScanId = "pipeline.file_scan_id";

    /// <summary>Two scans with one name, or one scan named twice for the same target.</summary>
    public const string ScanTwice = "pipeline.file_scan_twice";

    /// <summary>More scans than a definition may name.</summary>
    public const string ScansTooMany = "pipeline.file_scans_too_many";

    /// <summary>A scan does not say which of several targets it is a scan of.</summary>
    public const string ScanTargetNeeded = "pipeline.file_scan_target_needed";

    /// <summary>A stage has a name that means something else already.</summary>
    public const string StageReserved = "pipeline.file_stage_reserved";

    /// <summary>
    /// The endings of a file a build takes from the configuration's own exports: a drawing, a model,
    /// a KML, a shapefile, a table, a page. Anything else is refused, so a build never takes a file
    /// nothing of SilexGIS can show or publish. A shapefile is the folder Therion writes for an export
    /// whose name ends in <c>.shp</c>, and is taken as one archive.
    /// </summary>
    public static readonly IReadOnlyList<string> TakeExtensions = [".pdf", ".svg", ".lox", ".3d", ".kml", ".shp", ".csv", ".sql", ".html"];

    /// <summary>
    /// Whether an output can become a vector layer: the catalogue's KML or shapefile, or a KML or a
    /// shapefile the configuration's own exports write.
    /// </summary>
    public static bool IsLayerSource(PipelineOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return output.Export is "kml" or "shp"
            || (output.Taken && Publishing.PublishDefaults.Extension(output.FromThconfig) is ".kml" or ".shp");
    }

    /// <summary>The kind of model a catalogue export or a taken file is: <c>lox</c> or <c>3d</c>; null for anything that is not a model.</summary>
    public static string? ModelKind(PipelineOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return output.Export switch
        {
            "lox" => "lox",
            "3d" => "3d",
            null => Publishing.PublishDefaults.Extension(output.FromThconfig) switch
            {
                ".lox" => "lox",
                ".3d" => "3d",
                _ => null,
            },
            _ => null,
        };
    }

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
