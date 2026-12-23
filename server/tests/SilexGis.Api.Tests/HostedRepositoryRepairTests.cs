// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// What the reconciliation and the routes around hosted repositories do when the git server does
/// not do as asked: a branch rule it would not make leaves the run unfinished and tried again; the
/// push list the link's card counts is the one the server holds; a person makes only so many
/// repositories; a repository gone from the server with no link can be deleted; and a cave recorded
/// by another request at the same moment does not cost the others their place in the set.
/// </summary>
/// <remarks>Every account, cave and repository is invented; the git server is a stand-in.</remarks>
public sealed class HostedRepositoryRepairTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const int Bound = 2;
    private static readonly CancellationToken None = CancellationToken.None;

    private HostedWorld world = null!;

    public async ValueTask InitializeAsync() => world = await HostedWorld.CreateAsync(
        postgres.ConnectionString, more: services => services.PostConfigure<GitServerOptions>(o => o.MaxRepositoriesPerAccount = Bound));

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task A_branch_rule_the_server_will_not_make_leaves_the_run_unfinished_and_tried_again()
    {
        var cave = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("unruled");
        var linkId = await world.HostedLinkAsync(cave, repository);
        await world.SyncAsync();
        var okBefore = (await world.DbAsync(db => db.GitServerStates.SingleAsync())).LastSyncOkAt.ShouldNotBeNull();

        world.Server.Failing[nameof(IGitServer.SetBranchRuleAsync)] = GitServerFailure.Refused;
        (await world["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}", HostedWorld.UpdateBody(repository, branch: "trunk")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        await world.DbAsync(db => db.ProcessingJobs.Where(j => j.Kind == ProcessingJobKinds.GitServerSync).ExecuteDeleteAsync());
        await world.SyncAsync();

        (await world.PushersAsync(repository, "trunk")).ShouldBeNull("the fixture: the server made no rule");
        var state = await world.DbAsync(db => db.GitServerStates.SingleAsync());
        state.LastSyncError.ShouldBe(GitServerSyncHandler.FailedCode);
        state.LastSyncOkAt.ShouldBe(okBefore);
        (await world.QueuedRunsAsync()).ShouldBe(1, "the run is tried again before the interval");

        world.Server.Failing.Clear();
        await world.SyncAsync();
        (await world.PushersAsync(repository, "trunk")).ShouldNotBeNull();
        (await world.DbAsync(db => db.GitServerStates.SingleAsync())).LastSyncError.ShouldBeNull();
    }

    [Fact]
    public async Task The_push_list_a_link_shows_is_the_one_the_server_holds_after_the_run()
    {
        var writer = await world.Rights.AddAsync("writer", GlobalRoles.Editor);
        var cave = await world.Rights.CreateCaveAsync();
        await world.Rights.GrantOnCaveAsync(cave, (writer.Id, "read, write", "allow"));
        var writerId = await world.GitAccountAsync("writer");
        var repository = world.Unique("read-back");
        var linkId = await world.HostedLinkAsync(cave, repository);
        await world.Rights.GrantOnLinkAsync(linkId, (writer.Id, PipelineRightsWorld.AllLinkActions));

        // The writer is never made a collaborator, so the server drops them from the list it is given.
        world.Server.Failing[nameof(IGitServer.SetCollaboratorAsync)] = GitServerFailure.Refused;
        await world.SyncAsync();

        world.Server.RulesSet.ShouldContain(r => r.Repository == repository && r.Pushers.Contains(writerId), "the fixture: the run asked for them");
        (await world.PushersAsync(repository)).ShouldNotBeNull().ShouldBeEmpty();
        var findings = GitServerFindings.Read((await world.DbAsync(db => db.GitServerStates.SingleAsync())).Findings);
        findings.PushListCount(repository, "main").ShouldBe(0);
    }

    [Fact]
    public async Task A_person_makes_only_so_many_repositories_archived_ones_counted_and_a_deleted_one_gives_its_place_back()
    {
        var cave = await world.Rights.CreateCaveAsync();
        var first = await world.HostedLinkAsync(cave, world.Unique("one"));
        await world.HostedLinkAsync(cave, world.Unique("two"));

        (await PipelineRightsWorld.CodeAsync(await world.PostHostedAsync(cave, world.Unique("three")))).ShouldBe(GitAccessCodes.RepositoryLimit);
        (await world.Server.ListAllRepositoriesAsync(None)).ShouldNotContain(r => r.Name == world.Unique("three"));

        // Attaching makes nothing, and is not counted.
        (await world.PostHostedAsync(cave, world.Unique("one"), existing: true)).StatusCode.ShouldBe(HttpStatusCode.Created);

        // Unlinked, a repository is archived and stays the person's until an administrator deletes it.
        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{first}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var other = await world.DbAsync(db => db.PipelineProjects.Where(p => p.HostedRepository == world.Unique("one") && p.Id != first).Select(p => p.Id).SingleAsync());
        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{other}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await PipelineRightsWorld.CodeAsync(await world.PostHostedAsync(cave, world.Unique("three")))).ShouldBe(GitAccessCodes.RepositoryLimit);

        (await world["admin"].Client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/admin/git-server/repositories/{world.Unique("one")}")
        {
            Content = JsonContent.Create(new { confirm = world.Unique("one") }),
        })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await world.PostHostedAsync(cave, world.Unique("three"))).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_repository_gone_from_the_server_with_no_link_can_be_deleted_and_one_with_a_link_cannot()
    {
        var cave = await world.Rights.CreateCaveAsync();
        var gone = world.Unique("gone");
        var kept = world.Unique("kept");
        var goneLink = await world.HostedLinkAsync(cave, gone);
        await world.HostedLinkAsync(cave, kept);
        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{goneLink}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await world.Server.DeleteRepositoryAsync(gone, None);
        await world.Server.DeleteRepositoryAsync(kept, None);
        await world.SyncAsync();
        (await world.DbAsync(db => db.GitHostedRepositories.Where(r => r.Name == gone || r.Name == kept).Select(r => r.State).ToListAsync()))
            .ShouldAllBe(s => s == GitHostedRepositoryState.Missing, "the fixture");

        (await PipelineRightsWorld.CodeAsync(await world["admin"].Client.SendAsync(Delete(kept)))).ShouldBe(GitAccessCodes.RepositoryInUse);
        (await world["admin"].Client.SendAsync(Delete(gone))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await world.DbAsync(db => db.GitHostedRepositories.CountAsync(r => r.Name == gone))).ShouldBe(0);
    }

    [Fact]
    public async Task A_cave_another_request_records_at_the_same_moment_costs_the_others_nothing()
    {
        var own = await world.Rights.CreateCaveAsync();
        var second = await world.Rights.CreateCaveAsync();
        var third = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("race");
        var linkId = await world.HostedLinkAsync(own, repository, definition: ThreeTargets());
        foreach (var (target, cave) in new[] { ("second", second), ("third", third) })
        {
            (await world["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/targets/{target}/cave", new { caveId = cave }))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // Back to the link's own cave alone, then the two bindings recorded while somebody else
        // records one of them first, between this request's reading of the set and its writing.
        await world.DbAsync(db => db.GitHostedRepositoryCaves.Where(c => c.RepositoryName == repository && c.CaveFeatureId != own).ExecuteDeleteAsync());
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<SilexGisDbContext>>();
            var racing = new CaveRecordedMeanwhile(world, repository, second, linkId);
            var builder = new DbContextOptionsBuilder<SilexGisDbContext>(options).AddInterceptors(racing);
            await using var db = new SilexGisDbContext(builder.Options);
            var project = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == linkId);
            await HostedRepositoryCaves.RecordAsync(db, project, TimeProvider.System, None);
            racing.Fired.ShouldBeTrue("the fixture: the other request wrote first");
        }

        (await world.DbAsync(db => db.GitHostedRepositoryCaves.Where(c => c.RepositoryName == repository).Select(c => c.CaveFeatureId).ToListAsync()))
            .ShouldBe([own, second, third], ignoreOrder: true);
    }

    [Fact]
    public async Task A_repository_that_is_gone_before_it_is_closed_is_neither_listed_nor_told()
    {
        await world.HostedLinkAsync(await world.Rights.CreateCaveAsync(), world.Unique("adopted"));
        await world.SyncAsync();
        world.Server.AddForeignRepository("someone-else", world.Unique("undone"));
        world.Server.Failing[nameof(IGitServer.CloseForeignRepositoryAsync)] = GitServerFailure.NotFound;

        await world.SyncAsync();

        var state = await world.DbAsync(db => db.GitServerStates.SingleAsync());
        GitServerFindings.Read(state.Findings).UnownedRepositories.ShouldBeEmpty();
        state.LastSyncError.ShouldBeNull();
        (await world.DbAsync(db => db.Notifications.CountAsync(n => n.TemplateKey == Domain.Messaging.MessageTemplateCatalog.NotifyGitServerUnowned)))
            .ShouldBe(0);
    }

    [Fact]
    public async Task A_repository_the_server_will_not_unarchive_still_loses_its_readers_in_the_run()
    {
        var leaving = await world.Rights.AddAsync("leaving", GlobalRoles.Viewer);
        var cave = await world.Rights.CreateCaveAsync();
        await world.GitAccountAsync("leaving");
        var repository = world.Unique("unarchive");
        var linkId = await world.HostedLinkAsync(cave, repository);
        await world.Rights.GrantOnLinkAsync(linkId, (leaving.Id, "read, execute"));
        await world.SyncAsync();
        (await world.LevelAsync(repository, "leaving")).ShouldBe(GitCollaboration.Read, "the fixture");

        // An older row, as a restore leaves it: archived, though a link builds it.
        await world.DbAsync(db => db.GitHostedRepositories.Where(r => r.Name == repository)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.State, GitHostedRepositoryState.Archived)));
        await world.Rights.GrantOnLinkAsync(linkId);
        world.Server.Failing[nameof(IGitServer.SetArchivedAsync)] = GitServerFailure.Refused;

        await world.SyncAsync();

        (await world.LevelAsync(repository, "leaving")).ShouldBe(GitCollaboration.None);
        (await world.DbAsync(db => db.GitServerStates.SingleAsync())).LastSyncError.ShouldBe(GitServerSyncHandler.FailedCode);
    }

    private static System.Text.Json.Nodes.JsonObject ThreeTargets()
    {
        var definition = PipelineSeveralCavesTests.TwoTargets();
        ((System.Text.Json.Nodes.JsonArray)definition["targets"]!).Add(new System.Text.Json.Nodes.JsonObject
        {
            ["id"] = "third", ["thconfig"] = "thconfig", ["outputs"] = new System.Text.Json.Nodes.JsonArray("plan-pdf"),
        });
        return definition;
    }

    private static HttpRequestMessage Delete(string repository) =>
        new(HttpMethod.Delete, $"/api/v1/admin/git-server/repositories/{repository}") { Content = JsonContent.Create(new { confirm = repository }) };

    /// <summary>
    /// Before the first write to a repository's set, writes one of its caves from a connection of its
    /// own — another request that got there first.
    /// </summary>
    private sealed class CaveRecordedMeanwhile(HostedWorld world, string repository, Guid cave, Guid project)
        : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public bool Fired { get; private set; }

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            await FireAsync(command);
            return result;
        }

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command,
            Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await FireAsync(command);
            return result;
        }

        private async Task FireAsync(System.Data.Common.DbCommand command)
        {
            if (Fired || !command.CommandText.Contains("INSERT INTO git_hosted_repository_caves", StringComparison.Ordinal))
            {
                return;
            }

            Fired = true;
            await world.DbAsync(async db =>
            {
                db.GitHostedRepositoryCaves.Add(new GitHostedRepositoryCave
                {
                    RepositoryName = repository, CaveFeatureId = cave, AddedAt = DateTimeOffset.UtcNow, AddedByProject = project,
                });
                await db.SaveChangesAsync();
            });
        }
    }
}
