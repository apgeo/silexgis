// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Security.Cryptography;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// <see cref="IGitServer"/> over dictionaries, behaving as the pinned Forgejo was seen to behave:
/// names compared without case; a taken name a conflict; a name the server keeps for its own pages
/// refused; a branch rule that may name a branch not there yet, and that drops from its push list any
/// account without write access at the moment it is set; the service account on no push list unless
/// named; an account that owns a repository not deleted. Each failure can be switched on.
/// </summary>
/// <remarks>
/// A stand-in is only worth what its comparison with the real server shows: the same script of
/// calls is run against both and the outcomes compared.
/// </remarks>
internal sealed class FakeGitServer : IGitServer
{
    public const string Version = "15.0.14+gitea-1.22.0";
    public const string Organization = "silexgis";
    public const string ServiceUser = "silexgis-service";

    // The calls that only read.
    private static readonly HashSet<string> Reads =
    [
        nameof(InfoAsync), nameof(ListUsersAsync), nameof(ListTokensAsync), nameof(ListAllRepositoriesAsync), nameof(RepositoryAsync),
        nameof(ListCollaboratorsAsync), nameof(BranchRuleAsync), nameof(ListPushesAsync), nameof(TagCommitAsync),
    ];

    private readonly object gate = new();
    private readonly Dictionary<long, GitRemoteUser> users = [];
    private readonly Dictionary<long, List<GitRemoteToken>> tokens = [];
    private readonly Dictionary<string, GitRemoteRepository> repositories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<long, GitCollaboration>> collaborators = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Repository, string Branch), List<long>> rules = [];
    private readonly Dictionary<string, List<GitRemotePush>> pushes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Repository, string Tag), GitTag> tags = [];
    private long nextId = 1;

    public FakeGitServer()
    {
        ServiceUserId = Add(new GitRemoteUser(0, ServiceUser, ServiceUser + "@users.git.invalid", true, true));
    }

    /// <summary>The service account's number.</summary>
    public long ServiceUserId { get; }

    /// <summary>Every call fails as the server not answering; <see cref="InfoAsync"/> says it is unreachable.</summary>
    public bool Down { get; set; }

    /// <summary>Every call fails as a refused credential.</summary>
    public bool Unauthorized { get; set; }

    /// <summary>Every call fails in a way that is no answer of a git server: a defect, not a failure to wait out.</summary>
    public bool Broken { get; set; }

    /// <summary>The calls made, by name, in order.</summary>
    public ConcurrentQueue<string> Calls { get; } = new();

    /// <summary>Calls, by name, that fail as the server refusing them, each time they are made, until taken out.</summary>
    public ConcurrentDictionary<string, GitServerFailure> Failing { get; } = new();

    /// <summary>What else happens right after a call, by name, before its caller goes on; done once.</summary>
    public ConcurrentDictionary<string, Func<Task>> Meanwhile { get; } = new();

    /// <summary>Every push list set, in order: the repository, the branch and the accounts named.</summary>
    public ConcurrentQueue<(string Repository, string Branch, long[] Pushers)> RulesSet { get; } = new();

    /// <summary>The calls made, by name, that change something on the server.</summary>
    public IReadOnlyList<string> Changes => [.. Calls.Where(c => !Reads.Contains(c))];

    /// <summary>A collaborator given by hand on any repository, named owner/name.</summary>
    public void AddCollaborator(string key, long userId, GitCollaboration level)
    {
        lock (gate)
        {
            collaborators[key][userId] = level;
        }
    }

    /// <summary>The collaborators of any repository, named owner/name.</summary>
    public IReadOnlyDictionary<long, GitCollaboration> CollaboratorsOf(string key)
    {
        lock (gate)
        {
            return new Dictionary<long, GitCollaboration>(collaborators[key]);
        }
    }

    /// <summary>A repository's size, as the server would count it after pushes.</summary>
    public void Resize(string owner, string name, long bytes)
    {
        lock (gate)
        {
            repositories[owner + "/" + name] = repositories[owner + "/" + name] with { SizeBytes = bytes };
        }
    }

    /// <summary>A repository or an account made on the server by somebody other than SilexGIS.</summary>
    public GitRemoteRepository AddForeignRepository(string owner, string name, bool fork = false)
    {
        lock (gate)
        {
            var repository = new GitRemoteRepository(nextId++, owner, name, Private: false, Archived: false, Fork: fork, Empty: true, SizeBytes: 0);
            repositories[owner + "/" + name] = repository;
            collaborators[owner + "/" + name] = [];
            return repository;
        }
    }

    /// <summary>A push as the server would record it.</summary>
    public void RecordPush(string repository, long? userId, string reference, string head)
    {
        lock (gate)
        {
            var list = pushes.TryGetValue(repository, out var found) ? found : pushes[repository] = [];
            list.Add(new GitRemotePush(nextId++, userId, reference, head, DateTimeOffset.UtcNow));
        }
    }

    public Task<GitServerInfo> InfoAsync(CancellationToken ct)
    {
        Calls.Enqueue(nameof(InfoAsync));
        return Task.FromResult(Down ? new GitServerInfo(false, null) : new GitServerInfo(true, Version));
    }

    public Task EnsureOrganizationAsync(CancellationToken ct) => Run(nameof(EnsureOrganizationAsync), () => true);

    public Task<IReadOnlyList<GitRemoteUser>> ListUsersAsync(CancellationToken ct) =>
        Run<IReadOnlyList<GitRemoteUser>>(nameof(ListUsersAsync), () => [.. users.Values.OrderBy(u => u.Id)]);

    public Task<GitRemoteUser> CreateUserAsync(string username, string email, string password, CancellationToken ct) =>
        Run(nameof(CreateUserAsync), () =>
        {
            if (!GitAccountRules.NameFitsPattern(username.ToLowerInvariant()) || GitAccountRules.ReservedNames.Contains(username.ToLowerInvariant()))
            {
                throw new GitServerException(GitServerFailure.Refused, 422);
            }

            if (users.Values.Any(u => string.Equals(u.Username, username, StringComparison.OrdinalIgnoreCase)))
            {
                throw new GitServerException(GitServerFailure.Conflict, 422);
            }

            var id = Add(new GitRemoteUser(0, username, email, true, false));
            return users[id];
        });

    public Task RenameUserAsync(long userId, string username, CancellationToken ct) => Run(nameof(RenameUserAsync), () =>
    {
        var user = User(userId);
        if (users.Values.Any(u => u.Id != userId && string.Equals(u.Username, username, StringComparison.OrdinalIgnoreCase)))
        {
            throw new GitServerException(GitServerFailure.Conflict, 422);
        }

        users[userId] = user with { Username = username };
        return true;
    });

    public Task SetSignInAllowedAsync(long userId, bool allowed, CancellationToken ct) => Run(nameof(SetSignInAllowedAsync), () =>
    {
        users[userId] = User(userId) with { SignInAllowed = allowed };
        return true;
    });

    public Task DeleteUserAsync(long userId, CancellationToken ct) => Run(nameof(DeleteUserAsync), () =>
    {
        var user = User(userId);
        if (repositories.Values.Any(r => string.Equals(r.Owner, user.Username, StringComparison.OrdinalIgnoreCase)))
        {
            throw new GitServerException(GitServerFailure.Refused, 422);
        }

        users.Remove(userId);
        tokens.Remove(userId);
        foreach (var list in collaborators.Values)
        {
            list.Remove(userId);
        }

        return true;
    });

    public Task<GitRemoteToken> CreateTokenAsync(long userId, string name, GitTokenAccess access, CancellationToken ct) =>
        Run(nameof(CreateTokenAsync), () =>
        {
            User(userId);
            var list = tokens.TryGetValue(userId, out var found) ? found : tokens[userId] = [];
            if (list.Any(t => t.Name == name))
            {
                throw new GitServerException(GitServerFailure.Conflict, 400);
            }

            var secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(20));
            var scope = access == GitTokenAccess.Write ? "write:repository" : "read:repository";
            var token = new GitRemoteToken(nextId++, name, secret[^8..], [scope], secret);
            list.Add(token with { Secret = null });
            return token;
        });

    public Task<IReadOnlyList<GitRemoteToken>> ListTokensAsync(long userId, CancellationToken ct) =>
        Run<IReadOnlyList<GitRemoteToken>>(nameof(ListTokensAsync), () =>
        {
            User(userId);
            return [.. tokens.GetValueOrDefault(userId) ?? []];
        });

    public Task DeleteTokenAsync(long userId, long tokenId, CancellationToken ct) => Run(nameof(DeleteTokenAsync), () =>
    {
        User(userId);
        if (tokens.GetValueOrDefault(userId)?.RemoveAll(t => t.Id == tokenId) is not > 0)
        {
            throw new GitServerException(GitServerFailure.NotFound, 404);
        }

        return true;
    });

    public Task<IReadOnlyList<GitRemoteRepository>> ListAllRepositoriesAsync(CancellationToken ct) =>
        Run<IReadOnlyList<GitRemoteRepository>>(nameof(ListAllRepositoriesAsync), () => [.. repositories.Values.OrderBy(r => r.Id)]);

    public Task<GitRemoteRepository> CreateRepositoryAsync(string name, string defaultBranch, CancellationToken ct) =>
        Run(nameof(CreateRepositoryAsync), () =>
        {
            if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase) || name.Contains('/'))
            {
                throw new GitServerException(GitServerFailure.Refused, 422);
            }

            var key = Organization + "/" + name;
            if (repositories.ContainsKey(key))
            {
                throw new GitServerException(GitServerFailure.Conflict, 409);
            }

            // The real server answers an empty description, not none.
            var repository = new GitRemoteRepository(
                nextId++, Organization, name, Private: true, Archived: false, Fork: false, Empty: true, SizeBytes: 0, Description: string.Empty);
            repositories[key] = repository;
            collaborators[key] = [];
            return repository;
        });

    public Task<GitRemoteRepository> RepositoryAsync(string name, CancellationToken ct) =>
        Run(nameof(RepositoryAsync), () => repositories[Own(name)]);

    public Task SetGenerationAsync(string name, long generation, CancellationToken ct) => Run(nameof(SetGenerationAsync), () =>
    {
        var key = Own(name);
        repositories[key] = repositories[key] with { Description = GitRepositoryGeneration.Describe(generation) };
        return true;
    });

    /// <summary>
    /// A repository's description as it is on the server — what a git volume restored from another
    /// moment than the database carries, or what somebody wrote there by hand.
    /// </summary>
    public void Describe(string name, string? description)
    {
        lock (gate)
        {
            var key = Organization + "/" + name;
            repositories[key] = repositories[key] with { Description = description };
        }
    }

    /// <summary>The number a repository of the organisation carries on the server, or null.</summary>
    public long? GenerationOf(string name)
    {
        lock (gate)
        {
            return repositories[Organization + "/" + name].Generation;
        }
    }

    public Task SetArchivedAsync(string name, bool archived, CancellationToken ct) => Run(nameof(SetArchivedAsync), () =>
    {
        var key = Own(name);
        repositories[key] = repositories[key] with { Archived = archived };
        return true;
    });

    public Task DeleteRepositoryAsync(string name, CancellationToken ct) => Run(nameof(DeleteRepositoryAsync), () =>
    {
        var key = Own(name);
        repositories.Remove(key);
        collaborators.Remove(key);
        foreach (var rule in rules.Keys.Where(k => string.Equals(k.Repository, key, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            rules.Remove(rule);
        }

        return true;
    });

    public Task CloseForeignRepositoryAsync(GitRemoteRepository repository, CancellationToken ct) =>
        Run(nameof(CloseForeignRepositoryAsync), () =>
        {
            var key = repository.Owner + "/" + repository.Name;
            if (!repositories.TryGetValue(key, out var found))
            {
                throw new GitServerException(GitServerFailure.NotFound, 404);
            }

            repositories[key] = found with { Private = true };
            collaborators[key] = [];
            return true;
        });

    public Task<IReadOnlyDictionary<long, GitCollaboration>> ListCollaboratorsAsync(string name, CancellationToken ct) =>
        Run<IReadOnlyDictionary<long, GitCollaboration>>(nameof(ListCollaboratorsAsync), () => new Dictionary<long, GitCollaboration>(collaborators[Own(name)]));

    public Task SetCollaboratorAsync(string name, long userId, GitCollaboration level, CancellationToken ct) =>
        Run(nameof(SetCollaboratorAsync), () =>
        {
            User(userId);
            if (level is not (GitCollaboration.Read or GitCollaboration.Write))
            {
                throw new GitServerException(GitServerFailure.Refused, 422);
            }

            collaborators[Own(name)][userId] = level;
            return true;
        });

    public Task RemoveCollaboratorAsync(string name, long userId, CancellationToken ct) => Run(nameof(RemoveCollaboratorAsync), () =>
    {
        collaborators[Own(name)].Remove(userId);
        return true;
    });

    public Task<GitBranchRule?> BranchRuleAsync(string name, string branch, CancellationToken ct) => Run(nameof(BranchRuleAsync), () =>
    {
        var key = Own(name);
        return rules.TryGetValue((key, branch), out var listed)
            ? new GitBranchRule(branch, [.. listed.Where(id => id != ServiceUserId)], listed.Contains(ServiceUserId), true, [])
            : null;
    });

    public Task SetBranchRuleAsync(string name, string branch, IReadOnlyList<long> pushers, CancellationToken ct) =>
        Run(nameof(SetBranchRuleAsync), () =>
        {
            var key = Own(name);
            var writers = collaborators[key];
            RulesSet.Enqueue((name, branch, [.. pushers]));

            // The server keeps on a push list only accounts that may write at that moment; the
            // service account owns the organisation and may always write, but is listed only when named.
            rules[(key, branch)] =
            [
                ServiceUserId,
                .. pushers.Where(id => id != ServiceUserId && writers.GetValueOrDefault(id) >= GitCollaboration.Write).Distinct(),
            ];
            return true;
        });

    public Task RemoveBranchRuleAsync(string name, string branch, CancellationToken ct) => Run(nameof(RemoveBranchRuleAsync), () =>
    {
        if (!rules.Remove((Own(name), branch)))
        {
            throw new GitServerException(GitServerFailure.NotFound, 404);
        }

        return true;
    });

    public Task<IReadOnlyList<GitRemotePush>> ListPushesAsync(string name, long afterId, CancellationToken ct) =>
        Run<IReadOnlyList<GitRemotePush>>(nameof(ListPushesAsync), () =>
        {
            Own(name);
            return [.. (pushes.GetValueOrDefault(name) ?? []).Where(p => p.Id > afterId).OrderBy(p => p.Id)];
        });

    public Task CreateTagAsync(string name, string tag, string commit, string message, CancellationToken ct) =>
        Run(nameof(CreateTagAsync), () =>
        {
            Own(name);
            if (MissingCommits.Contains(commit))
            {
                throw new GitServerException(GitServerFailure.NotFound, 404);
            }

            if (!tags.TryAdd((name, tag), new GitTag(tag, commit, message)))
            {
                throw new GitServerException(GitServerFailure.Conflict, 409);
            }

            return true;
        });

    public Task<string?> TagCommitAsync(string name, string tag, CancellationToken ct) =>
        Run(nameof(TagCommitAsync), () =>
        {
            Own(name);
            return tags.TryGetValue((name, tag), out var found) ? found.Commit : null;
        });

    /// <summary>The tags of a repository, whoever made them.</summary>
    public IReadOnlyList<GitTag> TagsOf(string name)
    {
        lock (gate)
        {
            return [.. tags.Where(t => t.Key.Repository == name).Select(t => t.Value)];
        }
    }

    /// <summary>A tag somebody pushed.</summary>
    public void PushTag(string name, string tag, string commit)
    {
        lock (gate)
        {
            tags[(name, tag)] = new GitTag(tag, commit, string.Empty);
        }
    }

    /// <summary>Commits the server does not have.</summary>
    public HashSet<string> MissingCommits { get; } = [];

    private long Add(GitRemoteUser user)
    {
        lock (gate)
        {
            var id = nextId++;
            users[id] = user with { Id = id };
            return id;
        }
    }

    private GitRemoteUser User(long userId) =>
        users.TryGetValue(userId, out var user) ? user : throw new GitServerException(GitServerFailure.NotFound, 404);

    private string Own(string name)
    {
        var key = Organization + "/" + name;
        return repositories.ContainsKey(key) ? key : throw new GitServerException(GitServerFailure.NotFound, 404);
    }

    private Task Run(string call, Func<bool> body) => Run<bool>(call, body);

    private Task<T> Run<T>(string call, Func<T> body)
    {
        Calls.Enqueue(call);
        if (Broken)
        {
            return Task.FromException<T>(new InvalidOperationException("The stand-in is broken on purpose."));
        }

        if (Down)
        {
            return Task.FromException<T>(new GitServerException(GitServerFailure.Unreachable));
        }

        if (Unauthorized)
        {
            return Task.FromException<T>(new GitServerException(GitServerFailure.Unauthorized, 401));
        }

        if (Failing.TryGetValue(call, out var failure))
        {
            return Task.FromException<T>(new GitServerException(failure, 422));
        }

        T result;
        lock (gate)
        {
            try
            {
                result = body();
            }
            catch (GitServerException e)
            {
                return Task.FromException<T>(e);
            }
        }

        return Meanwhile.TryRemove(call, out var act) ? AfterAsync(act, result) : Task.FromResult(result);
    }

    private static async Task<T> AfterAsync<T>(Func<Task> act, T result)
    {
        await act();
        return result;
    }
}

/// <summary>A tag on the stand-in server: its name, its commit and what it says.</summary>
internal sealed record GitTag(string Name, string Commit, string Message);
