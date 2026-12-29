// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Potential;

namespace SilexGis.Domain.GroundSearch;

/// <summary>What a search keeps. Lengths in metres, areas in square metres, slopes in degrees.</summary>
/// <param name="MinDepthM">The least depth of a depression or height of a step.</param>
/// <param name="MinAreaM2">The least area of a depression.</param>
/// <param name="MaxAreaM2">The most area of a candidate, or null for no limit. Always set when looking for entrances.</param>
/// <param name="MinRoundness">
/// The least roundness of a depression, from nought to one, where one is a circle (4πA/P²). Not
/// asked of a step, which is never round.
/// </param>
/// <param name="MinSideSteepnessDegrees">When looking for entrances, how steep the sides of a depression must be; otherwise nought.</param>
/// <param name="MinDropSteepnessDegrees">When looking for entrances, how steep a step must be; otherwise nought.</param>
public sealed record TerrainSearchParameters(
    double MinDepthM,
    double MinAreaM2,
    double? MaxAreaM2,
    double MinRoundness,
    double MinSideSteepnessDegrees,
    double MinDropSteepnessDegrees)
{
    public static string Serialize(TerrainSearchParameters parameters) =>
        JsonSerializer.Serialize(parameters, JsonSerializerOptions.Web);

    public static TerrainSearchParameters? Deserialize(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<TerrainSearchParameters>(json, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>What a search may be asked, and what it is asked when nobody says otherwise.</summary>
public static class TerrainSearchRules
{
    /// <summary>The finest cell a search may be made on: finer than any airborne survey resolves.</summary>
    public const double MinCellMeters = 0.25d;

    /// <summary>The coarsest: beyond it no sinkhole is more than a cell or two wide.</summary>
    public const double MaxCellMeters = 100d;

    /// <summary>
    /// The most cells one search may hold, the ground around the area included. A search keeps
    /// several numbers for every cell in memory while it runs, so this bounds what one takes from
    /// the server: two kilometres by two at one metre.
    /// </summary>
    public const long MaxCells = 4_000_000;

    /// <summary>The most candidates kept of one search, the best of them; how many there were is said beside them.</summary>
    public const int MaxCandidates = 2_000;

    /// <summary>
    /// Elevation measured more coarsely than this finds only the largest sinkholes and draws some
    /// that are not there; a search is still made, and says so.
    /// </summary>
    public const double CoarseAboveMeters = 5d;

    /// <summary>The coarsest elevation in which an opening the size of an entrance can show at all.</summary>
    public const double EntranceResolutionMeters = 2d;

    /// <summary>The largest vertical figure a search may ask for, in metres: deeper than any sinkhole known.</summary>
    public const double MaxDepthM = 1_000d;

    public const double MaxAreaM2 = 100_000_000d;

    private const double MarginShare = 0.1d;
    private const int LeastMarginCells = 10;
    private const int MostMarginCells = 100;

    /// <summary>Why a search over a box at a cell size is refused, as a stable code, or null.</summary>
    public static string? GridProblem(double west, double south, double east, double north, double cellMeters)
    {
        if (!double.IsFinite(cellMeters) || cellMeters < MinCellMeters || cellMeters > MaxCellMeters)
        {
            return EvidenceGridRules.CellSizeCode;
        }

        if (!double.IsFinite(west) || !double.IsFinite(south) || !double.IsFinite(east) || !double.IsFinite(north)
            || west < -180d || east > 180d || south < -89d || north > 89d || !(east > west) || !(north > south))
        {
            return EvidenceGridRules.ExtentCode;
        }

        var (columns, rows, _, _, _) = Shape(west, south, east, north, cellMeters);
        return columns * rows > MaxCells ? EvidenceGridRules.TooManyCellsCode : null;
    }

    /// <summary>
    /// The grid a search over a box is made on, or null when <see cref="GridProblem"/> would refuse it.
    /// </summary>
    /// <remarks>
    /// It runs past the box on every side — by a tenth of the longer side, at least ten cells and
    /// at most a hundred — because the edge of a grid is where filling lets water out: without
    /// that ground, a sinkhole on the area's own boundary would be cut short or missed.
    /// </remarks>
    public static EvidenceGrid? GridOver(double west, double south, double east, double north, double cellMeters)
    {
        if (GridProblem(west, south, east, north, cellMeters) is not null)
        {
            return null;
        }

        var (columns, rows, width, height, margin) = Shape(west, south, east, north, cellMeters);
        return new EvidenceGrid(
            west - (margin * width), north + (margin * height), width, height, (int)columns, (int)rows, cellMeters);
    }

    /// <summary>
    /// The finest cell not finer than <paramref name="resolutionMeters"/> at which a box can be
    /// searched whole, or null when even the coarsest is too fine.
    /// </summary>
    public static double? SuggestedCell(double west, double south, double east, double north, double resolutionMeters)
    {
        var cell = Math.Clamp(Math.Round(resolutionMeters, 2), MinCellMeters, MaxCellMeters);
        while (GridProblem(west, south, east, north, cell) == EvidenceGridRules.TooManyCellsCode)
        {
            if (cell >= MaxCellMeters)
            {
                return null;
            }

            cell = Math.Min(MaxCellMeters, Math.Ceiling(cell * 1.1d * 4d) / 4d);
        }

        return GridProblem(west, south, east, north, cell) is null ? cell : null;
    }

    /// <summary>
    /// What a search asks for when nobody chooses. The figures are this application's own starting
    /// points, not published thresholds; the person looking at the list is expected to move them.
    /// </summary>
    /// <param name="verticalAccuracyM">The elevation's stated vertical error, when it has one: no depth under twice it is worth a look.</param>
    public static TerrainSearchParameters Defaults(TerrainSearchKind kind, double cellMeters, double? verticalAccuracyM)
    {
        var cellArea = cellMeters * cellMeters;
        if (kind == TerrainSearchKind.Entrances)
        {
            return new TerrainSearchParameters(
                Depth(1.5d, verticalAccuracyM), Math.Max(4d, 4d * cellArea), 400d, 0d, 30d, 60d);
        }

        return new TerrainSearchParameters(
            Depth(cellMeters > CoarseAboveMeters ? 5d : 1d, verticalAccuracyM),
            Math.Max(100d, 9d * cellArea),
            null,
            0.3d,
            0d,
            0d);
    }

    /// <summary>Why the thresholds are refused, as a sentence, or null when they may be searched with.</summary>
    public static string? ParametersProblem(TerrainSearchKind kind, TerrainSearchParameters? parameters)
    {
        if (parameters is null)
        {
            return "The thresholds are missing.";
        }

        if (!(parameters.MinDepthM >= 0.1d && parameters.MinDepthM <= MaxDepthM))
        {
            return "The least depth is between 0.1 and 1000 metres.";
        }

        if (!(parameters.MinAreaM2 >= 0d && parameters.MinAreaM2 <= MaxAreaM2))
        {
            return "The least area is between 0 and 100000000 square metres.";
        }

        if (parameters.MaxAreaM2 is { } most && !(most > parameters.MinAreaM2 && most <= MaxAreaM2))
        {
            return "The most area is above the least and at most 100000000 square metres.";
        }

        if (!(parameters.MinRoundness >= 0d && parameters.MinRoundness <= 1d))
        {
            return "The least roundness is between 0 and 1.";
        }

        if (!Slope(parameters.MinSideSteepnessDegrees) || !Slope(parameters.MinDropSteepnessDegrees))
        {
            return "A steepness is between 0 and 89 degrees.";
        }

        if (kind != TerrainSearchKind.Entrances)
        {
            return null;
        }

        if (parameters.MaxAreaM2 is null)
        {
            return "A search for entrances needs a most area.";
        }

        return parameters.MinDropSteepnessDegrees >= 30d
            ? null
            : "A step has to be at least 30 degrees steep, or every hillside is one.";
    }

    private static bool Slope(double degrees) => degrees >= 0d && degrees <= 89d;

    private static double Depth(double least, double? verticalAccuracyM) =>
        verticalAccuracyM is { } error && double.IsFinite(error)
            ? Math.Min(MaxDepthM, Math.Max(least, Math.Ceiling(error * 2d * 2d) / 2d))
            : least;

    private static (long Columns, long Rows, double WidthDegrees, double HeightDegrees, long Margin) Shape(
        double west, double south, double east, double north, double cellMeters)
    {
        var (columns, rows, width, height) = EvidenceGridRules.Shape(west, south, east, north, cellMeters);
        var margin = Math.Clamp(
            (long)Math.Ceiling(Math.Max(columns, rows) * MarginShare), LeastMarginCells, MostMarginCells);
        return (columns + (2 * margin), rows + (2 * margin), width, height, margin);
    }
}

/// <summary>Why a search could not be finished, as stable codes.</summary>
public static class TerrainSearchFailures
{
    /// <summary>The account the search is for may no longer read the terrain or place the area.</summary>
    public const string AccessChanged = "terrain_search.access_changed";

    /// <summary>The area is no longer an outline that can be searched at this cell size.</summary>
    public const string AreaUnusable = "terrain_search.area_unusable";

    /// <summary>There is no elevation over the area.</summary>
    public const string NoElevation = "terrain_search.no_elevation";

    /// <summary>The elevation is too coarse for an entrance to show, or nobody has said how fine it is.</summary>
    public const string TooCoarse = "terrain_search.too_coarse";

    /// <summary>The analysis program is not set up on this installation, or did not answer.</summary>
    public const string AnalysisUnavailable = "terrain_search.analysis_unavailable";

    /// <summary>The analysis program took longer than the installation allows.</summary>
    public const string AnalysisTimedOut = "terrain_search.analysis_timed_out";

    /// <summary>At these thresholds the ground nests more hollows inside each other than one search may hold.</summary>
    public const string TooManyHollows = "terrain_search.too_many_hollows";

    /// <summary>Anything else.</summary>
    public const string Failed = "terrain_search.failed";
}

/// <summary>A search that cannot be finished, for a reason the person who asked can be told.</summary>
public sealed class TerrainSearchException(string code, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public string Code { get; } = code;
}
