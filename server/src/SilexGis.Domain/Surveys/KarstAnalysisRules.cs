// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SilexGis.Domain.Surveys;

/// <summary>The analyses that may be asked for, by the names the worker knows them under.</summary>
public static class KarstAnalysisKinds
{
    public const string FractalDimension = "fractal-dimension";
    public const string RandomWalkDimension = "random-walk-dimension";
    public const string ConductanceExponent = "conductance-exponent";
    public const string EquivalentConductance = "equivalent-conductance";

    public const string Flow = "flow";
    public const string Sectors = "sectors";
    public const string PassageSize = "passage-size";
    public const string PassageSizeEstimate = "passage-size-estimate";
    public const string CleanUp = "clean-up";

    public static IReadOnlyList<string> All { get; } =
    [
        FractalDimension, RandomWalkDimension, ConductanceExponent, EquivalentConductance,
        Flow, Sectors, PassageSize, PassageSizeEstimate, CleanUp,
    ];

    /// <summary>Whether the analysis is between two stations somebody chooses.</summary>
    public static bool IsBetweenStations(string kind) => kind is EquivalentConductance or Flow;

    /// <summary>Whether the analysis answers for single legs or stations as well, and not only for the whole.</summary>
    public static bool HasElements(string kind) => kind is Flow or Sectors or PassageSize or PassageSizeEstimate or CleanUp;

    /// <summary>Whether the analysis starts from the shots at the passages' walls.</summary>
    public static bool NeedsWallShots(string kind) => kind is PassageSize or PassageSizeEstimate;
}

/// <summary>What a leg of a survey conducts, for the analyses that send a flow through the network.</summary>
public static class KarstLegConductance
{
    /// <summary>One over its length, as if every passage had the same bore.</summary>
    public const string ByLength = "length";

    /// <summary>The same for every leg, whatever its length.</summary>
    public const string Equal = "equal";
}

/// <summary>
/// What an analysis was asked with. A member an analysis does not take is null for it.
/// </summary>
/// <param name="Seed">What the random draws start from: the same seed gives the same result.</param>
/// <param name="MaxRadius">Fractal dimension: the radius of the largest box the network is covered with, in legs.</param>
/// <param name="Walks">Random-walk dimension: how many walks are sent out.</param>
/// <param name="Pairs">Conductance exponent: how many pairs of stations are drawn.</param>
/// <param name="Conductance">What a leg conducts, one of <see cref="KarstLegConductance"/>.</param>
/// <param name="FromStation">Conductance between two stations: the one, by its stored name.</param>
/// <param name="ToStation">The other.</param>
/// <param name="Sectors">Sectors: into how many parts the network is to be divided.</param>
/// <param name="JoinWithinM">Clean-up: how near two places have to be to ask whether they join, in metres.</param>
public sealed record KarstAnalysisParameters(
    int? Seed = null,
    int? MaxRadius = null,
    int? Walks = null,
    int? Pairs = null,
    string? Conductance = null,
    string? FromStation = null,
    string? ToStation = null,
    int? Sectors = null,
    double? JoinWithinM = null)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// As it is stored. Members an analysis does not take are left out, so that a parameter added
    /// later does not make the stored rows of the other analyses unequal to the same request.
    /// </summary>
    public string Serialize() => JsonSerializer.Serialize(this, Options);

    public static KarstAnalysisParameters Deserialize(string json) =>
        JsonSerializer.Deserialize<KarstAnalysisParameters>(json, Options)
        ?? throw new JsonException("No parameters.");
}

/// <summary>One point of the curve a figure was read off.</summary>
public sealed record KarstCurvePoint(double? X, double? Y);

/// <summary>
/// The curve behind a fitted exponent: points on two logarithmic scales, and the straight line
/// through those from <paramref name="FitFrom"/> up to but not including <paramref name="FitTo"/>,
/// in logarithms to the base ten.
/// </summary>
public sealed record KarstCurve(
    IReadOnlyList<KarstCurvePoint> Points, int FitFrom, int FitTo, double? Slope, double? Intercept);

/// <summary>
/// How the sizes of two places differ with the way between them, in the logarithm of the size: the
/// points measured, and the curve through them, <c>Nugget + Sill * (1 - exp(-3 x / RangeM))</c>.
/// </summary>
public sealed record KarstVariogram(IReadOnlyList<KarstCurvePoint> Points, double Nugget, double Sill, double RangeM);

/// <summary>How good an estimate of the width or of the height is, tried on the stations that were measured.</summary>
/// <param name="TypicalErrorPercent">How far off half of the estimates were, in percent, each made without the station's own size.</param>
/// <param name="PlainErrorPercent">The same with the cave's middle size given for every station: an estimate no nearer than that knows nothing of the place.</param>
public sealed record KarstSizeEstimate(double TypicalErrorPercent, double PlainErrorPercent, KarstVariogram Variogram);

/// <summary>One part of a network divided into sectors.</summary>
public sealed record KarstSector(int Stations, double LengthM);

/// <summary>What an analysis answered.</summary>
/// <param name="Value">
/// The headline: the dimension or exponent, the conductance, how many sectors there are, the median
/// width in metres, measured or estimated, or how many places are worth a second look.
/// </param>
/// <param name="Low">The lower end of the interval the figure lies in; null when the points allow none.</param>
/// <param name="High">The upper end; null beside a lower one when the points set the figure no upper bound.</param>
/// <param name="Confidence">How sure that interval is, out of one; null for a figure that is not fitted.</param>
/// <param name="Stations">The stations of the network.</param>
/// <param name="StationsUsed">Those of the piece that was analysed: the largest one, or the one holding the chosen stations.</param>
/// <param name="Pieces">How many pieces the network is in.</param>
/// <param name="ShortestWayM">Between two stations: the shortest way through the passages.</param>
/// <param name="StraightLineM">Between two stations: the straight line.</param>
/// <param name="LegsCarrying">Flow: how many legs carry any of it.</param>
/// <param name="CarryingM">Flow: how long those are together.</param>
/// <param name="Sectors">Sectors: each of them, the largest first.</param>
/// <param name="JoiningLegs">Sectors: how many legs lead from one to another.</param>
/// <param name="JoiningM">Sectors: how long those are together.</param>
/// <param name="MedianHeightM">Passage size: the median height, beside the median width.</param>
/// <param name="Junctions">Passage size: stations with wall shots at a junction, where there is no one width; left out of the medians.</param>
/// <param name="Unmeasured">Passage size: stations whose wall shots give no width or no height, on a shaft or shot to one side only.</param>
/// <param name="Estimated">Size estimate: how many stations without a measured size were given one.</param>
/// <param name="OutOfReach">Size estimate: how many were not, being in a piece of the survey where nothing was measured.</param>
/// <param name="Coverage">Size estimate: what share of the measured sizes lay in the range their own estimate gave, out of one.</param>
/// <param name="WidthEstimate">Size estimate: how good the widths are.</param>
/// <param name="HeightEstimate">Size estimate: how good the heights are.</param>
/// <param name="LikelyWallShots">Clean-up: legs that look like wall shots nobody marked.</param>
/// <param name="MissingJoints">Clean-up: places where two pieces of the survey come near each other.</param>
/// <param name="PossibleLoops">Clean-up: dead ends near a place they are a long way round from.</param>
public sealed record KarstAnalysisResult(
    double Value,
    double? Low,
    double? High,
    double? Confidence,
    int Stations,
    int StationsUsed,
    int LegsUsed,
    int Pieces,
    KarstCurve? Curve = null,
    double? ShortestWayM = null,
    double? StraightLineM = null,
    int? LegsCarrying = null,
    double? CarryingM = null,
    IReadOnlyList<KarstSector>? Sectors = null,
    int? JoiningLegs = null,
    double? JoiningM = null,
    double? MedianHeightM = null,
    int? Junctions = null,
    int? Unmeasured = null,
    int? LikelyWallShots = null,
    int? MissingJoints = null,
    int? PossibleLoops = null,
    int? Estimated = null,
    int? OutOfReach = null,
    double? Coverage = null,
    KarstSizeEstimate? WidthEstimate = null,
    KarstSizeEstimate? HeightEstimate = null);

/// <summary>What an analysis found at one station, which is named by its number in the survey file.</summary>
/// <param name="Sector">Sectors: which one, counted from nought.</param>
/// <param name="Junction">Passage size: more than two passages meet here, so the size is a mean reach and no cross-section.</param>
/// <param name="Range">Size estimate: what the size may be instead; null for a measured one.</param>
public sealed record KarstStationElement(
    long Station, int? Sector = null, double? WidthM = null, double? HeightM = null, bool? Junction = null, KarstSizeRange? Range = null);

/// <summary>The ends of the range an estimated width and height lie in.</summary>
public sealed record KarstSizeRange(double WidthLowM, double WidthHighM, double HeightLowM, double HeightHighM);

/// <summary>A leg between two stations of the file, and the share of the flow it carries where that was asked.</summary>
public sealed record KarstLegElement(long From, long To, double? Share = null);

/// <summary>Two stations that are near each other and not joined there.</summary>
public sealed record KarstGap(long From, long To, double DistanceM);

/// <summary>
/// What an analysis answered leg by leg or station by station. It names places of the survey, so it is
/// for whoever may see the cave's exact location and for nobody else.
/// </summary>
public sealed record KarstElements(
    IReadOnlyList<KarstLegElement>? Legs = null,
    IReadOnlyList<KarstStationElement>? Stations = null,
    IReadOnlyList<KarstLegElement>? WallShots = null,
    IReadOnlyList<KarstGap>? Joints = null,
    IReadOnlyList<KarstGap>? Loops = null)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Serialize() => JsonSerializer.Serialize(this, Options);

    public static KarstElements Deserialize(string json) =>
        JsonSerializer.Deserialize<KarstElements>(json, Options) ?? throw new JsonException("No elements.");

    /// <summary>
    /// The figure each leg is drawn by, in the order of <see cref="Legs"/>: the share of the flow; the
    /// sector, for a leg that lies in one; or the size of the passage, the square root of width times
    /// height, over whichever of its ends was measured. Null where a leg has none.
    /// </summary>
    public IReadOnlyList<double?> LegValues()
    {
        var at = new Dictionary<long, KarstStationElement>();
        foreach (var station in Stations ?? [])
        {
            at.TryAdd(station.Station, station);
        }

        double? Size(long station) =>
            at.GetValueOrDefault(station) is { Junction: not true, WidthM: > 0 and var width, HeightM: > 0 and var height }
                ? Math.Sqrt(width * height)
                : null;
        double? Of(KarstLegElement leg)
        {
            if (leg.Share is not null)
            {
                return leg.Share;
            }

            if (at.GetValueOrDefault(leg.From)?.Sector is { } sector)
            {
                return at.GetValueOrDefault(leg.To)?.Sector == sector ? sector : null;
            }

            var (from, to) = (Size(leg.From), Size(leg.To));
            return from is null ? to : to is null ? from : (from + to) / 2;
        }

        return [.. (Legs ?? []).Select(Of)];
    }

    /// <summary>
    /// For an estimate, the lowest and highest figure each leg may have instead of that of
    /// <see cref="LegValues"/>, in the same order and formed in the same way; null for a leg without one.
    /// </summary>
    public IReadOnlyList<(double Low, double High)?> LegRanges()
    {
        var at = new Dictionary<long, KarstSizeRange>();
        foreach (var station in Stations ?? [])
        {
            if (station.Range is { } range)
            {
                at.TryAdd(station.Station, range);
            }
        }

        (double Low, double High)? Of(KarstLegElement leg)
        {
            KarstSizeRange[] ends = [.. new[] { at.GetValueOrDefault(leg.From), at.GetValueOrDefault(leg.To) }.OfType<KarstSizeRange>()];
            return ends.Length == 0
                ? null
                : (ends.Average(e => Math.Sqrt(e.WidthLowM * e.HeightLowM)), ends.Average(e => Math.Sqrt(e.WidthHighM * e.HeightHighM)));
        }

        return [.. (Legs ?? []).Select(Of)];
    }
}

/// <summary>
/// What may be asked of the karstnet worker, with which parameters, and what it would cost.
/// </summary>
/// <remarks>
/// The cost matters because the worker does one thing at a time: an analysis that runs for an hour
/// holds up everybody else's. The estimates are fitted to timings of the worker on generated networks
/// of 41 to 20,000 stations; they are for deciding whether to ask first, not a promise.
/// </remarks>
public static class KarstAnalysisRules
{
    public const int DefaultSeed = 1;
    public const int DefaultMaxRadius = 10;
    public const int DefaultWalks = 5_000;
    public const int DefaultPairs = 10_000;
    public const int MaxStationName = 500;

    public const int DefaultSectors = 6;
    public const double DefaultJoinWithinM = 15;

    private const int MinSectors = 2;
    private const int MinMaxRadius = 3;
    private const int MinWalks = 100;
    private const int MinPairs = 100;

    /// <summary>
    /// The most legs one random walk goes. The reference program lets a walk go as many as the cave's
    /// extent holds average legs, and keeps every position of every walk in memory; a large cave
    /// surveyed in short legs would fill the worker. The exponent is read off long before this many.
    /// </summary>
    public const int MaxWalkSteps = 1_000;

    /// <summary>An analysis expected to take longer than this is started only by somebody who was told so.</summary>
    public const double ConfirmAboveSeconds = 60;

    /// <summary>
    /// The conductance exponent holds several square matrices of the network's size in memory; past
    /// this many stations they do not fit in what the worker is given.
    /// </summary>
    public const int MaxStationsForExponent = 6_000;

    /// <summary>The parameters as they are stored and run: defaults filled in, a station pair in one order.</summary>
    public static KarstAnalysisParameters Complete(string kind, KarstAnalysisParameters? asked)
    {
        var p = asked ?? new KarstAnalysisParameters();
        var seed = p.Seed ?? DefaultSeed;
        switch (kind)
        {
            case KarstAnalysisKinds.FractalDimension:
                return new KarstAnalysisParameters(seed, MaxRadius: p.MaxRadius ?? DefaultMaxRadius);
            case KarstAnalysisKinds.RandomWalkDimension:
                return new KarstAnalysisParameters(seed, Walks: p.Walks ?? DefaultWalks);
            case KarstAnalysisKinds.ConductanceExponent:
                return new KarstAnalysisParameters(
                    seed, Pairs: p.Pairs ?? DefaultPairs, Conductance: p.Conductance ?? KarstLegConductance.ByLength);
            case KarstAnalysisKinds.Sectors:
                return new KarstAnalysisParameters(
                    seed, Conductance: p.Conductance ?? KarstLegConductance.ByLength, Sectors: p.Sectors ?? DefaultSectors);
            case KarstAnalysisKinds.PassageSize:
                return new KarstAnalysisParameters();
            case KarstAnalysisKinds.PassageSizeEstimate:
                return new KarstAnalysisParameters(seed);
            case KarstAnalysisKinds.CleanUp:
                return new KarstAnalysisParameters(JoinWithinM: p.JoinWithinM ?? DefaultJoinWithinM);
            case KarstAnalysisKinds.EquivalentConductance:
            case KarstAnalysisKinds.Flow:
                // The way back conducts as the way there does, so one order holds both questions.
                var swap = string.CompareOrdinal(p.FromStation, p.ToStation) > 0;
                return new KarstAnalysisParameters(
                    Conductance: p.Conductance ?? KarstLegConductance.ByLength,
                    FromStation: swap ? p.ToStation : p.FromStation,
                    ToStation: swap ? p.FromStation : p.ToStation);
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not an analysis.");
        }
    }

    /// <summary>The parameters an analysis costs least with: a network too large for these is too large for it.</summary>
    public static KarstAnalysisParameters Least(string kind) =>
        Complete(kind, new KarstAnalysisParameters(MaxRadius: MinMaxRadius, Walks: MinWalks, Pairs: MinPairs, Sectors: MinSectors));

    /// <summary>What is wrong with a request, one entry a member; empty when it may be run.</summary>
    public static IReadOnlyDictionary<string, string> Problems(string kind, KarstAnalysisParameters? asked)
    {
        var problems = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!KarstAnalysisKinds.All.Contains(kind))
        {
            problems["kind"] = $"Must be one of: {string.Join(", ", KarstAnalysisKinds.All)}.";
            return problems;
        }

        var p = asked ?? new KarstAnalysisParameters();
        var taken = Complete(kind, new KarstAnalysisParameters(FromStation: "a", ToStation: "b"));
        void Member(string name, object? given, object? takes, bool valid, string rule)
        {
            if (given is not null && takes is null)
            {
                problems[name] = "This analysis does not take it.";
            }
            else if (given is not null && !valid)
            {
                problems[name] = rule;
            }
        }

        Member("seed", p.Seed, taken.Seed, p.Seed is >= 0, "Must be nought or more.");
        Member("maxRadius", p.MaxRadius, taken.MaxRadius, p.MaxRadius is >= MinMaxRadius and <= 50, "Must be from 3 to 50.");
        Member("walks", p.Walks, taken.Walks, p.Walks is >= MinWalks and <= 50_000, "Must be from 100 to 50000.");
        Member("pairs", p.Pairs, taken.Pairs, p.Pairs is >= MinPairs and <= 200_000, "Must be from 100 to 200000.");
        Member("conductance", p.Conductance, taken.Conductance,
            p.Conductance is KarstLegConductance.ByLength or KarstLegConductance.Equal, "Must be one of: length, equal.");
        Member("fromStation", p.FromStation, taken.FromStation, IsName(p.FromStation), "Must name a station.");
        Member("toStation", p.ToStation, taken.ToStation, IsName(p.ToStation), "Must name a station.");
        Member("sectors", p.Sectors, taken.Sectors, p.Sectors is >= MinSectors and <= 30, "Must be from 2 to 30.");
        Member("joinWithinM", p.JoinWithinM, taken.JoinWithinM, p.JoinWithinM is >= 0.5 and <= 100, "Must be from 0.5 to 100.");
        if (KarstAnalysisKinds.IsBetweenStations(kind))
        {
            if (p.FromStation is null)
            {
                problems["fromStation"] = "Must name a station.";
            }

            if (p.ToStation is null)
            {
                problems["toStation"] = "Must name a station.";
            }
            else if (p.ToStation == p.FromStation)
            {
                problems["toStation"] = "Must be another station.";
            }
        }

        return problems;
    }

    // A control character is in no station's name, and the database refuses to look for some of them.
    private static bool IsName(string? name) => name?.Length is > 0 and <= MaxStationName && !name.Any(char.IsControl);

    /// <summary>Roughly how long the worker needs, in seconds, for a network of this many stations.</summary>
    public static double EstimateSeconds(string kind, int stations, KarstAnalysisParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        double Power(double seconds, double at, double exponent) => seconds * Math.Pow(Math.Max(0, stations) / at, exponent);
        var cost = kind switch
        {
            // Each width is one covering of the network.
            KarstAnalysisKinds.FractalDimension =>
                Power(13.9, 1716, 2.6) * (parameters.MaxRadius ?? DefaultMaxRadius) / DefaultMaxRadius,
            // Two millionths of a second a leg walked. A walk goes as many legs as the cave's extent holds
            // average ones, which is never more than the network has.
            KarstAnalysisKinds.RandomWalkDimension =>
                (parameters.Walks ?? DefaultWalks) * (double)Math.Clamp(stations, 0, MaxWalkSteps) * 2.2e-6,
            KarstAnalysisKinds.ConductanceExponent => Power(2.1, 1716, 2.8) + ((parameters.Pairs ?? DefaultPairs) / 20_000d),
            KarstAnalysisKinds.EquivalentConductance or KarstAnalysisKinds.Flow => Power(1.7, 20_000, 1.2),
            // The stations are grouped several times over; the most groups cost most.
            KarstAnalysisKinds.Sectors =>
                Power(12, 20_000, 1.2) * (0.2 + (0.8 * (parameters.Sectors ?? DefaultSectors) / 30)),
            KarstAnalysisKinds.PassageSize => Power(4.5, 20_000, 1),
            KarstAnalysisKinds.PassageSizeEstimate => Power(15, 20_000, 1.2),
            // The way round from each dead end, and every station near one: the second part is that of a
            // survey in legs so short that most of it lies within the distance.
            KarstAnalysisKinds.CleanUp =>
                Power(4, 20_000, 1.2) + (Power(33, 20_000, 1.8) * (parameters.JoinWithinM ?? DefaultJoinWithinM) / 100),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not an analysis."),
        };
        return Math.Max(1, cost);
    }

    /// <summary>Whether the network is larger than this analysis is ever run on.</summary>
    /// <param name="limitSeconds">The longest the worker lets one job run.</param>
    /// <param name="maxStations">The largest network handed to the worker at all.</param>
    public static bool TooLarge(
        string kind, int stations, KarstAnalysisParameters parameters, double limitSeconds, int maxStations) =>
        stations > maxStations
        || (kind == KarstAnalysisKinds.ConductanceExponent && stations > MaxStationsForExponent)
        || EstimateSeconds(kind, stations, parameters) > limitSeconds;
}
