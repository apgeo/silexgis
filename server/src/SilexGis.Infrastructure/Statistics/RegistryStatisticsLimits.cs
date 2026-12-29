// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Statistics;

/// <summary>
/// The bounds a registry statistic is answered within, in one place so the rule that refuses a
/// request and the arithmetic that answers it cannot come to disagree about what is allowed.
/// </summary>
/// <remarks>
/// The floor below is the one that is not a matter of taste. The others bound work; that one bounds
/// what may be said, and it is checked as validation rather than being buried in a query so a
/// caller who asks for a histogram fine enough to isolate a single cave is told no in the same
/// language as any other bad request.
/// </remarks>
public static class RegistryStatisticsLimits
{
    /// <summary>Fewest sectors a histogram may be asked for.</summary>
    public const int MinimumBinCount = 2;

    /// <summary>
    /// Most sectors a histogram may be asked for. A hundred sectors over a registry of a few
    /// hundred caves is already finer than the data supports; past that the request is a way of
    /// asking for the values one at a time.
    /// </summary>
    public const int MaximumBinCount = 100;

    /// <summary>Sectors a histogram is drawn with when the caller names no number.</summary>
    public const int DefaultBinCount = 20;

    /// <summary>
    /// Fewest caves a published sector may hold. A sector holding one or two is joined to its
    /// neighbour — never removed, because a gap in an even axis announces that something rare sits
    /// exactly there, and on an axis of lengths that is narrow enough to name the cave.
    /// </summary>
    /// <remarks>
    /// Three rather than two: two caves of nearly equal length in one narrow sector identify each
    /// other to anybody who knows one of them, which is the disclosure the floor exists to prevent.
    /// </remarks>
    public const int MinimumBinCaveCount = 3;

    /// <summary>
    /// The highest floor a caller may name. Past it the rule stops being a protection and becomes a
    /// second way of asking for a coarse histogram, which the sector count already offers — and a
    /// floor above the registry's own size collapses every answer to a single sector whatever was
    /// asked for.
    /// </summary>
    public const int MaximumBinCaveCount = 50;

    /// <summary>
    /// Fewest measured caves a group of a comparison by category may hold and still have its five
    /// numbers published. Five percentiles taken over five or fewer values are those values, near
    /// enough to read each one off — so below this a group is published as its counts alone; it is
    /// kept rather than dropped, so the counts still add up to the caves in scope.
    /// </summary>
    public const int MinimumBoxCaveCount = 6;

    /// <summary>
    /// Most quantiles one request may ask for. Quantiles are order statistics: enough of them over
    /// a small registry reconstructs the sorted values, and the sorted values are the registry.
    /// </summary>
    public const int MaximumPercentileCount = 21;

    /// <summary>The quantiles published when the caller names none: the quartiles and the deciles at
    /// each end, which is what a box plot is drawn from.</summary>
    public static IReadOnlyList<double> DefaultPercentiles { get; } =
        [0.1, 0.25, 0.5, 0.75, 0.9];

    /// <summary>
    /// Most measures one grouping may be taken over. The bound is not about work: a cave is
    /// excluded from a grouping for want of any one selected measure, so each measure added
    /// narrows the population it describes, and past a handful the answer is reliably a statement
    /// about the best-surveyed few caves in the registry however large the registry is.
    /// </summary>
    public const int MaximumClusteringMeasureCount = 6;

    /// <summary>Groups a request is answered with when the caller names no number.</summary>
    public const int DefaultClusterCount = 3;

    /// <summary>
    /// Most caves one grouping may be taken over. Reaching it is refused rather than served from
    /// the first so many rows: a grouping silently computed over part of the registry and labelled
    /// as the registry is the exact misreading this surface exists to make impossible, and it
    /// would be invisible in an answer that otherwise looks complete.
    /// </summary>
    public const int MaximumClusteredCaveCount = 20_000;

    /// <summary>
    /// Most recorded values the two distribution fits are taken over. The counts, the histogram and
    /// the quantiles are worked out by the database over every cave whatever the registry's size;
    /// only the fits need the values themselves, and choosing where a tail begins reads them a
    /// hundred times over inside one request. Past this many the fits are taken over an even sample
    /// and the answer says so.
    /// </summary>
    public const int MaximumFitSampleCount = 20_000;

    /// <summary>
    /// Most caves set side by side in one comparison. Each has its survey read leg by leg, and more
    /// small diagrams than this no longer fit one screen.
    /// </summary>
    public const int MaximumComparedCaveCount = 12;

    /// <summary>
    /// Most caves a relationship lists behind its line. Past it the answer carries an even sample
    /// and says so: a chart of more points than this is a solid patch, and the fit itself is always
    /// taken over every cave.
    /// </summary>
    public const int MaximumPairCount = 5_000;
}
