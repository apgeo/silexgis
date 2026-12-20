// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Surveys;
using Therion.Build;

namespace SilexGis.Infrastructure.Pipelines.Releases;

/// <summary>
/// What a target's compile measured, read from its log by the parser a survey upload's own run
/// uses: the survey's length, its vertical range, whether it has a coordinate system it can be
/// placed by, and the counts its summary gives. A log that is not Therion's, or a summary without a
/// figure, leaves the member out.
/// </summary>
/// <remarks>
/// "Georeferenced" is the same fact an imported version was placed by: the output coordinate
/// system the log names, turned into an EPSG code. A survey that names a system no code is known
/// for cannot be placed on the map, so it counts as not georeferenced.
/// </remarks>
public static class ReleaseFigures
{
    public const string LengthM = "lengthM";

    public const string DepthM = "depthM";

    public const string Georeferenced = "georeferenced";

    /// <summary>The EPSG code of the output coordinate system the log names, when one is known for it.</summary>
    public const string Epsg = "epsg";

    /// <summary>True when the log names an output coordinate system no EPSG code is known for.</summary>
    public const string CoordinateSystemUnknown = "coordinateSystemUnknown";

    /// <summary>The figures of one log, as a release stores them for its target.</summary>
    public static JsonObject Of(string logText)
    {
        if (!TherionLogParser.LooksLikeTherionLog(SandboxedTherionRunner.LogFileName, logText))
        {
            return [];
        }

        var summary = TherionLogParser.Parse(logText);
        var figures = new JsonObject();
        if (summary.TotalLength is { } length)
        {
            figures[LengthM] = length;
        }

        if (summary.VerticalRange?.Length is { } depth)
        {
            figures[DepthM] = depth;
        }

        // A model is read and placed in this system, as an imported version's was.
        var epsg = TherionCoordinateSystems.EpsgOf(summary.OutputCoordinateSystem);
        figures[Georeferenced] = epsg is not null;
        if (epsg is { } code)
        {
            figures[Epsg] = code;
        }
        else if (!string.IsNullOrWhiteSpace(summary.OutputCoordinateSystem))
        {
            figures[CoordinateSystemUnknown] = true;
        }
        if (summary.StationCount is { } stations)
        {
            figures["stations"] = stations;
        }

        if (summary.ShotCount is { } shots)
        {
            figures["shots"] = shots;
        }

        if (summary.LoopCount is { } loops)
        {
            figures["loops"] = loops;
        }

        return figures;
    }
}
