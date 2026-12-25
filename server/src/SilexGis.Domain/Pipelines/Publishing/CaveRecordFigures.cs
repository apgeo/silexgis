// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Features;

namespace SilexGis.Domain.Pipelines.Publishing;

/// <summary>
/// What a release's measured figure becomes in a cave's record: metres to two places, within what
/// the record holds. The one place a figure measured from a compile is rounded or bounded, so the plan
/// that shows a change and the writer that makes it cannot disagree about the value.
/// </summary>
/// <remarks>
/// The record's surveyed length and depth are fixed-scale columns of two decimals, bounded by
/// <see cref="CaveMetricLimits"/> — the same limits the cave's own form is validated against. A
/// figure that rounds outside them is not written: the publication withholds it with
/// <see cref="PublishCodes.FigureOutOfRange"/> rather than letting the database refuse the whole
/// transaction over one number.
/// </remarks>
public static class CaveRecordFigures
{
    /// <summary>The figure as the record would hold it, rounded half away from zero to two places; null for none.</summary>
    public static decimal? Rounded(double? metres)
    {
        if (metres is not { } value || double.IsNaN(value) || double.IsInfinity(value))
        {
            return null;
        }

        // Beyond what a decimal holds is beyond the record too; it is answered as out of range.
        if (Math.Abs(value) >= (double)decimal.MaxValue / 10)
        {
            return value > 0 ? decimal.MaxValue : decimal.MinValue;
        }

        return Math.Round((decimal)value, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>Whether a rounded figure is one the record holds: not negative, and no larger than its column.</summary>
    public static bool InRange(decimal value) => value is >= 0 and <= CaveMetricLimits.MaxMeasure;

    /// <summary>
    /// The value a change writes into the record, or the code it is withheld with: no figure, or one
    /// the record does not hold.
    /// </summary>
    public static (decimal? Value, string? WithheldCode) ToRecord(double? metres)
    {
        if (Rounded(metres) is not { } rounded)
        {
            return (null, PublishCodes.FigureMissing);
        }

        return InRange(rounded) ? (rounded, null) : (null, PublishCodes.FigureOutOfRange);
    }

    /// <summary>The figure of <paramref name="field"/> a target's compile measured.</summary>
    public static double? Of(TargetFigures? figures, CaveRecordField field) => field switch
    {
        CaveRecordField.Length => figures?.LengthM,
        CaveRecordField.Depth => figures?.DepthM,
        _ => null,
    };
}
