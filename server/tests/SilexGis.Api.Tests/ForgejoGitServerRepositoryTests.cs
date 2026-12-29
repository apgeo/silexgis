// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net.Http.Json;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Api.Tests;

/// <summary>
/// The repositories half of the application's client, against a running git server: a repository
/// somebody else made closed without being deleted (the installation's server makes every repository
/// private already; the closure says so again and takes the collaborators away), and the pushes read
/// once each with their head.
/// </summary>
/// <remarks>Every account and repository is invented.</remarks>
[Collection(GitServerContainerFixture.Collection)]
public sealed class ForgejoGitServerRepositoryTests(GitServerContainerFixture git)
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task A_repository_somebody_else_made_is_made_private_and_loses_its_collaborators_and_is_kept()
    {
        var server = git.Server();
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var owner = await server.CreateUserAsync($"maker-{suffix}", $"maker-{suffix}@example.invalid", "Invented-" + Guid.NewGuid().ToString("N"), None);
        var guest = await server.CreateUserAsync($"guest-{suffix}", $"guest-{suffix}@example.invalid", "Invented-" + Guid.NewGuid().ToString("N"), None);
        using var service = git.Client(asService: true);
        (await service.PostAsJsonAsync(new Uri($"api/v1/admin/users/{owner.Username}/repos", UriKind.Relative),
            new { name = "their-survey", @private = false })).IsSuccessStatusCode.ShouldBeTrue();
        (await service.PutAsJsonAsync(new Uri($"api/v1/repos/{owner.Username}/their-survey/collaborators/{guest.Username}", UriKind.Relative),
            new { permission = "write" })).IsSuccessStatusCode.ShouldBeTrue();
        var theirs = (await server.ListAllRepositoriesAsync(None)).Single(r => r.Owner == owner.Username);
        (await service.GetFromJsonAsync<System.Text.Json.JsonElement>(
            new Uri($"api/v1/repos/{owner.Username}/their-survey/collaborators", UriKind.Relative))).GetArrayLength().ShouldBe(1, "the fixture: a collaborator");

        await server.CloseForeignRepositoryAsync(theirs, None);

        var after = (await server.ListAllRepositoriesAsync(None)).Single(r => r.Id == theirs.Id);
        after.Private.ShouldBeTrue();
        var collaborators = await service.GetFromJsonAsync<System.Text.Json.JsonElement>(
            new Uri($"api/v1/repos/{owner.Username}/their-survey/collaborators", UriKind.Relative));
        collaborators.GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Each_push_is_read_once_with_its_head_and_only_those_after_the_last_one_read()
    {
        var server = git.Server();
        var suffix = Guid.NewGuid().ToString("N")[..6];
        await server.EnsureOrganizationAsync(None);
        var writer = await server.CreateUserAsync($"pusher-{suffix}", $"pusher-{suffix}@users.git.invalid", "Invented-" + Guid.NewGuid().ToString("N"), None);
        var name = $"pushed-{suffix}";
        await server.CreateRepositoryAsync(name, "main", None);
        await server.SetCollaboratorAsync(name, writer.Id, GitCollaboration.Write, None);
        var token = await server.CreateTokenAsync(writer.Id, $"push-{suffix}", GitTokenAccess.Write, None);
        var root = Path.Combine(TestScratch.Root, $"silexgis-test-pushes-{suffix}");
        var local = TestGitRepository.Create(root);
        var address = new UriBuilder(git.BaseAddress) { UserName = writer.Username, Password = token.Secret, Path = $"{GitServerContainerFixture.Organization}/{name}.git" }.Uri.AbsoluteUri;
        try
        {
            var first = local.Commit(("a.th", "encoding utf-8\n"));
            local.Git("push", "--quiet", address, "HEAD:main");
            var pushes = await WaitForPushesAsync(server, name, 0, 1);
            pushes.ShouldHaveSingleItem().Head.ShouldBe(first);
            pushes[0].UserId.ShouldBe(writer.Id);

            var second = local.Commit(("b.th", "encoding utf-8\n"));
            local.Git("push", "--quiet", address, "HEAD:main");
            var later = await WaitForPushesAsync(server, name, pushes[0].Id, 1);
            later.ShouldHaveSingleItem().Head.ShouldBe(second);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            await server.DeleteRepositoryAsync(name, None);
        }
    }

    /// <summary>
    /// A tag under a name with slashes, on the commit asked for, read back by that name; a name already
    /// there is a conflict on whatever commit, and a push of the branch and a clone's fetch bring it along.
    /// </summary>
    [Fact]
    public async Task A_tag_is_put_on_the_commit_asked_for_once_and_whoever_clones_gets_it()
    {
        var server = git.Server();
        var suffix = Guid.NewGuid().ToString("N")[..6];
        await server.EnsureOrganizationAsync(None);
        var writer = await server.CreateUserAsync($"tagger-{suffix}", $"tagger-{suffix}@users.git.invalid", "Invented-" + Guid.NewGuid().ToString("N"), None);
        var name = $"tagged-{suffix}";
        await server.CreateRepositoryAsync(name, "main", None);
        await server.SetCollaboratorAsync(name, writer.Id, GitCollaboration.Write, None);
        var token = await server.CreateTokenAsync(writer.Id, $"push-{suffix}", GitTokenAccess.Write, None);
        var root = Path.Combine(TestScratch.Root, $"silexgis-test-tags-{suffix}");
        var local = TestGitRepository.Create(root);
        var address = new UriBuilder(git.BaseAddress) { UserName = writer.Username, Password = token.Secret, Path = $"{GitServerContainerFixture.Organization}/{name}.git" }.Uri.AbsoluteUri;
        const string tag = "silexgis/live/0123abcd/00001";
        try
        {
            var first = local.Commit(("a.th", "encoding utf-8\n"));
            var second = local.Commit(("b.th", "encoding utf-8\n"));
            local.Git("push", "--quiet", address, "HEAD:main");
            (await server.TagCommitAsync(name, tag, None)).ShouldBeNull();

            await server.CreateTagAsync(name, tag, first, "Published by SilexGIS\n\nrelease: 1\n", None);

            (await server.TagCommitAsync(name, tag, None)).ShouldBe(first);
            (await Should.ThrowAsync<GitServerException>(() => server.CreateTagAsync(name, tag, second, "again", None)))
                .Failure.ShouldBe(GitServerFailure.Conflict);
            (await server.TagCommitAsync(name, tag, None)).ShouldBe(first);
            await Should.ThrowAsync<GitServerException>(
                () => server.CreateTagAsync(name, tag + "9", "00000000000000000000000000000000deadbeef", "nowhere", None));

            local.Git("fetch", "--quiet", "--tags", address);
            local.Git("cat-file", "-e", $"refs/tags/{tag}");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            await server.DeleteRepositoryAsync(name, None);
        }
    }

    // The server writes its feed after the push returns: asked until it has the entries, for a while.
    private static async Task<IReadOnlyList<GitRemotePush>> WaitForPushesAsync(IGitServer server, string name, long after, int count)
    {
        for (var i = 0; ; i++)
        {
            var pushes = await server.ListPushesAsync(name, after, None);
            if (pushes.Count >= count || i == 50)
            {
                return pushes;
            }

            await Task.Delay(200);
        }
    }
}
