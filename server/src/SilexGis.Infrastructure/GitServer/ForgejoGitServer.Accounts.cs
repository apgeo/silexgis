// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using SilexGis.Domain.GitAccess;

namespace SilexGis.Infrastructure.GitServer;

// The accounts, their tokens, and the organisation. Everything here is the administration's, so it
// is asked with the service account's password: the server refuses a repository-scope token on
// every one of these routes.
public sealed partial class ForgejoGitServer
{
    public async Task EnsureOrganizationAsync(CancellationToken ct)
    {
        try
        {
            var found = await GetAsync<OrganizationAnswer>($"orgs/{Segment(Options.Organization)}", Credential.Password, ct);
            if (!string.Equals(found.Visibility, "private", StringComparison.OrdinalIgnoreCase))
            {
                using var _ = await SendAsync(
                    HttpMethod.Patch, $"orgs/{Segment(Options.Organization)}", new { visibility = "private" }, Credential.Password, ct);
            }
        }
        catch (GitServerException e) when (e.Failure == GitServerFailure.NotFound)
        {
            using var _ = await SendAsync(
                HttpMethod.Post, "orgs", new { username = Options.Organization, visibility = "private" }, Credential.Password, ct);
        }
    }

    public async Task<IReadOnlyList<GitRemoteUser>> ListUsersAsync(CancellationToken ct)
    {
        var users = await PagesAsync<UserAnswer>("admin/users", Credential.Password, ct);
        return [.. users.Select(u => u.ToRemote())];
    }

    public async Task<GitRemoteUser> CreateUserAsync(string username, string email, string password, CancellationToken ct)
    {
        var made = await SendAsync<UserAnswer>(
            HttpMethod.Post,
            "admin/users",
            new { username, email, password, must_change_password = false, visibility = "private" },
            Credential.Password,
            ct,
            // One status for a name taken and a name refused; only the first is a conflict.
            (status, words) => status == HttpStatusCode.UnprocessableEntity
                && (words.Contains("already exists", StringComparison.OrdinalIgnoreCase)
                    || words.Contains("already in use", StringComparison.OrdinalIgnoreCase)
                    || words.Contains("already taken", StringComparison.OrdinalIgnoreCase))
                ? GitServerFailure.Conflict
                : null);
        return made.ToRemote();
    }

    public async Task RenameUserAsync(long userId, string username, CancellationToken ct)
    {
        var name = await NameOfAsync(userId, ct);
        using var _ = await SendAsync(
            HttpMethod.Post,
            $"admin/users/{Segment(name)}/rename",
            new { new_username = username },
            Credential.Password,
            ct,
            (status, words) => status == HttpStatusCode.UnprocessableEntity
                && words.Contains("already", StringComparison.OrdinalIgnoreCase)
                ? GitServerFailure.Conflict
                : null);
    }

    public async Task SetSignInAllowedAsync(long userId, bool allowed, CancellationToken ct)
    {
        var name = await NameOfAsync(userId, ct);
        using var _ = await SendAsync(
            HttpMethod.Patch, $"admin/users/{Segment(name)}", new { prohibit_login = !allowed }, Credential.Password, ct);
    }

    public async Task DeleteUserAsync(long userId, CancellationToken ct)
    {
        var name = await NameOfAsync(userId, ct);

        // Never with purge: an account that still owns a repository is refused, and its repositories
        // are the reconciliation's to close, never the machine's to delete.
        using var _ = await SendAsync(HttpMethod.Delete, $"admin/users/{Segment(name)}", null, Credential.Password, ct);
    }

    public async Task<GitRemoteToken> CreateTokenAsync(long userId, string name, GitTokenAccess access, CancellationToken ct)
    {
        var owner = await NameOfAsync(userId, ct);
        var made = await SendAsync<TokenAnswer>(
            HttpMethod.Post,
            $"users/{Segment(owner)}/tokens",
            new { name, scopes = new[] { ScopeOf(access) } },
            Credential.Password,
            ct,
            (status, words) => status == HttpStatusCode.BadRequest
                && words.Contains("has been used", StringComparison.OrdinalIgnoreCase)
                ? GitServerFailure.Conflict
                : null);
        if (string.IsNullOrEmpty(made.Sha1))
        {
            throw new GitServerException(GitServerFailure.Refused, (int)HttpStatusCode.Created);
        }

        return made.ToRemote(made.Sha1);
    }

    public async Task<IReadOnlyList<GitRemoteToken>> ListTokensAsync(long userId, CancellationToken ct)
    {
        var owner = await NameOfAsync(userId, ct);
        var tokens = await PagesAsync<TokenAnswer>($"users/{Segment(owner)}/tokens", Credential.Password, ct);
        return [.. tokens.Select(t => t.ToRemote(secret: null))];
    }

    public async Task DeleteTokenAsync(long userId, long tokenId, CancellationToken ct)
    {
        var owner = await NameOfAsync(userId, ct);
        using var _ = await SendAsync(
            HttpMethod.Delete,
            $"users/{Segment(owner)}/tokens/{tokenId.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            null,
            Credential.Password,
            ct);
    }

    /// <summary>The scope a token of each access is given: exactly one, and of repositories only.</summary>
    internal static string ScopeOf(GitTokenAccess access) =>
        access == GitTokenAccess.Write ? "write:repository" : "read:repository";

    /// <summary>
    /// The account's name now, from its number: the server has no route that finds an account by
    /// number, so the list is read. Never from a row — a name is what is checked, not what is trusted.
    /// </summary>
    private async Task<string> NameOfAsync(long userId, CancellationToken ct)
    {
        var users = await ListUsersAsync(ct);
        return users.FirstOrDefault(u => u.Id == userId)?.Username
            ?? throw new GitServerException(GitServerFailure.NotFound, (int)HttpStatusCode.NotFound);
    }

    private sealed record OrganizationAnswer(long Id, string? Visibility);

    private sealed record UserAnswer(long Id, string Login, string? Email, bool ProhibitLogin, bool IsAdmin)
    {
        public GitRemoteUser ToRemote() => new(Id, Login, Email ?? string.Empty, !ProhibitLogin, IsAdmin);
    }

    private sealed record TokenAnswer(long Id, string Name, string? Sha1, string? TokenLastEight, List<string>? Scopes)
    {
        public GitRemoteToken ToRemote(string? secret) =>
            new(Id, Name, TokenLastEight ?? string.Empty, Scopes ?? [], secret);
    }
}
