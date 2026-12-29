// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.GitAccess;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>
/// The installation's own git server, as SilexGIS administers it: its accounts, their tokens, the
/// repositories of its one organisation, who may read and push them, and who pushed what.
/// </summary>
/// <remarks>
/// <para>
/// Every call but <see cref="CreateUserAsync"/> names an account by the server's number. A name is
/// what is checked, never what is trusted: a renamed account's old name keeps answering for a time,
/// so a call made by name could reach whoever took it.
/// </para>
/// <para>
/// Every failure is a <see cref="GitServerException"/> carrying one of five
/// <see cref="GitServerFailure"/>s and the status, and never the server's own words: an answer's body
/// may quote a name.
/// </para>
/// </remarks>
public interface IGitServer
{
    /// <summary>The server's version and whether it answered; never fails for a server that is not there.</summary>
    Task<GitServerInfo> InfoAsync(CancellationToken ct);

    /// <summary>The installation's organisation, made private and owned by the service account when it is missing.</summary>
    Task EnsureOrganizationAsync(CancellationToken ct);

    /// <summary>Every account on the server, whoever made it.</summary>
    Task<IReadOnlyList<GitRemoteUser>> ListUsersAsync(CancellationToken ct);

    /// <summary>A private account with no full name; the address is one of the installation's no-reply ones.</summary>
    Task<GitRemoteUser> CreateUserAsync(string username, string email, string password, CancellationToken ct);

    Task RenameUserAsync(long userId, string username, CancellationToken ct);

    /// <summary>Whether the account may sign in at all — over git as much as on the pages.</summary>
    Task SetSignInAllowedAsync(long userId, bool allowed, CancellationToken ct);

    /// <summary>Removes the account; refused while it owns a repository. Never removes repositories with it.</summary>
    Task DeleteUserAsync(long userId, CancellationToken ct);

    /// <summary>A token in the account with exactly the one repository scope asked for; the secret is in the answer, once.</summary>
    Task<GitRemoteToken> CreateTokenAsync(long userId, string name, GitTokenAccess access, CancellationToken ct);

    /// <summary>Every token of the account, whoever made it; the secrets are not in them.</summary>
    Task<IReadOnlyList<GitRemoteToken>> ListTokensAsync(long userId, CancellationToken ct);

    Task DeleteTokenAsync(long userId, long tokenId, CancellationToken ct);

    /// <summary>Every repository on the server, whoever owns it: the inventory the reconciliation starts from.</summary>
    Task<IReadOnlyList<GitRemoteRepository>> ListAllRepositoriesAsync(CancellationToken ct);

    /// <summary>An empty, private repository in the organisation, with nothing but its code turned on.</summary>
    Task<GitRemoteRepository> CreateRepositoryAsync(string name, string defaultBranch, CancellationToken ct);

    Task SetArchivedAsync(string name, bool archived, CancellationToken ct);

    /// <summary>One repository of the organisation, as the inventory lists it.</summary>
    Task<GitRemoteRepository> RepositoryAsync(string name, CancellationToken ct);

    /// <summary>
    /// Writes the repository's number (<see cref="GitRepositoryGeneration"/>) to its description —
    /// a field only an administrator of the repository can change, which on SilexGIS's server is the
    /// service account alone.
    /// </summary>
    Task SetGenerationAsync(string name, long generation, CancellationToken ct);

    Task DeleteRepositoryAsync(string name, CancellationToken ct);

    /// <summary>A repository SilexGIS did not make: made private, its collaborators removed; never deleted.</summary>
    Task CloseForeignRepositoryAsync(GitRemoteRepository repository, CancellationToken ct);

    /// <summary>The accounts given access to a repository of the organisation, by number, with their level.</summary>
    Task<IReadOnlyDictionary<long, GitCollaboration>> ListCollaboratorsAsync(string name, CancellationToken ct);

    /// <summary>Gives an account read or write access; administration is never given.</summary>
    Task SetCollaboratorAsync(string name, long userId, GitCollaboration level, CancellationToken ct);

    /// <summary>Takes an account's access away; an account that had none is no failure.</summary>
    Task RemoveCollaboratorAsync(string name, long userId, CancellationToken ct);

    /// <summary>A branch's rule, or <c>null</c> when the branch has none.</summary>
    Task<GitBranchRule?> BranchRuleAsync(string name, string branch, CancellationToken ct);

    /// <summary>
    /// The branch's rule: pushes by the service account and the named accounts only, no force push,
    /// no deletion. The branch need not exist yet. The server leaves out of the list any account that
    /// has no write access at that moment, so collaborators are set first and the rule read back.
    /// </summary>
    Task SetBranchRuleAsync(string name, string branch, IReadOnlyList<long> pushers, CancellationToken ct);

    Task RemoveBranchRuleAsync(string name, string branch, CancellationToken ct);

    /// <summary>Who updated which ref of a repository, as the server recorded it, oldest first, after the entry given.</summary>
    Task<IReadOnlyList<GitRemotePush>> ListPushesAsync(string name, long afterId, CancellationToken ct);

    /// <summary>
    /// An annotated tag on a commit of one of SilexGIS's repositories, by the service account. A name
    /// already there is a conflict, whatever commit it is on; a commit that is not there is not found.
    /// </summary>
    Task CreateTagAsync(string name, string tag, string commit, string message, CancellationToken ct);

    /// <summary>The commit a tag is on, or null when the repository has no tag of that name.</summary>
    Task<string?> TagCommitAsync(string name, string tag, CancellationToken ct);
}

/// <summary>Whether the server answered, and the version it gave.</summary>
public sealed record GitServerInfo(bool Reachable, string? Version);

/// <summary>An account on the server: its number, its name, its address, whether it may sign in, and whether it administers the server.</summary>
public sealed record GitRemoteUser(long Id, string Username, string Email, bool SignInAllowed, bool Administrator);

/// <summary>
/// A token on the server. <see cref="Secret"/> is set only in the answer that made it; the server
/// keeps no end date and no time of last use.
/// </summary>
public sealed record GitRemoteToken(long Id, string Name, string LastEight, IReadOnlyList<string> Scopes, string? Secret);

/// <summary>A repository on the server, whoever owns it.</summary>
public sealed record GitRemoteRepository(
    long Id, string Owner, string Name, bool Private, bool Archived, bool Fork, bool Empty, long SizeBytes, string? Description = null)
{
    /// <summary>The number its description carries (<see cref="GitRepositoryGeneration"/>), or null.</summary>
    public long? Generation => GitRepositoryGeneration.Read(Description);
}

/// <summary>
/// A branch's rule as the server holds it: the accounts on its push list besides the service account,
/// by number; whether the service account itself is on it; and names on the list that are no account
/// the server lists any more.
/// </summary>
public sealed record GitBranchRule(
    string Branch, IReadOnlyList<long> Pushers, bool ServiceAccountListed, bool PushRestricted, IReadOnlyList<string> UnknownPushers);

/// <summary>One update of a ref as the server recorded it: the account that pushed, the ref and the commit it was left at.</summary>
public sealed record GitRemotePush(long Id, long? UserId, string Ref, string? Head, DateTimeOffset At);

/// <summary>What went wrong with a call to the git server.</summary>
public enum GitServerFailure
{
    /// <summary>The server did not answer, or not in time.</summary>
    Unreachable,

    /// <summary>The server refused the credential SilexGIS used.</summary>
    Unauthorized,

    /// <summary>What was named is not there.</summary>
    NotFound,

    /// <summary>A name is taken: an account's, a token's or a repository's.</summary>
    Conflict,

    /// <summary>Anything else the server refused, with its status.</summary>
    Refused,
}

/// <summary>A call to the git server that failed; never carries what the server said.</summary>
public sealed class GitServerException(GitServerFailure failure, int? status = null)
    : Exception($"The git server call failed: {failure}{(status is null ? string.Empty : $" ({status})")}.")
{
    public GitServerFailure Failure { get; } = failure;

    public int? Status { get; } = status;
}
