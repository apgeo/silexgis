// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Events;

/// <summary>
/// The statements of the outbox of messages to outside addresses: claiming events to route, claiming
/// the one delivery due next, and pruning what is finished.
/// </summary>
/// <remarks>
/// <para>
/// Routing's claim is terminal: it stamps <c>routed_at</c>, so an event is never fanned out twice. A
/// crash between the claim and the deliveries' insert loses that event's deliveries — the cheaper
/// failure, since a second set would tell a receiver twice.
/// </para>
/// <para>
/// A delivery's claim is a lease, not a status: it pushes <c>not_before</c> past the end of the
/// attempt, so a process that dies mid-send leaves the delivery due again once the lease is over.
/// <b>One delivery is claimed at a time</b>, and its outcome saved before the next is claimed: a
/// batch claimed under one lease would have its last rows wait out the attempts of all the others,
/// and a second process — or the next pass — would claim them again while still waiting their turn,
/// and send them twice.
/// </para>
/// <para>
/// Whether a delivery is due is judged against <c>@now</c>, the application's clock, which stamped
/// every <c>not_before</c>.
/// </para>
/// </remarks>
public static class PipelineEventSql
{
    /// <summary>Stamps up to <paramref name="batch"/> unrouted events, oldest first, and answers their ids.</summary>
    public static Task<List<Guid>> ClaimUnroutedAsync(SilexGisDbContext db, DateTimeOffset now, int batch, CancellationToken ct) =>
        IdsAsync(
            db,
            """
            UPDATE pipeline_events
            SET routed_at = @now
            WHERE id IN (
                SELECT id FROM pipeline_events
                WHERE routed_at IS NULL
                ORDER BY id
                LIMIT @batch
                FOR UPDATE SKIP LOCKED)
            RETURNING id
            """,
            [Time("now", now), new NpgsqlParameter("batch", batch)],
            ct);

    /// <summary>
    /// Leases the one pending delivery due soonest until <paramref name="now"/> plus
    /// <paramref name="lease"/>, and answers its id; null when none is due.
    /// </summary>
    public static async Task<Guid?> ClaimDueAsync(SilexGisDbContext db, DateTimeOffset now, TimeSpan lease, CancellationToken ct)
    {
        var ids = await IdsAsync(
            db,
            """
            UPDATE pipeline_webhook_deliveries
            SET not_before = @until
            WHERE id = (
                SELECT id FROM pipeline_webhook_deliveries
                WHERE status = 0 AND not_before <= @now
                ORDER BY not_before, id
                LIMIT 1
                FOR UPDATE SKIP LOCKED)
            RETURNING id
            """,
            [Time("now", now), Time("until", now + lease)],
            ct);
        return ids.Count == 0 ? null : ids[0];
    }

    /// <summary>
    /// Deletes events created before <paramref name="before"/> none of whose deliveries is still
    /// pending, their deliveries going with them, and answers how many events went.
    /// </summary>
    public static Task<int> PruneEventsAsync(SilexGisDbContext db, DateTimeOffset before, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync(
            """
            DELETE FROM pipeline_events e
            WHERE e.created_at < @before
              AND e.routed_at IS NOT NULL
              AND NOT EXISTS (
                  SELECT 1 FROM pipeline_webhook_deliveries d
                  WHERE d.pipeline_event_id = e.id AND d.status = 0)
            """,
            [Time("before", before)],
            ct);

    /// <summary>Clears every previous secret whose time has passed, and answers how many.</summary>
    public static Task<int> PrunePreviousSecretsAsync(SilexGisDbContext db, DateTimeOffset now, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync(
            """
            UPDATE pipeline_webhook_endpoints
            SET protected_previous_secret = NULL, previous_secret_until = NULL
            WHERE previous_secret_until IS NOT NULL AND previous_secret_until <= @now
            """,
            [Time("now", now)],
            ct);

    /// <summary>Sent as <c>timestamptz</c> in UTC, as every stamp it is compared with is stored.</summary>
    private static NpgsqlParameter Time(string name, DateTimeOffset value) =>
        new(name, NpgsqlDbType.TimestampTz) { Value = value.ToUniversalTime() };

    private static async Task<List<Guid>> IdsAsync(
        SilexGisDbContext db, string sql, IReadOnlyList<NpgsqlParameter> parameters, CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(ct);
        }

        await using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(parameter);
        }

        var ids = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }
}
