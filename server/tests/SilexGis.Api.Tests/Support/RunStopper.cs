// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// Stops the application a run is in at a chosen one of the run's own statements: the token the
/// host would cancel is cancelled as the statement is about to be sent, so it is not. Statements of
/// everything else the application does are neither counted nor stopped.
/// </summary>
internal sealed class RunStopper : DbCommandInterceptor
{
    private readonly AsyncLocal<Watched?> watched = new();

    /// <summary>One run being watched.</summary>
    /// <param name="stopping">What stops it.</param>
    /// <param name="at">Whether to stop at a statement, by its text and its number in the run, from 1.</param>
    public sealed class Watched(CancellationTokenSource stopping, Func<string, int, bool> at)
    {
        private int count;

        public CancellationTokenSource Stopping { get; } = stopping;

        /// <summary>The statement the run was stopped at, or null while it was not.</summary>
        public string? StoppedAt { get; private set; }

        /// <summary>How many statements the run made.</summary>
        public int Count => count;

        internal void Statement(string text)
        {
            count++;
            if (StoppedAt is null && at(text, count))
            {
                StoppedAt = text;
                Stopping.Cancel();
            }
        }
    }

    /// <summary>Watches whatever is awaited from the caller's flow from here on.</summary>
    public void Watch(Watched run) => watched.Value = run;

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) =>
        Next(command, result, cancellationToken);

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default) =>
        Next(command, result, cancellationToken);

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
        Next(command, result, cancellationToken);

    private ValueTask<T> Next<T>(DbCommand command, T result, CancellationToken ct)
    {
        watched.Value?.Statement(command.CommandText);
        ct.ThrowIfCancellationRequested();
        return new(result);
    }
}
