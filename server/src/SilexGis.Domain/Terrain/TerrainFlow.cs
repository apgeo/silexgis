// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Potential;

namespace SilexGis.Domain.Terrain;

/// <summary>What a water-flow run does with the closed hollows of the ground.</summary>
/// <remarks>Stored as a number: appended to, never renumbered.</remarks>
public enum TerrainFlowDepressions : short
{
    /// <summary>
    /// Water that runs into a closed hollow ends there. The default, because on karst a closed
    /// hollow is as a rule a real one: a doline or a swallow hole takes the water underground.
    /// </summary>
    Keep = 0,

    /// <summary>Every closed hollow is filled to its lowest rim, and water runs on over it.</summary>
    Fill = 1,
}

/// <summary>One picture of a water-flow run.</summary>
/// <remarks>Named in stored summaries, so members are appended and never renamed.</remarks>
public enum TerrainFlowProduct : short
{
    /// <summary>How much ground drains through a cell, as the decimal logarithm of square metres.</summary>
    Accumulation = 0,

    /// <summary>Topographic wetness index, ln(a / tan β): where water gathers and lingers.</summary>
    Wetness = 1,

    /// <summary>
    /// How contour lines bend, in 1/metres. Positive where they bow outwards and water spreads (a
    /// spur), negative where they bow inwards and water gathers (a valley).
    /// </summary>
    PlanCurvature = 2,

    /// <summary>
    /// How the slope itself bends going down it, in 1/metres. Positive where it steepens (convex),
    /// negative where it eases (concave).
    /// </summary>
    ProfileCurvature = 3,
}

/// <summary>The pictures of a run by the name each has in an address and on the disk.</summary>
public static class TerrainFlowProducts
{
    public static string NameOf(TerrainFlowProduct product) => product switch
    {
        TerrainFlowProduct.Accumulation => "accumulation",
        TerrainFlowProduct.Wetness => "wetness",
        TerrainFlowProduct.PlanCurvature => "plan-curvature",
        TerrainFlowProduct.ProfileCurvature => "profile-curvature",
        _ => throw new ArgumentOutOfRangeException(nameof(product), product, null),
    };

    /// <summary>The picture of that name, or null when none has it.</summary>
    public static TerrainFlowProduct? Named(string? name)
    {
        foreach (var product in Enum.GetValues<TerrainFlowProduct>())
        {
            if (string.Equals(NameOf(product), name, StringComparison.Ordinal))
            {
                return product;
            }
        }

        return null;
    }
}

/// <summary>What a water-flow run may be asked for.</summary>
public static class TerrainFlowRules
{
    public const double MinCellMeters = 1d;

    public const double MaxCellMeters = 1_000d;

    /// <summary>
    /// The most cells one run may cover, its margin included. A run holds a handful of numbers per
    /// cell in memory, and a catchment is walked over the same cells while a reader waits.
    /// </summary>
    public const long MaxCells = 4_000_000;

    /// <summary>Ground computed around the area when nothing else is asked, in metres.</summary>
    public const double DefaultMarginMeters = 1_000d;

    public const double MaxMarginMeters = 20_000d;

    /// <summary>The deepest hollow that can still be asked to be treated as a flaw of the elevation.</summary>
    public const double MaxShallowMeters = 50d;

    /// <summary>The furthest a point may be moved to the drainage line beside it.</summary>
    public const double MaxSnapMeters = 1_000d;

    /// <summary>How many cells away the drainage line is looked for when no distance is given.</summary>
    public const double DefaultSnapCells = 2d;

    /// <summary>
    /// The tallest a grid may be, in degrees of latitude. The cells are handed to the analysis
    /// program as squares of one size, measured at the grid's middle latitude; over half a degree
    /// either way the true width of a cell stays within about two percent of that at any latitude
    /// up to 60.
    /// </summary>
    public const double MaxLatitudeSpanDegrees = 1d;

    public const string CellSizeCode = "cell_size";
    public const string MarginCode = "margin";
    public const string ExtentCode = "extent";
    public const string TooManyCellsCode = "too_many_cells";

    /// <summary>
    /// The grid over a box and the margin round it, or the stable code of why there is none.
    /// </summary>
    public static (EvidenceGrid? Grid, string? Problem) Grid(
        double west, double south, double east, double north, double cellMeters, double marginMeters)
    {
        if (!double.IsFinite(cellMeters) || cellMeters < MinCellMeters || cellMeters > MaxCellMeters)
        {
            return (null, CellSizeCode);
        }

        if (!double.IsFinite(marginMeters) || marginMeters < 0d || marginMeters > MaxMarginMeters)
        {
            return (null, MarginCode);
        }

        if (!double.IsFinite(west) || !double.IsFinite(south) || !double.IsFinite(east) || !double.IsFinite(north)
            || !(east > west) || !(north > south))
        {
            return (null, ExtentCode);
        }

        var padLatitude = marginMeters / EvidenceGrid.MetersPerDegree;
        var cosine = Math.Max(Math.Cos((south + north) / 2d * Math.PI / 180d), 1e-6d);
        var padLongitude = padLatitude / cosine;
        var (w, s, e, n) = (west - padLongitude, south - padLatitude, east + padLongitude, north + padLatitude);
        if (w < -180d || e > 180d || s < -90d || n > 90d || n - s > MaxLatitudeSpanDegrees)
        {
            return (null, ExtentCode);
        }

        var (columns, rows, width, height) = EvidenceGridRules.Shape(w, s, e, n, cellMeters);
        return columns * rows > MaxCells
            ? (null, TooManyCellsCode)
            : (new EvidenceGrid(w, n, width, height, (int)columns, (int)rows, cellMeters), null);
    }
}

/// <summary>Why a water-flow run could not be finished, as stable codes.</summary>
public static class TerrainFlowFailures
{
    public const string Failed = "terrain_flow.failed";
    public const string AccessChanged = "terrain_flow.access_changed";
    public const string AreaUnusable = "terrain_flow.area_unusable";
    public const string NoElevation = "terrain_flow.no_elevation";
    public const string AnalysisUnavailable = "terrain_flow.analysis_unavailable";
    public const string AnalysisTimedOut = "terrain_flow.analysis_timed_out";
}

/// <summary>A run that cannot be finished, for a reason the person who asked can be told.</summary>
public sealed class TerrainFlowException(string code, string message, string? logTail = null, Exception? inner = null)
    : Exception(message, inner)
{
    public string Code { get; } = code;

    /// <summary>What the analysis program printed, for the administrator's log only: it can name paths.</summary>
    public string? LogTail { get; } = logTail;
}
