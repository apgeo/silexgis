// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Diagnostics;
using Npgsql;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// The text of every statement sent to one database while it listens, whoever sent it. It hears the
/// driver rather than Entity Framework: a claim, a lease and a sweep are written on the connection
/// itself, and an interceptor of the framework's commands never sees those.
/// </summary>
/// <remarks>
/// The driver's spans are the process's, so each is kept only when it names this database, which is
/// the test class's own.
/// </remarks>
internal sealed class StatementLog : IDisposable
{
    private readonly ConcurrentQueue<string> statements = new();
    private readonly ActivityListener listener;

    public StatementLog(string connectionString)
    {
        var database = new NpgsqlConnectionStringBuilder(connectionString).Database;
        listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Npgsql",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = span =>
            {
                if (span.GetTagItem("db.namespace") as string == database && span.GetTagItem("db.query.text") is string text)
                {
                    statements.Enqueue(text);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
    }

    /// <summary>What it heard that contains <paramref name="word"/>.</summary>
    public IReadOnlyList<string> Naming(string word) =>
        [.. statements.Where(s => s.Contains(word, StringComparison.OrdinalIgnoreCase))];

    public void Dispose() => listener.Dispose();
}
