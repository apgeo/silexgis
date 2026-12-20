// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Features;
using SilexGis.Domain.Pipelines.Publishing;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>What a compile's measured figure becomes in a cave's record: two places, within the record's own limits.</summary>
public class CaveRecordFiguresTests
{
    [Theory]
    [InlineData(1234.564, "1234.56")]
    [InlineData(1234.565, "1234.57")]
    [InlineData(0.004, "0.00")]
    [InlineData(0.005, "0.01")]
    [InlineData(67.8, "67.80")]
    public void A_figure_is_rounded_half_away_from_zero_to_two_places(double metres, string expected) =>
        CaveRecordFigures.Rounded(metres).ShouldBe(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void No_figure_is_withheld_as_missing()
    {
        CaveRecordFigures.ToRecord(null).ShouldBe(((decimal?)null, PublishCodes.FigureMissing));
        CaveRecordFigures.ToRecord(double.NaN).ShouldBe(((decimal?)null, PublishCodes.FigureMissing));
    }

    [Fact]
    public void The_limits_are_the_records_own()
    {
        CaveRecordFigures.ToRecord((double)CaveMetricLimits.MaxMeasure).ShouldBe((CaveMetricLimits.MaxMeasure, (string?)null));
        CaveRecordFigures.ToRecord(0).ShouldBe((0m, (string?)null));
    }

    [Theory]
    [InlineData(100_000_000.0)]
    [InlineData(-0.01)]
    [InlineData(1e30)]
    [InlineData(double.PositiveInfinity)]
    public void A_figure_the_record_cannot_hold_is_withheld_as_out_of_range(double metres)
    {
        var (value, code) = CaveRecordFigures.ToRecord(metres);
        value.ShouldBeNull();
        code.ShouldBe(double.IsInfinity(metres) ? PublishCodes.FigureMissing : PublishCodes.FigureOutOfRange);
    }

    [Fact]
    public void A_figure_that_rounds_to_zero_from_below_is_held()
    {
        // -0.004 is a log's rounding noise around a zero depth; two places make it 0.00, which the record holds.
        CaveRecordFigures.ToRecord(-0.004).ShouldBe((0m, (string?)null));
    }

    [Fact]
    public void Each_field_reads_its_own_figure()
    {
        var figures = new TargetFigures(1234.5, 67.8, true);
        CaveRecordFigures.Of(figures, CaveRecordField.Length).ShouldBe(1234.5);
        CaveRecordFigures.Of(figures, CaveRecordField.Depth).ShouldBe(67.8);
        CaveRecordFigures.Of(new TargetFigures(null, null, false), CaveRecordField.Depth).ShouldBeNull();
        CaveRecordFigures.Of(null, CaveRecordField.Length).ShouldBeNull();
    }
}
