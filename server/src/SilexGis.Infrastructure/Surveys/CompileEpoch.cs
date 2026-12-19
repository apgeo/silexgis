// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Surveys;

/// <summary>
/// The time a compile's tools stamp their outputs with (<c>SOURCE_DATE_EPOCH</c>), in Unix seconds.
/// </summary>
/// <remarks>
/// <para>
/// pdfTeX writes the time it is given into every PDF it makes — the creation and modification
/// dates and the document's id — so two compiles of the same files give the same bytes only when
/// they are given the same time. That time is decided once, where a compile is asked for, from a
/// fact about what is compiled (the commit's time, an upload's creation), and travels down as a
/// number: nothing below reads a clock in its place. A compile that ran again later, or on another
/// machine, is then given the same number and gives the same bytes.
/// </para>
/// <para>
/// The bounds are the ones the tools accept without complaint: ZIP-based formats cannot hold a time
/// before 1980, and a time far in the future is a defect, never a commit.
/// </para>
/// </remarks>
public static class CompileEpoch
{
    /// <summary>1980-01-01, the earliest time a compile is stamped with and the one used when nothing else can be.</summary>
    public const long Floor = 315_532_800;

    /// <summary>2100-01-01: no time at or after this is used.</summary>
    public const long Ceiling = 4_102_444_800;

    /// <summary>
    /// <paramref name="time"/> when it lies within the bounds; else <paramref name="fallback"/>
    /// when that does; else <see cref="Floor"/>.
    /// </summary>
    public static long For(DateTimeOffset? time, DateTimeOffset fallback)
    {
        if (time?.ToUnixTimeSeconds() is { } seconds && IsWithinBounds(seconds))
        {
            return seconds;
        }

        var instead = fallback.ToUnixTimeSeconds();
        return IsWithinBounds(instead) ? instead : Floor;
    }

    /// <summary>Whether <paramref name="seconds"/> is a time a compile may be stamped with.</summary>
    public static bool IsWithinBounds(long seconds) => seconds is >= Floor and < Ceiling;
}
