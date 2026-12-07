// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.TestData;

/// <summary>
/// The ground heights of one region, read once from the installation's terrain before a run is
/// planned: a regular grid in longitude and latitude, row 0 at the south edge.
/// </summary>
/// <remarks>
/// The planner is pure and synchronous, and it asks for thousands of heights in an order nobody
/// can predict (every passage of every cave is kept under the ground above it). So the heights are
/// read in one batch beforehand and the planner interpolates between them. A cell the terrain had
/// no value for is <see cref="float.NaN"/>.
/// </remarks>
public sealed class TestDataHeightGrid
{
    private readonly float[] heights;

    public TestDataHeightGrid(double west, double south, double stepLon, double stepLat, int columns, int rows, float[] heights)
    {
        ArgumentNullException.ThrowIfNull(heights);
        if (columns < 2 || rows < 2 || heights.Length != columns * rows || stepLon <= 0 || stepLat <= 0)
        {
            throw new ArgumentException("A height grid needs at least two rows and two columns, positive steps and one height per node.");
        }

        West = west;
        South = south;
        StepLon = stepLon;
        StepLat = stepLat;
        Columns = columns;
        Rows = rows;
        this.heights = heights;
    }

    public double West { get; }

    public double South { get; }

    public double StepLon { get; }

    public double StepLat { get; }

    public int Columns { get; }

    public int Rows { get; }

    public double East => West + ((Columns - 1) * StepLon);

    public double North => South + ((Rows - 1) * StepLat);

    /// <summary>The longitude and latitude of every node, row by row from the south-west corner.</summary>
    public static IEnumerable<(double Lon, double Lat)> Nodes(double west, double south, double stepLon, double stepLat, int columns, int rows)
    {
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < columns; c++)
            {
                yield return (west + (c * stepLon), south + (r * stepLat));
            }
        }
    }

    /// <summary>
    /// The height at a point, interpolated between the four nodes around it; null outside the grid,
    /// or where none of those four has a value. Where only some do, the nearest of them answers.
    /// </summary>
    public double? At(double lon, double lat)
    {
        var x = (lon - West) / StepLon;
        var y = (lat - South) / StepLat;
        if (double.IsNaN(x) || double.IsNaN(y) || x < 0 || y < 0 || x > Columns - 1 || y > Rows - 1)
        {
            return null;
        }

        var c0 = Math.Min((int)x, Columns - 2);
        var r0 = Math.Min((int)y, Rows - 2);
        var fx = x - c0;
        var fy = y - r0;
        var h00 = heights[(r0 * Columns) + c0];
        var h10 = heights[(r0 * Columns) + c0 + 1];
        var h01 = heights[((r0 + 1) * Columns) + c0];
        var h11 = heights[((r0 + 1) * Columns) + c0 + 1];
        if (!float.IsNaN(h00) && !float.IsNaN(h10) && !float.IsNaN(h01) && !float.IsNaN(h11))
        {
            var south = h00 + ((h10 - h00) * fx);
            var north = h01 + ((h11 - h01) * fx);
            return south + ((north - south) * fy);
        }

        var nearest = new[] { (h00, fx + fy), (h10, 1 - fx + fy), (h01, fx + 1 - fy), (h11, 2 - fx - fy) }
            .Where(n => !float.IsNaN(n.Item1))
            .OrderBy(n => n.Item2)
            .Select(n => (double?)n.Item1)
            .FirstOrDefault();
        return nearest;
    }
}

/// <summary>
/// Where the ground is, for the planner: the installation's real terrain where it was read, an
/// invented smooth surface everywhere else.
/// </summary>
public sealed class TestDataGround
{
    private readonly long seed;
    private readonly IReadOnlyDictionary<string, TestDataHeightGrid> grids;

    public TestDataGround(long seed, IReadOnlyDictionary<string, TestDataHeightGrid>? grids = null)
    {
        this.seed = seed;
        this.grids = grids ?? new Dictionary<string, TestDataHeightGrid>();
    }

    /// <summary>The regions whose heights come from real terrain.</summary>
    public IReadOnlyCollection<string> MeasuredRegions => [.. grids.Keys];

    public double HeightAt(TestDataRegion region, double lon, double lat)
    {
        ArgumentNullException.ThrowIfNull(region);
        return grids.TryGetValue(region.Code, out var grid) && grid.At(lon, lat) is { } height
            ? height
            : TestDataPlanner.SurfaceHeight(region, seed, lon, lat);
    }

    /// <summary>
    /// The box a region's grid is read over: the region's own box with a margin, because entrances
    /// lie a few hundred metres apart and a long cave's passages reach kilometres from its entrance.
    /// </summary>
    public static (double West, double South, double East, double North) GridBox(TestDataRegion region)
    {
        ArgumentNullException.ThrowIfNull(region);
        const double margin = 0.04;
        return (region.West - margin, region.South - margin, region.East + margin, region.North + margin);
    }
}
