// SPDX-License-Identifier: AGPL-3.0-or-later
using Dapper;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Statistics;

/// <summary>
/// The statements behind the registry's series over time that are counted over caves and surveys.
/// </summary>
/// <remarks>
/// The caller's access walk is inside every one of them, for the reasons written out beside the
/// other registry statistics, whose scope builder this uses. Which of the two access rules applies
/// is decided here and not by the caller: caves are counted over those that may be read, narrowed to
/// those that may be placed when the scope names an area; <b>surveyed length is always taken over
/// caves that may be placed exactly</b>, because a leg's date travels only with the leg, and a leg is
/// a cave coordinate.
/// </remarks>
public static class RegistryTimelineSql
{
    /// <summary>Legs that are not passage surveyed for the first time: wall shots, legs above
    /// ground, and legs that measure again what another leg already covers.</summary>
    private const SurveyShotFlags NotNewPassage =
        SurveyShotFlags.Splay | SurveyShotFlags.Surface | SurveyShotFlags.Duplicate;

    /// <param name="surveyed">The figures are read off the survey, so only caves that may be placed
    /// count. An area asks the same of every figure.</param>
    private static (string Where, DynamicParameters Parameters) BuildScope(
        AccessContext ctx, RegistryTimelineScope scope, bool surveyed)
    {
        ArgumentNullException.ThrowIfNull(scope);

        var (where, parameters) = RegistryStatisticsSql.BuildScope(
            ctx, new RegistryStatisticsScope(scope.AreaId), surveyed || scope.AreaId is not null);

        if (scope.CaveId is { } caveId)
        {
            parameters.Add("rt_cave_id", caveId);
            where += "\n  AND f.id = @rt_cave_id";
        }

        if (scope.CavingGroupId is { } groupId)
        {
            parameters.Add("rt_group_id", groupId);
            where += "\n  AND f.caving_group_id = @rt_group_id";
        }

        return (where, parameters);
    }

    /// <summary>
    /// Caves per discovery year, those of no known year on rows of their own that say whether a date
    /// was written at all. A year that has not come yet is a mistyped one and counts as unknown.
    /// </summary>
    public static (string Sql, DynamicParameters Parameters) BuildDiscovered(
        AccessContext ctx, RegistryTimelineScope scope, int thisYear)
    {
        var (where, parameters) = BuildScope(ctx, scope, surveyed: false);
        parameters.Add("rt_this_year", thisYear);

        var sql = $"""
            SELECT CASE WHEN c.discovery_year <= @rt_this_year THEN c.discovery_year END AS "Year",
                   COALESCE(btrim(c.discovery_date), '') <> '' AS "HasText",
                   COUNT(*)::int AS "Count"
            FROM features f
            JOIN caves c ON c.id = f.id
            WHERE {where}
            GROUP BY 1, 2
            ORDER BY 1 NULLS LAST, 2
            """;

        return (sql, parameters);
    }

    /// <summary>Caves per year their record was made in.</summary>
    public static (string Sql, DynamicParameters Parameters) BuildRegistered(
        AccessContext ctx, RegistryTimelineScope scope)
    {
        var (where, parameters) = BuildScope(ctx, scope, surveyed: false);

        var sql = $"""
            SELECT EXTRACT(YEAR FROM f.created_at AT TIME ZONE 'UTC')::int AS "Year",
                   COUNT(*)::int AS "Count"
            FROM features f
            JOIN caves c ON c.id = f.id
            WHERE {where}
            GROUP BY 1
            ORDER BY 1
            """;

        return (sql, parameters);
    }

    /// <summary>
    /// How many caves in scope have a survey that was read: the ones the lengths below come from.
    /// </summary>
    public static (string Sql, DynamicParameters Parameters) BuildSurveyedCaveCount(
        AccessContext ctx, RegistryTimelineScope scope)
    {
        var (where, parameters) = BuildScope(ctx, scope, surveyed: true);
        return ($"WITH {Chosen(where)}\nSELECT COUNT(*)::int FROM chosen", parameters);
    }

    /// <summary>
    /// Metres of passage per year of the date on its leg, over the one survey that answers for each
    /// cave, with the undated metres on a row of their own.
    /// </summary>
    /// <remarks>
    /// One survey per cave, chosen by the shared rule: a corrected export stands beside the one it
    /// replaced, and both together would count every metre twice.
    /// </remarks>
    public static (string Sql, DynamicParameters Parameters) BuildSurveyedLength(
        AccessContext ctx, RegistryTimelineScope scope, int thisYear)
    {
        var (where, parameters) = BuildScope(ctx, scope, surveyed: true);
        parameters.Add("rt_this_year", thisYear);

        var sql = $"""
            WITH {Chosen(where)}
            SELECT CASE WHEN EXTRACT(YEAR FROM s.surveyed_on) <= @rt_this_year
                        THEN EXTRACT(YEAR FROM s.surveyed_on)::int END AS "Year",
                   SUM(s.length_m)::double precision AS "LengthM"
            FROM chosen
            JOIN survey_shots s ON s.survey_model_id = chosen.model_id
            WHERE (s.flags & {(int)NotNewPassage}) = 0
            GROUP BY 1
            ORDER BY 1 NULLS LAST
            """;

        return (sql, parameters);
    }

    /// <summary>The caves in scope as a materialised list first, so that the survey is looked up for
    /// those alone.</summary>
    private static string Chosen(string where) => $"""
        cave AS MATERIALIZED (
            SELECT f.id
            FROM features f
            JOIN caves c ON c.id = f.id
            WHERE {where}
        ),
        chosen AS (
            SELECT answer.model_id
            FROM cave
            CROSS JOIN LATERAL (
                {SurveySegmentSql.ChosenModel("cave.id")}
            ) answer
            WHERE answer.model_id IS NOT NULL
        )
        """;
}
