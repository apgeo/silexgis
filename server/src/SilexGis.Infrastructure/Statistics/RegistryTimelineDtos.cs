// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Statistics;

namespace SilexGis.Infrastructure.Statistics;

/// <summary>
/// What a series over time is about: the whole registry, or one area, one cave or one caving group.
/// At most one of the three is set.
/// </summary>
/// <param name="AreaId">Caves inside the area by the declared containment chain. Naming a place
/// makes the answer a statement about where caves are, so it takes the exact-view rule with it.</param>
/// <param name="CaveId">One cave.</param>
/// <param name="CavingGroupId">Caves filed under the group.</param>
public sealed record RegistryTimelineScope(Guid? AreaId = null, Guid? CaveId = null, Guid? CavingGroupId = null);

/// <summary>Caves of one discovery year; null for those whose year is not known.</summary>
/// <param name="HasText">Whether something is written as the discovery date, readable or not.</param>
public sealed record DiscoveryYearRow(int? Year, bool HasText, int Count);

/// <summary>Caves put into the registry in one year.</summary>
public sealed record RegistrationYearRow(int Year, int Count);

/// <summary>Passage surveyed in one year; null for legs whose survey gives them no date.</summary>
public sealed record SurveyedYearRow(int? Year, double LengthM);

/// <summary>
/// Caves by the year they were discovered.
/// </summary>
/// <param name="CaveCount">Caves in scope. The periods and the two counts below add up to it, unless
/// too few caves have a year for any period to be published.</param>
/// <param name="WithoutDateCount">Caves with nothing written as their discovery date.</param>
/// <param name="UnclearDateCount">Caves whose discovery date names no single year that has
/// already come: a decade, "about 1960", a mistyped number.</param>
public sealed record DiscoverySeries(
    int CaveCount, int WithoutDateCount, int UnclearDateCount, IReadOnlyList<YearPeriod> Periods);

/// <summary>One year of trips.</summary>
/// <param name="DeepestM">The greatest depth written on a trip of that year; null where none was.</param>
/// <param name="DeepestSoFarM">The greatest one written by the end of it.</param>
public sealed record TripYear(int Year, int Trips, decimal? DeepestM, decimal? DeepestSoFarM);

/// <summary>Trips that took place, by the year they started in.</summary>
/// <param name="TripsWithDepth">How many of the trips have a depth written on them.</param>
public sealed record TripYearSeries(int TripCount, int TripsWithDepth, IReadOnlyList<TripYear> Years);

/// <summary>One year of surveying.</summary>
public sealed record SurveyedYear(int Year, double LengthM, double SoFarM);

/// <summary>
/// Passage surveyed by the date on the survey's own legs.
/// </summary>
/// <param name="SurveyedCaveCount">Caves in scope with a survey that was read.</param>
/// <param name="UndatedLengthM">Passage whose survey gives it no date, or a date that has not come.
/// It is in no year, so it is stated beside them.</param>
public sealed record SurveyedLengthSeries(
    int SurveyedCaveCount, double DatedLengthM, double UndatedLengthM, IReadOnlyList<SurveyedYear> Years);

/// <summary>
/// Exploration over time.
/// </summary>
/// <param name="Discovered">Null when the scope is one cave, whose own page says it.</param>
/// <param name="Registered">Caves by the year their record was made here, which is when somebody
/// typed or imported them and not when they were found. A separate series for that reason, and
/// null on the same terms.</param>
/// <param name="MinimumPeriodCaveCount">Fewest caves a published run of years holds, unless it holds
/// none; a reader meeting a joined run is told why by it.</param>
/// <param name="BasisKind">Which sentence says what the caves were counted over: "readable" or "area".</param>
public sealed record RegistryTimeline(
    DiscoverySeries? Discovered,
    IReadOnlyList<YearPeriod>? Registered,
    TripYearSeries Trips,
    SurveyedLengthSeries SurveyedLength,
    int MinimumPeriodCaveCount,
    string BasisKind);
