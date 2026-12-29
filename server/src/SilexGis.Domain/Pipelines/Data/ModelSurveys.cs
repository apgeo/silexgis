// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines.Data;

/// <summary>
/// Which surveys of an export a compiled model covers, by the names the model gives its own.
/// </summary>
/// <remarks>
/// The export always covers the whole project and spells a survey from the project's root. A model of
/// a target that selects one survey starts at that survey instead: what the export calls
/// <c>system.north.upper</c> is <c>north.upper</c> or <c>upper</c> there. So a name that is no path of
/// the export stands for the one path that ends with it; when several do, nothing tells which is
/// meant, and it stands for none.
/// </remarks>
public static class ModelSurveys
{
    /// <summary>The paths of <paramref name="export"/> that <paramref name="names"/> stand for; the empty name is the project as a whole.</summary>
    public static IReadOnlySet<string> In(SqlExport export, IEnumerable<string> names) =>
        PathsOf(export, names).Values.ToHashSet(StringComparer.Ordinal);

    /// <summary>Each of <paramref name="names"/> that stands for a path of <paramref name="export"/>, with that path; the others are left out.</summary>
    public static IReadOnlyDictionary<string, string> PathsOf(SqlExport export, IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(export);
        ArgumentNullException.ThrowIfNull(names);
        var paths = export.Surveys.Select(s => s.Path).Append("").ToHashSet(StringComparer.Ordinal);

        // Each path by every shorter name it ends with; null where two paths end with the same.
        var byEnding = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            for (var dot = path.IndexOf('.', StringComparison.Ordinal); dot >= 0; dot = path.IndexOf('.', dot + 1))
            {
                var ending = path[(dot + 1)..];
                byEnding[ending] = byEnding.ContainsKey(ending) ? null : path;
            }
        }

        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (paths.Contains(name))
            {
                found[name] = name;
            }
            else if (byEnding.GetValueOrDefault(name) is { } path)
            {
                found[name] = path;
            }
        }

        return found;
    }
}
