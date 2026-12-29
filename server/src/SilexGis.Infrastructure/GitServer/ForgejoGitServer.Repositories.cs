// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Text.Json;
using SilexGis.Domain.GitAccess;

namespace SilexGis.Infrastructure.GitServer;

// The repositories, their collaborators, their branches' rules and their pushes. Making, deleting
// and closing a repository need the service account's password — a repository-scope token is refused
// there; the routine calls about one repository go with the service account's own token.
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

    public async Task<GitRemoteRepository> CreateRepositoryAsync(string name, string defaultBranch, CancellationToken ct)
    {
        // Empty and private; the overlay keeps every unit but the code switched off. A taken name is
        // 409, a name the server will not take 422 — a refusal.
        var made = await SendAsync<RepositoryAnswer>(
            HttpMethod.Post,
            $"orgs/{Segment(Options.Organization)}/repos",
            new { name, @private = true, default_branch = defaultBranch, auto_init = false },
            Credential.Password,
            ct);
        return made.ToRemote();
    }

    public async Task SetArchivedAsync(string name, bool archived, CancellationToken ct)
    {
        using var _ = await SendAsync(HttpMethod.Patch, Own(name), new { archived }, Credential.ServiceToken, ct);
    }

    public async Task<GitRemoteRepository> RepositoryAsync(string name, CancellationToken ct) =>
        (await GetAsync<RepositoryAnswer>(Own(name), Credential.ServiceToken, ct)).ToRemote();

    public async Task SetGenerationAsync(string name, long generation, CancellationToken ct)
    {
        using var _ = await SendAsync(
            HttpMethod.Patch, Own(name), new { description = GitRepositoryGeneration.Describe(generation) }, Credential.ServiceToken, ct);
    }

    public async Task DeleteRepositoryAsync(string name, CancellationToken ct)
    {
        using var _ = await SendAsync(HttpMethod.Delete, Own(name), null, Credential.Password, ct);
    }

    public async Task CloseForeignRepositoryAsync(GitRemoteRepository repository, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var path = $"repos/{Segment(repository.Owner)}/{Segment(repository.Name)}";
        using (await SendAsync(HttpMethod.Patch, path, new { @private = true }, Credential.Password, ct))
        {
        }

        foreach (var collaborator in await PagesAsync<UserAnswer>($"{path}/collaborators", Credential.Password, ct))
        {
            using var _ = await SendAsync(
                HttpMethod.Delete, $"{path}/collaborators/{Segment(collaborator.Login)}", null, Credential.Password, ct);
        }
    }

    public async Task<IReadOnlyDictionary<long, GitCollaboration>> ListCollaboratorsAsync(string name, CancellationToken ct)
    {
        // The list carries no level; each collaborator's is asked on its own.
        var levels = new Dictionary<long, GitCollaboration>();
        foreach (var user in await PagesAsync<UserAnswer>($"{Own(name)}/collaborators", Credential.ServiceToken, ct))
        {
            var permission = await GetAsync<PermissionAnswer>(
                $"{Own(name)}/collaborators/{Segment(user.Login)}/permission", Credential.ServiceToken, ct);
            levels[user.Id] = LevelOf(permission.Permission);
        }

        return levels;
    }

    public async Task SetCollaboratorAsync(string name, long userId, GitCollaboration level, CancellationToken ct)
    {
        if (level is not (GitCollaboration.Read or GitCollaboration.Write))
        {
            // Administration is never given, and "none" is a removal.
            throw new GitServerException(GitServerFailure.Refused);
        }

        var user = await NameOfAsync(userId, ct);
        using var _ = await SendAsync(
            HttpMethod.Put,
            $"{Own(name)}/collaborators/{Segment(user)}",
            new { permission = level == GitCollaboration.Write ? "write" : "read" },
            Credential.ServiceToken,
            ct);
    }

    public async Task RemoveCollaboratorAsync(string name, long userId, CancellationToken ct)
    {
        var user = await NameOfAsync(userId, ct);
        using var _ = await SendAsync(HttpMethod.Delete, $"{Own(name)}/collaborators/{Segment(user)}", null, Credential.ServiceToken, ct);
    }

    public async Task<GitBranchRule?> BranchRuleAsync(string name, string branch, CancellationToken ct)
    {
        BranchProtectionAnswer rule;
        try
        {
            rule = await GetAsync<BranchProtectionAnswer>(RulePath(name, branch), Credential.ServiceToken, ct);
        }
        catch (GitServerException e) when (e.Failure == GitServerFailure.NotFound)
        {
            return null;
        }

        var users = await ListUsersAsync(ct);
        var byName = new Dictionary<string, GitRemoteUser>(StringComparer.OrdinalIgnoreCase);
        foreach (var user in users)
        {
            byName.TryAdd(user.Username, user);
        }

        var listed = rule.PushWhitelistUsernames ?? [];
        bool IsService(string n) => string.Equals(n, Options.ServiceUser, StringComparison.OrdinalIgnoreCase);
        var pushers = listed.Where(n => !IsService(n) && byName.ContainsKey(n)).Select(n => byName[n].Id).Distinct().Order().ToList();
        var unknown = listed.Where(n => !IsService(n) && !byName.ContainsKey(n)).ToList();
        return new GitBranchRule(branch, pushers, listed.Any(IsService), rule.EnablePush && rule.EnablePushWhitelist, unknown);
    }

    public async Task SetBranchRuleAsync(string name, string branch, IReadOnlyList<long> pushers, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pushers);
        var users = await ListUsersAsync(ct);
        var names = pushers
            .Distinct()
            .Select(id => users.FirstOrDefault(u => u.Id == id)?.Username
                ?? throw new GitServerException(GitServerFailure.NotFound, (int)HttpStatusCode.NotFound))
            .Where(n => !string.Equals(n, Options.ServiceUser, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // The service account is not let through by owning the organisation: unless it is on the
        // list its own pushes to the branch are refused. Force pushes and deletions stay refused to
        // everybody, the listed included — the server's default for a protected branch.
        var body = new
        {
            rule_name = branch,
            branch_name = branch,
            enable_push = true,
            enable_push_whitelist = true,
            push_whitelist_usernames = new[] { Options.ServiceUser }.Concat(names).ToArray(),
        };
        try
        {
            using var _ = await SendAsync(HttpMethod.Patch, RulePath(name, branch), body, Credential.ServiceToken, ct);
        }
        catch (GitServerException e) when (e.Failure == GitServerFailure.NotFound)
        {
            using var _ = await SendAsync(HttpMethod.Post, $"{Own(name)}/branch_protections", body, Credential.ServiceToken, ct);
        }
    }

    public async Task RemoveBranchRuleAsync(string name, string branch, CancellationToken ct)
    {
        using var _ = await SendAsync(HttpMethod.Delete, RulePath(name, branch), null, Credential.ServiceToken, ct);
    }

    public async Task<IReadOnlyList<GitRemotePush>> ListPushesAsync(string name, long afterId, CancellationToken ct)
    {
        // The feed is newest first and kept for good: pages are read until one reaches what was
        // already seen. Each push is two entries, one with its head and one without; the one with
        // the head is the push.
        var found = new List<GitRemotePush>();
        for (var page = 1; page <= MaxPages; page++)
        {
            var batch = await GetAsync<List<ActivityAnswer>>(
                $"{Own(name)}/activities/feeds?limit={PageSize}&page={page}", Credential.ServiceToken, ct);
            foreach (var entry in batch.Where(e => e.Id > afterId && e.OpType == "commit_repo"))
            {
                if (HeadOf(entry.Content) is { } head)
                {
                    found.Add(new GitRemotePush(entry.Id, entry.ActUserId, entry.RefName ?? string.Empty, head, entry.Created));
                }
            }

            if (batch.Count < PageSize || batch.Any(e => e.Id <= afterId))
            {
                return [.. found.OrderBy(p => p.Id)];
            }
        }

        throw new GitServerException(GitServerFailure.Refused);
    }

    public async Task CreateTagAsync(string name, string tag, string commit, string message, CancellationToken ct)
    {
        // With a message the server makes an annotated tag, by the account the token is of.
        using var _ = await SendAsync(
            HttpMethod.Post, $"{Own(name)}/tags", new { tag_name = tag, target = commit, message }, Credential.ServiceToken, ct);
    }

    public async Task<string?> TagCommitAsync(string name, string tag, CancellationToken ct)
    {
        try
        {
            var found = await GetAsync<TagAnswer>(
                $"{Own(name)}/tags/{string.Join('/', tag.Split('/').Select(Segment))}", Credential.ServiceToken, ct);
            return found.Commit?.Sha?.ToLowerInvariant();
        }
        catch (GitServerException e) when (e.Failure == GitServerFailure.NotFound)
        {
            return null;
        }
    }

    private string Own(string name) => $"repos/{Segment(Options.Organization)}/{Segment(name)}";

    // The rule is named after its branch, and a branch's name may hold a slash, which travels encoded.
    private string RulePath(string name, string branch) => $"{Own(name)}/branch_protections/{Segment(branch)}";

    private static GitCollaboration LevelOf(string? permission) => permission switch
    {
        "read" => GitCollaboration.Read,
        "write" => GitCollaboration.Write,
        "admin" or "owner" => GitCollaboration.Admin,
        _ => GitCollaboration.None,
    };

    // The head a push left, read from the entry's own record of it; nothing else of it — a commit's
    // author and message — is kept.
    private static string? HeadOf(string? content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(content);
            return document.RootElement.TryGetProperty("HeadCommit", out var head)
                && head.ValueKind == JsonValueKind.Object
                && head.TryGetProperty("Sha1", out var sha)
                && sha.GetString() is { Length: > 0 } value
                ? value.ToLower(CultureInfo.InvariantCulture)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record RepositorySearchAnswer(List<RepositoryAnswer>? Data);

    private sealed record OwnerAnswer(string Login);

    private sealed record TagAnswer(TagCommitAnswer? Commit);

    private sealed record TagCommitAnswer(string? Sha);

    private sealed record PermissionAnswer(string? Permission);

    private sealed record BranchProtectionAnswer(bool EnablePush, bool EnablePushWhitelist, List<string>? PushWhitelistUsernames);

    private sealed record ActivityAnswer(long Id, string? OpType, long? ActUserId, string? RefName, string? Content, DateTimeOffset Created);

    private sealed record RepositoryAnswer(
        long Id, OwnerAnswer? Owner, string Name, bool Private, bool Archived, bool Fork, bool Empty, long Size, string? Description)
    {
        // The server gives a repository's size in kibibytes.
        public GitRemoteRepository ToRemote() =>
            new(Id, Owner?.Login ?? string.Empty, Name, Private, Archived, Fork, Empty, Size * 1024, Description);
    }
}
