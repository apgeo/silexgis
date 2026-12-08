// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Terrain;
using SilexGis.Domain.TestData;
using SilexGis.Infrastructure.Terrain;

namespace SilexGis.Infrastructure.TestData;

/// <summary>
/// Reads the ground under a run's regions out of the terrain build the installation serves, so
/// generated entrances sit on the real ground and every passage stays under it.
/// </summary>
/// <remarks>
/// <para>
/// Heights are read through the same reader every elevation probe in the application uses, so the
/// datum correction, the preference for the finest raster and the handling of a missing file are
/// that reader's and not a second copy of them. They are read once, as a grid per region, before
/// the run is planned: the planner is pure, and it is the grid that makes a run repeatable on the
/// same installation.
/// </para>
/// <para>
/// A region the terrain does not cover at all gets no grid and the planner's invented surface; a
/// region it covers in part gets a grid with holes, and the planner falls back to the invented
/// surface only at the points the holes leave unanswered.
/// </para>
/// </remarks>
public static class TestDataTerrainReader
{
    /// <summary>
    /// The grid spacing, in degrees of latitude: about 55 metres. Fine enough that an entrance
    /// placed between nodes is within a few metres of the ground on all but the steepest walls,
    /// and coarse enough that ten massifs read in seconds.
    /// </summary>
    public const double StepLatDeg = 0.0005;

    /// <summary>The smallest share of a region's nodes that must have a height for its grid to be used.</summary>
    private const double MinimumCoverage = 0.5;

    public static async Task<TestDataGround> ReadAsync(
        TerrainRasterIndex index, IDemSampleService sampler, long seed, IReadOnlyList<TestDataRegion> regions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(sampler);
        ArgumentNullException.ThrowIfNull(regions);
        var coverage = await index.ActiveCoverageAsync(ct);
        if (coverage.Rasters.Count == 0)
        {
            return new TestDataGround(seed);
        }

        var grids = new Dictionary<string, TestDataHeightGrid>(StringComparer.Ordinal);
        foreach (var region in regions)
        {
            if (!Overlaps(coverage, region))
            {
                continue;
            }

            var (west, south, east, north) = TestDataGround.GridBox(region);
            var stepLon = StepLatDeg / Math.Cos((south + north) / 2 * Math.PI / 180);
            var columns = (int)Math.Ceiling((east - west) / stepLon) + 1;
            var rows = (int)Math.Ceiling((north - south) / StepLatDeg) + 1;
            var points = TestDataHeightGrid.Nodes(west, south, stepLon, StepLatDeg, columns, rows)
                .Select(n => new DemSamplePoint(n.Lon, n.Lat))
                .ToList();
            var samples = await sampler.SampleAsync(coverage, points, ct);
            var heights = new float[samples.Count];
            var answered = 0;
            for (var i = 0; i < samples.Count; i++)
            {
                if (samples[i].ElevationM is { } h)
                {
                    heights[i] = (float)h;
                    answered++;
                }
                else
                {
                    heights[i] = float.NaN;
                }
            }

            if (answered >= samples.Count * MinimumCoverage)
            {
                grids[region.Code] = new TestDataHeightGrid(west, south, stepLon, StepLatDeg, columns, rows, heights);
            }
        }

        return new TestDataGround(seed, grids);
    }

    private static bool Overlaps(TerrainCoverage coverage, TestDataRegion region) =>
        coverage.Rasters.Any(r => r.West < region.East && r.East > region.West && r.South < region.North && r.North > region.South);
}
