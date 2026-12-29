// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Options;
using OSGeo.GDAL;
using OSGeo.OSR;
using SilexGis.Domain.Potential;
using SilexGis.Domain.Terrain;
using SilexGis.Infrastructure.Analysis;
using SilexGis.Infrastructure.Geodata;

namespace SilexGis.Infrastructure.Terrain;

/// <summary>What the analysis program works out over one grid of heights.</summary>
/// <param name="Directions">See <see cref="TerrainFlowDirections"/>.</param>
/// <param name="Upslope">How many cells drain through each cell, itself included.</param>
public sealed record TerrainFlowSurfaceSet(
    byte[] Directions, float[] Upslope, float[] SlopeDegrees, float[] PlanCurvature, float[] ProfileCurvature);

/// <summary>
/// Has WhiteboxTools work out where water runs over a grid of heights, and how the ground bends.
/// </summary>
/// <remarks>
/// <para>
/// <b>The program is never told where the ground is.</b> It is handed the heights on a grid of
/// square metres that always starts at the same made-up corner of a made-up place, so nothing in
/// the files it reads says which area of the world is being looked at. The cells it hands back are
/// matched to the ground here, by their order.
/// </para>
/// <para>
/// <b>Two grounds.</b> Water is routed over the heights as the run asks for them to be prepared:
/// level stretches given a fall too small to matter towards where they drain, and closed hollows
/// either kept or filled. Slope and curvature are measured on the heights as they are, because a
/// filled hollow is a level the ground does not have.
/// </para>
/// </remarks>
public sealed class TerrainFlowAnalysis(IWhiteboxTools tools, IOptions<WhiteboxOptions> options)
{
    /// <summary>
    /// The fall given to a level stretch, in metres a cell. The heights are single-precision
    /// numbers, which at two thousand metres are a tenth of a millimetre apart; the program works
    /// in double precision and writes in it, so a hundredth of a millimetre survives.
    /// </summary>
    private const double FlatFallMeters = 0.00001;

    private const float Hole = -32768f;

    // Any projected system in metres and any corner inside it would do; these two never change.
    private const int PlainGridEpsg = 32631;
    private const double PlainEasting = 500_000d;
    private const double PlainNorthing = 5_000_000d;

    private const string HeightsFile = "heights.tif";
    private const string RoutedFile = "routed.tif";
    private const string DirectionsFile = "directions.tif";
    private const string UpslopeFile = "upslope.tif";
    private const string SlopeFile = "slope.tif";
    private const string PlanFile = "plan.tif";
    private const string ProfileFile = "profile.tif";

    static TerrainFlowAnalysis() => GdalRuntime.Configure();

    public bool IsAvailable => tools.IsAvailable;

    public string? ToolVersion => tools.IsAvailable ? tools.Version : null;

    /// <summary>Works out the surfaces of one grid of heights.</summary>
    /// <param name="heights">Row by row from the north-west, not-a-number for a hole.</param>
    /// <param name="shallowMeters">Used when hollows are kept: how deep one may be and still be filled.</param>
    /// <param name="scratch">A directory of the caller's own, empty, which the caller removes.</param>
    /// <exception cref="TerrainFlowException">The program is not there, ran out of time or failed.</exception>
    public async Task<TerrainFlowSurfaceSet> ComputeAsync(
        EvidenceGrid grid,
        float[] heights,
        TerrainFlowDepressions depressions,
        double shallowMeters,
        string scratch,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(heights);
        GdalDemDerivatives.RequireAbsolute(scratch, nameof(scratch));
        if (heights.Length != grid.CellCount)
        {
            throw new ArgumentException("One height for every cell of the grid.", nameof(heights));
        }

        if (!tools.IsAvailable)
        {
            throw Unavailable(null);
        }

        using (GdalScratchDirectory.At(scratch))
        {
            WriteHeights(Path.Combine(scratch, HeightsFile), grid, heights);
        }

        var fill = new List<WhiteboxArgument>
        {
            WhiteboxArgument.Input("dem", HeightsFile),
            WhiteboxArgument.Output("output", RoutedFile),
            WhiteboxArgument.Switch("fix_flats"),
            WhiteboxArgument.Number("flat_increment", FlatFallMeters),
        };
        if (depressions == TerrainFlowDepressions.Keep)
        {
            // Hollows deeper than this are left as they are; without it every one is filled.
            fill.Add(WhiteboxArgument.Number("max_depth", shallowMeters));
        }

        await RunAsync("FillDepressions", fill);
        await RunAsync("D8Pointer", [WhiteboxArgument.Input("dem", RoutedFile), WhiteboxArgument.Output("output", DirectionsFile)]);
        await RunAsync(
            "D8FlowAccumulation",
            [
                WhiteboxArgument.Input("input", DirectionsFile),
                WhiteboxArgument.Output("output", UpslopeFile),
                WhiteboxArgument.Switch("pntr"),
            ]);
        await RunAsync("Slope", OnHeights(SlopeFile));
        await RunAsync("PlanCurvature", OnHeights(PlanFile));
        await RunAsync("ProfileCurvature", OnHeights(ProfileFile));

        using (GdalScratchDirectory.At(scratch))
        {
            var pointers = ReadCells(Path.Combine(scratch, DirectionsFile), grid);
            var directions = new byte[pointers.Length];
            for (var i = 0; i < pointers.Length; i++)
            {
                var direction = float.IsNaN(pointers[i]) || float.IsNaN(heights[i]) ? TerrainFlowDirections.NoGround : (int)pointers[i];
                if (!TerrainFlowDirections.IsDirection(direction))
                {
                    throw Failed("The analysis program gave a direction that is not one.", null);
                }

                directions[i] = (byte)direction;
            }

            // The program answers with the area drained per metre of cell width, whatever its help
            // says of cells: a cell nothing drains into holds one cell's side.
            var upslope = ReadCells(Path.Combine(scratch, UpslopeFile), grid);
            for (var i = 0; i < upslope.Length; i++)
            {
                upslope[i] = directions[i] == TerrainFlowDirections.NoGround
                    ? float.NaN
                    : MathF.Round(upslope[i] / (float)grid.CellMeters);
            }

            return new TerrainFlowSurfaceSet(
                directions,
                upslope,
                ReadCells(Path.Combine(scratch, SlopeFile), grid),
                ReadCells(Path.Combine(scratch, PlanFile), grid),
                ReadCells(Path.Combine(scratch, ProfileFile), grid));
        }

        async Task RunAsync(string tool, IReadOnlyList<WhiteboxArgument> arguments)
        {
            WhiteboxRunResult result;
            try
            {
                result = await tools.RunSteadilyAsync(
                    new WhiteboxRunRequest(scratch, tool, arguments, options.Value.Timeout), ct);
            }
            catch (WhiteboxUnavailableException e)
            {
                throw Unavailable(e);
            }
            catch (TimeoutException e)
            {
                throw new TerrainFlowException(
                    TerrainFlowFailures.AnalysisTimedOut,
                    "The run took longer than this installation allows. A larger cell takes less time.",
                    inner: e);
            }

            if (!result.Succeeded)
            {
                throw Failed("The analysis program could not finish the run.", $"{tool}: {result.OutputTail}");
            }
        }
    }

    private static WhiteboxArgument[] OnHeights(string output) =>
        [WhiteboxArgument.Input("dem", HeightsFile), WhiteboxArgument.Output("output", output)];

    private static void WriteHeights(string path, EvidenceGrid grid, float[] heights)
    {
        var cells = Array.ConvertAll(heights, h => float.IsNaN(h) ? Hole : h);
        Gdal.ErrorReset();
        using var file = Gdal.GetDriverByName("GTiff").Create(
            path, grid.Columns, grid.Rows, 1, DataType.GDT_Float32, ["COMPRESS=NONE", "TILED=NO"])
            ?? throw Failed("The heights could not be prepared.", GdalDemDerivatives.Reason(null));
        file.SetGeoTransform([PlainEasting, grid.CellMeters, 0d, PlainNorthing, 0d, -grid.CellMeters]);
        using (var reference = new SpatialReference(string.Empty))
        {
            reference.ImportFromEPSG(PlainGridEpsg);
            reference.ExportToWkt(out var wkt, null);
            file.SetProjection(wkt);
        }

        using var band = file.GetRasterBand(1);
        band.SetNoDataValue(Hole);
        if (band.WriteRaster(0, 0, grid.Columns, grid.Rows, cells, grid.Columns, grid.Rows, 0, 0) != CPLErr.CE_None)
        {
            throw Failed("The heights could not be prepared.", GdalDemDerivatives.Reason(null));
        }

        file.FlushCache();
    }

    private static float[] ReadCells(string path, EvidenceGrid grid)
    {
        Gdal.ErrorReset();
        using var file = Gdal.OpenEx(path, (uint)(GdalConst.OF_RASTER | GdalConst.OF_READONLY), null, null, null);
        if (file is null || file.RasterXSize != grid.Columns || file.RasterYSize != grid.Rows || file.RasterCount != 1)
        {
            throw Failed("The analysis program wrote something that is not the grid it was given.", GdalDemDerivatives.Reason(null));
        }

        var cells = new float[grid.CellCount];
        using var band = file.GetRasterBand(1);
        if (band.ReadRaster(0, 0, grid.Columns, grid.Rows, cells, grid.Columns, grid.Rows, 0, 0) != CPLErr.CE_None)
        {
            throw Failed("What the analysis program wrote could not be read.", GdalDemDerivatives.Reason(null));
        }

        band.GetNoDataValue(out var declared, out var has);
        for (var i = 0; i < cells.Length; i++)
        {
            if (!float.IsFinite(cells[i]) || cells[i] == Hole || (has != 0 && cells[i] == (float)declared))
            {
                cells[i] = float.NaN;
            }
        }

        return cells;
    }

    private static TerrainFlowException Unavailable(Exception? inner) => new(
        TerrainFlowFailures.AnalysisUnavailable,
        "Water flow is worked out by WhiteboxTools, which did not answer or is not run by this installation at the moment.",
        inner: inner);

    private static TerrainFlowException Failed(string message, string? tail) =>
        new(TerrainFlowFailures.Failed, message, tail);
}
