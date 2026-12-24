// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using SilexGis.Domain.GitAccess;

namespace SilexGis.Api.Features.GitAccess;

/// <summary>What the caller has on the installation's git server, and what they may do there.</summary>
/// <param name="Enabled">Whether this installation has a git server at all; when not, nothing else here is meaningful.</param>
/// <param name="Reachable">Whether the git server answered when it was last asked.</param>
/// <param name="PublicUrl">Where people reach the git server: the base of every clone address.</param>
/// <param name="ProposedUsername">A name proposed from the caller's display name; empty when none could be made.</param>
/// <param name="Account">The caller's account there; null while they have none.</param>
/// <param name="Repositories">The repositories they would be let read, the level they would be given, and the branches they may push directly.</param>
public sealed record GitAccessDto(
    bool Enabled,
    bool Reachable,
    string? PublicUrl,
    string ProposedUsername,
    GitAccountDto? Account,
    IReadOnlyList<GitRepositoryAccessDto> Repositories);

/// <summary>A person's account on the git server.</summary>
/// <param name="Suspended">
/// The SilexGIS account is locked for a time: the git server refuses it meanwhile, and lets it in
/// again by itself, with the same tokens, when the lock ends.
/// </param>
public sealed record GitAccountDto(string Username, GitAccountState State, bool Suspended, DateTimeOffset CreatedAt);

/// <summary>A repository the caller would be let read, at the level they would be given.</summary>
/// <param name="PushableBranches">The branches they may push directly; empty for most people.</param>
public sealed record GitRepositoryAccessDto(
    string Name, string CloneUrl, GitCollaboration Access, IReadOnlyList<string> PushableBranches);

/// <summary>A token the caller made on the git server. The token itself is in the creation answer and nowhere else.</summary>
/// <param name="LastEight">Its last eight characters, so its holder can tell which one a device holds.</param>
public sealed record GitTokenDto(
    Guid Id, string Name, GitTokenAccess Access, string LastEight, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

/// <summary>The creation answer: the one time the token is ever shown.</summary>
public sealed record GitTokenCreatedDto(GitTokenDto Token, string Secret);

/// <summary>The caller's tokens, newest first, with the lifetimes a new one may have on this installation.</summary>
public sealed record GitTokenListDto(IReadOnlyList<int> OfferedDays, int DefaultDays, IReadOnlyList<GitTokenDto> Tokens);

/// <summary>Asks for an account on the git server under a name the caller chose.</summary>
public sealed record GitAccountCreateRequest(string Username);

public sealed class GitAccountCreateRequestValidator : AbstractValidator<GitAccountCreateRequest>
{
    public GitAccountCreateRequestValidator()
    {
        RuleFor(x => x.Username).NotEmpty().MaximumLength(GitAccountRules.UsernameMaxLength);
    }
}

/// <summary>Asks for a token: its label, read or write, and how many days it lasts — the installation's default when omitted.</summary>
public sealed record GitTokenCreateRequest(string Name, GitTokenAccess Access, int? ExpiresInDays);

public sealed class GitTokenCreateRequestValidator : AbstractValidator<GitTokenCreateRequest>
{
    public GitTokenCreateRequestValidator()
    {
        RuleFor(x => x.Name).Must(GitTokenRules.LabelValid)
            .WithMessage("Give the token a name of up to 100 characters, so you can tell it apart later.");
        RuleFor(x => x.Access).IsInEnum();
    }
}

/// <summary>A typed confirmation: the repository's name, written out.</summary>
public sealed record GitServerConfirmRequest(string Confirm);

public sealed class GitServerConfirmRequestValidator : AbstractValidator<GitServerConfirmRequest>
{
    public GitServerConfirmRequestValidator()
    {
        RuleFor(x => x.Confirm).NotEmpty().MaximumLength(200);
    }
}

/// <summary>The git server as a full administrator sees it.</summary>
/// <param name="InUseByOthers">The git server held accounts or repositories SilexGIS did not make when it was first found, and was not taken.</param>
/// <param name="VersionTested">Whether its version is one this release was tested with.</param>
/// <param name="Stale">The last good reconciliation is older than three of its intervals.</param>
/// <param name="LastSyncError">Why the last reconciliation failed, as a stable code.</param>
/// <param name="UnknownAccounts">Names of accounts on the git server SilexGIS did not make.</param>
/// <param name="UnownedRepositories">Repositories on the git server SilexGIS did not make, as owner/name.</param>
/// <param name="TokensRemovedWithoutRow">Tokens the last reconciliation deleted because no row named them.</param>
/// <param name="QuotaBytes">The most the git server as a whole may hold.</param>
public sealed record GitServerAdminDto(
    bool Enabled,
    bool Reachable,
    bool InUseByOthers,
    string? Version,
    bool VersionTested,
    string? PublicUrl,
    DateTimeOffset? LastSyncAt,
    DateTimeOffset? LastSyncOkAt,
    bool Stale,
    string? LastSyncError,
    int Accounts,
    IReadOnlyList<string> UnknownAccounts,
    IReadOnlyList<string> UnownedRepositories,
    int TokensRemovedWithoutRow,
    long? QuotaBytes,
    IReadOnlyList<GitServerRepositoryDto> Repositories);

/// <summary>
/// A hosted repository. Its links and caves are those the administrator may see; the rest are counted.
/// </summary>
/// <param name="OverFetchLimit">It is larger than one build may fetch.</param>
/// <param name="QueuedDraftBuilds">Builds of its drafts waiting to run; always 0 on an installation without drafts.</param>
/// <param name="HeldAt">
/// Since when it is held: the git server's data was found newer than the database's for it, so
/// access to it is only being taken away until a full administrator releases it. Null: not held.
/// </param>
public sealed record GitServerRepositoryDto(
    string Name,
    GitHostedRepositoryState State,
    int Collaborators,
    long? SizeBytes,
    bool OverFetchLimit,
    IReadOnlyList<GitServerLinkDto> Links,
    int HiddenLinks,
    IReadOnlyList<GitServerCaveDto> Caves,
    int HiddenCaves,
    int QueuedDraftBuilds,
    DateTimeOffset? HeldAt);

/// <summary>A link that builds a hosted repository.</summary>
public sealed record GitServerLinkDto(Guid ProjectId, string Name, Guid CaveId, string Branch, bool ProtectBranch);

/// <summary>A cave a hosted repository is held to.</summary>
/// <param name="Linked">A link of the repository covers it now; otherwise it is held for what the repository's history holds.</param>
/// <param name="Exists">The cave still exists.</param>
public sealed record GitServerCaveDto(Guid CaveId, string Name, bool Linked, bool Exists);
