// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Scans;

/// <summary>Why a survey cannot be set down in a scan's own frame.</summary>
public enum ScanSurveyObstacle
{
    /// <summary>The scan has no tiles yet, so there is no frame.</summary>
    NotTiled,

    /// <summary>Nobody has said where the scan stands.</summary>
    NotPlaced,

    /// <summary>The survey's heights are measured from its own zero point, and the scan's are altitudes.</summary>
    HeightsRelative,
}

/// <summary>The two things a survey is carried into a scan's frame by.</summary>
/// <param name="Placement">Where the scan stands.</param>
/// <param name="TilesZero">The point of the cloud's own frame the tiles are written about.</param>
/// <param name="FittedOnThisSurvey">Whether the scan was placed on stations of this very survey.</param>
/// <param name="FittedStations">Those stations, by the names the survey's rows hold; empty when it was not.</param>
public sealed record ScanSurveyFrame(
    ScanPlacement Placement,
    (double X, double Y, double Z) TilesZero,
    bool FittedOnThisSurvey,
    IReadOnlyList<string> FittedStations);

/// <summary>One station of a survey, in the tiles' metres.</summary>
/// <param name="Underground">Whether a leg underground starts or ends at it.</param>
public sealed record ScanSurveyStation(string Name, double X, double Y, double Z, bool Entrance, bool Underground);

/// <summary>One leg of a survey, its ends given as places in the list of stations.</summary>
public readonly record struct ScanSurveyLeg(int From, int To, bool Surface, bool Duplicate);

/// <summary>A survey's stations and legs in a scan's frame.</summary>
/// <param name="Truncated">The survey holds more than was asked for, and this is a part of it.</param>
public sealed record ScanSurveyLine(IReadOnlyList<ScanSurveyStation> Stations, IReadOnlyList<ScanSurveyLeg> Legs, bool Truncated);

/// <summary>
/// A cave's survey carried into the frame of one of its scans, so that it can be drawn through the
/// points and compared with them.
/// </summary>
/// <remarks>
/// Asks nothing about the caller. What comes out is the shape of the cave and where its stations
/// are, so every route that hands it out decides first, by the survey models' own rule, whether the
/// caller may have the cave's exact location.
/// </remarks>
public static class ScanSurveyLines
{
    /// <summary>
    /// The frame this scan and this line plot meet in, or why there is none.
    /// </summary>
    /// <remarks>
    /// A survey whose heights are only relative stands somewhere unknown above or below the scan,
    /// with one exception: a scan placed on stations of that same survey was fitted to those very
    /// heights, so both count from the same zero and nothing is unknown between them.
    /// </remarks>
    public static (ScanSurveyFrame? Frame, ScanSurveyObstacle? Obstacle) FrameOf(SurveyModel scan, SurveyModel linePlot)
    {
        ArgumentNullException.ThrowIfNull(scan);
        ArgumentNullException.ThrowIfNull(linePlot);
        if (PointCloudFacts.FromJson(scan.PointCloud) is not { } facts || ScanPlacement.TilesZeroPoint(facts) is not { } zero)
        {
            return (null, ScanSurveyObstacle.NotTiled);
        }

        if (ScanAutoPlacement.Read(scan) is not { } placement)
        {
            return (null, ScanSurveyObstacle.NotPlaced);
        }

        var pairs = placement.Source == ScanPlacementSource.ControlPoints
            && ScanControlRecord.FromJson(scan.PlacementControlPoints) is { } record
            && record.LinePlotId == linePlot.Id
                ? record.Pairs.Select(p => p.Station).Distinct(StringComparer.Ordinal).ToList()
                : [];
        return linePlot.AltitudesRelative && pairs.Count == 0
            ? (null, ScanSurveyObstacle.HeightsRelative)
            : (new ScanSurveyFrame(placement, zero, pairs.Count > 0, pairs), null);
    }

    /// <summary>
    /// The stations and legs of a line plot in the scan's frame, in the order the file held them.
    /// Shots at the wall are left out, and so is every station no other leg reaches: a dot with no
    /// line to it is a fixed point or the far end of a wall shot, not a place in the passage.
    /// </summary>
    /// <param name="db">The database.</param>
    /// <param name="linePlotId">The line plot.</param>
    /// <param name="frame">What it is carried in by.</param>
    /// <param name="maxStations">The most stations answered; past it the answer is truncated.</param>
    /// <param name="maxLegs">The most legs read; past it the answer is truncated.</param>
    /// <param name="ct">The caller's giving up.</param>
    public static async Task<ScanSurveyLine> ReadAsync(
        SilexGisDbContext db, Guid linePlotId, ScanSurveyFrame frame, int maxStations, int maxLegs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var legs = await db.SurveyShots.AsNoTracking()
            .Where(l => l.SurveyModelId == linePlotId
                && (l.Flags & SurveyShotFlags.Splay) == 0
                && l.FromStationName != null && l.ToStationName != null
                && l.FromStationName != l.ToStationName)
            .OrderBy(l => l.Id)
            .Take(maxLegs + 1)
            .Select(l => new { From = l.FromStationName!, To = l.ToStationName!, l.Flags })
            .ToListAsync(ct);
        var truncated = legs.Count > maxLegs;
        if (truncated)
        {
            legs.RemoveAt(legs.Count - 1);
        }

        var reached = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var leg in legs)
        {
            var underground = (leg.Flags & SurveyShotFlags.Surface) == 0;
            reached[leg.From] = underground || reached.GetValueOrDefault(leg.From);
            reached[leg.To] = underground || reached.GetValueOrDefault(leg.To);
        }

        var stations = new List<ScanSurveyStation>(Math.Min(reached.Count, maxStations));
        var placeOf = new Dictionary<string, int>(StringComparer.Ordinal);
        var rows = db.SurveyStations.AsNoTracking()
            .Where(s => s.SurveyModelId == linePlotId
                && (s.Flags & (SurveyStationFlags.Anonymous | SurveyStationFlags.Wall)) == 0)
            .OrderBy(s => s.Id)
            .Select(s => new { s.Name, s.Position, s.Flags })
            .AsAsyncEnumerable();
        await foreach (var row in rows.WithCancellation(ct))
        {
            if (!reached.TryGetValue(row.Name, out var underground))
            {
                continue;
            }

            if (stations.Count == maxStations)
            {
                truncated = true;
                break;
            }

            var (x, y, z) = frame.Placement.InTiles(
                row.Position.X, row.Position.Y, double.IsFinite(row.Position.Z) ? row.Position.Z : 0);
            if (placeOf.TryAdd(row.Name, stations.Count))
            {
                stations.Add(new ScanSurveyStation(
                    row.Name, x, y, z, (row.Flags & SurveyStationFlags.Entrance) != 0, underground));
            }
        }

        var drawn = new List<ScanSurveyLeg>(legs.Count);
        foreach (var leg in legs)
        {
            if (placeOf.TryGetValue(leg.From, out var from) && placeOf.TryGetValue(leg.To, out var to))
            {
                drawn.Add(new ScanSurveyLeg(
                    from, to, (leg.Flags & SurveyShotFlags.Surface) != 0, (leg.Flags & SurveyShotFlags.Duplicate) != 0));
            }
        }

        return new ScanSurveyLine(stations, drawn, truncated);
    }

    /// <summary>
    /// The finished line plot of this cave with this id, or — no id given — the cave's current one,
    /// once read. Null when there is none, and in the same way when the id is another cave's, a model
    /// of another kind, or one still being read: whoever asked may see this cave's models and is told
    /// nothing about any other.
    /// </summary>
    public static async Task<SurveyModel?> LinePlotAsync(SilexGisDbContext db, Guid caveFeatureId, Guid? id, CancellationToken ct)
    {
        var formats = SurveyModelKinds.FormatsOf(SurveyModelKind.LinePlot).ToList();
        return await db.SurveyModels.AsNoTracking()
            .Where(m => m.CaveFeatureId == caveFeatureId
                && m.Status == SurveyModelStatus.Ready
                && formats.Contains(m.Format)
                && (id == null ? m.IsCurrent : m.Id == id))
            .FirstOrDefaultAsync(ct);
    }
}
