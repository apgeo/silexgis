// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Api.Tests;

/// <summary>
/// What may be pushed to the installation's git server is bounded on the server: a writer with a
/// git client has no other limit, and a full data volume would stop every repository on it.
/// </summary>
/// <remarks>
/// The server counts a push against the repository's owner — the organisation — and not against the
/// person who pushed, so with one organisation the figure bounds the server as a whole. The bound is
/// soft: the push that crosses it is taken, the next one is refused, the application's own account
/// included, and deleting a branch still works so that space can be made again. The overlay's
/// figure is far too large to reach in a test, so the rows that push give one organisation of their
/// own a small limit through the server's own quota groups, which the same switch governs.
/// </remarks>
[Collection(GitServerContainerFixture.Collection)]
public sealed class GitServerQuotaTests(GitServerContainerFixture git)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_server_is_given_the_quota_the_application_says_it_has()
    {
        var configuration = await git.ExecAsync(["cat", GitServerContainerFixture.ConfigurationFile], Ct);
        configuration.ExitCode.ShouldBe(0);
        var sections = Sections(configuration.Stdout);

        sections["quota"]["ENABLED"].ShouldBe("true");
        long.Parse(sections["quota.default"]["TOTAL"], System.Globalization.CultureInfo.InvariantCulture)
            .ShouldBe(new GitServerOptions().MaxServerBytes, "the overlay's default and the application's must be one figure");
    }

    [Fact]
    public async Task A_push_past_the_quota_is_refused_after_the_one_that_crosses_it_whoever_pushes()
    {
        var scene = await GitServerScene.CreateAsync(git, "quota", Ct);
        var limit = "quota-" + Guid.NewGuid().ToString("N")[..6];
        await scene.ExpectAsync(HttpMethod.Post, "/api/v1/admin/quota/rules", scene.Service,
            new { name = limit, limit = 200_000, subjects = new[] { "size:repos:all" } }, Ct);
        await scene.ExpectAsync(HttpMethod.Post, "/api/v1/admin/quota/groups", scene.Service, new { name = limit, rules = new[] { new { name = limit } } }, Ct);
        await scene.ExpectAsync(HttpMethod.Put, $"/api/v1/admin/quota/groups/{limit}/users/{scene.Organization}", scene.Service, null, Ct);

        var source = TestGitRepository.Create(TestScratch.Root);
        var bulk = Path.Combine(source.Path, "bulk.bin");
        await File.WriteAllBytesAsync(bulk, System.Security.Cryptography.RandomNumberGenerator.GetBytes(300_000), Ct);
        source.Commit(("cave.th", "survey bulk\nendsurvey\n"));
        var crossing = scene.Push(source, scene.WriterWriteToken, "HEAD:refs/heads/work-bulk");
        crossing.ExitCode.ShouldBe(0, "the push that crosses the quota is taken; git said: " + crossing.Said);

        // The server sizes a repository after a push, in the background.
        var over = false;
        for (var waited = 0; waited < 120 && !over; waited++)
        {
            await Task.Delay(250, Ct);
            var check = await scene.SendAsync(HttpMethod.Get, $"/api/v1/orgs/{scene.Organization}/quota/check?subject=size:repos:all", scene.Service, null, Ct);
            over = check.Body.Trim() == "false";
        }

        over.ShouldBeTrue("the organisation is over its quota");
        var mine = await scene.SendAsync(HttpMethod.Get, $"/api/v1/admin/users/{scene.Writer}/quota", scene.Service, null, Ct);
        JsonNode.Parse(mine.Body)!["used"]!["size"]!["repos"]!["private"]!.GetValue<long>().ShouldBe(0, "the pusher's own usage is not what counts");

        source.Commit(("cave.th", "survey bulk again\nendsurvey\n"));
        var writer = scene.Push(source, scene.WriterWriteToken, "HEAD:refs/heads/work-bulk");
        writer.ExitCode.ShouldNotBe(0, "a push past the quota was taken");
        writer.Said.ShouldContain("Quota exceeded");
        var service = scene.Push(source, scene.ServiceToken, "HEAD:refs/heads/work-service");
        service.ExitCode.ShouldNotBe(0, "the application's own push past the quota was taken");
        service.Said.ShouldContain("Quota exceeded");

        scene.Push(source, scene.WriterWriteToken, ":refs/heads/work-bulk").ExitCode.ShouldBe(0, "a branch can still be deleted to make room");
    }

    private static Dictionary<string, Dictionary<string, string>> Sections(string ini)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var current = sections[string.Empty] = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in ini.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                current = sections[line[1..^1]] = new Dictionary<string, string>(StringComparer.Ordinal);
            }
            else if (line.Contains('=', StringComparison.Ordinal) && !line.StartsWith(';') && !line.StartsWith('#'))
            {
                var at = line.IndexOf('=', StringComparison.Ordinal);
                current[line[..at].Trim()] = line[(at + 1)..].Trim();
            }
        }

        return sections;
    }
}
