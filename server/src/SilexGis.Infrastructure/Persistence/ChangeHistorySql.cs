// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace SilexGis.Infrastructure.Persistence;

/// <summary>
/// The two questions the change history asks the database before a save. Table and column names come
/// from the mapped model, quoted by its own helper; values are always parameters.
/// </summary>
/// <remarks>
/// Each takes <c>wait</c>: false runs the same statements without giving up the thread, for the
/// synchronous save, so the returned task is then already finished.
/// </remarks>
internal static class ChangeHistorySql
{
    /// <summary>The next <paramref name="count"/> numbers an identity column would have given out.</summary>
    public static async Task<List<long>> NextIdsAsync(
        DbContext db, string table, string column, int count, bool wait, CancellationToken ct)
    {
        var ids = new List<long>(count);
        await ReadAsync(
            db,
            "SELECT nextval(pg_get_serial_sequence(@table, @column)) FROM generate_series(1, @count)",
            [
                new NpgsqlParameter<string>("table", table),
                new NpgsqlParameter<string>("column", column),
                new NpgsqlParameter<int>("count", count),
            ],
            reader => ids.Add(reader.GetInt64(0)),
            wait,
            ct);
        return ids;
    }

    /// <summary>The rows of one table that name any of the given parents: parent key, own key.</summary>
    public static async Task<List<(object Parent, object Key)>> ChildrenAsync(
        DbContext db, string table, string parentColumn, string key, Array parents, bool wait, CancellationToken ct)
    {
        var rows = new List<(object, object)>();
        await ReadAsync(
            db,
            $"SELECT {parentColumn}, {key} FROM {table} WHERE {parentColumn} = ANY(@parents)",
            [new NpgsqlParameter("parents", parents)],
            reader => rows.Add((reader.GetValue(0), reader.GetValue(1))),
            wait,
            ct);
        return rows;
    }

    private static async Task ReadAsync(
        DbContext db, string sql, NpgsqlParameter[] parameters, Action<DbDataReader> row, bool wait, CancellationToken ct)
    {
        // Counted by the context, so a connection it already holds open is left open.
        if (wait) await db.Database.OpenConnectionAsync(ct);
        else db.Database.OpenConnection();
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = sql;
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.Parameters.AddRange(parameters);
            if (wait)
            {
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct)) row(reader);
            }
            else
            {
                using var reader = command.ExecuteReader();
                while (reader.Read()) row(reader);
            }
        }
        finally
        {
            if (wait) await db.Database.CloseConnectionAsync();
            else db.Database.CloseConnection();
        }
    }
}
