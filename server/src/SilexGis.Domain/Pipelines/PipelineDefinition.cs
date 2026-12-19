// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines;

/// <summary>
/// What every pipeline definition shares, whether a repository's file carries it or a link's
/// settings do: the version and kind read here, the shipped template, the file's name, the bounds
/// of a path and a scale, and the rule a repository path must pass.
/// </summary>
/// <remarks>
/// A definition itself is a document of the pipeline file's schema, read and checked by the
/// pipeline file's validator wherever it comes from; there is no second, typed form of it.
/// </remarks>
public static class PipelineDefinition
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
}
