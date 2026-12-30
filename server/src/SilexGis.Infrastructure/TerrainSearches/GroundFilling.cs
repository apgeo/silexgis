// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Options;
using OSGeo.GDAL;
using OSGeo.OSR;
using SilexGis.Domain.GroundSearch;
using SilexGis.Domain.Potential;
using SilexGis.Infrastructure.Analysis;
using SilexGis.Infrastructure.Geodata;

namespace SilexGis.Infrastructure.TerrainSearches;

/// <summary>What the analysis program made of a grid of heights.</summary>
/// <param name="FilledM">The heights with every closed depression filled to where it spills; not-a-number where the height is unknown.</param>
/// <param name="DrainedM2">The ground draining through each cell of the unfilled ground, when asked for.</param>
/// <param name="ToolVersion">The program and its version, or null when it cannot say.</param>
public sealed record FilledGround(float[] FilledM, float[]? DrainedM2, string? ToolVersion);

/// <summary>
/// Has WhiteboxTools fill the closed depressions of a grid of heights, and work out where its water
/// gathers.
/// </summary>
/// <remarks>
/// <para>
/// <b>The program is not told where the ground is.</b> It needs a projected system and a cell in
/// metres, so it is given the heights cell for cell on a square metric grid at a made-up place. The
/// grid searched is already square on the ground, so nothing is resampled and what comes back
/// belongs to the same cells.
/// </para>
/// <para>
/// The depth of a depression is worked out here, from the filled heights, and not taken from the
/// program's own depth tool, which now and then crashes on ground it can fill.
/// </para>
/// </remarks>
public sealed class GroundFilling(IWhiteboxTools tools, IOptions<WhiteboxOptions> options)
{
    /// <summary>The names WhiteboxTools knows the two steps by.</summary>
    public const string FillTool = "FillDepressionsWangAndLiu";
    public const string DrainageTool = "D8FlowAccumulation";

    private const string ElevationFile = "elevation.tif";
    private const string FilledFile = "filled.tif";
    private const string DrainageFile = "drainage.tif";

    /// <summary>The hole marker handed to the program; no height on land is near it.</summary>
    private const double Hole = -32768d;

    // Any projected system does; the origin is the same for every search.
    private const int NominalEpsg = 32631;
    private const double NominalEasting = 500_000d;
    private const double NominalNorthing = 1_000_000d;

    static GroundFilling() => GdalRuntime.Configure();

    /// <summary>Whether this installation can search the ground at all.</summary>
    public bool IsAvailable => tools.IsAvailable;

    /// <summary>Why it cannot, as a stable code, or null when it can.</summary>
    public string? UnavailableReason => tools.IsAvailable ? null : tools.UnavailableReason;

    /// <param name="directory">An empty directory of the run's own; the caller removes it.</param>
    /// <param name="elevation">The heights in metres, one per cell, not-a-number where unknown.</param>
    /// <exception cref="TerrainSearchException">
    /// The program is not available, took too long or failed. The message is this application's own
    /// sentence and never what the program printed, which can name paths on the server.
    /// </exception>
    public async Task<FilledGround> FillAsync(
        string directory, EvidenceGrid grid, float[] elevation, bool withDrainage, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(elevation);
        if (!tools.IsAvailable)
        {
            throw Unavailable(null);
        }

        Write(Path.Combine(directory, ElevationFile), grid, elevation);
        await RunAsync(
            directory,
            FillTool,
            [WhiteboxArgument.Input("dem", ElevationFile), WhiteboxArgument.Output("output", FilledFile)],
            ct);
        var filled = Read(Path.Combine(directory, FilledFile), grid);

        float[]? drained = null;
        if (withDrainage)
        {
            await RunAsync(
                directory,
                DrainageTool,
                [WhiteboxArgument.Input("input", ElevationFile), WhiteboxArgument.Output("output", DrainageFile)],
                ct);
            drained = Read(Path.Combine(directory, DrainageFile), grid);
            for (var i = 0; i < drained.Length; i++)
            {
                // The program counts cells times the cell's side; once more the side makes it an area.
                drained[i] *= (float)grid.CellMeters;
            }
        }

        return new FilledGround(filled, drained, tools.Version);
    }

    private async Task RunAsync(
        string directory, string tool, IReadOnlyList<WhiteboxArgument> arguments, CancellationToken ct)
    {
        WhiteboxRunResult result;
        try
        {
            result = await tools.RunSteadilyAsync(
                new WhiteboxRunRequest(directory, tool, arguments, options.Value.Timeout), ct);
        }
        catch (WhiteboxUnavailableException e)
        {
            throw Unavailable(e);
        }
        catch (TimeoutException e)
        {
            throw new TerrainSearchException(
                TerrainSearchFailures.AnalysisTimedOut,
                "The search took longer than this installation allows. A smaller area or a larger cell takes less time.",
                e);
        }

        if (!result.Succeeded)
        {
            throw Broken();
        }
    }

    private static void Write(string path, EvidenceGrid grid, float[] elevation)
    {
        var cells = Array.ConvertAll(elevation, v => float.IsNaN(v) ? (float)Hole : v);
        using var raster = Gdal.GetDriverByName("GTiff").Create(
            path, grid.Columns, grid.Rows, 1, DataType.GDT_Float32, ["COMPRESS=NONE", "TILED=NO"]);
        if (raster is null)
        {
            throw Broken();
        }

        raster.SetGeoTransform([NominalEasting, grid.CellMeters, 0d, NominalNorthing, 0d, -grid.CellMeters]);
        using (var reference = new SpatialReference(string.Empty))
        {
            reference.ImportFromEPSG(NominalEpsg);
            reference.ExportToWkt(out var wkt, null);
            raster.SetProjection(wkt);
        }

        using var band = raster.GetRasterBand(1);
        band.SetNoDataValue(Hole);
        if (band.WriteRaster(0, 0, grid.Columns, grid.Rows, cells, grid.Columns, grid.Rows, 0, 0) != CPLErr.CE_None)
        {
            throw Broken();
        }

        raster.FlushCache();
    }

    private static float[] Read(string path, EvidenceGrid grid)
    {
        using var raster = Gdal.OpenEx(path, (uint)(GdalConst.OF_RASTER | GdalConst.OF_READONLY), null, null, null);
        if (raster is null || raster.RasterXSize != grid.Columns || raster.RasterYSize != grid.Rows)
        {
            throw Broken();
        }

        using var band = raster.GetRasterBand(1);
        var values = new float[grid.CellCount];
        if (band.ReadRaster(0, 0, grid.Columns, grid.Rows, values, grid.Columns, grid.Rows, 0, 0) != CPLErr.CE_None)
        {
            throw Broken();
        }

        band.GetNoDataValue(out var stated, out var hasNoData);
        var hole = hasNoData != 0 ? (float)stated : (float)Hole;
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] == hole)
            {
                values[i] = float.NaN;
            }
        }

        return values;
    }

    private static TerrainSearchException Unavailable(Exception? inner) => new(
        TerrainSearchFailures.AnalysisUnavailable,
        "The ground is searched with WhiteboxTools, which this installation cannot run at the moment. "
        + "Ask again once the administrator has set it up.",
        inner);

    private static TerrainSearchException Broken() => new(
        TerrainSearchFailures.Failed, "The analysis program did not give back ground this search can be read from.");
}
