// SPDX-License-Identifier: AGPL-3.0-or-later
using Therion.Cave3D;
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

    /// <summary>
    /// The shots a surveyor fired at the walls from the stations of this network: the station's number
    /// here, and how far the wall is from it to the east, to the north and up, in metres.
    /// </summary>
    /// <remarks>
    /// Matched by where the shot starts: several names can stand at one point, and the network keeps one
    /// of them. A shot written from the wall to the station is turned round.
    /// </remarks>
    public IReadOnlyList<double[]> WallShots(CaveModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var at = new Dictionary<CaveVector3, int>(SourceStations.Count);
        for (var i = 0; i < SourceStations.Count; i++)
        {
            at[model.Stations[SourceStations[i]].Position] = i;
        }

        var shots = new List<double[]>();
        foreach (var shot in model.Shots)
        {
            if ((shot.Flags & CaveShotFlags.Splay) == 0 || (shot.Flags & CaveShotFlags.Surface) != 0)
            {
                continue;
            }

            var (from, to) = (shot.FromPosition, shot.ToPosition);
            if (!at.TryGetValue(from, out var station))
            {
                (from, to) = (to, from);
                if (!at.TryGetValue(from, out station))
                {
                    continue;
                }
            }

            double[] reach = [to.X - from.X, to.Y - from.Y, to.Z - from.Z];
            if (reach.All(double.IsFinite) && reach.Any(m => m != 0))
            {
                shots.Add([station, .. reach]);
            }
        }

        return shots;
    }
}
