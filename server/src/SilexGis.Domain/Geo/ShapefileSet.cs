// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Geo;

/// <summary>
/// The files a shapefile is made of, and whether a set of them can be put on the map: the one rule
/// a compile's shapefiles, a layer published from them and a layer's file replaced by hand share.
/// </summary>
/// <remarks>
/// A shapefile is several files of one name: the shapes (<c>.shp</c>), their index (<c>.shx</c>),
/// their attributes (<c>.dbf</c>), the coordinate system (<c>.prj</c>) and, sometimes, the
/// attributes' encoding (<c>.cpg</c>). A set may hold several shapefiles side by side — a drawn map
/// is its outline, its lines, its areas and its points. Without the coordinate system the
/// coordinates are only numbers: read as degrees they would lie somewhere else, so a set in which
/// one shapefile has none is refused whole.
/// <para>
/// The parts of one shapefile have exactly one name, capitals included, and an extension in small
/// letters or in capitals: that is how the library that reads them looks for them, and a part it does
/// not find is a part that is not there, whatever a person sees in the folder.
/// </para>
/// </remarks>
public static class ShapefileSet
{
    /// <summary>The most files one set may hold: some thirty shapefiles with every part.</summary>
    public const int MaxFiles = 128;

    /// <summary>The longest name a file of a set may have.</summary>
    public const int MaxNameLength = 100;

    /// <summary>The most a coordinate system's file may hold; a real one is about a kilobyte.</summary>
    public const int MaxPrjBytes = 64 * 1024;

    public const string ShapeExtension = ".shp";

    public const string CoordinateSystemExtension = ".prj";

    /// <summary>The extensions of a shapefile's files that are kept; anything else beside them is not part of it.</summary>
    public static IReadOnlyList<string> PartExtensions { get; } = [ShapeExtension, ".shx", ".dbf", CoordinateSystemExtension, ".cpg"];

    private static readonly string[] Required = [ShapeExtension, ".shx", ".dbf"];

    /// <summary>Whether a file of this name is one of a shapefile's parts.</summary>
    public static bool IsPart(string name) =>
        PartExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a name can be a file of a set a build makes: letters, digits, spaces, dots, hyphens and
    /// underscores, not starting with a dot, and no folder.
    /// </summary>
    public static bool IsPlainName(string name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Length <= MaxNameLength
        && name[0] != '.'
        && name.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or ' ');

    /// <summary>
    /// What is wrong with a set of these files, all of one folder, or null when each of its shapefiles
    /// has the parts a map needs; files that are not a shapefile's are passed over.
    /// <paramref name="hasCoordinateSystem"/> answers whether a <c>.prj</c> of the set names a coordinate system.
    /// </summary>
    public static ShapefileProblem? Check(IReadOnlyCollection<string> names, Func<string, bool> hasCoordinateSystem)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(hasCoordinateSystem);
        if (names.Count > MaxFiles || names.Any(n => n.Length > MaxNameLength || n.Any(char.IsControl)))
        {
            return ShapefileProblem.NotAccepted;
        }

        var parts = names.Where(IsPart).ToList();
        var shapes = parts.Where(n => IsWritten(n, ShapeExtension)).Select(Path.GetFileNameWithoutExtension).ToList();

        string? Part(string? stem, string extension) => parts.FirstOrDefault(
            p => string.Equals(Path.GetFileNameWithoutExtension(p), stem, StringComparison.Ordinal) && IsWritten(p, extension));

        if (shapes.Count == 0 || shapes.Any(s => Required.Any(e => Part(s, e) is null)))
        {
            return ShapefileProblem.Incomplete;
        }

        if (shapes.Any(s => Part(s, CoordinateSystemExtension) is not { } prj || !hasCoordinateSystem(prj)))
        {
            return ShapefileProblem.NoCoordinateSystem;
        }

        // Attributes or a coordinate system with no shapes beside them: a part was lost.
        return parts.Any(p => !shapes.Contains(Path.GetFileNameWithoutExtension(p), StringComparer.Ordinal))
            ? ShapefileProblem.Incomplete
            : null;
    }

    /// <summary>Whether a name ends in the extension as it is looked for: all in small letters, or all in capitals.</summary>
    private static bool IsWritten(string name, string extension) =>
        Path.GetExtension(name) is var written && (written == extension || written == extension.ToUpperInvariant());
}

/// <summary>Why a set of shapefiles cannot become a map layer.</summary>
public enum ShapefileProblem
{
    /// <summary>Too many files, too large once unpacked, a name that is not a plain file name, or not an archive that can be read.</summary>
    NotAccepted,

    /// <summary>A shapefile without its shapes, its index or its attributes.</summary>
    Incomplete,

    /// <summary>A shapefile that does not say which coordinate system it is in.</summary>
    NoCoordinateSystem,
}
