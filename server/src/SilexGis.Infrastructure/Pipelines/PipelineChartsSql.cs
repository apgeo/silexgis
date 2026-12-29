// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Data.Common;
using Npgsql;
using NpgsqlTypes;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Infrastructure.Pipelines;

/// <summary>One day (UTC) of builds, or of the steps one machine ran, or a few days together; one with nothing has zero counts and null times.</summary>
/// <param name="Day">The day they ended, the first of them when a row is several days.</param>
/// <param name="Succeeded">How many ended well.</param>
/// <param name="Failed">How many failed.</param>
/// <param name="Cancelled">How many were stopped.</param>
/// <param name="WaitMedianSeconds">Half of them waited no longer than this before anything of them ran.</param>
/// <param name="WaitLongestSeconds">The longest wait.</param>
/// <param name="DurationMedianSeconds">Half of them took no longer than this.</param>
/// <param name="DurationLongestSeconds">The longest.</param>
/// <param name="CpuSeconds">Processor time of every attempt together; null when nothing measured any.</param>
/// <param name="PeakMemoryBytes">The largest single process of any attempt; null when nothing measured any.</param>
/// <param name="StoredBytes">What the outputs of the day's attempts take, a file two of them made counted twice.</param>
public sealed record PipelineChartDay(
    DateOnly Day,
    int Succeeded,
    int Failed,
    int Cancelled,
    double? WaitMedianSeconds,
    double? WaitLongestSeconds,
    double? DurationMedianSeconds,
    double? DurationLongestSeconds,
    double? CpuSeconds,
    long? PeakMemoryBytes,
    long StoredBytes);

/// <summary>One place steps ran in a period, by the name their attempts keep.</summary>
public sealed record PipelineChartMachine(string Name, int Steps, int Failed, double? BusySeconds, double? CpuSeconds, long? PeakMemoryBytes);

/// <summary>
/// Raw SQL for the charts of repository builds: what each day of a period had, for every build, for
/// some builds, or for the steps one machine ran, counted by the database from the rows the builds
/// left — and from nothing else, so builds removed since are not in it.
/// </summary>
/// <remarks>
/// <para>
/// A build belongs to the day it ended. Its processor time, memory and stored bytes are those of every
/// attempt of its steps, a repeated one included, since each was paid for; a step taken over from an
/// earlier build had no attempt and costs nothing.
/// </para>
/// <para>
/// A step's wait is what is left of the time between its queueing and its end once its own run is taken
/// off, so waiting for a build machine to fetch it counts as waiting, whichever machine that was.
/// </para>
/// </remarks>
public static class PipelineChartsSql
{
    /// <summary>What an attempt used, from its summary; the names are the summary's own.</summary>
    private const string Used = """
        ((a.resources->>'userMs')::numeric + coalesce((a.resources->>'sysMs')::numeric, 0)) / 1000 AS cpu,
               (a.resources->>'maxRssKiB')::numeric * 1024 AS memory,
               CASE WHEN a.status = 1 THEN coalesce((a.resources->>'outputBytes')::numeric, 0) ELSE 0 END AS stored
        """;

    /// <summary>The first day (UTC) of the group of days a row's end falls in; the groups are counted from the period's first day.</summary>
    private static string DayOf(string row) =>
        $"@from::date + (({row}.finished_at AT TIME ZONE 'UTC')::date - @from::date) / @step * @step";

    /// <summary>
    /// Every day from <paramref name="from"/> to <paramref name="to"/>, both included, of the builds in
    /// <paramref name="runIds"/>, or of all builds when it is null; <paramref name="step"/> days are
    /// one row, a median being nothing that can be worked out of the medians of single days.
    /// </summary>
    public static Task<IReadOnlyList<PipelineChartDay>> BuildsAsync(
        SilexGisDbContext db, DateOnly from, DateOnly to, int step, IReadOnlyCollection<Guid>? runIds, CancellationToken ct) =>
        DaysAsync(
            db,
            $"""
            WITH ended AS (
                SELECT r.id, {DayOf("r")} AS day,
                       r.status = 2 AS succeeded, r.status = 3 AS failed, r.status = 5 AS cancelled,
                       extract(epoch FROM r.started_at - r.created_at) AS wait,
                       extract(epoch FROM r.finished_at - r.started_at) AS took
                FROM pipeline_runs r
                WHERE r.finished_at >= @since AND r.finished_at < @until AND r.status IN (2, 3, 5)
                  AND (@runs::uuid[] IS NULL OR r.id = ANY (@runs))),
            used AS (
                SELECT e.day, {Used}
                FROM ended e
                JOIN pipeline_step_runs s ON s.pipeline_run_id = e.id
                JOIN pipeline_step_attempts a ON a.pipeline_step_run_id = s.id)
            """,
            from, to, step, ct,
            new NpgsqlParameter("runs", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = (object?)runIds?.ToArray() ?? DBNull.Value });

    /// <summary>The same of the attempts of steps that <paramref name="machine"/> ran.</summary>
    public static Task<IReadOnlyList<PipelineChartDay>> StepsOfAsync(
        SilexGisDbContext db, DateOnly from, DateOnly to, int step, string machine, CancellationToken ct) =>
        DaysAsync(
            db,
            $"""
            WITH attempts AS (
                SELECT {DayOf("a")} AS day, a.status, a.attempt, a.started_at, a.finished_at, s.enqueued_at,
                       coalesce((a.resources->>'wallMs')::numeric / 1000, extract(epoch FROM a.finished_at - a.started_at)) AS wall,
                       {Used}
                FROM pipeline_step_attempts a
                JOIN pipeline_step_runs s ON s.id = a.pipeline_step_run_id
                WHERE a.finished_at >= @since AND a.finished_at < @until AND a.worker = @machine),
            ended AS (
                SELECT day, status = 1 AS succeeded, status IN (2, 4) AS failed, status = 3 AS cancelled,
                       CASE WHEN attempt = 1 AND enqueued_at IS NOT NULL
                            THEN greatest(0, extract(epoch FROM finished_at - enqueued_at) - wall) END AS wait,
                       wall AS took
                FROM attempts),
            used AS (SELECT day, cpu, memory, stored FROM attempts)
            """,
            from, to, step, ct,
            new NpgsqlParameter("machine", machine));

    /// <summary>Where the steps of the period ran, the busiest first.</summary>
    public static async Task<IReadOnlyList<PipelineChartMachine>> MachinesAsync(
        SilexGisDbContext db, DateOnly from, DateOnly to, int take, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = $"""
            SELECT u.worker, count(*)::int, count(*) FILTER (WHERE u.status IN (2, 4))::int,
                   sum(u.wall)::float8, sum(u.cpu)::float8, max(u.memory)::bigint
            FROM (SELECT a.worker, a.status, (a.resources->>'wallMs')::numeric / 1000 AS wall, {Used}
                  FROM pipeline_step_attempts a
                  WHERE a.finished_at >= @since AND a.finished_at < @until AND a.worker IS NOT NULL) u
            GROUP BY u.worker
            ORDER BY count(*) DESC, u.worker
            LIMIT @take
            """;
        Period(command, from, to);
        command.Parameters.Add(new NpgsqlParameter("take", Math.Max(0, take)));
        var found = new List<PipelineChartMachine>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            found.Add(new PipelineChartMachine(
                reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2), Double(reader, 3), Double(reader, 4), Long(reader, 5)));
        }

        return found;
    }

    private static async Task<IReadOnlyList<PipelineChartDay>> DaysAsync(
        SilexGisDbContext db, string source, DateOnly from, DateOnly to, int step, CancellationToken ct, NpgsqlParameter about)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = $"""
            {source},
            counted AS (
                SELECT day,
                       count(*) FILTER (WHERE succeeded)::int AS succeeded,
                       count(*) FILTER (WHERE failed)::int AS failed,
                       count(*) FILTER (WHERE cancelled)::int AS cancelled,
                       (percentile_cont(0.5) WITHIN GROUP (ORDER BY wait::float8)) AS wait_median,
                       max(wait)::float8 AS wait_longest,
                       (percentile_cont(0.5) WITHIN GROUP (ORDER BY took::float8)) AS took_median,
                       max(took)::float8 AS took_longest
                FROM ended GROUP BY day),
            spent AS (
                SELECT day, sum(cpu)::float8 AS cpu, max(memory)::bigint AS memory, sum(stored)::bigint AS stored
                FROM used GROUP BY day)
            SELECT d.day::date, coalesce(c.succeeded, 0), coalesce(c.failed, 0), coalesce(c.cancelled, 0),
                   c.wait_median, c.wait_longest, c.took_median, c.took_longest,
                   s.cpu, s.memory, coalesce(s.stored, 0)::bigint
            FROM generate_series(@from::date, @to::date, make_interval(days => @step)) AS d(day)
            LEFT JOIN counted c ON c.day = d.day::date
            LEFT JOIN spent s ON s.day = d.day::date
            ORDER BY d.day
            """;
        Period(command, from, to);
        command.Parameters.Add(new NpgsqlParameter("from", from));
        command.Parameters.Add(new NpgsqlParameter("to", to));
        command.Parameters.Add(new NpgsqlParameter("step", step));
        command.Parameters.Add(about);
        var days = new List<PipelineChartDay>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            days.Add(new PipelineChartDay(
                await reader.GetFieldValueAsync<DateOnly>(0, ct),
                reader.GetInt32(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                Double(reader, 4),
                Double(reader, 5),
                Double(reader, 6),
                Double(reader, 7),
                Double(reader, 8),
                Long(reader, 9),
                reader.GetInt64(10)));
        }

        return days;
    }

    /// <summary>The period as moments, so the rows are found by their time and not by a day worked out of each.</summary>
    private static void Period(DbCommand command, DateOnly from, DateOnly to)
    {
        command.Parameters.Add(new NpgsqlParameter("since", Start(from)));
        command.Parameters.Add(new NpgsqlParameter("until", Start(to.AddDays(1))));
    }

    private static DateTimeOffset Start(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    private static double? Double(DbDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetDouble(column);

    private static long? Long(DbDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetInt64(column);
}
