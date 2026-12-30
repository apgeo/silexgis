// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Prepared;
using NetTopologySuite.Geometries.Utilities;
using NetTopologySuite.Index.Strtree;
using NetTopologySuite.IO;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Features;
using SilexGis.Domain.Potential;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.TerrainSearches;

/// <summary>A sinkhole or cave entrance recorded at a candidate, one the reader may place exactly.</summary>
public sealed record RecordedFeature(Guid Id, string? Name, bool IsEntrance);

/// <summary>
/// Finds which candidates already have a sinkhole or an entrance recorded at them, for one reader.
/// </summary>
/// <remarks>
/// <para>
/// <b>Worked out for the reader and never stored.</b> Only features the reader may both read and
/// place exactly take part. A mark is a position: "a sinkhole is recorded here", on an outline the
/// reader has in hand. So a candidate over one the reader may not place looks like any other, and
/// nothing — no mark, no count, no note that something was left out — tells the two apart.
/// </para>
/// </remarks>
public static class RecordedNearby
{
    /// <summary>
    /// How near a recorded feature has to be to an outline, in metres, to count as recorded there:
    /// the error of a position taken with a hand-held receiver, near enough.
    /// </summary>
    public const double WithinMeters = 10d;

    /// <summary>The most features of one kind looked through; over a window with more, no marks are drawn at all.</summary>
    public const int MaxFeatures = 50_000;

    /// <summary>For each candidate with any, what is recorded at it; null when there is too much to look through.</summary>
    /// <param name="candidates">Candidates of one search. A feature made from a candidate is not reported at that candidate.</param>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<RecordedFeature>>?> FindAsync(
        SilexGisDbContext db, AccessContext ctx, IReadOnlyList<TerrainCandidate> candidates, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(candidates);
        if (candidates.Count == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<RecordedFeature>>();
        }

        var box = new Envelope();
        foreach (var candidate in candidates)
        {
            box.ExpandToInclude(candidate.Outline.EnvelopeInternal);
        }

        // Metres on the ground, near enough over one search: longitude narrowed by the latitude.
        var perLatitude = EvidenceGrid.MetersPerDegree;
        var perLongitude = perLatitude * Math.Max(Math.Cos((box.MinY + box.MaxY) / 2d * Math.PI / 180d), 1e-6d);
        var toMetres = AffineTransformation.ScaleInstance(perLongitude, perLatitude);
        var padLongitude = WithinMeters / perLongitude;
        var padLatitude = WithinMeters / perLatitude;

        var sinkholeType = await db.FeatureTypes.AsNoTracking()
            .Where(t => t.Code == FeatureTypeSeeds.Sinkhole)
            .Select(t => (long?)t.Id)
            .FirstOrDefaultAsync(ct) ?? -1L;
        var index = new STRtree<(Guid Id, bool IsEntrance, Geometry Metres)>();
        var reader = new WKBReader();
        var any = false;
        foreach (var (source, types) in new[]
        {
            (CavePotentialEvidenceSource.Sinkholes, new[] { sinkholeType }),
            (CavePotentialEvidenceSource.Entrances, Array.Empty<long>()),
        })
        {
            var rows = await CavePotentialEvidenceSql.FeaturesAsync(
                db,
                ctx,
                source,
                types,
                box.MinX - padLongitude,
                box.MinY - padLatitude,
                box.MaxX + padLongitude,
                box.MaxY + padLatitude,
                MaxFeatures + 1,
                ct);
            if (rows.Count > MaxFeatures)
            {
                return null;
            }

            foreach (var row in rows)
            {
                var metres = toMetres.Transform(reader.Read(row.Wkb));
                index.Insert(metres.EnvelopeInternal, (row.Id, source == CavePotentialEvidenceSource.Entrances, metres));
                any = true;
            }
        }

        if (!any)
        {
            return new Dictionary<Guid, IReadOnlyList<RecordedFeature>>();
        }

        var at = new Dictionary<Guid, List<(Guid Id, bool IsEntrance)>>();
        foreach (var candidate in candidates)
        {
            var outline = toMetres.Transform(candidate.Outline);
            var near = outline.EnvelopeInternal.Copy();
            near.ExpandBy(WithinMeters);
            var prepared = PreparedGeometryFactory.Prepare(outline);
            foreach (var feature in index.Query(near))
            {
                if (feature.Id != candidate.FeatureId
                    && (prepared.Intersects(feature.Metres) || outline.IsWithinDistance(feature.Metres, WithinMeters)))
                {
                    if (!at.TryGetValue(candidate.Id, out var found))
                    {
                        at[candidate.Id] = found = [];
                    }

                    found.Add((feature.Id, feature.IsEntrance));
                }
            }
        }

        // Already found readable by the statement above, so their names may be read by id.
        var ids = at.Values.SelectMany(f => f.Select(x => x.Id)).Distinct().ToList();
        var names = await db.Features.AsNoTracking()
            .Where(f => ids.Contains(f.Id))
            .Select(f => new { f.Id, f.Name })
            .ToDictionaryAsync(f => f.Id, f => f.Name, ct);
        return at.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<RecordedFeature>)
            [
                .. pair.Value.OrderBy(f => f.Id).Select(f => new RecordedFeature(f.Id, names.GetValueOrDefault(f.Id), f.IsEntrance)),
            ]);
    }
}
