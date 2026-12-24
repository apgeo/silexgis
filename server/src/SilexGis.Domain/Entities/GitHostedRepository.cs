// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.GitAccess;

namespace SilexGis.Domain.Entities;

/// <summary>
/// A repository SilexGIS made on its own git server for a link. It lives in the installation's one
/// organisation, outlives its links, and is held for good to every cave any of its links ever
/// covered.
/// </summary>
public class GitHostedRepository : ITimestamped
{
    /// <summary>Its name in the organisation; also the key.</summary>
    public required string Name { get; set; }

    /// <summary>The git server's number for it: how a repository of the same name made otherwise is told from this one.</summary>
    public long? RemoteId { get; set; }

    public GitHostedRepositoryState State { get; set; } = GitHostedRepositoryState.Active;

    /// <summary>Its size as the git server last said, and when.</summary>
    public long? SizeBytes { get; set; }

    public DateTimeOffset? SizeSeenAt { get; set; }

    public Guid? CreatedBy { get; set; }

    public DateTimeOffset? ArchivedAt { get; set; }

    /// <summary>
    /// The number every change of what the repository covers raises, and that the same request
    /// writes to the repository on the server (<see cref="GitRepositoryGeneration"/>).
    /// </summary>
    public long Generation { get; set; }

    /// <summary>
    /// Since when the repository is held: the server's number was found ahead of this row's — the
    /// database is older than the git data — so the reconciliation takes access away on it and gives
    /// none, until a full administrator has looked and released it. Null: not held.
    /// </summary>
    public DateTimeOffset? HeldAt { get; set; }

    /// <summary>The server's number when the repository was held, for the administration page.</summary>
    public long? HeldServerGeneration { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// One cave a hosted repository is held to: a cave some link of it covered at some time.
/// </summary>
/// <remarks>
/// A repository's contents are everything ever pushed to it, whatever its links cover now, so the
/// set only grows: removing a link, pointing it elsewhere or putting the cave in the bin takes
/// nothing out. The cave is deliberately not a foreign key — a cave's row going away must not take
/// it out of the set, and a cave that no longer exists is placed by nobody, which keeps the
/// repository closed rather than opening it. Only a full administrator takes a cave out, by a
/// typed act that is recorded.
/// </remarks>
public class GitHostedRepositoryCave
{
    public required string RepositoryName { get; set; }

    /// <summary>The cave, by the key a link names its cave with.</summary>
    public Guid CaveFeatureId { get; set; }

    public DateTimeOffset AddedAt { get; set; }

    /// <summary>The link through which it came, as a plain id: the link may be gone.</summary>
    public Guid? AddedByProject { get; set; }
}

/// <summary>
/// What SilexGIS knows about its git server as a whole — one row: the version it last answered,
/// whether SilexGIS has taken it as its own, and how the last reconciliation went.
/// </summary>
public class GitServerState
{
    /// <summary>The one row's key, always 1.</summary>
    public const short SingleId = 1;

    public short Id { get; set; } = SingleId;

    public string? VersionSeen { get; set; }

    /// <summary>
    /// When SilexGIS first found the server holding nothing it did not make, and took it. Null: never —
    /// until then nothing is changed on the server.
    /// </summary>
    public DateTimeOffset? AdoptedAt { get; set; }

    public DateTimeOffset? LastSyncAt { get; set; }

    public DateTimeOffset? LastSyncOkAt { get; set; }

    /// <summary>A stable code; never a sentence of the server's.</summary>
    public string? LastSyncError { get; set; }

    /// <summary>
    /// What the last run found that SilexGIS did not make — names of accounts and repositories on the
    /// git server and counts, for the administration page; nothing of a cave.
    /// </summary>
    public string Findings { get; set; } = "{}";

    /// <summary>0: fine. 1: the Full Administrators were told the last good run is too old — once per crossing.</summary>
    public short SyncAlertLevel { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
