// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using OSGeo.GDAL;
using SilexGis.Domain.Potential;
using SilexGis.Domain.Terrain;
using SilexGis.Infrastructure.Geodata;

namespace SilexGis.Infrastructure.Terrain;

/// <summary>The ground over a grid, one height a cell, not-a-number where there is none.</summary>
/// <param name="SourceMeters">The cell size of the finest raster read, in metres on the ground.</param>
public sealed record AreaElevation(float[] Heights, double SourceMeters);

/// <summary>
/// Puts the prepared rasters of a build together over one area, on one grid.
/// </summary>
/// <remarks>
/// <para>
/// A build keeps its elevation as the many rasters it was made from. A slope can be worked out in
/// each of them by itself, but water crosses from one to the next, so what follows it needs the
/// ground in one piece. Rasters of one pixel size are first read as a single surface, so that a
/// cell on the line between two of them is made from both; coarser surfaces are laid down first
/// and finer ones over them, which is the order a height is read in elsewhere: the finest raster
/// that has an answer gives it.
/// </para>
/// <para>
/// Drives the raster library, so it is only called from the terrain lane, and it is synchronous so
/// that the scratch-directory hold it takes never spans an await.
/// </para>
/// </remarks>
public sealed class TerrainAreaElevation
{
    private const double Hole = -32768d;

    static TerrainAreaElevation() => GdalRuntime.Configure();

    /// <summary>Reads the ground over a grid.</summary>
    /// <param name="scratch">A directory of the caller's own, which the caller removes.</param>
    /// <exception cref="TerrainFlowException">There is no elevation there, or it could not be read.</exception>
    public AreaElevation Read(TerrainCoverage coverage, EvidenceGrid grid, string scratch)
    {
        ArgumentNullException.ThrowIfNull(coverage);
        ArgumentNullException.ThrowIfNull(grid);
        GdalDemDerivatives.RequireAbsolute(scratch, nameof(scratch));

        var over = coverage.Rasters
            .Where(r => r.West < grid.East && r.East > grid.West && r.South < grid.North && r.North > grid.South)
            .ToList();
        if (over.Count == 0)
        {
            throw NoElevation();
        }

        using var hold = GdalScratchDirectory.At(scratch);
        var surfaces = new List<Dataset>();
        try
        {
            // Grouped to a part in a million: two rasters of the same product differ in the last
            // digits of their pixel size and are the same size all the same.
            foreach (var group in over
                         .GroupBy(r => (long)Math.Round(Math.Log(r.PixelSizeDegrees) * 1e6d))
                         .OrderByDescending(g => g.Key))
            {
                // The library puts later rasters over earlier ones; the first listed is the one
                // that answers elsewhere, so it goes last.
                surfaces.Add(Joined(
                    [.. group.Select(r => r.Path).Reverse()],
                    Path.Combine(scratch, "surface-" + surfaces.Count.ToString(CultureInfo.InvariantCulture) + ".vrt")));
            }

            Gdal.ErrorReset();
            using var options = new GDALWarpAppOptions(
            [
                "-of", "GTiff", "-t_srs", "EPSG:" + TerrainRasterPreparation.TargetEpsg.ToString(CultureInfo.InvariantCulture),
                "-te", Invariant(grid.West), Invariant(grid.South), Invariant(grid.East), Invariant(grid.North),
                "-ts", grid.Columns.ToString(CultureInfo.InvariantCulture), grid.Rows.ToString(CultureInfo.InvariantCulture),
                "-r", "bilinear", "-ot", "Float32", "-dstnodata", Invariant(Hole),
            ]);
            using var placed = Gdal.Warp(Path.Combine(scratch, "ground.tif"), [.. surfaces], options, null, null)
                ?? throw Unreadable(null);
            var heights = new float[grid.CellCount];
            using (var band = placed.GetRasterBand(1))
            {
                if (band.ReadRaster(0, 0, grid.Columns, grid.Rows, heights, grid.Columns, grid.Rows, 0, 0) != CPLErr.CE_None)
                {
                    throw Unreadable(null);
                }
            }

            var any = false;
            for (var i = 0; i < heights.Length; i++)
            {
                if (heights[i] <= Hole || !float.IsFinite(heights[i]))
                {
                    heights[i] = float.NaN;
                }
                else
                {
                    any = true;
                }
            }

            return any
                ? new AreaElevation(
                    heights, TerrainLandforms.PixelMetres(over.Min(r => r.PixelSizeDegrees), grid.MiddleLatitude))
                : throw NoElevation();
        }
        catch (Exception e) when (e is not TerrainFlowException and not OperationCanceledException)
        {
            throw Unreadable(e);
        }
        finally
        {
            foreach (var surface in surfaces)
            {
                surface.Dispose();
            }
        }
    }

    private static Dataset Joined(string[] paths, string vrt)
    {
        Gdal.ErrorReset();
        if (paths.Length == 1)
        {
            return Gdal.OpenEx(paths[0], (uint)(GdalConst.OF_RASTER | GdalConst.OF_READONLY), null, null, null)
                ?? throw Unreadable(null);
        }

        using var options = new GDALBuildVRTOptions(["-resolution", "highest"]);
        return Gdal.wrapper_GDALBuildVRT_names(vrt, paths, options, null, null) ?? throw Unreadable(null);
    }

    private static TerrainFlowException NoElevation() =>
        new(TerrainFlowFailures.NoElevation, "The installation holds no elevation over that area.");

    // The library's own words can quote a path off the server, so they go to the log only.
    private static TerrainFlowException Unreadable(Exception? inner) => new(
        TerrainFlowFailures.Failed,
        "The elevation over the area could not be read.",
        GdalDemDerivatives.Reason(inner?.Message),
        inner);

    private static string Invariant(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
