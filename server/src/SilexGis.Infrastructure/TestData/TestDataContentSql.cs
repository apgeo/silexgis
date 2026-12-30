// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SilexGis.Domain.TestData;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.TestData;

/// <summary>
/// How much of what an installation holds no test-data run wrote, by kind. Counts only. Deleted
/// rows that can still be restored count: they are somebody's until they are gone.
/// </summary>
public static class TestDataContentSql
{
    // Table, column and condition come from a list in the source, never from a caller. The table is
    // a parameter only where it is compared with the registry's text.
    private static readonly string CountSql = string.Join(
        "\nUNION ALL ",
        TestDataContent.Counted.Select((t, i) =>
            $"SELECT @kind{i}::text AS kind, count(*)::int AS rows FROM \"{t.Table}\" d "
            + $"WHERE NOT EXISTS (SELECT 1 FROM test_data_rows r WHERE r.table_name = @table{i} AND r.row_id = d.\"{t.KeyColumn}\"::text)"
            + (t.Only is null ? string.Empty : $" AND ({t.Only})")));

    private sealed record KindRows(string Kind, int Rows);

    public static async Task<IReadOnlyDictionary<TestDataContentKind, int>> CountAsync(SilexGisDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var parameters = TestDataContent.Counted.SelectMany((t, i) => new object[]
        {
            new NpgsqlParameter($"kind{i}", t.Kind.ToString()),
            new NpgsqlParameter($"table{i}", t.Table),
        }).ToArray();
        var rows = await db.Database.SqlQueryRaw<KindRows>(CountSql, parameters).ToListAsync(ct);
        return rows.GroupBy(r => Enum.Parse<TestDataContentKind>(r.Kind)).ToDictionary(g => g.Key, g => g.Sum(r => r.Rows));
    }
}
