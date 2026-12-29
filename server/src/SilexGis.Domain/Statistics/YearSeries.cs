// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Statistics;

/// <summary>How many things fell in a run of years, and how many there were by the end of it.</summary>
/// <param name="FromYear">The first year of the run.</param>
/// <param name="ToYear">The last year of it, which is the same one where the run is a single year.</param>
/// <param name="Count">How many fell in the run.</param>
/// <param name="SoFar">How many fell in it or before it.</param>
/// <param name="Joined">True when the run is several periods joined because one of them held too
/// few to be published on its own.</param>
public sealed record YearPeriod(int FromYear, int ToYear, int Count, int SoFar, bool Joined);

/// <summary>
/// The arithmetic of a series over years: which years stand on the axis, and which are joined.
/// </summary>
public static class YearSeries
{
    /// <summary>
    /// How wide a run of years is drawn year by year. Past it a count is taken per ten years, and a
    /// series that has nothing to say about an empty year hands back only the years it has: one
    /// cave known since the Middle Ages, or one mistyped trip, would otherwise turn a few decades
    /// into a chart of empty centuries.
    /// </summary>
    public const int MaxYearSpan = 200;

    /// <summary>
    /// Counts per year as runs of years with no gap between them, each holding nothing or at least
    /// <paramref name="minimumCount"/>.
    /// </summary>
    /// <remarks>
    /// The joining is the one every published histogram uses, so a year with one cave in it is
    /// treated as a narrow range of lengths with one cave in it is. The running total stays exact
    /// at the end of every run however they were joined. Fewer than the floor altogether is no run
    /// at all: joining has nothing left to join, and one bar would be the years of one or two caves.
    /// </remarks>
    public static IReadOnlyList<YearPeriod> Periods(
        IEnumerable<KeyValuePair<int, int>> countsPerYear, int minimumCount)
    {
        ArgumentNullException.ThrowIfNull(countsPerYear);

        var counts = new SortedDictionary<int, int>();
        foreach (var (year, count) in countsPerYear)
        {
            if (count > 0)
            {
                counts[year] = counts.GetValueOrDefault(year) + count;
            }
        }

        if (counts.Count == 0 || counts.Values.Sum() < minimumCount)
        {
            return [];
        }

        var first = counts.Keys.First();
        var last = counts.Keys.Last();
        var step = last - first + 1 <= MaxYearSpan ? 1 : 10;
        var start = first - (first % step);

        var perStep = counts.GroupBy(x => (x.Key - start) / step)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Value));
        var bins = Enumerable.Range(0, ((last - start) / step) + 1)
            .Select(i => new DistributionBin(
                start + (i * step), start + ((i + 1) * step), perStep.GetValueOrDefault(i), false))
            .ToList();

        var soFar = 0;
        return
        [
            .. DistributionBins.Merge(bins, minimumCount).Select(bin =>
            {
                soFar += bin.Count;
                return new YearPeriod((int)bin.LowerBound, (int)bin.UpperBound - 1, bin.Count, soFar, bin.Merged);
            }),
        ];
    }

    /// <summary>
    /// The years a series is drawn over: every year between its first and last, so that a year
    /// nothing happened in is a gap a reader sees — or only the years given, where they are too far
    /// apart for that.
    /// </summary>
    public static IReadOnlyList<int> Years(IReadOnlyCollection<int> years)
    {
        ArgumentNullException.ThrowIfNull(years);
        if (years.Count == 0)
        {
            return [];
        }

        var first = years.Min();
        var span = years.Max() - first + 1;
        return span <= MaxYearSpan ? [.. Enumerable.Range(first, span)] : [.. years.Distinct().Order()];
    }
}
