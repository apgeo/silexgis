// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>
/// Raw SQL for joins: the lock their number is counted under, the bulk writing of their station
/// lists, and the removing of the trial builds of joins that are gone.
/// </summary>
public static class PipelineJoinSql
{
    /// <summary>The class of the transaction advisory lock two people starting a join at once meet at.</summary>
    private const int LockClass = 0x534C504A;

    /// <summary>Takes that lock for the caller's transaction, so the open joins counted are still the open joins when one is added.</summary>
    public static async Task LockAsync(SilexGisDbContext db, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct, needsTransaction: true);
        command.CommandText = "SELECT pg_advisory_xact_lock(@class, 0)";
        command.Parameters.Add(new NpgsqlParameter("class", LockClass));
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Locks a join's row for the caller's transaction and says whether it exists: a change of the
    /// request and a job writing its outcome are put one after the other here.
    /// </summary>
    public static async Task<bool> LockJoinAsync(SilexGisDbContext db, Guid joinId, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct, needsTransaction: true);
        command.CommandText = "SELECT 1 FROM pipeline_joins WHERE id = @id FOR UPDATE";
        command.Parameters.Add(new NpgsqlParameter("id", joinId));
        return await command.ExecuteScalarAsync(ct) is not null;
    }

    /// <summary>
    /// Replaces a join's station lists with <paramref name="stations"/>, in their order, inside the
    /// caller's transaction. Copied in bulk: a list may hold a hundred thousand.
    /// </summary>
    public static async Task ReplaceStationsAsync(
        SilexGisDbContext db, Guid joinId, IReadOnlyCollection<PipelineJoinStation> stations, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stations);
        await using (var command = await PipelineRunsSql.CommandAsync(db, ct, needsTransaction: true))
        {
            command.CommandText = "DELETE FROM pipeline_join_stations WHERE join_id = @join";
            command.Parameters.Add(new NpgsqlParameter("join", joinId));
            await command.ExecuteNonQueryAsync(ct);
        }

        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await using var importer = await connection.BeginBinaryImportAsync(
            "COPY pipeline_join_stations (join_id, side, name, path, file, hint) FROM STDIN (FORMAT BINARY)", ct);
        foreach (var station in stations)
        {
            await importer.StartRowAsync(ct);
            await importer.WriteAsync(joinId, NpgsqlDbType.Uuid, ct);
            await importer.WriteAsync((short)station.Side, NpgsqlDbType.Smallint, ct);
            await importer.WriteAsync(station.Name, NpgsqlDbType.Varchar, ct);
            await importer.WriteAsync(station.Path, NpgsqlDbType.Varchar, ct);
            await importer.WriteAsync(station.File, NpgsqlDbType.Varchar, ct);
            if (station.Hint is { } hint)
            {
                await importer.WriteAsync((short)hint, NpgsqlDbType.Smallint, ct);
            }
            else
            {
                await importer.WriteNullAsync(ct);
            }
        }

        await importer.CompleteAsync(ct);
    }

    /// <summary>
    /// Deletes the ended trial builds of the join <paramref name="joinId"/> — or, with null, of every
    /// join that is gone — with their steps, logs and artefact rows by cascade; answers how many went.
    /// A trial holds a copy of the survey joined, so none outlives its join, not one somebody marked to
    /// be kept either. Under the build store's lock, as every deletion of builds is.
    /// </summary>
    public static async Task<int> DeleteTrialsAsync(SilexGisDbContext db, Guid? joinId, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct, needsTransaction: true);
        command.CommandText = """
            DELETE FROM pipeline_runs
            WHERE join_trial AND status IN (2, 3, 5)
              AND ((@join::uuid IS NULL AND join_id IS NULL) OR join_id = @join::uuid)
            """;
        command.Parameters.Add(new NpgsqlParameter("join", NpgsqlDbType.Uuid) { Value = (object?)joinId ?? DBNull.Value });
        return await command.ExecuteNonQueryAsync(ct);
    }
}
