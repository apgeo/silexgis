// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.GitServer;

/// <summary>
/// The service account's own token for the git server, which it makes for itself when the
/// application starts and which lives in memory only: what every routine call about a repository,
/// and every git process that reaches a hosted repository, carries in place of the password.
/// </summary>
/// <remarks>
/// Held apart from the client so that the start that makes it and the fetch that uses it share it
/// without either reaching into the other. Forgotten when the server refuses it, so that a token
/// deleted there is made again at the next run instead of failing every call until a restart.
/// </remarks>
public sealed class GitServiceSession : IDisposable
{
    private volatile string? token;

    /// <summary>The token, or <c>null</c> while none has been made since the application started.</summary>
    public string? Token => token;

    public void Use(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        token = value;
    }

    public void Forget() => token = null;

    /// <summary>
    /// Held while a token is being made: making one deletes every earlier one, so two made at once —
    /// the scheduler's first look and a route's, in the first seconds after a start — would each
    /// delete the other's, and the process would be left holding a deleted token.
    /// </summary>
    public SemaphoreSlim Making { get; } = new(1, 1);

    public void Dispose() => Making.Dispose();
}
