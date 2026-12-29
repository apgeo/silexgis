// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Joins;
using Therion.Workspace.History;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>One station of a side: its full name, the file it is first measured in, and how many shots reach it.</summary>
public sealed record JoinStation(string Name, string File, int Shots);

/// <summary>
/// One side of a join, read whole: its files, its surveys and maps, and its stations, shots and fixed
/// points under the names a compiled model gives them.
/// </summary>
public sealed class JoinSide
{
    private int? shared;

    private JoinSide(JoinScan scan, JoinOutline outline, SurveySnapshot snapshot, IReadOnlyDictionary<string, JoinStation> stations)
    {
        Scan = scan;
        Outline = outline;
        Snapshot = snapshot;
        Stations = stations;
    }

    public JoinScan Scan { get; }

    public JoinOutline Outline { get; }

    public SurveySnapshot Snapshot { get; }

    /// <summary>The stations that can be named, by their full names.</summary>
    public IReadOnlyDictionary<string, JoinStation> Stations { get; }

    /// <summary>The surveys at the top level, by name, each once.</summary>
    public IReadOnlyList<string> Roots =>
        [.. Snapshot.Surveys.Where(s => s.Name.Length > 0 && !s.Name.Contains('.', StringComparison.Ordinal)).Select(s => s.Name)];

    /// <exception cref="JoinRefusal">The side cannot be read within its limits.</exception>
    public static JoinSide Read(JoinTree tree, string entry, string root, JoinLimits limits, CancellationToken ct)
    {
        var scan = JoinScan.Read(tree, entry, root, limits, ct);
        var outline = JoinOutline.Of(scan, new JoinOpenings(scan.Openings, ct));

        // Only the files the reader opens from the first one on: it would take every other survey file
        // it is given for one more survey at the top level.
        var opened = JoinRehearsal.Of(scan, outline.Scopes.Keys.ToHashSet(StringComparer.Ordinal), new JoinOpenings(scan.Openings, ct));
        var files = ProjectFiles.FromMemory(root, opened.ToDictionary(p => p, p => tree.Read(p)!, StringComparer.Ordinal));
        ct.ThrowIfCancellationRequested();
        var snapshot = SurveySnapshotReader.Read(files, entry);
        if (snapshot.Problems.FirstOrDefault(p => p.Kind == SnapshotProblemKind.ReadFailed) is { } failed)
        {
            throw new JoinRefusal(JoinCodes.Unexpected, failed.File);
        }

        return new JoinSide(scan, outline, snapshot, StationsOf(snapshot, limits));
    }

    /// <summary>The stations in the order they are offered: those worth suggesting first, then by their place in the model.</summary>
    public IEnumerable<PipelineJoinStation> Offered(Guid joinId, PipelineJoinSide side, JoinSide other)
    {
        ArgumentNullException.ThrowIfNull(other);
        var points = other.Stations.Keys.Select(JoinNames.PointOf).ToHashSet(StringComparer.Ordinal);
        return Stations.Values
            .Select(s => new PipelineJoinStation
            {
                JoinId = joinId,
                Side = side,
                Name = s.Name,
                Path = JoinNames.ModelPath(s.Name),
                File = s.File,
                Hint = HintOf(s, side, other, points),
            })
            .OrderBy(s => s.Hint ?? (PipelineJoinStationHint)short.MaxValue)
            .ThenBy(s => s.Path, NaturalOrder.Instance);
    }

    /// <summary>The coordinate systems the fixed points are in, each once.</summary>
    public IReadOnlyList<string> Systems =>
        [.. Snapshot.Fixes.Select(f => f.Cs).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).Take(20)];

    /// <summary>
    /// The new survey's stations of a name the project has too, unless they share most of their names,
    /// as two surveys that both count from nought do; and the new survey's ends of passages.
    /// </summary>
    private PipelineJoinStationHint? HintOf(JoinStation station, PipelineJoinSide side, JoinSide other, HashSet<string> points)
    {
        const int Few = 20;
        if (points.Contains(JoinNames.PointOf(station.Name)) && Shared(other) <= Few)
        {
            return PipelineJoinStationHint.SameName;
        }

        return side == PipelineJoinSide.New && station.Shots == 1 ? PipelineJoinStationHint.EndOfPassage : null;
    }

    private int Shared(JoinSide other) =>
        shared ??= Stations.Keys.Select(JoinNames.PointOf).Intersect(other.Stations.Keys.Select(JoinNames.PointOf), StringComparer.Ordinal).Count();

    private static Dictionary<string, JoinStation> StationsOf(SurveySnapshot snapshot, JoinLimits limits)
    {
        var stations = new Dictionary<string, JoinStation>(StringComparer.Ordinal);
        foreach (var shot in snapshot.Shots)
        {
            Add(shot.From, shot.File, shot.IsSplay ? 0 : 1);
            Add(shot.To, shot.File, shot.IsSplay ? 0 : 1);
        }

        return stations;

        void Add(string? name, string file, int shots)
        {
            if (name?.Length > JoinRequestRules.MaxNameLength)
            {
                throw new JoinRefusal(JoinCodes.NameTooLong, file);
            }

            // A name no request can give is not offered: the signs in it end a word in a survey file.
            if (name is null || !JoinRequestRules.IsName(name))
            {
                return;
            }

            stations[name] = stations.TryGetValue(name, out var known) ? known with { Shots = known.Shots + shots } : new JoinStation(name, file, shots);
            if (stations.Count > limits.Stations)
            {
                throw new JoinRefusal(JoinCodes.TooManyStations, file);
            }
        }
    }
}

/// <summary>Texts with their numbers in the order of their values, so that station 2 comes before station 10.</summary>
internal sealed class NaturalOrder : IComparer<string>
{
    public static NaturalOrder Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        var (a, b) = (x ?? string.Empty, y ?? string.Empty);
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                var p = Digits(a, ref i);
                var q = Digits(b, ref j);
                var numbers = p.Length != q.Length ? p.Length.CompareTo(q.Length) : p.CompareTo(q, StringComparison.Ordinal);
                if (numbers != 0)
                {
                    return numbers;
                }

                continue;
            }

            if (a[i] != b[j])
            {
                return a[i].CompareTo(b[j]);
            }

            i++;
            j++;
        }

        var rest = (a.Length - i).CompareTo(b.Length - j);
        return rest != 0 ? rest : string.CompareOrdinal(a, b);
    }

    private static ReadOnlySpan<char> Digits(string text, ref int at)
    {
        while (at < text.Length && text[at] == '0')
        {
            at++;
        }

        var from = at;
        while (at < text.Length && char.IsAsciiDigit(text[at]))
        {
            at++;
        }

        return text.AsSpan(from, at - from);
    }
}
