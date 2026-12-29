// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.GroundSearch;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Terrain;

namespace SilexGis.Infrastructure.TerrainSearches;

/// <summary>What is known of the elevation a search over a box would read.</summary>
/// <param name="ResolutionM">
/// The ground spacing of what was measured, in metres: what the build states, or the spacing of its
/// rasters where that is coarser or nothing is stated.
/// </param>
/// <param name="Stated">Whether the build states its spacing. Rasters can be stored finer than anybody measured.</param>
/// <param name="VerticalAccuracyM">The stated vertical error, or null.</param>
public sealed record SearchedElevation(Guid BuildId, double ResolutionM, bool Stated, double? VerticalAccuracyM)
{
    /// <summary>Whether so coarse a spacing leaves only the largest sinkholes to be found.</summary>
    public bool IsCoarse => ResolutionM > TerrainSearchRules.CoarseAboveMeters;

    /// <summary>
    /// Whether an opening the size of an entrance can show in it. Not when nobody has said how
    /// fine the measuring was: the spacing of the stored rasters alone would let a coarse model,
    /// resampled, pass for a fine one.
    /// </summary>
    public bool ShowsEntrances => Stated && ResolutionM <= TerrainSearchRules.EntranceResolutionMeters;

    /// <summary>The elevation in use over a box, or null when there is none there.</summary>
    public static async Task<SearchedElevation?> ReadAsync(
        SilexGisDbContext db,
        TerrainRasterIndex rasters,
        double west,
        double south,
        double east,
        double north,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(rasters);
        var build = await db.TerrainBuilds.AsNoTracking()
            .Where(b => b.IsActive)
            .Select(b => new { b.Id, b.SourceResolutionM, b.VerticalAccuracyM })
            .FirstOrDefaultAsync(ct);
        if (build is null)
        {
            return null;
        }

        var over = (await rasters.CoverageForAsync(build.Id, ct)).Rasters
            .Where(r => r.West < east && r.East > west && r.South < north && r.North > south)
            .ToList();
        if (over.Count == 0)
        {
            return null;
        }

        var spacing = TerrainLandforms.PixelMetres(over.Min(r => r.PixelSizeDegrees), (south + north) / 2d);
        var stated = build.SourceResolutionM is > 0d ? build.SourceResolutionM : null;
        return new SearchedElevation(
            build.Id, Math.Max(stated ?? spacing, spacing), stated is not null, build.VerticalAccuracyM);
    }
}
