// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using Shouldly;

namespace SilexGis.Architecture.Tests;

/// <summary>
/// One entry of a guard's list: how many matches the file holds, and why the file may hold them.
/// </summary>
/// <param name="Count">
/// The matches the file holds today. Pinned, so that a second read added to a file already listed —
/// beside the one its reason was written for — is a red test like a read in a new file.
/// </param>
/// <param name="Why">The reason the file may hold them; never empty.</param>
internal sealed record Listed(int Count, string Why);

/// <summary>
/// The machinery the guards over rows tied to a cave share — vector layers and map sheets each have
/// one: a row tied to a cave is the cave's position by another name, every read of its table that
/// answers a caller goes through the row's one rule, and the guard holds every other reader to a list.
/// </summary>
/// <remarks>
/// <para>
/// A table is read by its set in the model, by its entity type (<c>Find&lt;T&gt;</c>, <c>typeof(T)</c>,
/// a set asked for by type), by its name in a statement written by hand, and — the quiet way — through a
/// public member of a file that already reads it. So a guard holds four lists: files that read the
/// sets, files that name the type, files that name the tables in a string, and files that name a door
/// into the rows (an enum member or a service through which rows are reached by kind and id). Every
/// list's entry pins its count, so a second read added to a listed file is seen.
/// </para>
/// <para>
/// Each scan checks a positive twin — a file known to match — so a scan that matched nothing would not
/// pass by doing so; and every listed file must still match, so the lists cannot outlive their reasons.
/// </para>
/// </remarks>
internal static class TiedRowReadGuard
{
    /// <summary>
    /// A statement keyword beside a table name in any case: <c>FROM Geofiles</c> runs on PostgreSQL as
    /// well as <c>from geofiles</c> does, while a label that merely spells the word does not run at all.
    /// </summary>
    private static readonly Regex StatementKeyword = new(
        @"\b(?:from|join|update|into|table|delete)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>A view, function, trigger, rule or procedure made by a migration's statement.</summary>
    private static readonly Regex StoredRoutine = new(
        @"\bcreate\s+(?:or\s+replace\s+)?(?:materialized\s+)?(?:view|function|trigger|rule|procedure)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Per file, how many times <paramref name="pattern"/> matches the code (comments and literals apart).</summary>
    public static Dictionary<string, int> CodeMatches(Regex pattern) =>
        TripSoftDeleteGuardTests.Sources()
            .Select(s => (s.File, Count: pattern.Matches(CSharpText.Split(s.Source).Code).Count))
            .Where(s => s.Count > 0)
            .ToDictionary(s => s.File, s => s.Count, StringComparer.Ordinal);

    /// <summary>
    /// Per file, how many string literals name one of the tables: in lower case anywhere, or in any case
    /// beside a statement keyword.
    /// </summary>
    public static Dictionary<string, int> LiteralMatches(Regex lowerCaseName)
    {
        var anyCase = new Regex(lowerCaseName.ToString(), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        return TripSoftDeleteGuardTests.Sources()
            .Select(s => (s.File, Count: CSharpText.Split(s.Source).Literals.Count(literal =>
                lowerCaseName.IsMatch(literal) || (anyCase.IsMatch(literal) && StatementKeyword.IsMatch(literal)))))
            .Where(s => s.Count > 0)
            .ToDictionary(s => s.File, s => s.Count, StringComparer.Ordinal);
    }

    /// <summary>
    /// The migrations' statements that make a view, a function, a trigger, a rule or a procedure, each
    /// with the migration it is in: none of them is a reader this guard sees in the sources.
    /// </summary>
    public static List<(string File, string Statement)> StoredRoutines()
    {
        var found = new List<(string File, string Statement)>();
        foreach (var (file, source) in MigrationSources())
        {
            foreach (var literal in CSharpText.Split(source).Literals)
            {
                if (StoredRoutine.IsMatch(literal))
                {
                    found.Add((file, literal));
                }
            }
        }

        return found;
    }

    /// <summary>
    /// The found files against the list: none unlisted, none listed and gone, and each holding exactly
    /// the count its entry pins.
    /// </summary>
    public static void ShouldMatchTheList(
        Dictionary<string, int> found, IReadOnlyDictionary<string, Listed> listed, string unlistedAdvice)
    {
        found.Keys.Where(f => !listed.ContainsKey(f)).Order(StringComparer.Ordinal).ToList()
            .ShouldBeEmpty(unlistedAdvice);
        listed.Keys.Where(f => !found.ContainsKey(f)).Order(StringComparer.Ordinal).ToList()
            .ShouldBeEmpty("a listed file no longer holds what it was listed for; take it off the list");
        found.Where(f => listed.TryGetValue(f.Key, out var entry) && entry.Count != f.Value)
            .Select(f => $"{f.Key}: listed for {listed[f.Key].Count}, holds {f.Value}")
            .Order(StringComparer.Ordinal).ToList()
            .ShouldBeEmpty(
                "a listed file holds a different number of reads than its entry: a new one beside the listed "
                + "reads goes through the rule, or the entry's count and reason are brought up to date together");
        listed.Where(e => string.IsNullOrWhiteSpace(e.Value.Why)).Select(e => e.Key).ToList()
            .ShouldBeEmpty("every listed file says why");
    }

    /// <summary>The files that name a door into the rows, against its list — files only, the doors are few.</summary>
    public static void ShouldMatchTheDoors(Regex door, IReadOnlyDictionary<string, string> listed, string advice)
    {
        var found = CodeMatches(door).Keys.ToHashSet(StringComparer.Ordinal);
        found.Where(f => !listed.ContainsKey(f)).Order(StringComparer.Ordinal).ToList()
            .ShouldBeEmpty($"{door}: {advice}");
        listed.Keys.Where(f => !found.Contains(f)).Order(StringComparer.Ordinal).ToList()
            .ShouldBeEmpty($"{door}: a listed file no longer names it; take it off the list");
        listed.Where(e => string.IsNullOrWhiteSpace(e.Value)).Select(e => e.Key).ToList()
            .ShouldBeEmpty($"{door}: every listed file says why");
    }

    private static IEnumerable<(string File, string Source)> MigrationSources()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "server", "SilexGis.slnx")))
        {
            directory = directory.Parent;
        }

        var root = directory?.FullName ?? throw new InvalidOperationException("The working tree was not found.");
        var migrations = Path.Combine(root, "server", "src", "SilexGis.Infrastructure", "Migrations");
        foreach (var path in Directory.EnumerateFiles(migrations, "*.cs").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(path);
            if (name.EndsWith(".Designer.cs", StringComparison.Ordinal)
                || name.EndsWith("ModelSnapshot.cs", StringComparison.Ordinal))
            {
                continue;
            }

            yield return (Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'), File.ReadAllText(path));
        }
    }
}
