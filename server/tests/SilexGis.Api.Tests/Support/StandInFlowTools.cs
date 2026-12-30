// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using OSGeo.GDAL;
using SilexGis.Infrastructure.Analysis;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// Stands in for the six WhiteboxTools tools a water-flow run uses, by working the same surfaces
/// out the plain way: steepest descent to one of eight neighbours, the ground drained as an area a
/// metre, hollows filled from the edge inwards. The two curvatures are a constant each, since
/// only where they land is of interest here. Remembers what it was handed.
/// </summary>
internal sealed class StandInFlowTools : IWhiteboxTools
{
    public const float Plan = 0.02f;
    public const float Profile = -0.01f;

    private const float Hole = -32768f;

    private static readonly int[] StepColumn = [1, 1, 1, 0, -1, -1, -1, 0];
    private static readonly int[] StepRow = [-1, 0, 1, 1, 1, 0, -1, -1];

    public bool Available { get; set; } = true;

    /// <summary>When set, thrown by every run in place of an answer.</summary>
    public Exception? Throws { get; set; }

    /// <summary>What the first runs answer before the tools start working, in order.</summary>
    public Queue<WhiteboxRunResult> First { get; } = [];

    public List<WhiteboxRunRequest> Requests { get; } = [];

    /// <summary>Where every raster handed over said it starts, in its own system.</summary>
    public HashSet<(double East, double North, double Cell)> Origins { get; } = [];

    public string Mode => WhiteboxOptions.ModeLocal;

    public bool IsAvailable => Available;

    public string? UnavailableReason => Available ? null : WhiteboxUnavailable.NotConfigured;

    public string? Version => Available ? "WhiteboxTools 0.0-standin" : null;

    public Task<WhiteboxRunResult> RunAsync(WhiteboxRunRequest request, CancellationToken ct)
    {
        if (WhiteboxRequestRules.Problem(request.Tool, request.Arguments) is { } problem)
        {
            throw new ArgumentException(problem, nameof(request));
        }

        Requests.Add(request);
        if (Throws is { } failure)
        {
            throw failure;
        }

        var output = Path.Combine(request.WorkDirectory, request.Arguments.Single(a => a.Kind == WhiteboxArgumentKind.Output).Value!);
        if (File.Exists(output))
        {
            throw new ArgumentException("The output is already there.", nameof(request));
        }

        if (First.TryDequeue(out var early))
        {
            // What a stopped program leaves behind.
            File.WriteAllText(output, "half a raster");
            return Task.FromResult(early);
        }

        var (cells, columns, rows, transform, projection) = Read(
            Path.Combine(request.WorkDirectory, request.Arguments.Single(a => a.Kind == WhiteboxArgumentKind.Input).Value!));
        Origins.Add((transform[0], transform[3], transform[1]));
        var cell = transform[1];
        var answer = request.Tool switch
        {
            "FillDepressions" => Has(request, "max_depth") ? cells : Filled(cells, columns, rows),
            "D8Pointer" => Pointers(cells, columns, rows),
            "D8FlowAccumulation" => Drained(cells, columns, rows, cell),
            "Slope" => Slopes(cells, columns, rows, cell),
            "PlanCurvature" => Array.ConvertAll(cells, h => h == Hole ? Hole : Plan),
            "ProfileCurvature" => Array.ConvertAll(cells, h => h == Hole ? Hole : Profile),
            _ => throw new ArgumentOutOfRangeException(nameof(request), request.Tool, null),
        };
        Write(output, answer, columns, rows, transform, projection);
        return Task.FromResult(new WhiteboxRunResult(true, 0, [Path.GetFileName(output)], ""));
    }

    public static double? Number(WhiteboxRunRequest request, string name) =>
        request.Arguments.FirstOrDefault(a => a.Name == name) is { Value: { } value }
            ? double.Parse(value, CultureInfo.InvariantCulture)
            : null;

    private static bool Has(WhiteboxRunRequest request, string name) => request.Arguments.Any(a => a.Name == name);

    private static IEnumerable<(int Cell, int Step)> Around(int cell, int columns, int rows)
    {
        for (var step = 0; step < 8; step++)
        {
            var (column, row) = ((cell % columns) + StepColumn[step], (cell / columns) + StepRow[step]);
            if (column >= 0 && column < columns && row >= 0 && row < rows)
            {
                yield return ((row * columns) + column, step);
            }
        }
    }

    private static float[] Filled(float[] heights, int columns, int rows)
    {
        var filled = (float[])heights.Clone();
        var reached = new bool[heights.Length];
        var next = new PriorityQueue<int, float>();
        for (var cell = 0; cell < heights.Length; cell++)
        {
            if (heights[cell] == Hole)
            {
                reached[cell] = true;
            }
            else if (Around(cell, columns, rows).Count(n => heights[n.Cell] != Hole) < 8)
            {
                reached[cell] = true;
                next.Enqueue(cell, heights[cell]);
            }
        }

        while (next.TryDequeue(out var cell, out _))
        {
            foreach (var (neighbour, _) in Around(cell, columns, rows))
            {
                if (!reached[neighbour])
                {
                    reached[neighbour] = true;
                    filled[neighbour] = Math.Max(heights[neighbour], filled[cell] + 0.001f);
                    next.Enqueue(neighbour, filled[neighbour]);
                }
            }
        }

        return filled;
    }

    private static float[] Pointers(float[] heights, int columns, int rows)
    {
        var pointers = new float[heights.Length];
        for (var cell = 0; cell < heights.Length; cell++)
        {
            var steepest = 0d;
            pointers[cell] = heights[cell] == Hole ? Hole : 0f;
            foreach (var (neighbour, step) in Around(cell, columns, rows))
            {
                if (heights[cell] == Hole || heights[neighbour] == Hole)
                {
                    continue;
                }

                var fall = (heights[cell] - heights[neighbour]) / (step % 2 == 0 ? Math.Sqrt(2d) : 1d);
                if (fall > steepest)
                {
                    steepest = fall;
                    pointers[cell] = 1 << step;
                }
            }
        }

        return pointers;
    }

    private static float[] Drained(float[] pointers, int columns, int rows, double cellMeters)
    {
        var drained = Array.ConvertAll(pointers, p => p == Hole ? Hole : 0f);
        for (var start = 0; start < pointers.Length; start++)
        {
            for (var cell = start; pointers[cell] != Hole;)
            {
                drained[cell] += (float)cellMeters;
                if (pointers[cell] == 0f)
                {
                    break;
                }

                var step = System.Numerics.BitOperations.TrailingZeroCount((int)pointers[cell]);
                cell = (((cell / columns) + StepRow[step]) * columns) + (cell % columns) + StepColumn[step];
            }
        }

        return drained;
    }

    private static float[] Slopes(float[] heights, int columns, int rows, double cellMeters)
    {
        var slopes = new float[heights.Length];
        for (var cell = 0; cell < heights.Length; cell++)
        {
            float At(int column, int row)
            {
                var height = heights[(Math.Clamp(row, 0, rows - 1) * columns) + Math.Clamp(column, 0, columns - 1)];
                return height == Hole ? heights[cell] : height;
            }

            var (c, r) = (cell % columns, cell / columns);
            var east = (At(c + 1, r) - At(c - 1, r)) / (2d * cellMeters);
            var south = (At(c, r + 1) - At(c, r - 1)) / (2d * cellMeters);
            slopes[cell] = heights[cell] == Hole
                ? Hole
                : (float)(Math.Atan(Math.Sqrt((east * east) + (south * south))) * 180d / Math.PI);
        }

        return slopes;
    }

    private static (float[] Cells, int Columns, int Rows, double[] Transform, string Projection) Read(string path)
    {
        using var file = Gdal.Open(path, Access.GA_ReadOnly);
        var cells = new float[file.RasterXSize * file.RasterYSize];
        using var band = file.GetRasterBand(1);
        band.ReadRaster(0, 0, file.RasterXSize, file.RasterYSize, cells, file.RasterXSize, file.RasterYSize, 0, 0);
        var transform = new double[6];
        file.GetGeoTransform(transform);
        return (cells, file.RasterXSize, file.RasterYSize, transform, file.GetProjection());
    }

    private static void Write(string path, float[] cells, int columns, int rows, double[] transform, string projection)
    {
        using var file = Gdal.GetDriverByName("GTiff").Create(path, columns, rows, 1, DataType.GDT_Float32, null);
        file.SetGeoTransform(transform);
        file.SetProjection(projection);
        using var band = file.GetRasterBand(1);
        band.SetNoDataValue(Hole);
        band.WriteRaster(0, 0, columns, rows, cells, columns, rows, 0, 0);
        file.FlushCache();
    }
}
