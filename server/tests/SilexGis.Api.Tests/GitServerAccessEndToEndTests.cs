// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Api.Tests;

/// <summary>
/// The whole way, against a running git server: links and grants made through the routes, one
/// reconciliation, then git itself — who clones, who pushes the branch the links build, who only
/// another branch — and a poll and a build of the hosted link, which read the repository at the
/// server's internal address while the address people clone from leads nowhere.
/// </summary>
/// <remarks>Every account, cave, survey and repository is invented.</remarks>
[Collection(GitServerContainerFixture.Collection)]
public sealed class GitServerAccessEndToEndTests(GitServerContainerFixture git, PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task Readers_clone_pushers_push_a_writer_without_edit_source_on_every_link_does_not_and_the_link_builds_from_the_internal_address()
    {
        var settings = git.Options;
        settings.PublicUrl = HostedWorld.PublicUrl;
        await using var world = await HostedWorld.CreateAsync(postgres.ConnectionString, real: settings);
        var writer = await world.Rights.AddAsync("writer", GlobalRoles.Editor);
        var reader = await world.Rights.AddAsync("reader", GlobalRoles.Viewer);
        await world.Rights.AddAsync("stranger", GlobalRoles.Viewer);
        await world.Rights.EnrolAsync("writer");
        foreach (var name in new[] { "owner", "writer", "reader", "stranger" })
        {
            await world.GitAccountAsync(name);
        }

        var caveA = await world.Rights.CreateCaveAsync();
        var caveB = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("end-to-end");
        var first = await world.HostedLinkAsync(caveA, repository, watching: true);
        var second = await world.HostedLinkAsync(caveB, repository, existing: true);
        await world.Rights.GrantOnLinkAsync(first, (writer.Id, PipelineRightsWorld.AllLinkActions), (reader.Id, "read, execute"));
        await world.Rights.GrantOnLinkAsync(second, (reader.Id, "read, execute"));

        // An editor writes a cave unless a rule denies it: the writer may not change the second cave,
        // so holds edit-source on the first link only.
        await world.Rights.GrantOnCaveAsync(caveB, (writer.Id, "write", "deny"));

        await world.SyncAsync();

        var server = git.Server();
        var collaborators = await server.ListCollaboratorsAsync(repository, None);
        collaborators.GetValueOrDefault(world.RemoteId("owner")).ShouldBe(GitCollaboration.Write);
        collaborators.GetValueOrDefault(world.RemoteId("writer")).ShouldBe(GitCollaboration.Write);
        collaborators.GetValueOrDefault(world.RemoteId("reader")).ShouldBe(GitCollaboration.Read);
        collaborators.ShouldNotContainKey(world.RemoteId("stranger"));
        var rule = (await server.BranchRuleAsync(repository, "main", None)).ShouldNotBeNull();
        rule.Pushers.ShouldBe([world.RemoteId("owner")]);
        rule.ServiceAccountListed.ShouldBeTrue();

        var root = Path.Combine(TestScratch.Root, $"silexgis-test-git-e2e-{Guid.NewGuid():N}");
        try
        {
            var local = TestGitRepository.Create(root);
            var head = local.Commit(("thconfig", PipelineRightsWorld.InventedConfig), ("cave.th", PipelineRightsWorld.InventedSurvey));
            var owner = await AddressAsync(world, "owner", repository, "write");
            var asWriter = await AddressAsync(world, "writer", repository, "write");
            var asReader = await AddressAsync(world, "reader", repository, "read");
            var asStranger = await AddressAsync(world, "stranger", repository, "read");

            local.Git("push", "--quiet", owner, "HEAD:main");

            // A commit of its own, so that a push is a change and not "up to date".
            var next = local.Commit(("notes.txt", "invented\n"));
            Should.Throw<InvalidOperationException>(() => local.Git("push", "--quiet", asWriter, "HEAD:main"), "a writer without edit source on every link of main");
            local.Git("push", "--quiet", asWriter, "HEAD:refs/heads/elsewhere");
            local.Git("ls-remote", asReader).ShouldContain(next);
            local.Git("ls-remote", asReader).ShouldContain(head);
            Should.Throw<InvalidOperationException>(() => local.Git("push", "--quiet", asReader, "HEAD:refs/heads/reader"), "a reader");
            Should.Throw<InvalidOperationException>(() => local.Git("ls-remote", asStranger), "an account no link lets read");

            // The feed has the push once, with its head.
            IReadOnlyList<GitRemotePush> pushes = [];
            for (var i = 0; i < 50 && !pushes.Any(p => p.Head == head); i++)
            {
                await Task.Delay(200);
                pushes = await server.ListPushesAsync(repository, 0, None);
            }

            pushes.Count(p => p.Head == head && p.UserId == world.RemoteId("owner")).ShouldBe(1);

            // A poll and a build read the repository at the internal address: the one people clone
            // from names a host that does not exist.
            await world.Rights.PollAsync();
            var polled = await world.DbAsync(db => db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == first));
            polled.RepositoryUrl.ShouldStartWith(HostedWorld.PublicUrl);
            polled.PollErrorCode.ShouldBeNull();
            polled.LastSeenCommit.ShouldBe(head);
            // The watched link's poll saw a new commit and queued its build.
            var runId = await world.DbAsync(db => db.PipelineRuns.Where(r => r.PipelineProjectId == first).Select(r => r.Id).SingleAsync());
            (await world.Rights.RunBuildAsync(runId)).ShouldNotBeNull("the build of the hosted link records a release");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    /// <summary>The address git reaches the repository at as one of the world's people, with a token of their own made through the route.</summary>
    private async Task<string> AddressAsync(HostedWorld world, string name, string repository, string access)
    {
        var (_, secret) = await GitAccessWorld.TokenAsync(world[name].Client, "laptop", access);
        var username = await world.DbAsync(db => db.GitAccounts.Where(a => a.UserId == world[name].Id).Select(a => a.Username).SingleAsync());
        return new UriBuilder(git.BaseAddress)
        {
            UserName = username,
            Password = secret,
            Path = $"{GitServerContainerFixture.Organization}/{repository}.git",
        }.Uri.AbsoluteUri;
    }
}
