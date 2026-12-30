// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Scans;

/// <summary>Why a survey cannot be set down in a scan's own frame.</summary>
public enum ScanSurveyObstacle
{
    /// <summary>The scan has no tiles yet, so there is no frame.</summary>
    NotTiled,

    /// <summary>Nobody has said where the scan stands.</summary>
    NotPlaced,

    /// <summary>
    /// The survey's heights are measured from a zero point of its own, or the scan's are, having been
    /// placed on a survey with such heights; and nothing says how far apart the two zeros are.
    /// </summary>
    HeightsRelative,
}

/// <summary>The two things a survey is carried into a scan's frame by.</summary>
/// <param name="Placement">Where the scan stands.</param>
/// <param name="TilesZero">The point of the cloud's own frame the tiles are written about.</param>
/// <param name="Fitted">
/// The stations of this very survey the scan was placed on, by the names the survey's rows hold, and
/// how far the placing left each from the point it was paired with; empty when it was not.
/// </param>
/// <param name="Pairs">
/// For a survey that may be another than the one the scan was placed on: the pairs, by which a station
/// of an equal name is told from the station itself. Null when the name alone says it.
/// </param>
public sealed record ScanSurveyFrame(
    ScanPlacement Placement,
    (double X, double Y, double Z) TilesZero,
    IReadOnlyDictionary<string, double> Fitted,
    IReadOnlyList<ScanControlRecordPair>? Pairs = null)
{
    /// <summary>
    /// A station moved further than this since the scan was placed on it is no longer near rock because
    /// of the placing: what it is measured at says something.
    /// </summary>
    public const double SameStationM = 1;

    /// <summary>
    /// How far the placing left this station from the point it was paired with, or null when the scan
    /// was not placed on it. A name is not enough where <see cref="Pairs"/> are given: stations of
    /// another part of the cave, or of another project, are often numbered alike.
    /// </summary>
    /// <param name="name">Its name.</param>
    /// <param name="x">Where it is, in the tiles' metres.</param>
    /// <param name="y">The same.</param>
    /// <param name="z">The same.</param>
    public double? ResidualOf(string name, double x, double y, double z)
    {
        return Fitted.TryGetValue(name, out var residual)
            && (Pairs is null || Pairs.Any(p => p.Station == name && Away(p) <= p.DistanceM + SameStationM))
                ? residual
                : null;

        double Away(ScanControlRecordPair p) =>
            Math.Sqrt(((x - p.ScanX) * (x - p.ScanX)) + ((y - p.ScanY) * (y - p.ScanY)) + ((z - p.ScanZ) * (z - p.ScanZ)));
    }
}

/// <summary>What a scan that was placed on a survey's stations was placed on.</summary>
/// <param name="Record">The pairs; null when what was kept of them cannot be read.</param>
/// <param name="HeightsRelative">Whether the scan's height is therefore counted from that survey's own zero, or may be.</param>
public sealed record ScanSurveyFit(ScanControlRecord? Record, bool HeightsRelative);

/// <summary>One station of a survey, in the tiles' metres.</summary>
/// <param name="Underground">Whether a leg underground starts or ends at it.</param>
public sealed record ScanSurveyStation(string Name, double X, double Y, double Z, bool Entrance, bool Underground);

/// <summary>One leg of a survey, its ends given as places in the list of stations.</summary>
public readonly record struct ScanSurveyLeg(int From, int To, bool Surface, bool Duplicate);

/// <summary>A leg of a survey as it is kept: the names of its ends, and what kind of leg it is.</summary>
public readonly record struct SurveyLegNames(string From, string To, SurveyShotFlags Flags);

/// <summary>A station of a survey as it is kept: its name, where it is, and what kind of station it is.</summary>
public readonly record struct SurveyStationPlace(string Name, Point Position, SurveyStationFlags Flags);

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
    /// What this scan was placed on, or null when it was not placed on a survey's stations. The same
    /// answer for every line plot of its cave.
    /// </summary>
    public static async Task<ScanSurveyFit?> FitOfAsync(SilexGisDbContext db, SurveyModel scan, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scan);
        if (scan.PlacementSource != ScanPlacementSource.ControlPoints)
        {
            return null;
        }

        var record = ScanControlRecord.FromJson(scan.PlacementControlPoints);
        if (record?.LinePlotHeightsRelative is { } known)
        {
            return new ScanSurveyFit(record, known);
        }

        // Placed before this was kept: the line plot is asked, and where it is gone nothing is known.
        var plot = record?.LinePlotId;
        var relative = await db.SurveyModels.AsNoTracking()
            .Where(m => m.Id == plot).Select(m => (bool?)m.AltitudesRelative).FirstOrDefaultAsync(ct);
        return new ScanSurveyFit(record, relative ?? true);
    }

    /// <summary>
    /// The frame this scan and this line plot meet in, or why there is none.
    /// </summary>
    /// <remarks>
    /// A survey whose heights are only relative stands somewhere unknown above or below the scan, and
    /// so does every survey where the scan was placed on one with such heights. There is one exception:
    /// a scan placed on stations of that same survey was fitted to those very heights, so both count
    /// from the same zero and nothing is unknown between them. That ends when the survey is replaced
    /// or given another place or height, which the scan did not follow.
    /// </remarks>
    /// <param name="scan">The scan.</param>
    /// <param name="linePlot">The line plot.</param>
    /// <param name="fit">What the scan was placed on (<see cref="FitOfAsync"/>).</param>
    public static (ScanSurveyFrame? Frame, ScanSurveyObstacle? Obstacle) FrameOf(SurveyModel scan, SurveyModel linePlot, ScanSurveyFit? fit)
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

        var onThisSurvey = fit?.Record is { } record
            && record.LinePlotId == linePlot.Id
            // Of one placed before the line plot's identity was kept it is not known whether the survey
            // is still the same. Its stations are then still set apart, and relative heights not trusted.
            && (record.LinePlotAsFitted is { } asFitted ? asFitted == ScanComparisons.LineIdentity(linePlot) : !linePlot.AltitudesRelative);
        if ((linePlot.AltitudesRelative || fit?.HeightsRelative == true) && !onThisSurvey)
        {
            return (null, ScanSurveyObstacle.HeightsRelative);
        }

        return (new ScanSurveyFrame(placement, zero, FittedOf(onThisSurvey ? fit!.Record : null)), null);
    }

    /// <summary>
    /// The frame this scan and a survey that is no line plot of the cave's meet in — what a build of a
    /// repository made, standing where its own coordinate system puts it — or why there is none.
    /// </summary>
    /// <remarks>
    /// Stations of the names the scan was placed on, and still where it was placed on them, are told
    /// apart whichever survey they were taken from: a repository's next version names its stations as
    /// its last one did, and counted with the others they would make the survey look nearer than it is.
    /// </remarks>
    public static (ScanSurveyFrame? Frame, ScanSurveyObstacle? Obstacle) FrameOfRelease(SurveyModel scan, ScanSurveyFit? fit)
    {
        ArgumentNullException.ThrowIfNull(scan);
        if (PointCloudFacts.FromJson(scan.PointCloud) is not { } facts || ScanPlacement.TilesZeroPoint(facts) is not { } zero)
        {
            return (null, ScanSurveyObstacle.NotTiled);
        }

        if (ScanAutoPlacement.Read(scan) is not { } placement)
        {
            return (null, ScanSurveyObstacle.NotPlaced);
        }

        return fit?.HeightsRelative == true
            ? (null, ScanSurveyObstacle.HeightsRelative)
            : (new ScanSurveyFrame(placement, zero, FittedOf(fit?.Record), fit?.Record?.Pairs ?? []), null);
    }

    private static Dictionary<string, double> FittedOf(ScanControlRecord? record) =>
        record is null
            ? []
            : record.Pairs
                .GroupBy(p => p.Station, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Max(p => p.DistanceM), StringComparer.Ordinal);

    /// <summary>
    /// The stations and legs of a line plot in the scan's frame, in the order the file held them.
    /// Shots at the wall are left out, and so is every station no other leg reaches: a dot with no
    /// line to it is a fixed point or the far end of a wall shot, not a place in the passage. So is
    /// one whose place or height the file did not give: put at some height, it would be a wrong figure.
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
            .Select(l => new SurveyLegNames(l.FromStationName!, l.ToStationName!, l.Flags))
            .ToListAsync(ct);
        var rows = db.SurveyStations.AsNoTracking()
            .Where(s => s.SurveyModelId == linePlotId
                && (s.Flags & (SurveyStationFlags.Anonymous | SurveyStationFlags.Wall)) == 0)
            .OrderBy(s => s.Id)
            .Select(s => new SurveyStationPlace(s.Name, s.Position, s.Flags))
            .AsAsyncEnumerable();
        return await DrawnAsync(legs, rows, frame, maxStations, maxLegs, ct);
    }

    /// <summary>
    /// The same of a survey read out of a file and kept nowhere, by the same rules: which legs and
    /// which stations count must not depend on whether anybody has published it.
    /// </summary>
    public static Task<ScanSurveyLine> ReadAsync(
        SurveyGraphExtraction survey, ScanSurveyFrame frame, int maxStations, int maxLegs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(survey);
        ArgumentNullException.ThrowIfNull(frame);
        var legs = survey.Shots
            .Where(l => (l.Flags & SurveyShotFlags.Splay) == 0
                && l.FromStationName is not null && l.ToStationName is not null
                && l.FromStationName != l.ToStationName)
            .Take(maxLegs + 1)
            .Select(l => new SurveyLegNames(l.FromStationName!, l.ToStationName!, l.Flags))
            .ToList();
        var stations = survey.Stations
            .Where(s => (s.Flags & (SurveyStationFlags.Anonymous | SurveyStationFlags.Wall)) == 0)
            .Select(s => new SurveyStationPlace(s.Name, s.Position, s.Flags));
        return DrawnAsync(legs, stations.ToAsyncEnumerable(), frame, maxStations, maxLegs, ct);
    }

    private static async Task<ScanSurveyLine> DrawnAsync(
        List<SurveyLegNames> legs, IAsyncEnumerable<SurveyStationPlace> rows, ScanSurveyFrame frame, int maxStations, int maxLegs, CancellationToken ct)
    {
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
        await foreach (var row in rows.WithCancellation(ct))
        {
            var at = row.Position;
            if (!reached.TryGetValue(row.Name, out var underground)
                || !(double.IsFinite(at.X) && double.IsFinite(at.Y) && double.IsFinite(at.Z)))
            {
                continue;
            }

            if (stations.Count == maxStations)
            {
                truncated = true;
                break;
            }

            var (x, y, z) = frame.Placement.InTiles(at.X, at.Y, at.Z);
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
