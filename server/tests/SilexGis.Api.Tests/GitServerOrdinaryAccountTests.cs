// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Docker.DotNet.Models;
using DotNet.Testcontainers.Builders;
using Shouldly;
using SilexGis.Api.Tests.Support;

namespace SilexGis.Api.Tests;

/// <summary>
/// What an ordinary account can do on the installation's git server, asked of the running server
/// with the tokens the installation gives people — a reader's read token and write token, a
/// writer's write token — and, where the server's own limit is what holds, with the account's
/// password, the strongest credential it could ever have.
/// </summary>
/// <remarks>
/// Every right on the git server is computed from who may see the caves a repository holds, and
/// taken away again when that changes. A copy the account could make for itself — a fork, a
/// repository of its own, a migration — would keep the survey and its fixed points where that
/// computation never looks; so would an organisation of its own, a collaborator it added, or a
/// repository moved to it. The walk at the end asks every writing route the server describes, so a
/// route a later version adds turns this red at the image bump instead of opening a door nobody named.
/// </remarks>
[Collection(GitServerContainerFixture.Collection)]
public sealed partial class GitServerOrdinaryAccountTests(GitServerContainerFixture git)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static GitServerScene? shared;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<GitServerScene> SceneAsync()
    {
        await Gate.WaitAsync(Ct);
        try
        {
            return shared ??= await GitServerScene.CreateAsync(git, "ordinary", Ct);
        }
        finally
        {
            Gate.Release();
        }
    }

    [Fact]
    public async Task A_reader_cannot_fork_the_repository_with_a_read_token_or_a_write_token()
    {
        var scene = await SceneAsync();

        foreach (var token in new[] { scene.ReaderReadToken, scene.ReaderWriteToken, scene.WriterWriteToken })
        {
            var fork = await scene.SendAsync(HttpMethod.Post, $"{scene.RepositoryPath}/forks", token, new { }, Ct);
            fork.Succeeded.ShouldBeFalse($"a {token.User} token forked the repository: {fork}");
        }

        var fork2 = await scene.SendAsync(HttpMethod.Post, $"{scene.RepositoryPath}/forks", scene.ReaderPassword, new { }, Ct);
        fork2.Succeeded.ShouldBeFalse($"the reader forked the repository with its password: {fork2}");
        (await ForksOfAsync(scene)).ShouldBe(0, "a fork of the repository exists");
    }

    [Fact]
    public async Task An_ordinary_account_cannot_create_a_repository_even_with_its_password()
    {
        var scene = await SceneAsync();

        foreach (var credential in new[] { scene.WriterPassword, scene.WriterWriteToken })
        {
            var made = await scene.SendAsync(HttpMethod.Post, "/api/v1/user/repos", credential, new { name = "own", @private = true }, Ct);
            made.Succeeded.ShouldBeFalse($"the writer made a repository of its own: {made}");
        }

        (await scene.SendAsync(HttpMethod.Get, $"/api/v1/repos/{scene.Writer}/own", scene.Service, null, Ct)).Status
            .ShouldBe(HttpStatusCode.NotFound, "a repository of the writer's own exists");
    }

    [Fact]
    public async Task An_ordinary_account_cannot_create_an_organisation_even_with_its_password()
    {
        var scene = await SceneAsync();
        var name = scene.Writer + "-own";

        foreach (var credential in new[] { scene.WriterPassword, scene.WriterWriteToken })
        {
            var made = await scene.SendAsync(HttpMethod.Post, "/api/v1/orgs", credential, new { username = name, visibility = "private" }, Ct);
            made.Succeeded.ShouldBeFalse($"the writer made an organisation: {made}");
        }

        (await scene.SendAsync(HttpMethod.Get, $"/api/v1/orgs/{name}", scene.Service, null, Ct)).Status.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Nobody_migrates_a_repository_in_not_even_the_administrator()
    {
        var scene = await SceneAsync();

        foreach (var credential in new[] { scene.WriterPassword, scene.WriterWriteToken, scene.Service })
        {
            var migrated = await scene.SendAsync(HttpMethod.Post, "/api/v1/repos/migrate", credential, new
            {
                clone_addr = "https://git.invalid/invented/none.git",
                repo_name = "migrated",
                repo_owner = credential == scene.Service ? scene.Organization : scene.Writer,
                @private = true,
            }, Ct);
            migrated.Succeeded.ShouldBeFalse($"a migration by {credential.User} was accepted: {migrated}");
        }
    }

    /// <summary>
    /// The repository's description carries the number that tells a database older than the git data
    /// (a restore of two different moments); a writer who could change it could hide that.
    /// </summary>
    [Fact]
    public async Task A_writer_cannot_change_the_repositorys_description()
    {
        var scene = await SceneAsync();
        var before = JsonNode.Parse((await scene.SendAsync(HttpMethod.Get, scene.RepositoryPath, scene.ServiceToken, null, Ct)).Body)!["description"]?.GetValue<string>();

        foreach (var credential in new[] { scene.WriterPassword, scene.WriterWriteToken, scene.ReaderWriteToken })
        {
            var changed = await scene.SendAsync(HttpMethod.Patch, scene.RepositoryPath, credential, new { description = "silexgis-generation:999999" }, Ct);
            changed.Succeeded.ShouldBeFalse($"an ordinary account changed the description: {changed}");
        }

        JsonNode.Parse((await scene.SendAsync(HttpMethod.Get, scene.RepositoryPath, scene.ServiceToken, null, Ct)).Body)!["description"]?.GetValue<string>()
            .ShouldBe(before);
    }

    [Fact]
    public async Task A_writer_cannot_transfer_the_repository_or_add_a_collaborator_to_it()
    {
        var scene = await SceneAsync();

        foreach (var credential in new[] { scene.WriterPassword, scene.WriterWriteToken })
        {
            var moved = await scene.SendAsync(HttpMethod.Post, $"{scene.RepositoryPath}/transfer", credential, new { new_owner = scene.Writer }, Ct);
            moved.Succeeded.ShouldBeFalse($"the writer moved the repository: {moved}");
            var added = await scene.SendAsync(HttpMethod.Put, $"{scene.RepositoryPath}/collaborators/{scene.Reader}", credential,
                new { permission = "write" }, Ct);
            added.Succeeded.ShouldBeFalse($"the writer made the reader a writer: {added}");
        }

        var reader = await scene.SendAsync(HttpMethod.Get, $"{scene.RepositoryPath}/collaborators/{scene.Reader}/permission", scene.ServiceToken, null, Ct);
        JsonNode.Parse(reader.Body)!["permission"]!.GetValue<string>().ShouldBe("read");
        (await scene.SendAsync(HttpMethod.Get, scene.RepositoryPath, scene.Service, null, Ct)).Succeeded.ShouldBeTrue("the repository stays where it was");
    }

    [Fact]
    public async Task A_repository_token_changes_nothing_of_its_own_account_and_makes_no_token()
    {
        var scene = await SceneAsync();

        foreach (var token in new[] { scene.ReaderWriteToken, scene.WriterWriteToken })
        {
            (await scene.SendAsync(HttpMethod.Patch, "/api/v1/user/settings", token, new { full_name = "Invented Name" }, Ct))
                .Succeeded.ShouldBeFalse("a repository token changed its account's settings");
            (await scene.SendAsync(HttpMethod.Post, "/api/v1/user/emails", token, new { emails = new[] { "other@users.git.invalid" } }, Ct))
                .Succeeded.ShouldBeFalse("a repository token added an address");
            (await scene.SendAsync(HttpMethod.Post, $"/api/v1/users/{token.User}/tokens", token, new { name = "self", scopes = new[] { "all" } }, Ct))
                .Succeeded.ShouldBeFalse("a repository token made a token");
            (await scene.SendAsync(HttpMethod.Post, "/api/v1/user/applications/oauth2", token,
                new { name = "app", redirect_uris = new[] { "https://app.invalid/" } }, Ct))
                .Succeeded.ShouldBeFalse("a repository token registered an application");
            (await scene.SendAsync(HttpMethod.Post, "/api/v1/user/keys", token, new { key = "ssh-ed25519 AAAA invented", title = "k" }, Ct))
                .Succeeded.ShouldBeFalse("a repository token added a key");
        }

        var account = await scene.SendAsync(HttpMethod.Get, $"/api/v1/users/{scene.Writer}", scene.Service, null, Ct);
        JsonNode.Parse(account.Body)!["full_name"]!.GetValue<string>().ShouldBeEmpty();
        JsonNode.Parse(account.Body)!["visibility"]!.GetValue<string>().ShouldBe("private");
    }

    [Fact]
    public async Task A_reader_cannot_write_a_file_or_push_with_a_write_token()
    {
        var scene = await SceneAsync();

        var written = await scene.SendAsync(HttpMethod.Post, $"{scene.RepositoryPath}/contents/other.th", scene.ReaderWriteToken, new
        {
            branch = "main",
            new_branch = "reader-branch",
            message = "invented",
            content = Convert.ToBase64String("survey other\nendsurvey\n"u8.ToArray()),
        }, Ct);
        written.Succeeded.ShouldBeFalse($"a reader wrote a file: {written}");

        var clone = Path.Combine(TestScratch.Root, "ordinary-" + Guid.NewGuid().ToString("N")[..8]);
        GitServerScene.Run(TestScratch.Root, scene.ReaderWriteToken, ["clone", "--quiet", scene.CloneUrl, clone]).ExitCode.ShouldBe(0, "a reader clones");
        var pushed = GitServerScene.Run(clone, scene.ReaderWriteToken, ["push", scene.CloneUrl, "HEAD:refs/heads/reader-branch"]);
        pushed.ExitCode.ShouldNotBe(0, "a reader's write token pushed a branch");
    }

    /// <summary>
    /// Every route with a writing method that the server's own description lists, called as each of
    /// the three. Each answers a refusal or is on the list below, with the reason it is harmless.
    /// </summary>
    [Fact]
    public async Task Every_writing_route_the_server_describes_is_refused_or_named_with_its_reason()
    {
        var scene = await SceneAsync();
        var routes = await WritingRoutesAsync();
        routes.Count.ShouldBeGreaterThan(200, "the server's description lists its writing routes");

        var open = new List<string>();
        var refused = 0;
        foreach (var (identity, token) in new[]
        {
            (Identity.ReaderRead, scene.ReaderReadToken),
            (Identity.ReaderWrite, scene.ReaderWriteToken),
            (Identity.WriterWrite, scene.WriterWriteToken),
        })
        {
            foreach (var route in routes)
            {
                var method = new HttpMethod(route.Method);
                var answer = await scene.SendAsync(method, Fill(route.Path, scene, token.User), token, method == HttpMethod.Delete ? null : new { }, Ct);
                if (answer.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
                {
                    refused++;
                    continue;
                }

                if (!Named(identity).ContainsKey($"{route.Method} {route.Path}"))
                {
                    open.Add($"{identity}: {route.Method} {route.Path} answered {answer}");
                }
            }
        }

        open.ShouldBeEmpty("routes neither refused nor named:\n" + string.Join('\n', open));
        refused.ShouldBeGreaterThan(routes.Count * 2, "the walk reached the server's refusals");
        (await ForksOfAsync(scene)).ShouldBe(0, "the walk made a fork");
    }

    private enum Identity
    {
        ReaderRead,
        ReaderWrite,
        WriterWrite,
    }

    // Routes that render text and write nothing; any signed-in token may call them.
    private static readonly Dictionary<string, string> AnyToken = new()
    {
        ["POST /markdown"] = "renders text it is sent and stores nothing",
        ["POST /markdown/raw"] = "renders text it is sent and stores nothing",
        ["POST /markup"] = "renders text it is sent and stores nothing",
    };

    // A reader holding a write token: what it reaches is its own account's watch of the repository.
    private static readonly Dictionary<string, string> ReaderWrite = new(AnyToken)
    {
        ["PUT /repos/{owner}/{repo}/subscription"] = "watching: writes only the account's own notification setting, and no mail is sent",
        ["DELETE /repos/{owner}/{repo}/subscription"] = "the same, undone",
        // The server reads the body before it decides; with a full body a reader is refused, as
        // A_reader_cannot_write_a_file_or_push_with_a_write_token and the migration row show.
        ["POST /repos/migrate"] = "answers that the body is incomplete; with a full one migrations are refused to everybody",
        ["POST /repos/{owner}/{repo}/contents"] = "answers that the body is incomplete; with a full one a reader is refused",
        ["PUT /repos/{owner}/{repo}/contents/{filepath}"] = "answers that the body is incomplete; with a full one a reader is refused",
        ["DELETE /repos/{owner}/{repo}/contents/{filepath}"] = "answers that the body is incomplete; with a full one a reader is refused",
    };

    // A writer holding a write token: each is what the same writer can already do by pushing a ref
    // that is not protected. The installation reads no tag, status or note, and none of them
    // reaches a protected branch: the rule refuses a commit, a rename and a deletion there.
    private static readonly Dictionary<string, string> WriterWrite = new(ReaderWrite)
    {
        ["POST /repos/{owner}/{repo}/branches"] = "a branch that is not protected, as a push makes one",
        ["PATCH /repos/{owner}/{repo}/branches/{branch}"] = "renaming a branch that is not protected; the default branch only by the repository's administrator",
        ["DELETE /repos/{owner}/{repo}/branches/{branch}"] = "deleting a branch that is not protected, as a push deletes one",
        ["POST /repos/{owner}/{repo}/contents"] = "a commit onto a branch that is not protected, as a push makes one",
        ["PUT /repos/{owner}/{repo}/contents/{filepath}"] = "a commit onto a branch that is not protected, as a push makes one",
        ["DELETE /repos/{owner}/{repo}/contents/{filepath}"] = "a commit onto a branch that is not protected, as a push makes one",
        ["POST /repos/{owner}/{repo}/diffpatch"] = "a commit onto a branch that is not protected, as a push makes one",
        ["POST /repos/{owner}/{repo}/tags"] = "a tag, as a push makes one; nothing the installation reads",
        ["DELETE /repos/{owner}/{repo}/tags/{tag}"] = "a tag removed, as a push removes one",
        ["POST /repos/{owner}/{repo}/statuses/{sha}"] = "a commit status; nothing the installation reads",
        ["DELETE /repos/{owner}/{repo}/git/notes/{sha}"] = "fails on the server and removes nothing; a note is pushed as any ref is",
        ["POST /repos/{owner}/{repo}/mirror-sync"] = "answers that mirrors are switched off",
        ["POST /repos/{owner}/{repo}/sync_fork"] = "answers that the repository is not a fork; none can be made",
        ["POST /repos/{owner}/{repo}/sync_fork/{branch}"] = "answers that the repository is not a fork; none can be made",
    };

    private static Dictionary<string, string> Named(Identity identity) => identity switch
    {
        Identity.ReaderRead => AnyToken,
        Identity.ReaderWrite => ReaderWrite,
        _ => WriterWrite,
    };

    private static string Fill(string path, GitServerScene scene, string me) =>
        "/api/v1" + Placeholder().Replace(path, m => m.Groups[1].Value switch
        {
            "owner" or "org" => scene.Organization,
            "repo" => scene.Repository,
            "username" or "user" => me,
            "collaborator" => me == scene.Writer ? scene.Reader : scene.Writer,
            "branch" or "name" or "head" => "work-walk",
            "sha" => scene.Head,
            "ref" or "base" => "main",
            "basehead" => "main...work-walk",
            "filepath" or "path" => "cave.th",
            "tag" => "v1",
            "email" => "nobody@users.git.invalid",
            "archive" => "main.zip",
            "rule_name" => "main",
            _ => "1",
        });

    [GeneratedRegex(@"\{([^}]+)\}")]
    private static partial Regex Placeholder();

    private async Task<int> ForksOfAsync(GitServerScene scene)
    {
        var all = await scene.SendAsync(HttpMethod.Get, $"/api/v1/repos/search?q={scene.Repository}&limit=50", scene.Service, null, Ct);
        return JsonNode.Parse(all.Body)!["data"]!.AsArray().Count(r => r!["fork"]!.GetValue<bool>()
            || r["name"]!.GetValue<string>() == scene.Repository && r["owner"]!["login"]!.GetValue<string>() != scene.Organization);
    }

    private sealed record Route(string Method, string Path);

    /// <summary>
    /// The writing routes of the server's own description. The installation's server does not
    /// publish it, so a second container of the same image, with nothing on it, is started only
    /// to read it, and removed with its volumes.
    /// </summary>
    private async Task<IReadOnlyList<Route>> WritingRoutesAsync()
    {
        var builder = new ContainerBuilder(git.Image)
            .WithEnvironment("FORGEJO__security__INSTALL_LOCK", "true")
            .WithEnvironment("FORGEJO__api__ENABLE_SWAGGER", "true")
            .WithEnvironment("FORGEJO__server__OFFLINE_MODE", "true")
            .WithPortBinding(3000, assignRandomHostPort: true)
            .WithCreateParameterModifier(create =>
            {
                create.HostConfig ??= new HostConfig();
                create.HostConfig.PortBindings = new Dictionary<string, IList<PortBinding>>
                {
                    ["3000/tcp"] = [new PortBinding { HostIP = "127.0.0.1", HostPort = string.Empty }],
                };
                create.HostConfig.CapDrop = ["ALL"];
                create.HostConfig.SecurityOpt = ["no-new-privileges:true"];
            })
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(3000).ForPath("/api/healthz")));
        var runLabel = Environment.GetEnvironmentVariable("SILEXGIS_TEST_CONTAINER_LABEL");
        if (!string.IsNullOrEmpty(runLabel))
        {
            builder = builder.WithLabel("silexgis.test-run", runLabel);
        }

        await using var described = builder.Build();
        await described.StartAsync(Ct);
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{described.GetMappedPublicPort(3000)}/") };
        var description = JsonNode.Parse(await client.GetStringAsync(new Uri("swagger.v1.json", UriKind.Relative), Ct))!;
        description["basePath"]!.GetValue<string>().ShouldBe("/api/v1");

        var routes = new List<Route>();
        foreach (var (path, operations) in description["paths"]!.AsObject())
        {
            foreach (var (method, _) in operations!.AsObject())
            {
                if (method is "post" or "put" or "patch" or "delete")
                {
                    routes.Add(new Route(method.ToUpperInvariant(), path));
                }
            }
        }

        // The repository's own deletion and transfer last, so every other route meets the repository.
        return [.. routes.OrderBy(r => r.Path == "/repos/{owner}/{repo}" && r.Method == "DELETE")
            .ThenBy(r => r.Path.EndsWith("/transfer", StringComparison.Ordinal))
            .ThenBy(r => r.Path, StringComparer.Ordinal)];
    }
}
