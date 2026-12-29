// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text;

namespace SilexGis.Domain.Pipelines.Sharing;

/// <summary>
/// The names of the files inside a share's zip: plain names that unpack beside each other on any
/// system, and never over one another or outside the folder.
/// </summary>
/// <remarks>
/// The names come from a repository, so they are whatever somebody wrote there: a path, a name one
/// system keeps for a device, characters another refuses, two names that differ only in case.
/// </remarks>
public static class ShareArchiveNames
{
    /// <summary>The text that names what was left out; no file of the share is given this name.</summary>
    public const string NotIncluded = "NOT-INCLUDED.txt";

    /// <summary>The longest name given, extension and number included.</summary>
    public const int MaxLength = 120;

    private const string Fallback = "file";
    private const string Refused = "<>:\"/\\|?*";

    private static readonly HashSet<string> Devices = new(
        ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(1, 9).SelectMany(n => new[] { $"COM{n}", $"LPT{n}" })],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>One name for each of <paramref name="paths"/>, in their order, no two alike whatever their case.</summary>
    public static IReadOnlyList<string> Unique(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { NotIncluded };
        var names = new List<string>();
        foreach (var path in paths)
        {
            var clean = Clean(path);
            var name = clean;
            for (var n = 2; !taken.Add(name); n++)
            {
                name = Numbered(clean, n);
            }

            names.Add(name);
        }

        return names;
    }

    /// <summary>
    /// The last part of a path as a plain file name: no folder, no character a system refuses or a
    /// reader cannot see, no device's name, not empty and not longer than <see cref="MaxLength"/>.
    /// </summary>
    public static string Clean(string? path)
    {
        var last = (path ?? string.Empty).Split('/', '\\')[^1].Normalize(NormalizationForm.FormC);
        var kept = new StringBuilder(last.Length);
        foreach (var c in last)
        {
            if (!Refused.Contains(c) && char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse))
            {
                kept.Append(c);
            }
        }

        var name = kept.ToString().Trim().TrimEnd('.', ' ');
        if (name.Length == 0)
        {
            return Fallback;
        }

        var (stem, extension) = Split(name);
        if (Devices.Contains(stem.Split('.')[0].TrimEnd()))
        {
            stem = "_" + stem;
        }

        return Fit(stem, extension);
    }

    private static string Numbered(string name, int n)
    {
        var (stem, extension) = Split(name);
        return Fit(stem, $" ({n.ToString(CultureInfo.InvariantCulture)}){extension}");
    }

    private static string Fit(string stem, string end)
    {
        var room = Math.Max(1, MaxLength - end.Length);
        return (stem.Length <= room ? stem : stem[..room]) + end;
    }

    /// <summary>The name and its extension with the dot; an extension too long to be one belongs to the name.</summary>
    private static (string Stem, string Extension) Split(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot > 0 && name.Length - dot <= 12 ? (name[..dot], name[dot..]) : (name, string.Empty);
    }
}
