// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Pipelines.Data;

/// <summary>What a station flagged in a survey most likely is, beside what the register already holds.</summary>
public enum StationVerdict
{
    /// <summary>It is the register's thing: close enough to be the same.</summary>
    Matches,

    /// <summary>Probably the register's entrance, placed elsewhere: within a few hundred metres.</summary>
    Near,

    /// <summary>Kilometres from the cave and from every entrance: the survey's fix is most likely wrong.</summary>
    Far,

    /// <summary>Nothing of the register is there: a new entrance or lead.</summary>
    New,
}

/// <summary>
/// How a flagged station of a survey is read against the register: an entrance station against the
/// cave's entrances, a lead station against the continuation points, both against the cave's own
/// point. Distances on the ground, in metres.
/// </summary>
/// <remarks>
/// <para>
/// Fifteen metres and not one for an entrance: a survey fixed a few metres off the register's GPS
/// point is the ordinary case. Five for a lead, which is a point a person put on a survey's end.
/// </para>
/// <para>
/// <b>Far is the ordinary sign of a broken fix.</b> A project fixed in the wrong zone, or with
/// easting and northing swapped, places every station kilometres away, and each would otherwise be
/// offered as new. A station near any entrance of the cave is not far, however far the cave's own
/// point is.
/// </para>
/// </remarks>
public static class StationBindingRules
{
    /// <summary>Within this of an entrance, an entrance station is that entrance.</summary>
    public const double EntranceMatchMetres = 15;

    /// <summary>Within this of an entrance, an entrance station is probably that entrance, placed elsewhere.</summary>
    public const double EntranceNearMetres = 500;

    /// <summary>Within this of a continuation point, a lead station is that point.</summary>
    public const double LeadMatchMetres = 5;

    /// <summary>Beyond this from the cave's point and from every entrance, a station is far.</summary>
    public const double FarMetres = 2000;

    /// <summary>Within this of a station, an existing thing may be bound to it.</summary>
    public const double BindMetres = 500;

    /// <summary>
    /// The verdict for one station; null when the survey has no coordinate system, so nothing of it
    /// has a place on the earth to compare.
    /// </summary>
    /// <param name="kind">An entrance station or a lead station.</param>
    /// <param name="nearest">The distance to the nearest thing of its kind the caller may place: an entrance, or a continuation point.</param>
    /// <param name="cave">The distance to the cave's own point.</param>
    /// <param name="nearestEntrance">The distance to the cave's nearest entrance; for an entrance station, the same as <paramref name="nearest"/>.</param>
    /// <param name="georeferenced">Whether the survey is placed in a coordinate system.</param>
    public static StationVerdict? Classify(PipelineStationKind kind, double? nearest, double? cave, double? nearestEntrance, bool georeferenced)
    {
        if (!georeferenced)
        {
            return null;
        }

        var match = kind == PipelineStationKind.Entrance ? EntranceMatchMetres : LeadMatchMetres;
        if (nearest is { } close && close <= match)
        {
            return StationVerdict.Matches;
        }

        if (kind == PipelineStationKind.Entrance && nearest is { } near && near <= EntranceNearMetres)
        {
            return StationVerdict.Near;
        }

        var entrance = kind == PipelineStationKind.Entrance ? nearest : nearestEntrance;
        if (cave is { } fromCave && fromCave > FarMetres && (entrance is null || entrance > FarMetres))
        {
            return StationVerdict.Far;
        }

        return StationVerdict.New;
    }

    /// <summary>The verdict as the answer spells it.</summary>
    public static string Name(StationVerdict verdict) => verdict switch
    {
        StationVerdict.Matches => "matches",
        StationVerdict.Near => "near",
        StationVerdict.Far => "far",
        _ => "new",
    };
}
