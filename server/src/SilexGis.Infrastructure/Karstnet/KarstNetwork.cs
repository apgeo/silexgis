// SPDX-License-Identifier: AGPL-3.0-or-later
using Therion.CaveGeometry;

namespace SilexGis.Infrastructure.Karstnet;

/// <summary>
/// A passage network as it is handed to the worker: the positions of the stations the network uses, in
/// the survey file's own metres, and the legs as pairs of indices into them.
/// </summary>
/// <remarks>
/// Built from the same graph the stored figures are measured over, and in the file's own coordinates:
/// the stored stations are longitudes and latitudes, and lengths taken back out of those would differ
/// from the measured ones by more than the comparison allows.
/// </remarks>
/// <param name="SourceStations">For each station here, its index in the graph it came from.</param>
public sealed record KarstNetwork(
    IReadOnlyList<double[]> Stations, IReadOnlyList<int[]> Legs, IReadOnlyList<int> SourceStations)
{
    /// <summary>Null when the graph holds no leg.</summary>
    public static KarstNetwork? From(CenterlineGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (graph.DistinctEdges.Count == 0)
        {
            return null;
        }

        var used = graph.DistinctEdges.SelectMany(e => new[] { e.From, e.To }).Distinct().Order().ToArray();
        var index = new Dictionary<int, int>(used.Length);
        for (var i = 0; i < used.Length; i++)
        {
            index[used[i]] = i;
        }

        return new KarstNetwork(
            [.. used.Select(s => graph.StationPosition(s)).Select(p => new[] { (double)p.X, p.Y, p.Z })],
            [.. graph.DistinctEdges.Select(e => new[] { index[e.From], index[e.To] })],
            used);
    }
}
