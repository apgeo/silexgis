// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Statistics;

namespace SilexGis.Domain.Tests;

public class YearSeriesTests
{
    private static KeyValuePair<int, int> In(int year, int count) => new(year, count);

    [Fact]
    public void Every_year_between_the_first_and_the_last_stands_and_the_total_runs()
    {
        var periods = YearSeries.Periods([In(1982, 4), In(1980, 3)], 3);

        periods.ShouldBe(
        [
            new YearPeriod(1980, 1980, 3, 3, false),
            new YearPeriod(1981, 1981, 0, 3, false),
            new YearPeriod(1982, 1982, 4, 7, false),
        ]);
    }

    [Fact]
    public void A_year_with_too_few_is_joined_and_no_count_is_lost()
    {
        var periods = YearSeries.Periods([In(1980, 1), In(1981, 5), In(1983, 2)], 3);

        // The last thin year has nothing after it, so it goes to the empty year before it, and that
        // run is thin in its turn.
        periods.ShouldBe([new YearPeriod(1980, 1983, 8, 8, true)]);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    public void No_period_is_published_under_the_floor(int floor)
    {
        var counts = Enumerable.Range(1950, 70).Select(y => In(y, (y * 7) % 5)).ToList();

        var periods = YearSeries.Periods(counts, floor);

        periods.ShouldAllBe(p => p.Count == 0 || p.Count >= floor);
        periods.Sum(p => p.Count).ShouldBe(counts.Sum(c => c.Value));
        periods[^1].SoFar.ShouldBe(counts.Sum(c => c.Value));
        for (var i = 1; i < periods.Count; i++)
        {
            periods[i].FromYear.ShouldBe(periods[i - 1].ToYear + 1);
        }
    }

    [Fact]
    public void A_very_long_run_is_counted_by_the_ten_years()
    {
        var periods = YearSeries.Periods([In(1503, 3), In(1998, 3), In(2001, 4)], 3);

        periods[0].ShouldBe(new YearPeriod(1500, 1509, 3, 3, false));
        periods[^2].ShouldBe(new YearPeriod(1990, 1999, 3, 6, false));
        periods[^1].ShouldBe(new YearPeriod(2000, 2009, 4, 10, false));
        periods.Count.ShouldBe(51);
    }

    [Fact]
    public void Nothing_counted_is_no_period()
    {
        YearSeries.Periods([], 3).ShouldBeEmpty();
        YearSeries.Periods([In(1980, 0)], 3).ShouldBeEmpty();
        YearSeries.Periods([In(1980, 1), In(1990, 1)], 3).ShouldBeEmpty();
        YearSeries.Years([]).ShouldBeEmpty();
    }

    [Fact]
    public void The_years_between_are_filled_unless_they_are_too_many()
    {
        YearSeries.Years([1983, 1980]).ShouldBe([1980, 1981, 1982, 1983]);
        YearSeries.Years([2020, 1020, 2020]).ShouldBe([1020, 2020]);
    }
}
