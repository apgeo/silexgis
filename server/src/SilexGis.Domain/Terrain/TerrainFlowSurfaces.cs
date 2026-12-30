// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Potential;

namespace SilexGis.Domain.Terrain;

/// <summary>One picture's numbers over the area, and the range it is coloured over.</summary>
/// <param name="Cells">How many cells of the area it has a value for.</param>
/// <param name="Low">Where the colours start: values below take the first colour.</param>
/// <param name="High">Where they end.</param>
public sealed record TerrainFlowProductSummary(
    TerrainFlowProduct Product, int Cells, double? Minimum, double? Maximum, double Low, double High);

/// <summary>What a water-flow run found.</summary>
/// <param name="AreaCells">How many cells lie inside the area.</param>
/// <param name="EdgeFedCells">
/// How many of them take in water from beyond the computed ground, or from a hole in the
/// elevation: what drains through them is at least what is shown, and may be more.
/// </param>
/// <param name="Sinks">
/// How many places inside the area water runs into and does not leave, a level floor counting once.
/// </param>
/// <param name="SourceMeters">The cell size of the finest elevation read, in metres on the ground.</param>
/// <param name="ToolVersion">The analysis program and its version.</param>
public sealed record TerrainFlowSummary(
    int AreaCells,
    int EdgeFedCells,
    int Sinks,
    double SourceMeters,
    string? ToolVersion,
    IReadOnlyList<TerrainFlowProductSummary> Products)
{
    public static string Serialize(TerrainFlowSummary summary) =>
        JsonSerializer.Serialize(summary, JsonSerializerOptions.Web);

    /// <summary>The stored summary, or null for a run that has none yet.</summary>
    public static TerrainFlowSummary? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var read = JsonSerializer.Deserialize<TerrainFlowSummary>(json, JsonSerializerOptions.Web);
            return read?.Products is null ? null : read;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// Turns what the analysis program works out — how many cells drain through each cell, how steep
/// it is, how it curves — into the pictures a run keeps.
/// </summary>
public static class TerrainFlowSurfaces
{
    /// <summary>
    /// The tightest bend stored, in 1/metres. On nearly level ground the contour lines a curvature
    /// is measured on lose their meaning and the number runs away; a bend of a millimetre says
    /// nothing a bend of a centimetre does not, and an unbounded one could meet the value that
    /// stands for "no answer".
    /// </summary>
    private const float MaxCurvature = 1_000f;

    /// <summary>
    /// The ground draining through each cell, the cell itself included, as log10 of square metres.
    /// </summary>
    /// <remarks>
    /// Drawn as a logarithm because the numbers run from one cell to the whole area: on an even
    /// scale every valley but the largest would be the colour of a hillside.
    /// </remarks>
    public static float[] LogArea(IReadOnlyList<float> cellsUpslope, double cellMeters)
    {
        ArgumentNullException.ThrowIfNull(cellsUpslope);
        var cellArea = Math.Log10(cellMeters * cellMeters);
        var values = new float[cellsUpslope.Count];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = cellsUpslope[i] > 0f ? (float)(Math.Log10(cellsUpslope[i]) + cellArea) : float.NaN;
        }

        return values;
    }

    /// <summary>
    /// The topographic wetness index of Beven and Kirkby: ln(a / tan β), with a the ground draining
    /// through a cell per metre of its width and β its slope.
    /// </summary>
    /// <remarks>Level ground has no answer: the index has no upper end there.</remarks>
    public static float[] Wetness(IReadOnlyList<float> cellsUpslope, IReadOnlyList<float> slopeDegrees, double cellMeters)
    {
        ArgumentNullException.ThrowIfNull(cellsUpslope);
        ArgumentNullException.ThrowIfNull(slopeDegrees);
        if (cellsUpslope.Count != slopeDegrees.Count)
        {
            throw new ArgumentException("One slope for every cell.", nameof(slopeDegrees));
        }

        var values = new float[cellsUpslope.Count];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = cellsUpslope[i] > 0f && slopeDegrees[i] > 0f
                ? (float)Math.Log(cellsUpslope[i] * cellMeters / Math.Tan(slopeDegrees[i] * Math.PI / 180d))
                : float.NaN;
        }

        return values;
    }

    /// <summary>A curvature as it is stored: the program's number, held inside a bound.</summary>
    public static float[] Curvature(IReadOnlyList<float> computed)
    {
        ArgumentNullException.ThrowIfNull(computed);
        var values = new float[computed.Count];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = float.IsNaN(computed[i]) ? float.NaN : Math.Clamp(computed[i], -MaxCurvature, MaxCurvature);
        }

        return values;
    }

    /// <summary>Takes the value of every cell outside the area away, in place.</summary>
    public static void KeepInside(float[] values, bool[] inside)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(inside);
        for (var i = 0; i < values.Length; i++)
        {
            if (!inside[i])
            {
                values[i] = float.NaN;
            }
        }
    }

    /// <summary>
    /// One picture's least and greatest value and the range it is coloured over: the whole range
    /// for drained ground, the middle ninety-six percent for wetness, and for a curvature the same
    /// distance either side of nought, so that nought is always the middle colour.
    /// </summary>
    public static TerrainFlowProductSummary Summarise(TerrainFlowProduct product, IReadOnlyList<float> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var sorted = values.Where(v => !float.IsNaN(v)).Order().ToArray();
        if (sorted.Length == 0)
        {
            return new TerrainFlowProductSummary(product, 0, null, null, 0d, 1d);
        }

        double low;
        double high;
        switch (product)
        {
            case TerrainFlowProduct.PlanCurvature or TerrainFlowProduct.ProfileCurvature:
                var bends = sorted.Select(Math.Abs).Order().ToArray();
                high = bends[At(bends.Length, 0.9)];
                low = -high;
                break;
            case TerrainFlowProduct.Wetness:
                (low, high) = (sorted[At(sorted.Length, 0.02)], sorted[At(sorted.Length, 0.98)]);
                break;
            default:
                (low, high) = (sorted[0], sorted[^1]);
                break;
        }

        if (!(high > low))
        {
            // One value everywhere: a range of some width, so the picture has a colour at all.
            var half = Math.Max(1e-6, Math.Abs(low) * 0.01);
            (low, high) = (low - half, low + half);
        }

        return new TerrainFlowProductSummary(product, sorted.Length, sorted[0], sorted[^1], low, high);
    }

    private static int At(int count, double share) => Math.Clamp((int)(share * (count - 1)), 0, count - 1);
}
