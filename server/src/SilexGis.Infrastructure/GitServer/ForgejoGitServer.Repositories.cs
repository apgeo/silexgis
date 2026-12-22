// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.GitAccess;

namespace SilexGis.Infrastructure.GitServer;

// The repositories, their collaborators, their branches' rules and their pushes. Not wired yet:
// nothing reaches these while the git server's routes answer that it is not enabled.
public sealed partial class ForgejoGitServer
{
    public Task<IReadOnlyList<GitRemoteRepository>> ListAllRepositoriesAsync(CancellationToken ct) => throw NotYet();

    public Task<GitRemoteRepository> CreateRepositoryAsync(string name, string defaultBranch, CancellationToken ct) => throw NotYet();

    public Task SetArchivedAsync(string name, bool archived, CancellationToken ct) => throw NotYet();

    public Task DeleteRepositoryAsync(string name, CancellationToken ct) => throw NotYet();

    public Task CloseForeignRepositoryAsync(GitRemoteRepository repository, CancellationToken ct) => throw NotYet();

    public Task<IReadOnlyDictionary<long, GitCollaboration>> ListCollaboratorsAsync(string name, CancellationToken ct) => throw NotYet();

    public Task SetCollaboratorAsync(string name, long userId, GitCollaboration level, CancellationToken ct) => throw NotYet();

    public Task RemoveCollaboratorAsync(string name, long userId, CancellationToken ct) => throw NotYet();

    public Task<GitBranchRule?> BranchRuleAsync(string name, string branch, CancellationToken ct) => throw NotYet();

    public Task SetBranchRuleAsync(string name, string branch, IReadOnlyList<long> pushers, CancellationToken ct) => throw NotYet();

    public Task RemoveBranchRuleAsync(string name, string branch, CancellationToken ct) => throw NotYet();

    public Task<IReadOnlyList<GitRemotePush>> ListPushesAsync(string name, long afterId, CancellationToken ct) => throw NotYet();
}
