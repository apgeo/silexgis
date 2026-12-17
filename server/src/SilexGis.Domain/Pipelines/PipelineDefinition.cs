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
/// A pipeline project's configuration in its internal form: what a pipeline file in a repository
/// is parsed into, and what a project without one is given. A run is planned from this and
/// nothing else.
/// </summary>
/// <remarks>
/// Only the built-in default template exists, and only its inputs can be chosen: build the named
/// configuration, take the outputs an upload takes, and import them as the next version of the
/// project's survey. The shape is the one a pipeline file is meant to have — a version, a kind, the
/// template it extends and the inputs it gives — so that file can be read into it later.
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

    /// <summary>The file a repository may one day carry its definition in; until then a repository holding it is refused.</summary>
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
    public static string? RelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > MaxPathLength)
        {
            return null;
        }

        var normalised = path.Trim().Replace('\\', '/');
        if (normalised.StartsWith('/') || normalised.Any(c => char.IsControl(c) || c is '"' or ':'))
        {
            return null;
        }

        var parts = normalised.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToList();
        return parts.Count == 0 || parts.Any(p => p == "..") ? null : string.Join('/', parts);
    }

    /// <summary>The definition's hash: SHA-256 of its JSON, lower-case hex.</summary>
    public string Hash() => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ToJson())));
}
