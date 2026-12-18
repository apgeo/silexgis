// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SilexGis.Domain.Pipelines;

/// <summary>What a Therion project's default template is asked to vary.</summary>
/// <param name="Thconfig">The repository's Therion configuration, relative to the repository's root with forward slashes.</param>
/// <param name="Scale">The drawings' scale, as 1 to this; null for the installation's default.</param>
public sealed record PipelineInputs(string Thconfig, int? Scale = null);

/// <summary>
/// A pipeline project's own settings, the form they are edited and stored in: a definition that
/// extends the default template with the inputs the project gives it. A commit without a pipeline
/// file is built by these.
/// </summary>
/// <remarks>
/// The stored shape is a valid pipeline file of the current version — a version, a kind, the
/// template it extends and the inputs it gives — and is checked and resolved the same way a file
/// is, so the two sources make one kind of plan.
/// </remarks>
public sealed record PipelineDefinition(
    int Version,
    string Kind,
    string Extends,
    PipelineInputs Inputs)
{
    public const int CurrentVersion = 1;

    public const string TherionProjectKind = "therion-project";

    /// <summary>The one template there is.</summary>
    public const string DefaultTemplate = "silexgis/default@1";

    /// <summary>The file at a repository's root that carries its definition; when a commit has it, it is built by that file and not by the project's settings.</summary>
    public const string FileName = "silexgis.pipeline.yaml";

    public const int MaxPathLength = 260;

    public const int MinScale = 50;

    public const int MaxScale = 100_000;

    public const string InvalidCode = "pipeline.definition_invalid";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The default template's definition for a configuration at <paramref name="thconfig"/>.</summary>
    public static PipelineDefinition Default(string thconfig, int? scale = null) =>
        new(CurrentVersion, TherionProjectKind, DefaultTemplate, new PipelineInputs(thconfig, scale));

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The definition stored as <paramref name="json"/>, or null when it is not one this version runs.</summary>
    public static PipelineDefinition? Parse(string json)
    {
        PipelineDefinition? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<PipelineDefinition>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }

        return parsed is not null && Problem(parsed) is null ? parsed : null;
    }

    /// <summary>What is wrong with a definition, in a sentence; null when it can be run.</summary>
    public static string? Problem(PipelineDefinition definition)
    {
        if (definition.Version != CurrentVersion)
        {
            return $"Only version {CurrentVersion} of a pipeline definition is read here.";
        }

        if (!string.Equals(definition.Kind, TherionProjectKind, StringComparison.Ordinal))
        {
            return "Only Therion projects are built here.";
        }

        if (!string.Equals(definition.Extends, DefaultTemplate, StringComparison.Ordinal))
        {
            return $"Only the template {DefaultTemplate} exists.";
        }

        if (definition.Inputs is null || RelativePath(definition.Inputs.Thconfig) is null)
        {
            return "The Therion configuration must be a path inside the repository, such as 'thconfig' or 'cave/thconfig'.";
        }

        if (definition.Inputs.Scale is { } scale && scale is < MinScale or > MaxScale)
        {
            return $"The scale must be between 1:{MinScale} and 1:{MaxScale}.";
        }

        return null;
    }

    /// <summary>
    /// The path as a relative one with forward slashes, or null when it is empty, rooted, climbs
    /// out with <c>..</c>, or holds a character no repository path here may hold.
    /// </summary>
    /// <remarks>
    /// A segment that ends in a space or a dot is refused: Windows drops those, so <c>.. </c> and
    /// <c>...</c> climb there however they read here. So is a format character or a line or
    /// paragraph separator: a zero-width or direction-changing character can make two different
    /// paths print alike, and the path that is built must be the path that is read.
    /// </remarks>
    public static string? RelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > MaxPathLength)
        {
            return null;
        }

        var normalised = path.Trim().Replace('\\', '/');
        if (normalised.StartsWith('/') || normalised.Any(c => char.IsControl(c) || c is '"' or ':' || Invisible(c)))
        {
            return null;
        }

        var parts = normalised.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToList();
        return parts.Count == 0 || parts.Any(p => p == ".." || p.EndsWith(' ') || p.EndsWith('.'))
            ? null
            : string.Join('/', parts);
    }

    private static bool Invisible(char c) =>
        char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format
            or System.Globalization.UnicodeCategory.LineSeparator
            or System.Globalization.UnicodeCategory.ParagraphSeparator;

    /// <summary>The definition's hash: SHA-256 of its JSON, lower-case hex.</summary>
    public string Hash() => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ToJson())));
}
