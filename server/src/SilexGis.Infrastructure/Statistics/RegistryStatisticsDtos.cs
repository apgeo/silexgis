// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Statistics;

namespace SilexGis.Infrastructure.Statistics;

/// <summary>
/// Which measured column a registry statistic is taken over.
/// </summary>
/// <remarks>
/// A closed set, and it is closed for two reasons. A column name cannot be a parameter, so the only
/// safe way to put one into a statement is for it never to have come from outside; and not every
/// number on a cave may be summarised. <b>Altitude is deliberately absent.</b> A height above sea
/// level is a coordinate: asked one range at a time it narrows to a value, and a value plus the
/// little else a registry gives away places a cave whose position is closed to the caller. Every
/// measure below is a measurement of the cave itself, or of its survey's passage network, and locates nothing.
/// <para>
/// <b>A figure is open here to whoever its own panel on the cave's page is open to.</b> The network
/// figures are shown to every reader of the cave; what the legs and the wall distances add up to is
/// shown only to a reader who may place the cave exactly, so for anybody else that cave stands here
/// as one that was never measured. <see cref="RegistryMeasureRights"/> says which is which.
/// </para>
/// </remarks>
public enum RegistryMeasure
{
    /// <summary>Surveyed passage length, in metres.</summary>
    SurveyedLength = 0,

    /// <summary>Length as estimated rather than surveyed, in metres.</summary>
    EstimatedLength = 1,

    /// <summary>Vertical extent, in metres — not a height above sea level.</summary>
    Depth = 2,

    /// <summary>Extent above the entrance, in metres.</summary>
    PositiveDepth = 3,

    /// <summary>Extent below the entrance, in metres.</summary>
    NegativeDepth = 4,

    /// <summary>Straight-line extent of the surveyed cave, in metres.</summary>
    RealExtension = 5,

    /// <summary>Extent of the cave projected onto the horizontal, in metres.</summary>
    ProjectedExtension = 6,

    /// <summary>Enclosed volume, in cubic metres.</summary>
    Volume = 7,

    /// <summary>Plan area, in square metres.</summary>
    Area = 8,

    /// <summary>Ramification index — passage length over extent, a pure number.</summary>
    RamificationIndex = 9,

    /// <summary>How evenly the passages run in every direction of space, from 0 to 1, measured from the cave's survey.</summary>
    OrientationEntropy3D = 10,

    /// <summary>The fractal dimension of the passage network, where somebody had karstnet compute it with the values first offered.</summary>
    FractalDimension = 11,

    /// <summary>The conductance exponent of the passage network, on the same terms.</summary>
    ConductanceExponent = 12,

    /// <summary>Loops of the surveyed network that do not follow from one another.</summary>
    IndependentLoops = 13,

    /// <summary>Places where three or more passages meet.</summary>
    PassageJunctions = 14,

    /// <summary>Places where the survey stops.</summary>
    DeadEnds = 15,

    /// <summary>Loops against the most a network of this size could hold.</summary>
    Loopiness = 16,

    /// <summary>Connections against the most a network of this size could hold.</summary>
    Connectedness = 17,

    /// <summary>Passages at an average junction or dead end.</summary>
    MeanDegree = 18,

    /// <summary>Whether junctions tend to join junctions (above nought) or dead ends (below it).</summary>
    JunctionCorrelation = 19,

    /// <summary>Average length of a passage between two junctions or dead ends, in metres.</summary>
    MeanBranchLength = 20,

    /// <summary>Spread of those lengths against their average.</summary>
    BranchLengthVariation = 21,

    /// <summary>How evenly those lengths are spread, from 0 to 1.</summary>
    LengthEntropy = 22,

    /// <summary>How evenly the passages run in every compass direction, from 0 to 1.</summary>
    OrientationEntropy = 23,

    /// <summary>Passage length over the straight line between its ends, averaged over the branches.</summary>
    MeanTortuosity = 24,

    /// <summary>Branches between two places of the network, on average.</summary>
    AverageShortestPath = 25,

    /// <summary>How far one junction dominates the routes through the network, from 0 to 1.</summary>
    CentralPointDominance = 26,

    /// <summary>Length of the surveyed passage as its legs add up, in metres; not the figure on the record.</summary>
    MeasuredLength = 27,

    /// <summary>Highest surveyed point less the lowest, in metres. A difference, never a height above sea level.</summary>
    MeasuredVerticalExtent = 28,

    /// <summary>Vertical extent over length, from 0 to 1.</summary>
    Verticality = 29,

    /// <summary>Length on the map over length along the passage, from 0 to 1.</summary>
    Horizontality = 30,

    /// <summary>The greatest distance across the cave over its length, from 0 to 1.</summary>
    Linearity = 31,

    /// <summary>The middle passage width over the stations where one was measured, in metres.</summary>
    MedianPassageWidth = 32,

    /// <summary>The middle passage height, in metres.</summary>
    MedianPassageHeight = 33,

    /// <summary>The middle cross-section area, in square metres.</summary>
    MedianPassageArea = 34,

    /// <summary>The middle width over height: above one is wider than it is tall.</summary>
    MedianWidthHeightRatio = 35,
}

/// <summary>Whose eyes a measure is open to, beyond the right to read the cave.</summary>
public static class RegistryMeasureRights
{
    /// <summary>
    /// Whether a cave's reading of this measure is open only to a caller who may place the cave
    /// exactly. True for what is summed from the survey's legs and wall distances, whose panels on
    /// the cave's page are withheld on those terms; false for what the record holds and for the
    /// figures of the network as a whole.
    /// </summary>
    /// <remarks>
    /// Exhaustive on purpose: a new measure does not compile into an answer until somebody has said
    /// which panel it comes from.
    /// </remarks>
    public static bool NeedsPlacement(this RegistryMeasure measure) => measure switch
    {
        RegistryMeasure.SurveyedLength
            or RegistryMeasure.EstimatedLength
            or RegistryMeasure.Depth
            or RegistryMeasure.PositiveDepth
            or RegistryMeasure.NegativeDepth
            or RegistryMeasure.RealExtension
            or RegistryMeasure.ProjectedExtension
            or RegistryMeasure.Volume
            or RegistryMeasure.Area
            or RegistryMeasure.RamificationIndex => false,
        RegistryMeasure.OrientationEntropy3D
            or RegistryMeasure.FractalDimension
            or RegistryMeasure.ConductanceExponent
            or RegistryMeasure.IndependentLoops
            or RegistryMeasure.PassageJunctions
            or RegistryMeasure.DeadEnds
            or RegistryMeasure.Loopiness
            or RegistryMeasure.Connectedness
            or RegistryMeasure.MeanDegree
            or RegistryMeasure.JunctionCorrelation
            or RegistryMeasure.MeanBranchLength
            or RegistryMeasure.BranchLengthVariation
            or RegistryMeasure.LengthEntropy
            or RegistryMeasure.OrientationEntropy
            or RegistryMeasure.MeanTortuosity
            or RegistryMeasure.AverageShortestPath
            or RegistryMeasure.CentralPointDominance => false,
        RegistryMeasure.MeasuredLength
            or RegistryMeasure.MeasuredVerticalExtent
            or RegistryMeasure.Verticality
            or RegistryMeasure.Horizontality
            or RegistryMeasure.Linearity
            or RegistryMeasure.MedianPassageWidth
            or RegistryMeasure.MedianPassageHeight
            or RegistryMeasure.MedianPassageArea
            or RegistryMeasure.MedianWidthHeightRatio => true,
        _ => throw new ArgumentOutOfRangeException(
            nameof(measure), measure, "nobody has said who may see this measure."),
    };
}

/// <summary>
/// Which caves a registry statistic is taken over.
/// </summary>
/// <param name="AreaId">A karst area, if the question is about one. Membership is the declared
/// containment chain somebody entered, never a spatial test — the same rule the per-area statistics
/// already publish, and for the same two reasons: a spatial test would be a second opinion about
/// what is in the area, and it would make every area's count a probe for where a protected cave
/// sits. <b>Scoping to an area makes the answer spatial</b>, which is what excludes caves the caller
/// may read but may not place; see the query's own remarks.</param>
/// <param name="CaveTypeId">One kind of cave, if the question is about one.</param>
/// <param name="RockTypeId">One rock, if the question is about one.</param>
/// <param name="Region">One named region, matched exactly. The region is not withheld from anybody
/// who may read the cave — the cave page and the listing both show it — so narrowing by it
/// discloses nothing the caller was not already shown.</param>
public sealed record RegistryStatisticsScope(
    Guid? AreaId = null,
    long? CaveTypeId = null,
    long? RockTypeId = null,
    string? Region = null)
{
    /// <summary>
    /// True when the scope names a place, and therefore when the answer is about where caves are
    /// rather than only about how big they are.
    /// </summary>
    public bool IsSpatiallyScoped => AreaId is not null;
}

/// <summary>The extent of a measure over a scope, before any histogram is drawn over it.</summary>
/// <param name="CaveCount">Caves in the scope, whether or not they record the measure.</param>
/// <param name="MeasuredCount">Caves that record it — the denominator every fraction here uses, and
/// the number that tells a small total from a mostly-unrecorded one.</param>
/// <param name="Minimum">Smallest recorded value, null when none is recorded.</param>
/// <param name="Maximum">Largest recorded value.</param>
public sealed record RegistryMeasureBoundsRow(
    int CaveCount, int MeasuredCount, double? Minimum, double? Maximum);

/// <summary>One sector of a histogram as the database counted it, before the publication rule.</summary>
public sealed record RegistryBinRow(int Bucket, int Count);

/// <summary>
/// One cave's readings of the measures a grouping was asked over, straight off the statement.
/// </summary>
/// <param name="Id">The cave.</param>
/// <param name="Values">One entry per named measure, in the order they were named. A null is a
/// measure this cave does not record — carried rather than dropped, because how many caves lack
/// which measure is half of the answer a grouping owes its reader.</param>
public sealed record RegistryMetricVectorRow(Guid Id, double?[] Values);

/// <summary>
/// A grouping of the caves in scope by their measures, with the account of who it left out.
/// </summary>
/// <param name="Measures">The measures the distances were taken over, in the order asked.</param>
/// <param name="Model">The grouping itself.</param>
/// <param name="Basis">What it was computed over, in words.</param>
/// <param name="BasisKind">Which sentence that is, by name.</param>
public sealed record RegistryClustering(
    IReadOnlyList<RegistryMeasure> Measures,
    MetricClusterModel Model,
    string Basis,
    string BasisKind);

/// <summary>
/// Raised when the scope holds more caves than one grouping is answered over.
/// </summary>
/// <remarks>
/// A refusal rather than a truncation on purpose. Grouping the first so many caves and labelling
/// the answer with the whole scope would be the one misreading this surface is built to prevent,
/// and unlike a missing measure it would leave no trace in the answer for a reader to notice.
/// </remarks>
public sealed class RegistryScopeTooLargeException(int limit)
    : Exception($"A grouping is answered over at most {limit} caves.")
{
    /// <summary>The most caves a grouping is answered over.</summary>
    public int Limit { get; } = limit;
}

/// <summary>A measure's quantiles, as fractions of the way through the recorded values.</summary>
/// <param name="Fraction">Between zero and one.</param>
/// <param name="Value">The value at that fraction, interpolated between the two observations it
/// falls between rather than snapped to one of them.</param>
public sealed record RegistryPercentileRow(double Fraction, double? Value);

/// <summary>
/// How two measures move together, over the caves that record both.
/// </summary>
/// <param name="Count">Caves contributing a pair. Everything else here is null below two of them.</param>
/// <param name="Slope">Slope of the least-squares line of the second measure on the first.</param>
/// <param name="Intercept">Where that line meets the axis.</param>
/// <param name="RSquared">The fraction of the variation the line accounts for.</param>
/// <param name="Correlation">The correlation coefficient, which carries the sign the squared figure
/// loses.</param>
/// <param name="Logarithmic">True when the fit was taken over the logarithms of both measures. A
/// length against a depth is a straight line only on logarithmic axes, and the slope of that line —
/// how many times longer a cave gets for each doubling of its depth — is the figure worth reading.</param>
public sealed record RegistryCorrelationRow(
    int Count,
    double? Slope,
    double? Intercept,
    double? RSquared,
    double? Correlation,
    bool Logarithmic);

/// <summary>How many caves stand under each region in the scope.</summary>
/// <param name="Region">Null for caves with no region recorded, which are a row of their own rather
/// than dropped: how much of a registry is unrecorded is part of what a breakdown says.</param>
public sealed record RegistryRegionRow(string? Region, int CaveCount);

/// <summary>One cave of a comparison, straight off the statement.</summary>
/// <param name="Values">One entry per measure asked for, in that order; null where the cave has no
/// reading, or none this caller may see.</param>
public sealed record RegistryComparedCaveRow(Guid Id, string? Name, double?[] Values);

/// <summary>How many caves in scope one entry of a vocabulary would leave, were it chosen.</summary>
public sealed record RegistryFacetCount(long Id, int CaveCount);

/// <summary>How many placeable caves in scope one region would leave, were it chosen.</summary>
public sealed record RegistryRegionFacet(string Region, int CaveCount);

/// <summary>
/// What the scope controls can say before one of them is used: beside every choice, how many caves
/// it would leave with the other narrowings as they stand.
/// </summary>
/// <param name="CaveTypes">Counted over the caves the caller may read, in the order of the
/// vocabulary. A type no cave in scope has is absent.</param>
/// <param name="RockTypes">The same, by rock.</param>
/// <param name="Regions">Counted only over the caves the caller may also place exactly, for the
/// reason the breakdown by region is: a count under a named place says where its caves are. In the
/// order of the names, never of the counts.</param>
public sealed record RegistryFacets(
    IReadOnlyList<RegistryFacetCount> CaveTypes,
    IReadOnlyList<RegistryFacetCount> RockTypes,
    IReadOnlyList<RegistryRegionFacet> Regions,
    string Basis,
    string BasisKind);

/// <summary>One cave's readings of the two measures a fit was taken over.</summary>
/// <param name="CaveId">The cave, which the caller may read.</param>
/// <param name="Name">Its name as the cave list shows it, null where it has none.</param>
public sealed record RegistryCavePair(Guid CaveId, string? Name, double X, double Y);

/// <summary>The observations behind a fitted line: the same caves the fit counted.</summary>
/// <param name="Count">How many caves the fit was taken over, whether or not all are listed.</param>
/// <param name="XMinimum">Least horizontal value over all of them, null when there is none.</param>
/// <param name="XMaximum">Greatest horizontal value over all of them.</param>
/// <param name="Truncated">True when there are more caves than one answer lists, and
/// <paramref name="Pairs"/> is an even sample of them.</param>
public sealed record RegistryCorrelationPairs(
    RegistryMeasure X,
    RegistryMeasure Y,
    bool Logarithmic,
    int Count,
    double? XMinimum,
    double? XMaximum,
    bool Truncated,
    IReadOnlyList<RegistryCavePair> Pairs,
    string Basis,
    string BasisKind);

/// <summary>What a grouping of caves is by: a vocabulary every cave record carries.</summary>
public enum RegistryCategory
{
    CaveType = 0,

    RockType = 1,
}

/// <summary>
/// One group of a comparison by category: its size, and the five numbers a box is drawn from.
/// </summary>
/// <param name="CategoryId">The cave type or rock type; null for the caves that record none.</param>
/// <param name="CaveCount">Caves in the group.</param>
/// <param name="MeasuredCount">Of those, how many record the measure.</param>
/// <param name="LowerDecile">The tenth percentile, where the box's lower whisker ends. It and the
/// other four numbers are null for a group measured on fewer caves than the floor the answer names,
/// and only its counts are published.</param>
/// <param name="UpperDecile">The ninetieth percentile, where the upper whisker ends.</param>
public sealed record RegistryCategoryGroup(
    long? CategoryId,
    int CaveCount,
    int MeasuredCount,
    double? LowerDecile,
    double? LowerQuartile,
    double? Median,
    double? UpperQuartile,
    double? UpperDecile);

/// <summary>A measure compared across the groups of one category, over a scope.</summary>
/// <param name="MinimumGroupCaveCount">The floor a group's figures need, published so a reader
/// meeting a group with no box knows why.</param>
public sealed record RegistryCategoryComparison(
    RegistryMeasure Measure,
    RegistryCategory Category,
    int MinimumGroupCaveCount,
    IReadOnlyList<RegistryCategoryGroup> Groups,
    string Basis,
    string BasisKind);

/// <summary>
/// A measure summarised over a scope: its extent, its histogram after the publication rule, its
/// quantiles, and the two distribution fits.
/// </summary>
/// <param name="FitSampleCount">Recorded values the two fits were given. A fit's own count can be
/// smaller, because a value of nought has no logarithm.</param>
/// <param name="FitSampleCut">True when more caves record the measure than the fits are taken over,
/// and they were given an even sample. Everything else in the answer is over all of them.</param>
/// <param name="Basis">What the figures were computed over, in words, so a reader who compares two
/// people's copies of the same answer can see why they differ.</param>
/// <param name="BasisKind">Which sentence <paramref name="Basis"/> is, by name ("readable" or
/// "area", or "surveyed" for a measure only a reader who may place the cave sees), so a client can
/// show it in the reader's own language.</param>
public sealed record RegistryDistribution(
    RegistryMeasure Measure,
    int CaveCount,
    int MeasuredCount,
    double? Minimum,
    double? Maximum,
    IReadOnlyList<DistributionBin> Bins,
    IReadOnlyList<RegistryPercentileRow> Percentiles,
    LognormalFit? Lognormal,
    ParetoTailFit? ParetoTail,
    int FitSampleCount,
    bool FitSampleCut,
    string Basis,
    string BasisKind);
