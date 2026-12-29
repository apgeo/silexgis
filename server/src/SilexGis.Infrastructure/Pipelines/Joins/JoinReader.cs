// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Pipelines.Joins;
using Therion.Syntax;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>What the preparing needs of a side beyond its stations: its maps with what they draw.</summary>
public static class JoinReader
{
    /// <summary>The most maps of a side offered.</summary>
    private const int MaxMaps = 500;

    /// <summary>The names of a side's first maps, each once, with the projection it is known to be in and whether it holds drawings.</summary>
    public static IReadOnlyList<JoinMapName> Maps(JoinSide side)
    {
        var maps = new JoinMaps(side);
        return [.. maps.Names.Order(NaturalOrder.Instance).Take(MaxMaps).Select(maps.Describe)];
    }
}

/// <summary>
/// The maps of one side by their full names, and what they come down to. A map holds other maps, or
/// drawings, of one projection; the compiler says so only when it draws it.
/// </summary>
internal sealed class JoinMaps
{
    private readonly Dictionary<string, OutlinedMap> maps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> drawings;
    private readonly JoinOutline outline;

    public JoinMaps(JoinSide side)
    {
        ArgumentNullException.ThrowIfNull(side);
        foreach (var map in side.Outline.Maps.Where(m => JoinRequestRules.IsName(m.Name)))
        {
            maps.TryAdd(map.Name, map);
        }

        outline = side.Outline;
        drawings = JoinScraps.Projections(side);
    }

    public IReadOnlyCollection<string> Names => maps.Keys;

    public OutlinedMap? Find(string name) => maps.GetValueOrDefault(name);

    public JoinMapName Describe(string name)
    {
        var map = maps[name];
        return new JoinMapName(name, map.File, ProjectionOf(name), HoldsDrawings(map));
    }

    /// <summary>The full names of a map's members, whether they are maps or drawings; a member's lines about its place are none.</summary>
    public IEnumerable<string> MembersOf(OutlinedMap map) =>
        map.Block.Members
            .Select(m => m.Id)
            .Where(m => m is not "break" and not "preview" && JoinRequestRules.IsName(m))
            .Select(m => outline.Resolve(m, map.Scope));

    /// <summary>Whether the map's members are drawings: none of them is a map. An empty map holds neither, and takes either.</summary>
    public bool HoldsDrawings(OutlinedMap map)
    {
        var members = MembersOf(map).ToList();
        return members.Count > 0 && !members.Any(maps.ContainsKey);
    }

    /// <summary>A map that holds <paramref name="name"/>, so that another map can go beside it; null when none does.</summary>
    public string? Above(string name) => maps.Values.FirstOrDefault(m => MembersOf(m).Contains(name))?.Name;

    /// <summary>Whether <paramref name="name"/> is, or holds however far down, <paramref name="wanted"/>.</summary>
    public bool Reaches(string name, string wanted)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var waiting = new Stack<string>([name]);
        while (waiting.TryPop(out var at))
        {
            if (at == wanted)
            {
                return true;
            }

            if (seen.Add(at) && maps.TryGetValue(at, out var map))
            {
                foreach (var member in MembersOf(map))
                {
                    waiting.Push(member);
                }
            }
        }

        return false;
    }

    /// <summary>The projection a map says, or its members are in; null when nothing says.</summary>
    public string? ProjectionOf(string name)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var waiting = new Stack<string>([name]);
        while (waiting.TryPop(out var at))
        {
            if (!seen.Add(at))
            {
                continue;
            }

            if (!maps.TryGetValue(at, out var map))
            {
                if (drawings.TryGetValue(at, out var drawn))
                {
                    return drawn;
                }

                continue;
            }

            if (map.Block.Projection is { Length: > 0 } said)
            {
                return JoinScraps.OneSpelling(said);
            }

            foreach (var member in MembersOf(map).Reverse())
            {
                waiting.Push(member);
            }
        }

        return null;
    }
}

/// <summary>The drawings of a side and their projections, read line by line and never parsed.</summary>
internal static class JoinScraps
{
    /// <summary>The projection of every drawing the side's files bring in, by its full name.</summary>
    public static Dictionary<string, string> Projections(JoinSide side)
    {
        const int MaxNamed = 100_000;
        var named = 0;
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var drawing in side.Outline.Drawings.GroupBy(d => d.Drawing, StringComparer.Ordinal))
        {
            foreach (var (id, projection) in Headers(side.Scan, drawing.Key))
            {
                foreach (var brought in drawing)
                {
                    // Known projections only spare somebody a failed trial: past this many, a map's is left unsaid.
                    if (++named > MaxNamed)
                    {
                        return found;
                    }

                    found.TryAdd(side.Outline.NameOf(id, brought.Scope), projection);
                }
            }
        }

        return found;
    }

    /// <summary>A projection as it is compared: without the index of a second one of its kind.</summary>
    public static string OneSpelling(string projection)
    {
        return TherionStrings.Unquote(projection).Trim('[', ']').Split([' ', ':'], 2)[0].ToLowerInvariant();
    }

    /// <summary>The <c>scrap</c> lines of a drawing: a name, and the projection its options say — a plan when they say none.</summary>
    private static IEnumerable<(string Id, string Projection)> Headers(JoinScan scan, string drawing)
    {
        var text = Therion.Workspace.Editing.SourceFileIo.Read(JoinScan.FullOf(scan.Root, drawing), scan.Tree.Read(drawing)!).Text;
        using var lines = new StringReader(text);
        while (lines.ReadLine() is { } line)
        {
            if (!line.AsSpan().TrimStart().StartsWith("scrap", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            while (line.AsSpan().TrimEnd().EndsWith("\\", StringComparison.Ordinal) && line.Length < 4096 && lines.ReadLine() is { } more)
            {
                line = string.Concat(line.AsSpan().TrimEnd()[..^1], " ", more);
            }

            var words = TherionStrings.SplitArguments(line).ToList();
            if (words.Count < 2 || !words[0].Equals("scrap", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var at = words.FindIndex(w => w.Equals("-projection", StringComparison.OrdinalIgnoreCase));
            yield return (words[1], at >= 0 && at + 1 < words.Count ? OneSpelling(words[at + 1]) : "plan");
        }
    }
}
