// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Surveys;
using Therion.Build;
using Therion.Cave3D;

namespace SilexGis.Infrastructure.Pipelines.Releases;

/// <summary>
/// What a target's compile measured: the length and the depth of the underground passages of the
/// model it made, and whether its log names a coordinate system the survey can be placed by. A
/// figure that cannot be told — no model, no passage in it, a log that is not Therion's — is left
/// out.
/// </summary>
/// <remarks>
/// <para>
/// The length and the depth are never the log's own. Its vertical range runs over every point of the
/// survey, the ends of splay shots and of legs on the surface included, and both it and its total
/// length are of everything the project has fixed or joined, also when the target selects one survey
/// of several. The model holds what the target selected, each leg with its flags.
/// </para>
/// <para>
/// "Georeferenced" is the same fact an imported version was placed by: the output coordinate
/// system the log names, turned into an EPSG code. A survey that names a system no code is known
/// for cannot be placed on the map, so it counts as not georeferenced.
/// </para>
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

    /// <summary>
    /// Which rule the length and the depth were measured by. A release without it has the log's own
    /// figures, recorded before they were taken from the model, and is not measured again.
    /// </summary>
    public const string MeasuredBy = "measuredBy";

    /// <summary>The value of <see cref="MeasuredBy"/> for the rule this class follows now.</summary>
    public const string Passages = "passages";

    /// <summary>How a survey is placed, from its log, as a release stores it for its target.</summary>
    public static JsonObject Of(string logText)
    {
        if (!TherionLogParser.LooksLikeTherionLog(SandboxedTherionRunner.LogFileName, logText))
        {
            return [];
        }

        var summary = TherionLogParser.Parse(logText);
        var figures = new JsonObject();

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

        return figures;
    }

    /// <summary>
    /// The length and the depth of <paramref name="model"/>'s underground passages, in metres to the
    /// centimetre; null when it has none. A leg on the surface and a shot at the wall are no passage.
    /// A passage surveyed twice counts once in the length, and both times in the depth: it is there.
    /// </summary>
    public static (double LengthM, double DepthM)? OfPassages(CaveModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        double length = 0, top = double.NegativeInfinity, bottom = double.PositiveInfinity;
        foreach (var shot in SurveyWallShots.Flagged(model).Shots)
        {
            if ((shot.Flags & (CaveShotFlags.Surface | CaveShotFlags.Splay)) != 0)
            {
                continue;
            }

            var (from, to) = (shot.FromPosition, shot.ToPosition);
            top = Math.Max(top, Math.Max(from.Z, to.Z));
            bottom = Math.Min(bottom, Math.Min(from.Z, to.Z));
            if ((shot.Flags & CaveShotFlags.Duplicate) == 0)
            {
                var (dx, dy, dz) = (to.X - from.X, to.Y - from.Y, to.Z - from.Z);
                length += Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
            }
        }

        return top < bottom || !double.IsFinite(length) || !double.IsFinite(top - bottom)
            ? null
            : (Math.Round(length, 2), Math.Round(top - bottom, 2));
    }
}
