// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Data;
using Dapper;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GroundSearch;
using SilexGis.Domain.Potential;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.TerrainSearches;

/// <summary>Turns a grid of heights and what the filling made of it into the candidates of one search.</summary>
/// <remarks>
/// It reads the ground and nothing else. Recorded sinkholes and entrances are neither used to find
/// a candidate nor to leave one out or to rank it: a candidate missing where a protected sinkhole
/// lies would give the sinkhole away.
/// </remarks>
public sealed class TerrainCandidateFinder(SilexGisDbContext db)
{
    /// <summary>How many outlines are measured by one statement.</summary>
    private const int MeasuredAtOnce = 5_000;

    private static readonly GeometryFactory Factory = new(new PrecisionModel(), 4326);

    /// <param name="inside">For each cell, whether it lies in the area searched; a candidate is kept when its lowest cell does.</param>
    /// <param name="workingSrid">The projected system the outlines are measured in, as recorded polygons are.</param>
    /// <returns>The candidates in list order, numbered, and how many met the thresholds before the list was cut.</returns>
    public async Task<(IReadOnlyList<TerrainCandidate> Kept, int Found)> FindAsync(
        TerrainSearch search,
        TerrainSearchParameters parameters,
        EvidenceGrid grid,
        float[] elevation,
        FilledGround ground,
        bool[] inside,
        int workingSrid,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(ground);
        ArgumentNullException.ThrowIfNull(inside);

        var depressions = DepressionDelineation.Find(
            grid, elevation, ground.FilledM, new DepressionLimits(parameters.MinDepthM, parameters.MinAreaM2), ct);
        var byIndex = new Dictionary<int, TerrainCandidate>();
        var candidates = new List<TerrainCandidate>();
        foreach (var depression in depressions)
        {
            if (!inside[depression.DeepestCell] || depression.Outline.IsEmpty)
            {
                continue;
            }

            var candidate = New(search, grid, depression.DeepestCell, depression.Outline);
            candidate.Kind = TerrainCandidateKind.Depression;
            candidate.DepthM = depression.DepthM;
            candidate.RimElevationM = depression.SpillElevationM;
            candidate.FloorElevationM = depression.FloorElevationM;
            candidate.VolumeM3 = depression.VolumeM3;
            candidate.TouchesEdge = depression.TouchesEdge;
            byIndex[depression.Index] = candidate;
            candidates.Add(candidate);
        }

        var measured = await MeasureAsync(candidates, workingSrid, ct);
        var kept = candidates
            .Where(c => measured.Contains(c.Id)
                && c.AreaM2 >= parameters.MinAreaM2
                && (parameters.MaxAreaM2 is not { } most || c.AreaM2 <= most)
                && c.Roundness >= parameters.MinRoundness)
            .ToList();
        foreach (var candidate in kept)
        {
            candidate.SteepnessDegrees = EntranceSigns.SideSteepnessDegrees(candidate.DepthM, candidate.AreaM2);
        }

        if (search.Kind == TerrainSearchKind.Entrances)
        {
            kept = await EntrancesAsync(kept, byIndex, depressions);
        }

        var found = kept.Count;
        var ordered = (search.Kind == TerrainSearchKind.Entrances
                ? kept.OrderByDescending(c => c.Score).ThenByDescending(c => c.DepthM)
                : kept.OrderByDescending(c => c.DepthM).ThenByDescending(c => c.AreaM2))
            .Take(TerrainSearchRules.MaxCandidates)
            .ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Number = i + 1;
        }

        // The nearest wider depression that is on the list; the ones between it and this may not be.
        var listed = ordered.Select(c => c.Id).ToHashSet();
        foreach (var (index, candidate) in byIndex)
        {
            var parent = depressions[index].Parent;
            while (parent is { } p && !(byIndex.TryGetValue(p, out var wider) && listed.Contains(wider.Id)))
            {
                parent = depressions[p].Parent;
            }

            candidate.ParentId = parent is { } holds ? byIndex[holds].Id : null;
        }

        return (ordered, found);

        async Task<List<TerrainCandidate>> EntrancesAsync(
            List<TerrainCandidate> round,
            Dictionary<int, TerrainCandidate> indexed,
            IReadOnlyList<DelineatedDepression> all)
        {
            var drained = ground.DrainedM2
                ?? throw new ArgumentException("A search for entrances needs to know where the water gathers.", nameof(ground));
            var pits = round
                .Where(c => c.SteepnessDegrees >= parameters.MinSideSteepnessDegrees)
                .ToDictionary(c => c.Id);
            var taken = new HashSet<int>();
            foreach (var (index, candidate) in indexed)
            {
                if (pits.ContainsKey(candidate.Id))
                {
                    candidate.Kind = TerrainCandidateKind.Pit;
                    Score(candidate, EntranceSigns.DrainedInto(grid, elevation, drained, all[index].Cells));
                    taken.UnionWith(all[index].Cells);
                }
            }

            var drops = new List<TerrainCandidate>();
            foreach (var drop in EntranceSigns.Drops(
                grid,
                elevation,
                parameters.MinDepthM,
                parameters.MinDropSteepnessDegrees,
                parameters.MaxAreaM2 ?? TerrainSearchRules.MaxAreaM2,
                taken,
                ct))
            {
                if (!inside[drop.FootCell] || drop.Outline.IsEmpty)
                {
                    continue;
                }

                var candidate = New(search, grid, drop.FootCell, drop.Outline);
                candidate.Kind = TerrainCandidateKind.Drop;
                candidate.DepthM = drop.HeightM;
                candidate.RimElevationM = drop.TopElevationM;
                candidate.FloorElevationM = drop.FootElevationM;
                candidate.SteepnessDegrees = drop.SteepnessDegrees;
                candidate.TouchesEdge = drop.TouchesEdge;
                Score(candidate, EntranceSigns.DrainedOver(drained, drop.Cells));
                drops.Add(candidate);
            }

            var drawn = await MeasureAsync(drops, workingSrid, ct);
            return [.. pits.Values, .. drops.Where(d => drawn.Contains(d.Id))];
        }
    }

    private static TerrainCandidate New(TerrainSearch search, EvidenceGrid grid, int lowest, Polygon outline)
    {
        var row = Math.DivRem(lowest, grid.Columns, out var column);
        return new TerrainCandidate
        {
            TerrainSearchId = search.Id,
            Outline = outline,
            LowestPoint = Factory.CreatePoint(new Coordinate(grid.LongitudeOf(column), grid.LatitudeOf(row))),
        };
    }

    private static void Score(TerrainCandidate candidate, double drainedM2)
    {
        var score = EntranceScore.Of(candidate.DepthM, candidate.SteepnessDegrees, drainedM2);
        candidate.DrainedM2 = drainedM2;
        candidate.DepthScore = score.Depth;
        candidate.SteepnessScore = score.Steepness;
        candidate.DrainageScore = score.Drainage;
        candidate.Score = score.Total;
    }

    /// <summary>Fills in the shape figures; answers which candidates have an outline that can be measured.</summary>
    private async Task<HashSet<Guid>> MeasureAsync(
        List<TerrainCandidate> candidates, int workingSrid, CancellationToken ct)
    {
        var measured = new HashSet<Guid>();
        var writer = new WKBWriter();
        foreach (var part in candidates.Chunk(MeasuredAtOnce))
        {
            var byId = part.ToDictionary(c => c.Id);
            var (sql, parameters) = PolygonMorphometrySql.BuildForOutlines(
                [.. part.Select(c => c.Id)], [.. part.Select(c => writer.Write(c.Outline))], workingSrid);
            var rows = await db.Database.GetDbConnection().QueryAsync<PolygonMorphometryRow>(
                new CommandDefinition(sql, parameters, cancellationToken: ct));
            foreach (var row in rows)
            {
                if (!row.GeometryValid || row.AreaM2 is not { } area || row.PerimeterM is not { } perimeter)
                {
                    continue;
                }

                var candidate = byId[row.FeatureId];
                candidate.AreaM2 = area;
                candidate.PerimeterM = perimeter;
                candidate.Roundness = row.Circularity ?? 0d;
                candidate.LongAxisM = row.LongAxisM;
                candidate.ShortAxisM = row.ShortAxisM;
                candidate.LongAxisAzimuthDegrees = row.LongAxisAzimuthDegrees;
                measured.Add(candidate.Id);
            }
        }

        return measured;
    }
}
