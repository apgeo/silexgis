// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Shouldly;

namespace SilexGis.Api.Tests.Support;

/// <summary>How a request or a git process signs in to the git server.</summary>
internal sealed record GitCredential(string User, string Secret, bool IsToken)
{
    public AuthenticationHeaderValue Header => IsToken
        ? new AuthenticationHeaderValue("token", Secret)
        : new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{User}:{Secret}")));

    /// <summary>The header git sends: a token goes as the password of any user name.</summary>
    public string GitHeader =>
        "Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{User}:{Secret}"));
}

/// <summary>An answer of the git server: its status and its body, for the test to judge.</summary>
internal sealed record GitAnswer(HttpStatusCode Status, string Body)
{
    public bool Succeeded => (int)Status is >= 200 and < 300;

    public override string ToString() => $"{(int)Status} {Body[..Math.Min(Body.Length, 200)]}";
}

/// <summary>
/// A small world on the real git server, made the way the installation would make it: an
/// organisation of its own owned by the service account, one private repository in it with a
/// commit on <c>main</c> (protected, pushed only by the service account) and on an unprotected
/// <c>work-walk</c>, a reader and a writer of it, and the tokens SilexGIS would give each — a
/// reader's read and write token, a writer's write token. Every name carries a prefix of its
/// own, so classes sharing the container never meet.
/// </summary>
/// <remarks>
/// The two ordinary accounts are given a password here because the server will not make an
/// account without one; the installation's are random and known to nobody. A test that uses one
/// shows that even the strongest credential an account could have is refused.
/// </remarks>
internal sealed class GitServerScene
{
    private readonly GitServerContainerFixture git;

    private GitServerScene(GitServerContainerFixture git, string id)
    {
        this.git = git;
        Organization = id + "-org";
        Repository = id + "-repo";
        Reader = id + "-reader";
        Writer = id + "-writer";
    }

    public string Organization { get; }

    public string Repository { get; }

    public string Reader { get; }

    public string Writer { get; }

    public GitCredential Service { get; private set; } = null!;

    public GitCredential ServiceToken { get; private set; } = null!;

    public GitCredential ReaderPassword { get; private set; } = null!;

    public GitCredential WriterPassword { get; private set; } = null!;

    public GitCredential ReaderReadToken { get; private set; } = null!;

    public GitCredential ReaderWriteToken { get; private set; } = null!;

    public GitCredential WriterWriteToken { get; private set; } = null!;

    /// <summary>The commit on both branches.</summary>
    public string Head { get; private set; } = string.Empty;

    public string RepositoryPath => $"/api/v1/repos/{Organization}/{Repository}";

    public string CloneUrl => new Uri(git.BaseAddress, $"{Organization}/{Repository}.git").ToString();

    public static async Task<GitServerScene> CreateAsync(GitServerContainerFixture git, string prefix, CancellationToken ct)
    {
        var scene = new GitServerScene(git, prefix + "-" + Guid.NewGuid().ToString("N")[..6]);
        await scene.BuildAsync(ct);
        return scene;
    }

    private async Task BuildAsync(CancellationToken ct)
    {
        Service = new GitCredential(GitServerContainerFixture.ServiceUser, git.ServicePassword, IsToken: false);
        await ExpectAsync(HttpMethod.Post, "/api/v1/orgs", Service, new { username = Organization, visibility = "private" }, ct);
        ReaderPassword = await AccountAsync(Reader, ct);
        WriterPassword = await AccountAsync(Writer, ct);
        ServiceToken = await TokenAsync(GitServerContainerFixture.ServiceUser, Organization, "write:repository", ct);
        ReaderReadToken = await TokenAsync(Reader, "read", "read:repository", ct);
        ReaderWriteToken = await TokenAsync(Reader, "write", "write:repository", ct);
        WriterWriteToken = await TokenAsync(Writer, "write", "write:repository", ct);

        await ExpectAsync(HttpMethod.Post, $"/api/v1/orgs/{Organization}/repos", Service,
            new { name = Repository, @private = true, default_branch = "main", auto_init = false }, ct);
        await ExpectAsync(HttpMethod.Put, $"{RepositoryPath}/collaborators/{Reader}", ServiceToken, new { permission = "read" }, ct);
        await ExpectAsync(HttpMethod.Put, $"{RepositoryPath}/collaborators/{Writer}", ServiceToken, new { permission = "write" }, ct);

        var source = TestGitRepository.Create(TestScratch.Root);
        Head = source.Commit(("cave.th", "survey invented\nendsurvey\n"));
        Push(source, ServiceToken, "main", "main:refs/heads/work-walk").ExitCode.ShouldBe(0);
        await ExpectAsync(HttpMethod.Post, $"{RepositoryPath}/branch_protections", ServiceToken, new
        {
            rule_name = "main",
            enable_push = true,
            enable_push_whitelist = true,
            push_whitelist_usernames = new[] { GitServerContainerFixture.ServiceUser },
        }, ct);
    }

    private async Task<GitCredential> AccountAsync(string name, CancellationToken ct)
    {
        var password = "Invented-" + Convert.ToHexString(Guid.NewGuid().ToByteArray());
        await ExpectAsync(HttpMethod.Post, "/api/v1/admin/users", Service, new
        {
            username = name,
            email = name + "@users.git.invalid",
            password,
            must_change_password = false,
            visibility = "private",
        }, ct);
        return new GitCredential(name, password, IsToken: false);
    }

    private async Task<GitCredential> TokenAsync(string user, string name, string scope, CancellationToken ct)
    {
        var made = await ExpectAsync(HttpMethod.Post, $"/api/v1/users/{user}/tokens", Service, new { name, scopes = new[] { scope } }, ct);
        return new GitCredential(user, JsonNode.Parse(made.Body)!["sha1"]!.GetValue<string>(), IsToken: true);
    }

    /// <summary>A request to the git server; never follows a redirect, which is an answer of its own.</summary>
    public async Task<GitAnswer> SendAsync(HttpMethod method, string path, GitCredential? signedInAs, object? body, CancellationToken ct,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        using var client = git.Client(asService: false);
        using var request = new HttpRequestMessage(method, new Uri(path.TrimStart('/'), UriKind.Relative));
        if (signedInAs is not null)
        {
            request.Headers.Authorization = signedInAs.Header;
        }

        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await client.SendAsync(request, ct);
        return new GitAnswer(response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    public async Task<GitAnswer> ExpectAsync(HttpMethod method, string path, GitCredential signedInAs, object? body, CancellationToken ct)
    {
        var answer = await SendAsync(method, path, signedInAs, body, ct);
        answer.Succeeded.ShouldBeTrue($"{method} {path}: {answer}");
        return answer;
    }

    /// <summary>Pushes refs of a local repository to this scene's repository.</summary>
    public GitRun Push(TestGitRepository source, GitCredential signedInAs, params string[] refspecs) =>
        Run(source.Path, signedInAs, ["push", CloneUrl, .. refspecs]);

    /// <summary>Runs git with the credential in its configuration, never on its command line.</summary>
    public static GitRun Run(string directory, GitCredential? signedInAs, IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        if (signedInAs is not null)
        {
            info.Environment["GIT_CONFIG_COUNT"] = "1";
            info.Environment["GIT_CONFIG_KEY_0"] = "http.extraHeader";
            info.Environment["GIT_CONFIG_VALUE_0"] = signedInAs.GitHeader;
        }

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return new GitRun(process.ExitCode, output.Result + error);
    }
}

/// <summary>What a git process ended with and said.</summary>
internal sealed record GitRun(int ExitCode, string Said);
