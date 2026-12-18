// SPDX-License-Identifier: AGPL-3.0-or-later
using Npgsql;
using NpgsqlTypes;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>What became of a chunk handed to the log.</summary>
public enum LogAppend
{
    /// <summary>Written at the step's next offset.</summary>
    Appended,

    /// <summary>Not written: the step's log would pass its cap.</summary>
    CapReached,

    /// <summary>Not written: the step is no longer running on this attempt.</summary>
    Fenced,
}

/// <summary>
/// Raw SQL for a step's log (raw SQL lives only in *Sql.cs files): the one statement that appends a
/// chunk, and its variant for the line that says the log was cut.
/// </summary>
/// <remarks>
/// The offset a chunk is written at is taken from the step row by the same statement that moves it
/// on, so two writers of one step are put one after the other by the row's lock and the offsets are
/// gap-free and increasing. The append is fenced on the attempt and on the step running, and on the
/// step's job still running on that attempt: between a claim of the next attempt and the commit of
/// its open the step row still names the old attempt, and only the job's row says it has moved on.
/// A late runner's lines are dropped, not appended.
/// </remarks>
public static class PipelineLogsSql
{
    /// <summary>
    /// Appends one chunk of <paramref name="length"/> bytes, if the step and its job <paramref name="jobId"/>
    /// are running on <paramref name="attempt"/> and the log stays within <paramref name="cap"/>.
    /// </summary>
    public static async Task<LogAppend> AppendAsync(
        SilexGisDbContext db, Guid stepRunId, long jobId, int attempt, short stream, string content, int length, long cap, CancellationToken ct)
    {
        if (await InsertAsync(db, stepRunId, jobId, attempt, stream, content, length, cap, cut: false, ct))
        {
            return LogAppend.Appended;
        }

        return await StillWritingAsync(db, stepRunId, jobId, attempt, ct) ? LogAppend.CapReached : LogAppend.Fenced;
    }

    /// <summary>
    /// Appends the line that says the log was cut, beyond the cap by its own length, and marks the
    /// log truncated — once per step: a log already marked gets no second line.
    /// </summary>
    public static Task<bool> AppendCutAsync(
        SilexGisDbContext db, Guid stepRunId, long jobId, int attempt, short stream, string content, int length, long cap, CancellationToken ct) =>
        InsertAsync(db, stepRunId, jobId, attempt, stream, content, length, cap + length, cut: true, ct);

    private static async Task<bool> InsertAsync(
        SilexGisDbContext db, Guid stepRunId, long jobId, int attempt, short stream, string content, int length, long cap, bool cut, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);

        // The two statements differ only in what they set and in the once-only guard of the cut.
        command.CommandText = cut
            ? """
                WITH taken AS (
                    UPDATE pipeline_step_runs
                    SET log_bytes = log_bytes + @length, log_truncated = true
                    WHERE id = @step AND attempt = @attempt AND status = 1 AND NOT log_truncated
                      AND log_bytes + @length <= @cap
                      AND EXISTS (SELECT 1 FROM processing_jobs WHERE id = @job AND status = 1 AND attempts = @attempt)
                    RETURNING log_bytes - @length AS at)
                INSERT INTO pipeline_step_logs (pipeline_step_run_id, attempt, stream, byte_offset, length, content, created_at)
                SELECT @step, @attempt, @stream, at, @length, @content, now() FROM taken
                """
            : """
                WITH taken AS (
                    UPDATE pipeline_step_runs
                    SET log_bytes = log_bytes + @length
                    WHERE id = @step AND attempt = @attempt AND status = 1 AND log_bytes + @length <= @cap
                      AND EXISTS (SELECT 1 FROM processing_jobs WHERE id = @job AND status = 1 AND attempts = @attempt)
                    RETURNING log_bytes - @length AS at)
                INSERT INTO pipeline_step_logs (pipeline_step_run_id, attempt, stream, byte_offset, length, content, created_at)
                SELECT @step, @attempt, @stream, at, @length, @content, now() FROM taken
                """;
        command.Parameters.Add(new NpgsqlParameter("step", stepRunId));
        command.Parameters.Add(new NpgsqlParameter("job", jobId));
        command.Parameters.Add(new NpgsqlParameter("attempt", attempt));
        command.Parameters.Add(new NpgsqlParameter("stream", NpgsqlDbType.Smallint) { Value = stream });
        command.Parameters.Add(new NpgsqlParameter("length", NpgsqlDbType.Bigint) { Value = (long)length });
        command.Parameters.Add(new NpgsqlParameter("cap", NpgsqlDbType.Bigint) { Value = cap });
        command.Parameters.Add(new NpgsqlParameter("content", NpgsqlDbType.Text) { Value = content });
        return await command.ExecuteNonQueryAsync(ct) > 0;
    }

    private static async Task<bool> StillWritingAsync(SilexGisDbContext db, Guid stepRunId, long jobId, int attempt, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = """
            SELECT 1 FROM pipeline_step_runs
            WHERE id = @step AND attempt = @attempt AND status = 1
              AND EXISTS (SELECT 1 FROM processing_jobs WHERE id = @job AND status = 1 AND attempts = @attempt)
            """;
        command.Parameters.Add(new NpgsqlParameter("step", stepRunId));
        command.Parameters.Add(new NpgsqlParameter("job", jobId));
        command.Parameters.Add(new NpgsqlParameter("attempt", attempt));
        return await command.ExecuteScalarAsync(ct) is not null;
    }
}
