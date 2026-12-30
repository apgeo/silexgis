// SPDX-License-Identifier: AGPL-3.0-or-later
using static SilexGis.Domain.Scans.ScanOutlineGrid;

namespace SilexGis.Domain.Scans;

/// <summary>A survey station to compare, in the cloud's own frame.</summary>
/// <param name="FittedResidualM">
/// How far it was left from the point it was paired with when the scan was placed on it, or null for
/// a station the scan was not placed on.
/// </param>
public sealed record ScanComparisonStation(string Name, double X, double Y, double Z, double? FittedResidualM = null);

/// <summary>A survey leg to compare, its ends given as places in the list of stations.</summary>
public readonly record struct ScanComparisonLeg(int From, int To);

/// <summary>How far a station is from the nearest rock of the scan.</summary>
public sealed record ScanComparisonDistance(string Name, double DistanceM);

/// <summary>A leg named by its stations.</summary>
public sealed record ScanComparisonLegName(string From, string To);

/// <summary>A station the scan was placed on.</summary>
/// <param name="DistanceM">How far it is from the nearest rock, or null when none is within reach.</param>
/// <param name="ResidualM">How far the placing left it from the point it was paired with.</param>
public sealed record ScanComparisonFitted(string Name, double? DistanceM, double ResidualM);

/// <summary>What a comparison found, in figures.</summary>
public sealed record ScanComparisonFigures
{
    /// <summary>The size of the cells the scan was reduced to, in metres: no distance is finer than about this.</summary>
    public double CellM { get; init; }

    /// <summary>The stations compared, those the scan was placed on left out: they are near by construction.</summary>
    public int Stations { get; init; }

    /// <summary>How many of them have rock of the scan within reach. The rest are in no other figure.</summary>
    public int Covered { get; init; }

    /// <summary>
    /// Half of the covered stations are at most this far from rock. Null when they are too few
    /// (<see cref="ScanComparison.FewestForShares"/>) for a share of them to say anything.
    /// </summary>
    public double? HalfM { get; init; }

    /// <summary>Nine of ten of the covered stations are at most this far from rock; null as above.</summary>
    public double? NineOfTenM { get; init; }

    /// <summary>The covered station furthest from rock, and how far.</summary>
    public double? WorstM { get; init; }

    /// <inheritdoc cref="WorstM"/>
    public string? WorstStation { get; init; }

    /// <summary>
    /// The legs looked at: those with scanned rock somewhere beside them. Of a leg with none nothing
    /// is known, so it is not counted among those that go through no rock.
    /// </summary>
    public int Legs { get; init; }

    /// <summary>
    /// How many of them go through rock of the scan, or null when none was looked at because the
    /// scan is compared too coarsely to tell (<see cref="ScanComparison.CoarsestForLegsM"/>).
    /// </summary>
    public int? LegsThrough { get; init; }

    /// <summary>The first of those legs, at most <see cref="ScanComparison.MaxLegsNamed"/>.</summary>
    public IReadOnlyList<ScanComparisonLegName> Through { get; init; } = [];

    /// <summary>The stations the scan was placed on, when it was placed on stations of this survey.</summary>
    public IReadOnlyList<ScanComparisonFitted> Fitted { get; init; } = [];

    /// <summary>
    /// How many stations the scan was placed on. More than <see cref="Fitted"/> holds when this survey
    /// has some of them under another name, or elsewhere; null in figures made before it was kept.
    /// </summary>
    public int? PlacedOn { get; init; }

    /// <summary>
    /// How much higher than the survey the scan lies, in metres, when nearly every station is off by
    /// nearly the same height; null otherwise. A hint at two kinds of height, not a finding.
    /// </summary>
    public double? HeightShiftM { get; init; }
}

/// <summary>What came of comparing: figures and distances, or the code of why there are none.</summary>
/// <param name="Figures">The figures, or null when it was refused.</param>
/// <param name="Stations">Every covered station's distance, the furthest first.</param>
/// <param name="Refusal">One of <see cref="ScanComparisonRefusals"/>.</param>
public sealed record ScanComparisonOutcome(
    ScanComparisonFigures? Figures, IReadOnlyList<ScanComparisonDistance> Stations, string? Refusal);

/// <summary>Why a scan and a survey were not compared. A code each, never a wrong figure.</summary>
public static class ScanComparisonRefusals
{
    /// <summary>The scan has no placement.</summary>
    public const string NotPlaced = "scan_comparison.not_placed";

    /// <summary>The scan has not been tiled, so its placement has no frame.</summary>
    public const string NotTiled = "scan_comparison.not_tiled";

    /// <summary>The survey holds no legs underground.</summary>
    public const string NoSurvey = "scan_comparison.no_survey";

    /// <summary>The survey's heights count from its own zero point.</summary>
    public const string HeightsRelative = "scan_comparison.heights_relative";

    /// <summary>No station is anywhere near the scan on the map.</summary>
    public const string FarApart = "scan_comparison.far_apart";

    /// <summary>The survey lies over or under the scan, too far for the two heights to be of one cave.</summary>
    public const string HeightsApart = "scan_comparison.heights_apart";

    /// <summary>The scan has not been prepared, or its preparing came to nothing.</summary>
    public const string OutlineMissing = "scan_comparison.outline_missing";

    /// <summary>The survey holds more than is compared at once.</summary>
    public const string TooLarge = "scan_comparison.too_large";

    /// <summary>What the scan was reduced to is not fit to compare with.</summary>
    public const string OutlineInvalid = "scan_comparison.outline_invalid";

    /// <summary>The survey a build made names no coordinate system, so nothing says where it lies.</summary>
    public const string SurveyNotPlaced = "scan_comparison.survey_not_placed";

    /// <summary>The survey a build made could not be read.</summary>
    public const string SurveyUnreadable = "scan_comparison.survey_unreadable";

    /// <summary>The files of the build are no longer kept.</summary>
    public const string SurveyGone = "scan_comparison.survey_gone";

    /// <summary>
    /// Whether the reason lies in the survey alone, so that it holds whatever is done with the scan.
    /// </summary>
    public static bool IsOfTheSurvey(string? code) => code is NoSurvey or TooLarge or SurveyNotPlaced or SurveyUnreadable or SurveyGone;
}

/// <summary>
/// How far apart a cave's survey and one of its scans are.
/// </summary>
/// <remarks>
/// <para>
/// Two questions a caver can check in the cave. A station is a mark on rock, so where the two agree
/// it lies on the scanned surface: how far is it from the nearest scanned rock? And a leg is a sight
/// line, so it goes through air: does it cross a wall of the scan?
/// </para>
/// <para>
/// The first is measured to the <em>nearest</em> rock, whichever rock that is, so the true gap can be
/// larger, and a survey shifted along a straight passage hardly shows. Said on the page beside the
/// figures, since no arithmetic here can tell.
/// </para>
/// </remarks>
public static class ScanComparison
{
    /// <summary>Rock further than this from a station is not the rock it is on: the scan does not cover the station.</summary>
    public const double ReachM = 5;

    /// <summary>A survey no station of which is this near the scan is not of the same place, or not at the same height.</summary>
    public const double FarApartM = 50;

    /// <summary>With fewer covered stations than this, "half of them" would be a figure about two or three marks.</summary>
    public const int FewestForShares = 5;

    /// <summary>
    /// At larger cells than this no leg is looked at. The plane of a wall is worked out from the cells
    /// around it, and in a passage a metre across those reach over to the other wall: tried on made
    /// passages, no crossing leg was found there and one in nine that stay inside was reported.
    /// </summary>
    public const double CoarsestForLegsM = 0.2;

    /// <summary>The most stations compared.</summary>
    public const int MaxStations = 100_000;

    /// <summary>The most legs named among those that go through rock.</summary>
    public const int MaxLegsNamed = 200;

    /// <summary>At each end of a leg this much is not looked at: its stations are on rock.</summary>
    private const double EndM = 0.5;

    /// <summary>No sight is longer; a leg that is joins two parts of a survey and is not a line anybody saw along.</summary>
    private const double LongestLegM = 500;

    /// <summary>How far to either side of a wall a leg is looked at to tell whether it crosses.</summary>
    private const double BesideWallM = 1;

    /// <summary>How far it has to be on each side of the wall there: less is a leg along an uneven wall.</summary>
    private const double AcrossM = 0.25;

    /// <summary>A shift in height smaller than this is a survey's error, not another kind of height.</summary>
    private const double LeastHeightShiftM = 10;

    /// <summary>Compares.</summary>
    /// <param name="outline">What the scan was reduced to.</param>
    /// <param name="stations">The survey's stations underground, in the cloud's own frame.</param>
    /// <param name="legs">Its legs underground.</param>
    /// <param name="ct">The caller's giving up.</param>
    public static ScanComparisonOutcome Of(
        ScanOutline outline, IReadOnlyList<ScanComparisonStation> stations, IReadOnlyList<ScanComparisonLeg> legs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(outline);
        ArgumentNullException.ThrowIfNull(stations);
        ArgumentNullException.ThrowIfNull(legs);
        if (stations.Count == 0 || legs.Count == 0)
        {
            return Refused(ScanComparisonRefusals.NoSurvey);
        }

        if (stations.Count > MaxStations)
        {
            return Refused(ScanComparisonRefusals.TooLarge);
        }

        if (ScanOutlineGrid.Of(outline, ct) is not { } rock)
        {
            return Refused(ScanComparisonRefusals.OutlineInvalid);
        }

        var at = stations.Select(s => new Place(s.X - outline.Base.X, s.Y - outline.Base.Y, s.Z - outline.Base.Z)).ToArray();
        if (!at.Any(place => rock.ToBox(place) <= FarApartM))
        {
            // Told apart, since they are mended in different places.
            return Refused(at.Any(place => rock.ToBoxOnTheMap(place) <= FarApartM)
                ? ScanComparisonRefusals.HeightsApart
                : ScanComparisonRefusals.FarApart);
        }

        var distances = new double?[at.Length];
        for (var i = 0; i < at.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            distances[i] = rock.Nearest(at[i], ReachM)?.DistanceM;
        }

        var through = new List<ScanComparisonLegName>();
        var looked = 0;
        var crossing = 0;
        var fineEnough = outline.CellM <= CoarsestForLegsM + 1e-9;
        foreach (var leg in fineEnough ? legs : [])
        {
            ct.ThrowIfCancellationRequested();
            if (GoesThrough(rock, at[leg.From], at[leg.To]) is not { } goes)
            {
                continue;
            }

            looked++;
            if (goes)
            {
                crossing++;
                if (through.Count < MaxLegsNamed)
                {
                    through.Add(new ScanComparisonLegName(stations[leg.From].Name, stations[leg.To].Name));
                }
            }
        }

        var covered = Enumerable.Range(0, at.Length)
            .Where(i => distances[i] is not null)
            .Select(i => (Station: stations[i], Distance: Rounded(distances[i]!.Value)))
            .OrderByDescending(s => s.Distance)
            .ToList();
        var counted = covered.Where(s => s.Station.FittedResidualM is null).ToList();
        var others = stations.Count(s => s.FittedResidualM is null);
        return new ScanComparisonOutcome(
            new ScanComparisonFigures
            {
                CellM = outline.CellM,
                Stations = others,
                Covered = counted.Count,
                HalfM = counted.Count < FewestForShares ? null : NearestShare(counted, 0.5),
                NineOfTenM = counted.Count < FewestForShares ? null : NearestShare(counted, 0.9),
                WorstM = counted.Count == 0 ? null : counted[0].Distance,
                WorstStation = counted.Count == 0 ? null : counted[0].Station.Name,
                Legs = looked,
                LegsThrough = fineEnough ? crossing : null,
                Through = through,
                Fitted =
                [
                    .. Enumerable.Range(0, at.Length)
                        .Where(i => stations[i].FittedResidualM is not null)
                        .Select(i => new ScanComparisonFitted(
                            stations[i].Name,
                            distances[i] is { } near ? Rounded(near) : null,
                            Rounded(stations[i].FittedResidualM!.Value)))
                        .OrderByDescending(s => s.ResidualM),
                ],
                HeightShiftM = HeightShift(rock, at, covered.Count, ct),
            },
            [.. covered.Select(s => new ScanComparisonDistance(s.Station.Name, s.Distance))],
            null);
    }

    private static ScanComparisonOutcome Refused(string code) => new(null, [], code);

    private static double Rounded(double metres) => Math.Round(metres, 2);

    /// <summary>The distance at least this share of the stations is within; they come furthest first.</summary>
    private static double NearestShare(List<(ScanComparisonStation Station, double Distance)> furthestFirst, double share) =>
        furthestFirst[furthestFirst.Count - (int)Math.Ceiling(share * furthestFirst.Count)].Distance;

    /// <summary>
    /// Whether a leg goes through rock of the scan, or null for one that is not looked at: too long to
    /// be a sight, with nothing left of it once its ends are left out, or with no scanned rock beside
    /// it anywhere.
    /// </summary>
    /// <remarks>
    /// Being near rock is not enough: a leg runs along a wall for metres, and a survey's stations are
    /// on walls. So where the leg touches rock the way that rock faces is worked out, and the leg goes
    /// through it when, a little before and a little after, it is on opposite sides. A leg that meets
    /// a wall at a very flat angle, some fifteen degrees or less, is not far enough to either side by
    /// then and is not found; the page says so.
    /// </remarks>
    private static bool? GoesThrough(ScanOutlineGrid rock, Place from, Place to)
    {
        var length = from.To(to);
        if (!(length > 2 * EndM && length <= LongestLegM))
        {
            return null;
        }

        var beside = false;
        for (var along = EndM; along <= length - EndM;)
        {
            var here = from.Along(to, along / length);
            if (rock.Nearest(here, BesideWallM) is not { } near)
            {
                along += BesideWallM - rock.CellM;
                continue;
            }

            beside = true;
            if (near.DistanceM >= rock.CellM)
            {
                // Nothing nearer than this in any direction, so nothing along the leg before that.
                along += Math.Max(rock.CellM / 2, near.DistanceM - rock.CellM);
                continue;
            }

            if (rock.FacingAt(near.Point, Math.Max(3 * rock.CellM, 0.3)) is { } wall)
            {
                var before = wall.Side(from.Along(to, Math.Max(0, along - BesideWallM) / length));
                var after = wall.Side(from.Along(to, Math.Min(length, along + BesideWallM) / length));
                if (Math.Min(Math.Abs(before), Math.Abs(after)) >= AcrossM && Math.Sign(before) != Math.Sign(after))
                {
                    return true;
                }
            }

            along += rock.CellM / 2;
        }

        return beside ? false : null;
    }

    /// <summary>
    /// How much higher the scan lies when nearly all of the survey is off by one height. Asked only
    /// where hardly any station is near rock: a survey that lies in its scan has no such shift, and
    /// the next level of the cave, found above every station, would be taken for one.
    /// </summary>
    private static double? HeightShift(ScanOutlineGrid rock, Place[] stations, int covered, CancellationToken ct)
    {
        if (stations.Length < 5 || covered > stations.Length / 5)
        {
            return null;
        }

        return rock.CommonRise(stations, ct) is { } rise && Math.Abs(rise.UpM) >= LeastHeightShiftM && rise.Places >= stations.Length * 0.8
            ? rise.UpM
            : null;
    }
}
