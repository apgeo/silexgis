// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines.Sharing;

/// <summary>Which of a build's outputs a public share may serve: drawings and models, and nothing else.</summary>
/// <remarks>
/// <para>
/// The export's kind decides, never where the output is published to. A catalogue export is judged by
/// its name; a file the configuration exports itself, which has no catalogue name, by its extension.
/// The SQL export, the CSV and the two lists are tables of the people who surveyed the cave and are
/// never served, nor is any page of the compiler's (<c>.html</c>), nor anything that is not an output
/// — a log, the sources, a snapshot, the configuration never reach this question.
/// </para>
/// <para>
/// Asked when an item is added and again at every read, so a rule tightened later closes items that
/// were shared under the old one.
/// </para>
/// </remarks>
public static class PublicOutputs
{
    /// <summary>The catalogue exports a share may serve.</summary>
    public static readonly IReadOnlySet<string> Exports = new HashSet<string>(
        ["lox", "3d", "plan-pdf", "extended-pdf", "plan-svg", "extended-svg", "kml", "dxf"], StringComparer.Ordinal);

    /// <summary>The extensions of a file the configuration exports itself that a share may serve.</summary>
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string>(
        [".pdf", ".svg", ".lox", ".3d", ".kml"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether an output of catalogue name <paramref name="export"/> — null for a file the
    /// configuration exports itself — written at <paramref name="path"/> may be served publicly.
    /// </summary>
    public static bool Shareable(string? export, string? path)
    {
        if (export is not null)
        {
            return Exports.Contains(export);
        }

        // Nothing a step makes is shared, whatever its ending: a bundle can hold any of the files a
        // share leaves out.
        if (string.IsNullOrWhiteSpace(path) || Steps.ExtraSteps.IsStepFile(path))
        {
            return false;
        }

        // The last segment's extension, whichever separator the compile used.
        var name = path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
        var dot = name.LastIndexOf('.');
        return dot > 0 && Extensions.Contains(name[dot..]);
    }
}
