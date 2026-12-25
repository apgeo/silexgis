// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;

namespace SilexGis.Api.Common;

/// <summary>
/// What every route that takes a window of days asks of it before reading anything.
/// </summary>
/// <remarks>
/// <para>
/// A window that ends before it begins is refused, in one wording and with one code on every
/// route. Asked as it stands it is not even a question with an empty answer: a row's span is
/// matched against each bound separately, so a record long enough to cover both days would be
/// found by a window that holds no day at all, and which rows came back would be decided by how
/// the query happens to be written. Turning the two round instead would answer a question nobody
/// asked and say nothing about it.
/// </para>
/// <para>
/// Half a window is a window: either bound may be absent, and then there is nothing to compare.
/// </para>
/// </remarks>
internal static class DateWindows
{
    /// <summary>The window's last day falls before its first.</summary>
    public const string InvertedCode = "date_window.inverted";

    /// <summary>The refusal a window earns, or nothing when it can be read.</summary>
    public static ProblemHttpResult? Refusal(DateOnly? from, DateOnly? to) =>
        from is { } first && to is { } last && last < first
            ? ApiProblems.BadRequest(InvertedCode, "'to' falls before 'from'.")
            : null;
}
