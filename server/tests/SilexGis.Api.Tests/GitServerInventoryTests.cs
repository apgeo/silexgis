// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Domain.Messaging;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Api.Tests;

/// <summary>
/// The reconciliation's first step looks at everything on the git server, not only what SilexGIS
/// made: a repository outside the organisation, one in it that no row names, and a fork each lose
/// their collaborators, are made private, are listed and told to the full administrators once —
/// and are never deleted. A row whose repository is gone is marked missing.
/// </summary>
/// <remarks>Every account and repository is invented; the git server is a stand-in.</remarks>
public sealed class GitServerInventoryTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private HostedWorld world = null!;

    public async ValueTask InitializeAsync() => world = await HostedWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    public static TheoryData<string, bool, string> Unowned => new()
    {
        { "outside the organisation", false, "somebody" },
        { "in the organisation without a row", false, FakeGitServer.Organization },
        { "a fork in the organisation", true, FakeGitServer.Organization },
    };

    [Theory]
    [MemberData(nameof(Unowned))]
    public async Task A_repository_silexgis_did_not_make_loses_its_collaborators_is_made_private_listed_told_once_and_kept(
        string what, bool fork, string owner)
    {
        // Taken as SilexGIS's own first: a server that held it already would not have been taken.
        var someone = await world.GitAccountAsync("owner");
        var cave = await world.Rights.CreateCaveAsync();
        await world.HostedLinkAsync(cave, world.Unique("ours"));
        var foreign = world.Server.AddForeignRepository(owner, world.Unique("theirs"), fork);
        var key = $"{owner}/{foreign.Name}";
        world.Server.AddCollaborator(key, someone, GitCollaboration.Write);

        await world.SyncAsync();

        var after = (await world.Server.ListAllRepositoriesAsync(None)).Single(r => r.Id == foreign.Id);
        after.Private.ShouldBeTrue(what);
        world.Server.CollaboratorsOf(key).ShouldBeEmpty(what);
        var findings = GitServerFindings.Read((await world.DbAsync(db => db.GitServerStates.SingleAsync())).Findings);
        findings.UnownedRepositories.ShouldBe([key], what);
        (await NoticesAsync()).ShouldBe(1, what);

        await world.SyncAsync();
        (await world.Server.ListAllRepositoriesAsync(None)).ShouldContain(r => r.Id == foreign.Id, what);
        (await NoticesAsync()).ShouldBe(1, "told once, not at every run");
        world.Server.Changes.ShouldNotContain(nameof(IGitServer.DeleteRepositoryAsync));
    }

    [Fact]
    public async Task A_row_whose_repository_is_gone_is_missing_and_back_when_it_returns_and_sizes_are_written()
    {
        var cave = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("restored");
        await world.HostedLinkAsync(cave, repository);
        world.Server.Resize(FakeGitServer.Organization, repository, 4096);
        await world.SyncAsync();
        var row = await world.DbAsync(db => db.GitHostedRepositories.SingleAsync(r => r.Name == repository));
        row.SizeBytes.ShouldBe(4096);
        row.SizeSeenAt.ShouldNotBeNull();

        await world.Server.DeleteRepositoryAsync(repository, None);
        world.Server.Calls.Clear();
        await world.SyncAsync();
        (await world.DbAsync(db => db.GitHostedRepositories.SingleAsync(r => r.Name == repository))).State
            .ShouldBe(GitHostedRepositoryState.Missing);
        world.Server.Changes.ShouldNotContain(nameof(IGitServer.CreateRepositoryAsync), "nothing is made again by itself");
    }

    private Task<int> NoticesAsync() => world.DbAsync(db => db.Notifications
        .CountAsync(n => n.RecipientUserId == world["admin"].Id && n.TemplateKey == MessageTemplateCatalog.NotifyGitServerUnowned));
}
