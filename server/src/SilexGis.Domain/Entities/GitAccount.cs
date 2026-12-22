// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.GitAccess;

namespace SilexGis.Domain.Entities;

/// <summary>
/// A person's account on the installation's git server: at most one per SilexGIS account, made
/// when the person asks for it.
/// </summary>
/// <remarks>
/// <para>
/// It carries nothing of the person but the name they chose. SilexGIS knows the account by the
/// server's number, not by the name: a name found changed on the server is changed back, and a
/// name can never be taken over by making a second account under it.
/// </para>
/// <para>
/// No column says "suspended": whether the account may sign in on the git server is what the
/// SilexGIS account's standing says at each reconciliation, and nothing is remembered about it.
/// </para>
/// </remarks>
public class GitAccount : ITimestamped
{
    /// <summary>The SilexGIS account; also the key.</summary>
    public Guid UserId { get; set; }

    /// <summary>The git server's number for the account; null only while <see cref="GitAccountState.Pending"/>.</summary>
    public long? RemoteId { get; set; }

    /// <summary>The name on the git server, fixed once made.</summary>
    public required string Username { get; set; }

    public GitAccountState State { get; set; } = GitAccountState.Pending;

    /// <summary>When the reconciliation last confirmed the account on the git server.</summary>
    public DateTimeOffset? SyncedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// A token a person made on the git server through SilexGIS. The secret passed through one answer
/// and is stored nowhere; the git server checks a token, SilexGIS never does.
/// </summary>
/// <remarks>
/// The row is written before the token is made, so that a failure in between leaves a row to clean
/// up and never a live token nothing names. Every token on the server that no confirmed, unrevoked,
/// unexpired row names is deleted there.
/// </remarks>
public class GitToken
{
    /// <summary>The row; the token is called <c>silexgis-&lt;id&gt;</c> on the server.</summary>
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid UserId { get; set; }

    /// <summary>The person's own label for it.</summary>
    public required string Name { get; set; }

    /// <summary>The git server's id for the token; null while the token is not yet made.</summary>
    public long? RemoteId { get; set; }

    /// <summary>The token's last eight characters, as the server answered them; null while pending.</summary>
    public string? LastEight { get; set; }

    public GitTokenAccess Access { get; set; }

    /// <summary>When SilexGIS's sweep deletes it on the server: the server's tokens carry no date of their own.</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Set first, then the token is deleted on the server; a revoked row whose token is still there is tried again.</summary>
    public DateTimeOffset? RevokedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
