// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.GitAccess;

namespace SilexGis.Infrastructure.GitServer;

// The accounts, their tokens, and the organisation. Not wired yet: nothing reaches these while the
// git server's routes answer that it is not enabled.
public sealed partial class ForgejoGitServer
{
    public Task EnsureOrganizationAsync(CancellationToken ct) => throw NotYet();

    public Task<IReadOnlyList<GitRemoteUser>> ListUsersAsync(CancellationToken ct) => throw NotYet();

    public Task<GitRemoteUser> CreateUserAsync(string username, string email, string password, CancellationToken ct) => throw NotYet();

    public Task RenameUserAsync(long userId, string username, CancellationToken ct) => throw NotYet();

    public Task SetSignInAllowedAsync(long userId, bool allowed, CancellationToken ct) => throw NotYet();

    public Task DeleteUserAsync(long userId, CancellationToken ct) => throw NotYet();

    public Task<GitRemoteToken> CreateTokenAsync(long userId, string name, GitTokenAccess access, CancellationToken ct) => throw NotYet();

    public Task<IReadOnlyList<GitRemoteToken>> ListTokensAsync(long userId, CancellationToken ct) => throw NotYet();

    public Task DeleteTokenAsync(long userId, long tokenId, CancellationToken ct) => throw NotYet();
}
