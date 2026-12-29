// SPDX-License-Identifier: AGPL-3.0-or-later
using OSGeo.GDAL;
using SilexGis.Domain.Tests;
using SilexGis.Infrastructure.Analysis;
using SilexGis.Infrastructure.TerrainSearches;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// Stands in for the two WhiteboxTools steps a search of the ground runs: reads the raster it is
/// handed and writes the filled heights, or the gathered water, worked out by the tests' own slow
/// and exact versions. What it writes has the real program's number formats and units.
/// </summary>
internal sealed class FillingWhiteboxTools : IWhiteboxTools
{
    public const string FakeVersion = "WhiteboxTools 0.0-filling";

    /// <summary>The names of the tools run, in order.</summary>
    public List<string> Ran { get; } = [];

    /// <summary>The place written in the last raster handed over: where its north-west corner is said to be.</summary>
    public (double X, double Y) HandedOrigin { get; private set; }

    /// <summary>When set, no run is made and this is thrown.</summary>
    public Exception? FailWith { get; set; }

    /// <summary>How many of the next runs stop on the program's own fault, as it does on a busy machine.</summary>
    public int Stumbles { get; set; }

    /// <summary>How long such a run takes before it stops.</summary>
    public TimeSpan StumbleAfter { get; init; }

    /// <summary>The time each run was given, in order.</summary>
    public List<TimeSpan> Given { get; } = [];

    public bool IsAvailable { get; set; } = true;

    public string Mode => WhiteboxOptions.ModeLocal;

    public string? UnavailableReason => IsAvailable ? null : "test_unavailable";

    public string? Version => FakeVersion;

    public Task<WhiteboxRunResult> RunAsync(WhiteboxRunRequest request, CancellationToken ct)
    {
        if (WhiteboxRequestRules.Problem(request.Tool, request.Arguments) is { } problem)
        {
            throw new ArgumentException(problem, nameof(request));
        }

        if (FailWith is not null)
        {
            throw FailWith;
        }

        Ran.Add(request.Tool);
        Given.Add(request.Timeout);
        if (Stumbles > 0)
        {
            Stumbles--;
            Thread.Sleep(StumbleAfter);
            System.IO.File.WriteAllText(Path.Combine(request.WorkDirectory, File(WhiteboxArgumentKind.Output)), "half a raster");
            return Task.FromResult(new WhiteboxRunResult(false, 101, [], "thread 'main' panicked: Error unwrapping 'output'"));
        }

        var input = Path.Combine(request.WorkDirectory, File(WhiteboxArgumentKind.Input));
        var output = File(WhiteboxArgumentKind.Output);
        using var dem = Gdal.Open(input, Access.GA_ReadOnly);
        var transform = new double[6];
        dem.GetGeoTransform(transform);
        HandedOrigin = (transform[0], transform[3]);

        var grid = InventedGround.Grid(dem.RasterXSize, dem.RasterYSize, transform[1]);
        var heights = new float[grid.CellCount];
        using (var band = dem.GetRasterBand(1))
        {
            band.ReadRaster(0, 0, grid.Columns, grid.Rows, heights, grid.Columns, grid.Rows, 0, 0);
        }

        heights = Array.ConvertAll(heights, h => h == -32768f ? float.NaN : h);
        var filling = request.Tool == GroundFilling.FillTool;
        var values = filling
            ? InventedGround.Filled(grid, heights)
            // Cells times the cell's side, as the program writes it, and not an area.
            : Array.ConvertAll(InventedGround.Drained(grid, heights), a => (float)(a / transform[1]));
        values = Array.ConvertAll(values, v => float.IsNaN(v) ? -32768f : v);

        using var written = Gdal.GetDriverByName("GTiff").Create(
            Path.Combine(request.WorkDirectory, output),
            grid.Columns,
            grid.Rows,
            1,
            filling ? DataType.GDT_Float64 : DataType.GDT_Float32,
            null);
        written.SetGeoTransform(transform);
        written.SetProjection(dem.GetProjection());
        using (var band = written.GetRasterBand(1))
        {
            band.SetNoDataValue(-32768);
            band.WriteRaster(0, 0, grid.Columns, grid.Rows, values, grid.Columns, grid.Rows, 0, 0);
        }

        written.FlushCache();
        return Task.FromResult(new WhiteboxRunResult(true, 0, [output], "done"));

        string File(WhiteboxArgumentKind kind) => request.Arguments.Single(a => a.Kind == kind).Value!;
    }
}
