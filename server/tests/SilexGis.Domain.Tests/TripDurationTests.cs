// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Trips;

namespace SilexGis.Domain.Tests;

/// <summary>
/// How long somebody was underground. The browser works the same figure out of a trip's own times
/// while they are still being typed, so the rule exists twice, and the figure on a trip's page and
/// the figure in a total over that trip are read side by side. Neither side has cases of its own:
/// both read <c>TripDurationCases.json</c>, the browser's in
/// <c>client/src/components/trips/tripDates.test.ts</c>, so a case added for one is asked of both
/// and a rule changed on one side alone fails on it.
/// </summary>
/// <remarks>
/// What the cases hold to: an exit before the entry crossed a midnight only on a trip that says it
/// lasted one day; a range that says which day it ended is as long as its days, counted as calendar
/// days whatever the clocks did; seconds are dropped; and what cannot be known is null and never
/// zero, because a sum would absorb a zero and report a plausible total.
/// </remarks>
public class TripDurationTests
{
    public sealed record Case(
        string Name, DateOnly TripDate, DateOnly? TripDateEnd, TimeOnly? Entry, TimeOnly? Exit, int? Minutes);

    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    private static List<Case> Cases()
    {
        using var file = typeof(TripDurationTests).Assembly.GetManifestResourceStream("TripDurationCases.json")!;
        return JsonSerializer.Deserialize<List<Case>>(file, Wire)!;
    }

    public static TheoryData<string> Names => [.. Cases().Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(Names))]
    public void The_shared_cases_come_out_as_they_are_written(string name)
    {
        var trip = Cases().Single(c => c.Name == name);
        TripDuration.UndergroundMinutes(trip.TripDate, trip.TripDateEnd, trip.Entry, trip.Exit)
            .ShouldBe(trip.Minutes);
    }
}
