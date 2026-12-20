// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>
/// The fence of a step: a lock every attempt of a step holds on it for its whole run, so that no two
/// attempts of one step ever work at the same time — not even when the queue has handed the step's
/// job to a second runner while the first still writes.
/// </summary>
/// <remarks>
/// <para>
/// The job's own fence covers the engine's rows only: a late runner's close is refused once its job
/// is somebody else's. What a step running in this process writes on its own — the release the
/// release step records — is not behind that fence. This lock is: the runner that holds it is the only one
/// working on the step, and a second claimant waits for it rather than opening an attempt beside it.
/// </para>
/// <para>
/// It is a session advisory lock, held on a connection of its own that is never pooled. A session
/// lock lasts as long as its session, so the connection's end is the lock's end: there is no unlock
/// statement that could fail, and no pool that a connection still holding the lock could go back to.
/// The transaction form of the same lock (<see cref="TryTakeForSweepAsync"/>) is the same lock — each
/// keeps the other out — and is how a sweep asks, inside its own transaction, whether anybody is
/// inside the step before it fails it from outside.
/// </para>
/// <para>
/// Two steps whose ids hash alike share a lock. The only effect is one of them waiting for the
/// other, which is not worth a wider key.
/// </para>
/// </remarks>
public static class StepFenceSql
{
    /// <summary>The class of the two-key advisory lock; no other lock of the application uses it.</summary>
    public const int LockClass = 0x534C5046;

    /// <summary>How often a claimant that found the fence held asks again.</summary>
    public static readonly TimeSpan Poll = TimeSpan.FromSeconds(5);

    /// <summary>How often a holder makes sure its fence's session still answers.</summary>
    public static readonly TimeSpan Watch = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How long a claimant that takes a step over from a holder that never let go waits before it
    /// opens its attempt. A database restart frees every session lock at the same moment, while the
    /// first holder still works: it notices within <see cref="Watch"/> and its statement's ten seconds,
    /// and then has to stop. This is that, with a margin.
    /// </summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(45);

    /// <summary>The name the fence's sessions carry in the server's list of sessions.</summary>
    public const string ApplicationName = "silexgis-step-fence";

    /// <summary>
    /// A session lock on the step, on a connection of its own, or null when another session holds it.
    /// </summary>
    /// <param name="connection">Where the fence's sessions are opened.</param>
    /// <param name="stepRunId">The step.</param>
    /// <param name="watch">How often the held fence looks at its session; <see cref="Watch"/> unless a test says otherwise.</param>
    /// <param name="ct">Stops the asking; a fence once held is ended by disposing it.</param>
    public static async Task<StepFence?> TryHoldAsync(
        StepFenceConnection connection, Guid stepRunId, TimeSpan? watch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var session = new NpgsqlConnection(connection.ConnectionString);
        try
        {
            await session.OpenAsync(ct);
            await using var command = session.CreateCommand();
            command.CommandText = "SELECT pg_try_advisory_lock(@class, hashtext(@id))";
            command.Parameters.Add(new NpgsqlParameter("class", LockClass));
            command.Parameters.Add(new NpgsqlParameter("id", stepRunId.ToString("N")));
            if (await command.ExecuteScalarAsync(ct) is true)
            {
                return new StepFence(session, watch ?? Watch);
            }
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }

        // Another session holds it. Closing this one gives nothing back: it took nothing.
        await session.DisposeAsync();
        return null;
    }

    /// <summary>
    /// Whether nobody holds the step's fence, asked inside the caller's transaction. It takes the same
    /// lock in its transaction form, so a true answer also keeps a claimant out until that transaction
    /// ends: a step a sweep fails is not opened under it.
    /// </summary>
    /// <remarks>Must be called inside a transaction; outside one the lock would end with the statement.</remarks>
    public static async Task<bool> TryTakeForSweepAsync(SilexGisDbContext db, Guid stepRunId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("A step's fence is asked for by a sweep only inside its transaction.");
        var connection = db.Database.GetDbConnection();
        await using DbCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT pg_try_advisory_xact_lock(@class, hashtext(@id))";
        command.Parameters.Add(new NpgsqlParameter("class", LockClass));
        command.Parameters.Add(new NpgsqlParameter("id", stepRunId.ToString("N")));
        return await command.ExecuteScalarAsync(ct) is true;
    }

    /// <summary>One look at a held fence's session: whether it still answers.</summary>
    internal static async Task AnswerAsync(NpgsqlConnection session, CancellationToken ct)
    {
        await using var command = session.CreateCommand();
        command.CommandText = "SELECT 1";
        await command.ExecuteScalarAsync(ct);
    }
}

/// <summary>
/// A held fence. Disposing it ends its session, which lets the lock go whatever else failed.
/// </summary>
/// <remarks>
/// While it is held it looks at its session every so often. When the session no longer answers —
/// the database restarted, the connection was cut, the session was ended from the server — the lock
/// may be somebody else's by now, and <see cref="Lost"/> is cancelled: whoever holds the fence stops
/// its step as a user's stop would stop it.
/// </remarks>
public sealed class StepFence : IAsyncDisposable
{
    private readonly NpgsqlConnection session;
    private readonly CancellationTokenSource lost = new();
    private readonly CancellationTokenSource stopping = new();
    private readonly Task watching;
    private int disposed;

    internal StepFence(NpgsqlConnection session, TimeSpan watch)
    {
        this.session = session;
        watching = Task.Run(() => WatchAsync(watch));
    }

    /// <summary>Cancelled when the fence's session no longer answers: the lock may be somebody else's by now.</summary>
    public CancellationToken Lost => lost.Token;

    private async Task WatchAsync(TimeSpan every)
    {
        try
        {
            while (true)
            {
                await Task.Delay(every, stopping.Token);

                // The statement's own timeout bounds a session that does not answer; this bounds one
                // whose timeout is not honoured because the socket itself hangs.
                using var bounded = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
                bounded.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, session.CommandTimeout)) + TimeSpan.FromSeconds(5));
                try
                {
                    await StepFenceSql.AnswerAsync(session, bounded.Token);
                }
                catch (Exception) when (!stopping.IsCancellationRequested)
                {
                    await lost.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 1)
        {
            return;
        }

        await stopping.CancelAsync();
        try
        {
            await watching;
        }
        catch (Exception)
        {
            // A look that failed with something other than a cancel just as the watch was stopped:
            // the fence is let go below either way.
        }

        // Closing a connection that is not pooled ends its session on the server, and the lock with
        // it: the socket is closed even when the goodbye cannot be sent, and a session the server
        // already ended has nothing left to release. Nothing here may throw over what ended the step.
        try
        {
            await session.DisposeAsync();
        }
        catch (Exception)
        {
        }
    }
}

/// <summary>
/// Where the step fence opens its sessions: the application's database, never through the pool, with
/// a keepalive and a statement timeout short enough for its watch, and a name of its own in the
/// server's list of sessions.
/// </summary>
/// <remarks>
/// The keepalive is asked of both ends. The client's own finds a server that went away; the server's
/// finds a host that went away without closing its socket — a machine switched off, a network cut —
/// whose session, and the fence with it, the server would otherwise keep until its default keepalive
/// gives up, about two hours on. Asked for here, that is under a minute: thirty seconds of silence,
/// then three probes ten seconds apart. The sessions must reach the server directly: a pooler that
/// shares one server session between clients would let two holders share one lock.
/// </remarks>
/// <param name="ConnectionString">The connection string the fence opens its sessions from.</param>
public sealed record StepFenceConnection(string ConnectionString)
{
    /// <summary>The server's keepalive for the fence's sessions, as startup options: idle seconds, seconds between probes, probes.</summary>
    private const string ServerKeepalive = "-c tcp_keepalives_idle=30 -c tcp_keepalives_interval=10 -c tcp_keepalives_count=3";

    /// <summary>The fence's connection made from the application's connection string.</summary>
    public static StepFenceConnection From(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Pooling = false,
            KeepAlive = 10,
            CommandTimeout = 10,
            ApplicationName = StepFenceSql.ApplicationName,
        };
        builder.Options = string.IsNullOrWhiteSpace(builder.Options) ? ServerKeepalive : $"{builder.Options} {ServerKeepalive}";
        return new StepFenceConnection(builder.ConnectionString);
    }
}
