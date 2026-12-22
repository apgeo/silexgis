// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.GitAccess;

namespace SilexGis.Infrastructure.GitServer;

// The repositories, their collaborators, their branches' rules and their pushes. Not wired yet:
// nothing reaches these while the git server's routes answer that it is not enabled.
public sealed partial class ForgejoGitServer
{
    public async Task<IReadOnlyList<GitRemoteRepository>> ListAllRepositoriesAsync(CancellationToken ct)
    {
        // As the administrator: the search then answers every repository on the server, other
        // accounts' private ones included — which is what an inventory has to see.
        var found = new List<RepositoryAnswer>();
        for (var page = 1; ; page++)
        {
            var answer = await GetAsync<RepositorySearchAnswer>($"repos/search?limit={PageSize}&page={page}", Credential.Password, ct);
            var batch = answer.Data ?? [];
            found.AddRange(batch);
            if (batch.Count < PageSize)
            {
                break;
            }

            if (page >= MaxPages)
            {
                throw new GitServerException(GitServerFailure.Refused);
            }
        }

        return [.. found.Select(r => r.ToRemote())];
    }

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

    // A call that is not there yet.
    private static NotSupportedException NotYet() => new("This call to the git server is not available in this build.");

    private sealed record RepositorySearchAnswer(List<RepositoryAnswer>? Data);

    private sealed record OwnerAnswer(string Login);

    private sealed record RepositoryAnswer(
        long Id, OwnerAnswer? Owner, string Name, bool Private, bool Archived, bool Fork, bool Empty, long Size)
    {
        // The server gives a repository's size in kibibytes.
        public GitRemoteRepository ToRemote() =>
            new(Id, Owner?.Login ?? string.Empty, Name, Private, Archived, Fork, Empty, Size * 1024);
    }
}
