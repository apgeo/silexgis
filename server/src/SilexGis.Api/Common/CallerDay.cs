// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;

namespace SilexGis.Api.Common;

/// <summary>
/// Which day it is for whoever is asking, for the answers that are cut at "today".
/// </summary>
/// <remarks>
/// <para>
/// Every date a trip, a camp or an event carries is a calendar day with no zone, and the server's
/// only clock is UTC. A reader's own day differs from it for the hours of their offset, so a page
/// that draws a line at the reader's today and asks for a list cut at the server's would show the
/// two disagreeing by a day around midnight. The caller may therefore say which day it is.
/// </para>
/// <para>
/// It may say so only within a day of the server's own: no place on earth is further from UTC than
/// that, so anything else is a clock that is wrong or a caller asking a different question, and
/// the date window is where that question belongs. Refused rather than clamped, because an answer
/// cut at a day nobody named reads as complete.
/// </para>
/// </remarks>
internal static class CallerDay
{
    /// <summary>A day no caller can be in: more than one away from the server's.</summary>
    public const string OutOfRangeCode = "caller_day.out_of_range";

    /// <summary>How far a caller's calendar may be from the server's, either way.</summary>
    private const int MaxDaysApart = 1;

    /// <summary>
    /// The day to cut at — the caller's where one was stated, the server's own otherwise — or the
    /// refusal a stated day earns.
    /// </summary>
    public static ProblemHttpResult? Resolve(DateOnly? stated, DateTimeOffset now, out DateOnly day)
    {
        var serverDay = DateOnly.FromDateTime(now.UtcDateTime);
        day = stated ?? serverDay;
        return Math.Abs(day.DayNumber - serverDay.DayNumber) <= MaxDaysApart
            ? null
            : ApiProblems.BadRequest(
                OutOfRangeCode, "'today' is more than a day away from the server's own date.");
    }
}
