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

    public static IReadOnlyList<string> All { get; } =
        [FractalDimension, RandomWalkDimension, ConductanceExponent, EquivalentConductance];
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
public sealed record KarstAnalysisParameters(
    int? Seed = null,
    int? MaxRadius = null,
    int? Walks = null,
    int? Pairs = null,
    string? Conductance = null,
    string? FromStation = null,
    string? ToStation = null)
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

/// <summary>What an analysis answered.</summary>
/// <param name="Low">The lower end of the interval the figure lies in; null when the points allow none.</param>
/// <param name="High">The upper end; null beside a lower one when the points set the figure no upper bound.</param>
/// <param name="Confidence">How sure that interval is, out of one; null for a figure that is not fitted.</param>
/// <param name="Stations">The stations of the network.</param>
/// <param name="StationsUsed">Those of the piece that was analysed: the largest one, or the one holding the chosen stations.</param>
/// <param name="Pieces">How many pieces the network is in.</param>
/// <param name="ShortestWayM">Between two stations: the shortest way through the passages.</param>
/// <param name="StraightLineM">Between two stations: the straight line.</param>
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
    double? StraightLineM = null);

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
            case KarstAnalysisKinds.EquivalentConductance:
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
        Complete(kind, new KarstAnalysisParameters(MaxRadius: MinMaxRadius, Walks: MinWalks, Pairs: MinPairs));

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
        if (kind == KarstAnalysisKinds.EquivalentConductance)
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
            KarstAnalysisKinds.EquivalentConductance => Power(1.7, 20_000, 1.2),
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
