// SPDX-License-Identifier: AGPL-3.0-or-later
using Npgsql;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Releases;

namespace SilexGis.Infrastructure.Pipelines.Store;

/// <summary>One repository's builds and the space the stored files they name take.</summary>
public sealed record ProjectStoreUsage(Guid ProjectId, long Bytes, int Runs);

/// <summary>The ended builds no limit keeps, and what only they name.</summary>
/// <param name="Runs">How many ended builds are beyond their repository's newest ones.</param>
/// <param name="Bytes">The stored files only those builds name: what removing them all would give back.</param>
public sealed record DroppableBuilds(int Runs, long Bytes);

/// <summary>
/// Raw SQL for what the build store holds by the rows that name it: the lock everything that counts
/// and drops stored builds takes, the space a repository's builds and all builds take, and the ended
/// builds that may be dropped.
/// </summary>
/// <remarks>
/// Space is counted over the distinct stored files the artefact rows name — a file two builds, or two
/// repositories, name counts once — and never over the disk: a file no row names any more stops
/// counting at once, though the collector keeps it for its grace.
/// </remarks>
public static class PipelineStoreSql
{
    /// <summary>The class of the transaction advisory lock that orders everything which counts and drops stored builds.</summary>
    public const int LockClass = 0x534C5053;

    /// <summary>The ended states, as stored: succeeded, failed and cancelled.</summary>
    private const string Ended = "(2, 3, 5)";

    /// <summary>
    /// Takes that lock for the caller's transaction and waits for it. Making room before a build, the
    /// clean-up's pass and a deletion from the storage report each count and delete under it: two of
    /// them over overlapping sets would otherwise delete the same rows in different orders, and the
    /// database would end one of them as a deadlock.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no transaction: the lock would end with the statement.</exception>
    public static async Task LockAsync(SilexGisDbContext db, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct, needsTransaction: true);
        command.CommandText = "SELECT pg_advisory_xact_lock(@class, 0)";
        command.Parameters.Add(new NpgsqlParameter("class", LockClass));
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Locks the project's row for the caller's transaction, as a removal of it does: a build queued
    /// for the project meanwhile — whose row names it — waits until the caller's transaction ends.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no transaction: the lock would end with the statement.</exception>
    public static async Task LockProjectAsync(SilexGisDbContext db, Guid projectId, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct, needsTransaction: true);
        command.CommandText = "SELECT 1 FROM pipeline_projects WHERE id = @project FOR UPDATE";
        command.Parameters.Add(new NpgsqlParameter("project", projectId));
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Bytes of the distinct stored files the project's artefact rows name.</summary>
    public static async Task<long> ProjectBytesAsync(SilexGisDbContext db, Guid projectId, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = """
            SELECT coalesce(sum(d.size_bytes), 0)::bigint FROM (
                SELECT DISTINCT a.sha256, a.size_bytes FROM pipeline_artefacts a
                JOIN pipeline_runs r ON r.id = a.pipeline_run_id
                WHERE r.pipeline_project_id = @project) d
            """;
        command.Parameters.Add(new NpgsqlParameter("project", projectId));
        return (long)(await command.ExecuteScalarAsync(ct))!;
    }

    /// <summary>The same over every project: a file two projects name counts once.</summary>
    public static async Task<long> TotalBytesAsync(SilexGisDbContext db, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = """
            SELECT coalesce(sum(d.size_bytes), 0)::bigint FROM (
                SELECT DISTINCT sha256, size_bytes FROM pipeline_artefacts) d
            """;
        return (long)(await command.ExecuteScalarAsync(ct))!;
    }

    /// <summary>The projects whose builds take the most, largest first, with how many builds each has.</summary>
    public static async Task<IReadOnlyList<ProjectStoreUsage>> LargestAsync(SilexGisDbContext db, int take, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = """
            SELECT p.id,
                   coalesce((SELECT sum(d.size_bytes) FROM (
                       SELECT DISTINCT a.sha256, a.size_bytes FROM pipeline_artefacts a
                       JOIN pipeline_runs r ON r.id = a.pipeline_run_id
                       WHERE r.pipeline_project_id = p.id) d), 0)::bigint AS bytes,
                   (SELECT count(*) FROM pipeline_runs r WHERE r.pipeline_project_id = p.id)::int AS runs
            FROM pipeline_projects p
            ORDER BY bytes DESC, p.id
            LIMIT @take
            """;
        command.Parameters.Add(new NpgsqlParameter("take", Math.Max(0, take)));
        var found = new List<ProjectStoreUsage>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            found.Add(new ProjectStoreUsage(reader.GetGuid(0), reader.GetInt64(1), reader.GetInt32(2)));
        }

        return found;
    }

    /// <summary>How many of its newest a ranked run's kind keeps: the newest builds asked for, and one trial.</summary>
    private const string Spared = "(CASE WHEN trial THEN least(@keep, 1) ELSE @keep END)";

    /// <summary>
    /// Ended runs that may be dropped, oldest first: not among the newest <paramref name="keepNewest"/>
    /// ended runs of their project, not kept, and not of a held release. One project's, or every
    /// project's when <paramref name="projectId"/> is null.
    /// </summary>
    /// <remarks>
    /// A kept build is one of the newest like any other, so keeping an older build does not put a
    /// newer one within reach of the limits; it is only never itself a build that may go. A build of a
    /// held release is the same (<see cref="PipelineReleasesSql.Held"/>). Trials are counted among
    /// themselves and only the newest is out of reach: what they take is given back before anything
    /// newer of the repository's own.
    /// </remarks>
    public static async Task<IReadOnlyList<Guid>> DroppableRunsAsync(
        SilexGisDbContext db, Guid? projectId, int keepNewest, int take, CancellationToken ct, int maxShareDays = 0)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = $"""
            SELECT id FROM (
                SELECT id, created_at, kept_at, release_id, {PipelineRunsSql.Trial} AS trial, row_number() OVER (
                    PARTITION BY pipeline_project_id, {PipelineRunsSql.Trial} ORDER BY created_at DESC, id DESC) AS n
                FROM pipeline_runs
                WHERE status IN {Ended} AND (@project::uuid IS NULL OR pipeline_project_id = @project)) ranked
            WHERE n > {Spared} AND kept_at IS NULL AND NOT {PipelineReleasesSql.Held("ranked.release_id", maxShareDays)}
            ORDER BY created_at, id
            LIMIT @take
            """;
        command.Parameters.Add(new NpgsqlParameter("project", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)projectId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("keep", Math.Max(0, keepNewest)));
        command.Parameters.Add(new NpgsqlParameter("take", Math.Max(0, take)));
        var found = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            found.Add(reader.GetGuid(0));
        }

        return found;
    }

    /// <summary>
    /// The ended runs beyond each project's newest <paramref name="keepNewest"/> that are not kept and
    /// not of a held release, counted, and the bytes of the stored files only they name — what the
    /// storage report offers to delete.
    /// </summary>
    public static async Task<DroppableBuilds> DroppableAsync(SilexGisDbContext db, int keepNewest, CancellationToken ct, int maxShareDays = 0)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = $"""
            WITH droppable AS (
                SELECT id FROM (
                    SELECT id, kept_at, release_id, {PipelineRunsSql.Trial} AS trial, row_number() OVER (
                        PARTITION BY pipeline_project_id, {PipelineRunsSql.Trial} ORDER BY created_at DESC, id DESC) AS n
                    FROM pipeline_runs
                    WHERE status IN {Ended}) ranked
                WHERE n > {Spared} AND kept_at IS NULL AND NOT {PipelineReleasesSql.Held("ranked.release_id", maxShareDays)})
            SELECT (SELECT count(*) FROM droppable)::int,
                   coalesce((SELECT sum(d.size_bytes) FROM (
                       SELECT DISTINCT a.sha256, a.size_bytes FROM pipeline_artefacts a
                       WHERE a.pipeline_run_id IN (SELECT id FROM droppable)
                         AND NOT EXISTS (
                             SELECT 1 FROM pipeline_artefacts o
                             WHERE o.sha256 = a.sha256 AND o.pipeline_run_id NOT IN (SELECT id FROM droppable))) d), 0)::bigint
            """;
        command.Parameters.Add(new NpgsqlParameter("keep", Math.Max(0, keepNewest)));
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new DroppableBuilds(reader.GetInt32(0), reader.GetInt64(1));
    }

    /// <summary>
    /// Deletes those of <paramref name="runIds"/> that are ended, not kept and not of a held release at
    /// the moment of the delete, with their steps, attempts, logs and artefact rows (by cascade);
    /// answers how many went. A run that came back to life meanwhile, was kept meanwhile, or whose
    /// release was published meanwhile, is not dropped. A run a newer one retried, or a step another
    /// reused, loses only that link.
    /// </summary>
    public static async Task<int> DeleteRunsAsync(
        SilexGisDbContext db, IReadOnlyCollection<Guid> runIds, CancellationToken ct, int maxShareDays = 0)
    {
        if (runIds.Count == 0)
        {
            return 0;
        }

        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = $"""
            DELETE FROM pipeline_runs
            WHERE id = ANY(@ids) AND status IN {Ended} AND kept_at IS NULL
              AND NOT {PipelineReleasesSql.Held("pipeline_runs.release_id", maxShareDays)}
            """;
        command.Parameters.Add(new NpgsqlParameter("ids", runIds.ToArray()));
        return await command.ExecuteNonQueryAsync(ct);
    }
}
