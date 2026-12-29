// SPDX-License-Identifier: AGPL-3.0-or-later
using Dapper;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Statistics;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Statistics;

/// <summary>
/// Exploration over time: caves by discovery and by registration, trips and the depth they reached,
/// and passage by the date it was surveyed — each over what the caller may read.
/// </summary>
/// <remarks>
/// <para>
/// <b>Discovery and registration are two series and never one.</b> A club entering its paper archive
/// registers in a month what it discovered in fifty years, so a line that fell back from the one to
/// the other would show an exploration boom in the year somebody bought a scanner.
/// </para>
/// <para>
/// <b>The two cave series are published in runs of years that hold no cave or at least the
/// registry's floor</b>, joined by the rule its histograms are. Trips and surveyed metres are not:
/// neither is a count of caves, and each trip and each leg behind them is one the caller may open.
/// </para>
/// </remarks>
public static class RegistryTimelineQuery
{
    /// <summary>
    /// The states of a trip that took place. A trip still being planned, put back or called off is
    /// not exploration, whatever date it carries. A confirmed one whose day has passed is counted,
    /// because the usual reason for the state is that nobody came back to change it; so is a draft,
    /// which is how a trip is written up after the event.
    /// </summary>
    private static readonly ActivityState[] TookPlace =
        [ActivityState.Draft, ActivityState.Confirmed, ActivityState.Done, ActivityState.Published];

    /// <param name="trips">The trips in scope out of those the caller may read. Taken ready-made,
    /// because which trips an area or a cave has is a rule shared with the trip list.</param>
    /// <param name="today">The day the question is asked on. Nothing later has happened yet.</param>
    public static async Task<RegistryTimeline> ComputeAsync(
        SilexGisDbContext db,
        AccessContext ctx,
        RegistryTimelineScope scope,
        IQueryable<TripLog> trips,
        DateOnly today,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(scope);

        var ofCaves = scope.CaveId is null;
        return new RegistryTimeline(
            ofCaves ? await DiscoveredAsync(db, ctx, scope, today.Year, ct) : null,
            ofCaves ? await RegisteredAsync(db, ctx, scope, ct) : null,
            await TripsAsync(trips, today, ct),
            await SurveyedAsync(db, ctx, scope, today.Year, ct),
            RegistryStatisticsLimits.MinimumBinCaveCount,
            RegistryStatisticsQuery.MeasurementBasisKind(new RegistryStatisticsScope(scope.AreaId)));
    }

    private static async Task<DiscoverySeries> DiscoveredAsync(
        SilexGisDbContext db, AccessContext ctx, RegistryTimelineScope scope, int thisYear, CancellationToken ct)
    {
        var (sql, parameters) = RegistryTimelineSql.BuildDiscovered(ctx, scope, thisYear);
        var rows = (await db.Database.GetDbConnection().QueryAsync<DiscoveryYearRow>(
            new CommandDefinition(sql, parameters, cancellationToken: ct))).ToList();

        return new DiscoverySeries(
            rows.Sum(r => r.Count),
            rows.Where(r => r.Year is null && !r.HasText).Sum(r => r.Count),
            rows.Where(r => r.Year is null && r.HasText).Sum(r => r.Count),
            YearSeries.Periods(
                rows.Where(r => r.Year is not null).Select(r => KeyValuePair.Create(r.Year!.Value, r.Count)),
                RegistryStatisticsLimits.MinimumBinCaveCount));
    }

    private static async Task<IReadOnlyList<YearPeriod>> RegisteredAsync(
        SilexGisDbContext db, AccessContext ctx, RegistryTimelineScope scope, CancellationToken ct)
    {
        var (sql, parameters) = RegistryTimelineSql.BuildRegistered(ctx, scope);
        var rows = await db.Database.GetDbConnection().QueryAsync<RegistrationYearRow>(
            new CommandDefinition(sql, parameters, cancellationToken: ct));

        return YearSeries.Periods(
            rows.Select(r => KeyValuePair.Create(r.Year, r.Count)), RegistryStatisticsLimits.MinimumBinCaveCount);
    }

    private static async Task<TripYearSeries> TripsAsync(
        IQueryable<TripLog> trips, DateOnly today, CancellationToken ct)
    {
        var rows = await trips
            .Where(t => TookPlace.Contains(t.State) && t.TripDate <= today)
            .GroupBy(t => t.TripDate.Year)
            .Select(g => new
            {
                Year = g.Key,
                Trips = g.Count(),
                WithDepth = g.Count(t => t.DepthReachedM != null),
                Deepest = g.Max(t => t.DepthReachedM),
            })
            .ToDictionaryAsync(x => x.Year, ct);

        decimal? soFar = null;
        var years = new List<TripYear>();
        foreach (var year in YearSeries.Years(rows.Keys))
        {
            var row = rows.GetValueOrDefault(year);
            if (row?.Deepest is { } deepest && (soFar is null || deepest > soFar))
            {
                soFar = deepest;
            }

            years.Add(new TripYear(year, row?.Trips ?? 0, row?.Deepest, soFar));
        }

        return new TripYearSeries(rows.Values.Sum(r => r.Trips), rows.Values.Sum(r => r.WithDepth), years);
    }

    private static async Task<SurveyedLengthSeries> SurveyedAsync(
        SilexGisDbContext db, AccessContext ctx, RegistryTimelineScope scope, int thisYear, CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        var (countSql, countParameters) = RegistryTimelineSql.BuildSurveyedCaveCount(ctx, scope);
        var caves = await connection.ExecuteScalarAsync<int>(
            new CommandDefinition(countSql, countParameters, cancellationToken: ct));
        if (caves == 0)
        {
            return new SurveyedLengthSeries(0, 0, 0, []);
        }

        var (sql, parameters) = RegistryTimelineSql.BuildSurveyedLength(ctx, scope, thisYear);
        var rows = (await connection.QueryAsync<SurveyedYearRow>(
            new CommandDefinition(sql, parameters, cancellationToken: ct))).ToList();
        var perYear = rows.Where(r => r.Year is not null).ToDictionary(r => r.Year!.Value, r => r.LengthM);

        var soFar = 0d;
        var years = new List<SurveyedYear>();
        foreach (var year in YearSeries.Years(perYear.Keys))
        {
            var length = perYear.GetValueOrDefault(year);
            soFar += length;
            years.Add(new SurveyedYear(year, length, soFar));
        }

        return new SurveyedLengthSeries(caves, soFar, rows.Where(r => r.Year is null).Sum(r => r.LengthM), years);
    }
}
