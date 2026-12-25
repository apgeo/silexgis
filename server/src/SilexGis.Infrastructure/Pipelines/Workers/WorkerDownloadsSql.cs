// SPDX-License-Identifier: AGPL-3.0-or-later
using Npgsql;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Infrastructure.Pipelines.Workers;

/// <summary>Raw SQL over the record of what build workers were served (raw SQL lives only in *Sql.cs files).</summary>
public static class WorkerDownloadsSql
{
    /// <summary>
    /// Of what is on record under each of these caves, the first entry of each build for each
    /// machine: every file served has an entry of its own, and which of a build's files went to a
    /// machine tells a reader of the cave nothing that the first one does not.
    /// </summary>
    /// <param name="db">The database.</param>
    /// <param name="caveKeys">The caves' ids, as an entry names them.</param>
    /// <param name="ct">Cancelled when nobody waits for the answer.</param>
    public static async Task<IReadOnlyList<(long Id, string CaveKey, WorkerDownloadAudit Served)>> FirstOfEachBuildAsync(
        SilexGisDbContext db, IReadOnlyCollection<string> caveKeys, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caveKeys);
        if (caveKeys.Count == 0)
        {
            return [];
        }

        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = """
            SELECT DISTINCT ON (entity_id, changes->>'runId', changes->>'workerId') id, entity_id, changes::text
            FROM audit_log
            WHERE entity_type = @type AND entity_id = ANY(@caves) AND action = @action
            ORDER BY entity_id, changes->>'runId', changes->>'workerId', id
            """;
        command.Parameters.Add(new NpgsqlParameter("type", WorkerDownloadAudit.EntityType));
        command.Parameters.Add(new NpgsqlParameter("caves", caveKeys.ToArray()));
        command.Parameters.Add(new NpgsqlParameter("action", AuditActions.Exported));
        var first = new List<(long Id, string CaveKey, WorkerDownloadAudit Served)>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (WorkerDownloadAudit.Parse(reader.GetString(2)) is { } served)
            {
                first.Add((reader.GetInt64(0), reader.GetString(1), served));
            }
        }

        return first;
    }
}
