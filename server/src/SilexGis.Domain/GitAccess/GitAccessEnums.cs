// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.GitAccess;

/// <summary>Where a person's account on the installation's git server stands. Stored as smallint; append, never renumber.</summary>
public enum GitAccountState : short
{
    /// <summary>Made on the git server; SilexGIS knows it by the server's number.</summary>
    Active = 0,

    /// <summary>
    /// The SilexGIS account closed, or the person asked to give the git account up: its tokens are
    /// revoked and the git server has yet to confirm the account is gone.
    /// </summary>
    Closing = 1,

    /// <summary>
    /// The row is written and the account not yet made. A failure between the two leaves this, and
    /// the reconciliation finishes it or removes it.
    /// </summary>
    Pending = 2,
}

/// <summary>What a git token may do. Stored as smallint; append, never renumber.</summary>
public enum GitTokenAccess : short
{
    /// <summary>Clone and fetch the repositories the account may read.</summary>
    Read = 0,

    /// <summary>Also push, to the branches the account may push.</summary>
    Write = 1,
}

/// <summary>Where a repository SilexGIS made on its git server stands. Stored as smallint; append, never renumber.</summary>
public enum GitHostedRepositoryState : short
{
    /// <summary>A link uses it.</summary>
    Active = 0,

    /// <summary>No link uses it: archived on the server and nobody collaborates on it, until an administrator deletes it.</summary>
    Archived = 1,

    /// <summary>A row with no repository on the server behind it — what a restore of two different moments leaves.</summary>
    Missing = 2,
}

/// <summary>
/// How far an account may go in a repository on the git server. SilexGIS asks only for
/// <see cref="Read"/> and <see cref="Write"/>; <see cref="Admin"/> is what the server can report
/// of a collaborator somebody added by hand, so that the reconciliation sees it and takes it back.
/// </summary>
public enum GitCollaboration
{
    None = 0,
    Read = 1,
    Write = 2,
    Admin = 3,
}
