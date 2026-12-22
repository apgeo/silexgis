// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Shouldly;
using SilexGis.Api.Tests.Support;

namespace SilexGis.Api.Tests;

/// <summary>
/// The closures the overlay sets on the installation's git server, each asked of the running server
/// by what it does rather than read from the setting that claims it: nobody signed out sees
/// anything, nobody signs themselves up or in from elsewhere, nothing runs a pushed workflow, the
/// server mirrors nothing and calls no address on a webhook, it listens for nothing but HTTP, and
/// a signed-in person finds no list of people, no keys and no password to change.
/// </summary>
/// <remarks>
/// The server holds survey sources with fixed points and sits on a network with the application.
/// Anything it shows without signing in, to an account that made itself or through a door its
/// settings were meant to close, is a cave's location told to somebody the installation never
/// asked about; anything it fetches or calls on request is a way into the network it sits in.
/// </remarks>
[Collection(GitServerContainerFixture.Collection)]
public sealed class GitServerHardeningTests(GitServerContainerFixture git)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static GitServerScene? shared;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<GitServerScene> SceneAsync()
    {
        await Gate.WaitAsync(Ct);
        try
        {
            return shared ??= await GitServerScene.CreateAsync(git, "hardening", Ct);
        }
        finally
        {
            Gate.Release();
        }
    }

    [Fact]
    public async Task Nobody_signed_out_sees_a_repository_a_page_or_the_programming_interface()
    {
        var scene = await SceneAsync();

        foreach (var page in new[] { "/explore/repos", "/explore/users", "/explore/organizations", $"/{scene.Organization}/{scene.Repository}", $"/{scene.Writer}" })
        {
            var answer = await scene.SendAsync(HttpMethod.Get, page, null, null, Ct);
            answer.Status.ShouldNotBe(HttpStatusCode.OK, $"{page} is shown to nobody in particular");
        }

        (await scene.SendAsync(HttpMethod.Get, "/explore/repos", null, null, Ct)).Status.ShouldBe(HttpStatusCode.SeeOther, "sent to sign in");
        (await scene.SendAsync(HttpMethod.Get, "/api/v1/repos/search?q=", null, null, Ct)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await scene.SendAsync(HttpMethod.Get, "/api/v1/users/search?q=", null, null, Ct)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await scene.SendAsync(HttpMethod.Get, scene.RepositoryPath, null, null, Ct)).Succeeded.ShouldBeFalse();
        (await scene.SendAsync(HttpMethod.Get, $"/{scene.Organization}/{scene.Repository}.git/info/refs?service=git-upload-pack", null, null, Ct))
            .Status.ShouldBe(HttpStatusCode.Unauthorized);
        foreach (var page in new[] { "/swagger.v1.json", "/api/swagger", "/metrics" })
        {
            (await scene.SendAsync(HttpMethod.Get, page, null, null, Ct)).Status.ShouldNotBe(HttpStatusCode.OK, page);
        }

        var clone = Path.Combine(TestScratch.Root, "anonymous-" + Guid.NewGuid().ToString("N")[..8]);
        GitServerScene.Run(TestScratch.Root, null, ["clone", "--quiet", scene.CloneUrl, clone]).ExitCode.ShouldNotBe(0, "cloned without signing in");
    }

    [Fact]
    public async Task Nobody_signs_up_and_nobody_signs_in_from_elsewhere()
    {
        var scene = await SceneAsync();
        var name = "signup-" + Guid.NewGuid().ToString("N")[..6];

        using var anonymous = git.Client(asService: false);
        var signUp = await PostAsync(anonymous, "/user/sign_up", new()
        {
            ["user_name"] = name,
            ["email"] = name + "@users.git.invalid",
            ["password"] = "Invented-password-1234",
            ["retype"] = "Invented-password-1234",
        });
        signUp.ShouldBe(HttpStatusCode.Forbidden);
        (await scene.SendAsync(HttpMethod.Get, $"/api/v1/users/{name}", scene.Service, null, Ct)).Status.ShouldBe(HttpStatusCode.NotFound);

        (await scene.SendAsync(HttpMethod.Get, "/user/login/openid", null, null, Ct)).Status.ShouldNotBe(HttpStatusCode.OK, "OpenID sign-in");
        (await scene.SendAsync(HttpMethod.Get, "/user/sign_up/openid", null, null, Ct)).Status.ShouldNotBe(HttpStatusCode.OK, "OpenID sign-up");
        (await scene.SendAsync(HttpMethod.Get, "/login/oauth/authorize?client_id=x&response_type=code", null, null, Ct))
            .Status.ShouldNotBe(HttpStatusCode.OK, "the server as a sign-in provider");
    }

    [Fact]
    public async Task A_request_carrying_a_proxy_sign_in_header_is_not_signed_in()
    {
        var scene = await SceneAsync();
        var asService = new Dictionary<string, string> { ["X-WEBAUTH-USER"] = GitServerContainerFixture.ServiceUser };

        (await scene.SendAsync(HttpMethod.Get, "/api/v1/user", null, null, Ct, asService)).Succeeded.ShouldBeFalse();
        (await scene.SendAsync(HttpMethod.Get, "/explore/repos", null, null, Ct, asService)).Status.ShouldBe(HttpStatusCode.SeeOther);
    }

    [Fact]
    public async Task A_pushed_workflow_starts_nothing_and_no_runner_can_register()
    {
        var scene = await SceneAsync();
        var source = TestGitRepository.Create(TestScratch.Root);
        source.Commit(
            ("cave.th", "survey invented\nendsurvey\n"),
            (".forgejo/workflows/run.yml", "on: [push]\njobs:\n  run:\n    runs-on: docker\n    steps:\n      - run: echo invented\n"),
            (".github/workflows/run.yml", "on: [push]\njobs:\n  run:\n    runs-on: ubuntu-latest\n    steps:\n      - run: echo invented\n"));
        scene.Push(source, scene.WriterWriteToken, "--force", "HEAD:refs/heads/work-workflow").ExitCode.ShouldBe(0);

        // Nothing a runner could connect to: the runners' own interface is not there at all.
        var register = await scene.SendAsync(HttpMethod.Post, "/api/actions/runner.v1.RunnerService/Register", null,
            new { name = "invented", token = "invented" }, Ct);
        register.Status.ShouldBe(HttpStatusCode.NotFound, $"the runners' interface answered: {register}");
        var tasks = await scene.SendAsync(HttpMethod.Get, $"{scene.RepositoryPath}/actions/tasks", scene.Service, null, Ct);
        tasks.Succeeded.ShouldBeFalse($"the repository has workflow runs to list: {tasks}");
    }

    [Fact]
    public async Task The_server_mirrors_nothing_and_migrates_nothing_for_anybody()
    {
        var scene = await SceneAsync();

        var push = await scene.SendAsync(HttpMethod.Post, $"{scene.RepositoryPath}/push_mirrors", scene.Service,
            new { remote_address = "https://git.invalid/invented/copy.git", interval = "8h" }, Ct);
        push.Succeeded.ShouldBeFalse($"a push mirror was set up: {push}");
        var pull = await scene.SendAsync(HttpMethod.Post, "/api/v1/repos/migrate", scene.Service, new
        {
            clone_addr = "https://git.invalid/invented/none.git",
            repo_name = "pulled",
            repo_owner = scene.Organization,
            mirror = true,
            @private = true,
        }, Ct);
        pull.Succeeded.ShouldBeFalse($"a pull mirror was set up: {pull}");
    }

    [Fact]
    public async Task A_webhook_to_an_address_on_the_server_s_own_network_is_never_called()
    {
        var scene = await SceneAsync();
        const int Port = 9911;
        var heard = $"/tmp/gitea/hook-{Guid.NewGuid():N}";

        // A listener inside the server's own container, which the server's process can certainly reach.
        (await git.ExecAsync(["sh", "-c", $"nohup nc -l -p {Port} > {heard} 2>/dev/null & echo $! > {heard}.pid"], Ct)).ExitCode.ShouldBe(0);
        try
        {
            await HookNeverCalledAsync(scene, Port, heard);
        }
        finally
        {
            // The listener goes with the row, so nothing it opened is counted as the server's own.
            await git.ExecAsync(["sh", "-c", $"kill $(cat {heard}.pid) 2>/dev/null; true"], Ct);
        }
    }

    private async Task HookNeverCalledAsync(GitServerScene scene, int port, string heard)
    {
        await Task.Delay(500, Ct);
        var control = $"/tmp/gitea/control-{Guid.NewGuid():N}";
        (await git.ExecAsync(["sh", "-c", $"nohup nc -l -p {port + 1} > {control} 2>/dev/null & sleep 0.5; curl -s -m 3 -d reached http://127.0.0.1:{port + 1}/; sleep 0.5; cat {control}"], Ct))
            .Stdout.ShouldContain("reached", Case.Sensitive, "the listener is reachable from where the server runs");

        var hookUrl = $"http://127.0.0.1:{port}/hook";
        await scene.ExpectAsync(HttpMethod.Post, $"{scene.RepositoryPath}/hooks", scene.Service, new
        {
            type = "forgejo",
            config = new { url = hookUrl, content_type = "json" },
            events = new[] { "push" },
            active = true,
        }, Ct);
        var source = TestGitRepository.Create(TestScratch.Root);
        source.Commit(("cave.th", "survey hooked\nendsurvey\n"));
        scene.Push(source, scene.WriterWriteToken, "--force", "HEAD:refs/heads/work-hook").ExitCode.ShouldBe(0);

        var refused = false;
        for (var waited = 0; waited < 60 && !refused; waited++)
        {
            await Task.Delay(500, Ct);
            var log = await git.LogAsync(Ct);
            refused = log.Contains("webhook can only call allowed HTTP servers", StringComparison.Ordinal)
                && log.Contains($"127.0.0.1:{port}", StringComparison.Ordinal);
        }

        refused.ShouldBeTrue("the server tried the webhook and said it may not call that address");
        var received = await git.ExecAsync(["sh", "-c", $"wc -c < {heard}"], Ct);
        int.Parse(received.Stdout.Trim(), CultureInfo.InvariantCulture).ShouldBe(0, "the webhook reached the listener");
    }

    [Fact]
    public async Task Nothing_listens_but_the_web_server()
    {
        var sockets = await git.ExecAsync(["cat", "/proc/net/tcp", "/proc/net/tcp6"], Ct);
        sockets.ExitCode.ShouldBe(0);
        var listening = sockets.Stdout.Split('\n')
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(f => f.Length > 3 && f[3] == "0A" && f[1].Contains(':', StringComparison.Ordinal))
            .Select(f => f[1])
            .ToList();
        var ports = listening.Select(a => int.Parse(a[(a.IndexOf(':', StringComparison.Ordinal) + 1)..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToList();

        ports.ShouldContain(3000);
        ports.ShouldNotContain(22, "an SSH listener");
        ports.ShouldNotContain(2222, "the image's own SSH listener");
        // Docker's own name server for a user-defined network listens on 127.0.0.11 inside the
        // container; it is Docker's and not the git server's.
        listening.Where(a => !a.EndsWith(":0BB8", StringComparison.Ordinal) && !a.StartsWith("0B00007F:", StringComparison.Ordinal))
            .ShouldBeEmpty("something else listens");
    }

    [Fact]
    public async Task A_signed_in_person_finds_no_list_of_people_no_keys_and_no_password_to_change()
    {
        var scene = await SceneAsync();
        using var session = await SignInAsync(scene.WriterPassword);

        (await GetAsync(session, "/explore/repos")).ShouldBe(HttpStatusCode.OK, "signed in");
        (await GetAsync(session, "/explore/users")).ShouldNotBe(HttpStatusCode.OK, "the list of the server's people");
        (await PostAsync(session, "/user/settings/keys", new()
        {
            ["type"] = "ssh",
            ["title"] = "invented",
            ["content"] = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl invented",
        })).ShouldBe(HttpStatusCode.NotFound, "a key added");
        (await PostAsync(session, "/user/settings/account", new()
        {
            ["old_password"] = scene.WriterPassword.Secret,
            ["password"] = "Another-invented-password-1",
            ["retype"] = "Another-invented-password-1",
        })).ShouldBe(HttpStatusCode.NotFound, "the password changed");
        (await PostAsync(session, "/user/settings/account/delete", new() { ["password"] = scene.WriterPassword.Secret }))
            .ShouldBe(HttpStatusCode.NotFound, "the account deleted by its holder");

        (await scene.SendAsync(HttpMethod.Get, "/api/v1/user", scene.WriterPassword, null, Ct)).Succeeded.ShouldBeTrue("the password is unchanged");
    }

    [Fact]
    public async Task Pictures_of_people_are_the_server_s_own_and_fetched_from_nowhere()
    {
        var scene = await SceneAsync();

        var account = await scene.SendAsync(HttpMethod.Get, $"/api/v1/users/{scene.Writer}", scene.Service, null, Ct);
        var avatar = new Uri(JsonNode.Parse(account.Body)!["avatar_url"]!.GetValue<string>());
        avatar.Host.ShouldBe("localhost", "the picture is served by the server itself, at its own address");
        avatar.AbsolutePath.ShouldStartWith("/avatars/");
    }

    private async Task<HttpClient> SignInAsync(GitCredential account)
    {
        var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, CookieContainer = new CookieContainer() })
        {
            BaseAddress = git.BaseAddress,
        };
        (await GetAsync(client, "/user/login")).ShouldBe(HttpStatusCode.OK);
        var signedIn = await PostAsync(client, "/user/login", new() { ["user_name"] = account.User, ["password"] = account.Secret });
        signedIn.ShouldBe(HttpStatusCode.SeeOther, "signed in to the pages");
        return client;
    }

    private static async Task<HttpStatusCode> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path.TrimStart('/'), UriKind.Relative), Ct);
        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> PostAsync(HttpClient client, string path, Dictionary<string, string> fields)
    {
        using var content = new FormUrlEncodedContent(fields);
        using var response = await client.PostAsync(new Uri(path.TrimStart('/'), UriKind.Relative), content, Ct);
        return response.StatusCode;
    }
}
