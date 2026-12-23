// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Api.Tests;

/// <summary>
/// The reconciliation of who may read, write and push each hosted repository: made as the rule says
/// from what each account holds on each link and every cave the repository is held to, whatever the
/// server holds — removals first, a failed removal tried again before the interval, a hand-made change
/// put back, an account known by its number whatever its name there.
/// </summary>
/// <remarks>Every account, cave and repository is invented; the git server is a stand-in.</remarks>
public sealed class GitServerAccessSyncTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private HostedWorld world = null!;

    public async ValueTask InitializeAsync() => world = await HostedWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task An_account_that_does_not_place_a_second_cave_of_the_link_is_no_reader()
    {
        var reader = await world.Rights.AddAsync("reader", GlobalRoles.Viewer);
        var both = await world.Rights.AddAsync("both", GlobalRoles.Viewer);
        var own = await world.Rights.CreateCaveAsync();
        var second = await world.Rights.CreateCaveAsync(locationProtected: true);
        await world.Rights.GrantOnCaveAsync(second, (reader.Id, "read", "deny"), (both.Id, "read, viewExactLocation", "allow"));
        await world.GitAccountAsync("reader");
        await world.GitAccountAsync("both");
        var repository = world.Unique("second-cave");
        var linkId = await world.HostedLinkAsync(own, repository, definition: PipelineSeveralCavesTests.TwoTargets());
        (await world["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/targets/second/cave", new { caveId = second }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        await world.Rights.GrantOnLinkAsync(linkId, (reader.Id, "read, execute"), (both.Id, "read, execute"));

        await world.SyncAsync();

        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.None);
        (await world.LevelAsync(repository, "both")).ShouldBe(GitCollaboration.Read, "the fixture: whoever places both caves reads");
    }

    [Fact]
    public async Task Seeing_a_link_without_its_logs_is_not_reading_its_repository_and_a_rule_taken_away_removes_at_the_next_run()
    {
        var reader = await world.Rights.AddAsync("reader", GlobalRoles.Viewer);
        var cave = await world.Rights.CreateCaveAsync();
        await world.GitAccountAsync("reader");
        var repository = world.Unique("logs");
        var linkId = await world.HostedLinkAsync(cave, repository);

        await world.Rights.GrantOnLinkAsync(linkId, (reader.Id, "read"));
        await world.SyncAsync();
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.None);

        await world.Rights.GrantOnLinkAsync(linkId, (reader.Id, "read, execute"));
        await world.SyncAsync();
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.Read);

        await world.Rights.GrantOnLinkAsync(linkId);
        await world.SyncAsync();
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.None);
    }

    [Fact]
    public async Task Removals_happen_first_and_though_an_addition_fails()
    {
        var leaving = await world.Rights.AddAsync("leaving", GlobalRoles.Viewer);
        var coming = await world.Rights.AddAsync("coming", GlobalRoles.Viewer);
        var cave = await world.Rights.CreateCaveAsync();
        await world.GitAccountAsync("leaving");
        await world.GitAccountAsync("coming");
        var repository = world.Unique("order");
        var linkId = await world.HostedLinkAsync(cave, repository);
        await world.Rights.GrantOnLinkAsync(linkId, (leaving.Id, "read, execute"));
        await world.SyncAsync();
        (await world.LevelAsync(repository, "leaving")).ShouldBe(GitCollaboration.Read);

        await world.Rights.GrantOnLinkAsync(linkId, (coming.Id, "read, execute"));
        world.Server.Failing[nameof(IGitServer.SetCollaboratorAsync)] = GitServerFailure.Refused;
        world.Server.Calls.Clear();
        await world.SyncAsync();

        (await world.LevelAsync(repository, "leaving")).ShouldBe(GitCollaboration.None);
        (await world.LevelAsync(repository, "coming")).ShouldBe(GitCollaboration.None);
        var calls = world.Server.Calls.ToList();
        calls.IndexOf(nameof(IGitServer.RemoveCollaboratorAsync)).ShouldBeLessThan(calls.IndexOf(nameof(IGitServer.SetCollaboratorAsync)));

        world.Server.Failing.Clear();
        await world.SyncAsync();
        (await world.LevelAsync(repository, "coming")).ShouldBe(GitCollaboration.Read);
    }

    [Fact]
    public async Task A_removal_that_fails_is_tried_again_before_the_interval()
    {
        var leaving = await world.Rights.AddAsync("leaving", GlobalRoles.Viewer);
        var cave = await world.Rights.CreateCaveAsync();
        await world.GitAccountAsync("leaving");
        var repository = world.Unique("retry");
        var linkId = await world.HostedLinkAsync(cave, repository);
        await world.Rights.GrantOnLinkAsync(linkId, (leaving.Id, "read, execute"));
        await world.SyncAsync();
        await world.Rights.GrantOnLinkAsync(linkId);
        await world.DbAsync(db => db.ProcessingJobs.Where(j => j.Kind == ProcessingJobKinds.GitServerSync).ExecuteDeleteAsync());

        world.Server.Failing[nameof(IGitServer.RemoveCollaboratorAsync)] = GitServerFailure.Refused;
        var before = DateTimeOffset.UtcNow;
        await world.SyncAsync();

        (await world.LevelAsync(repository, "leaving")).ShouldBe(GitCollaboration.Read);
        var retry = await world.DbAsync(db => db.ProcessingJobs.SingleAsync(j => j.Kind == ProcessingJobKinds.GitServerSync && j.Status == ProcessingJobStatus.Queued));
        retry.NotBefore.ShouldNotBeNull().ShouldBeLessThan(before + new GitServerOptions().SyncInterval);
        (await world.DbAsync(db => db.GitServerStates.SingleAsync())).LastSyncError.ShouldBe(GitServerSyncHandler.FailedCode);

        world.Server.Failing.Clear();
        await world.SyncAsync();
        (await world.LevelAsync(repository, "leaving")).ShouldBe(GitCollaboration.None);
        (await world.DbAsync(db => db.GitServerStates.SingleAsync())).LastSyncError.ShouldBeNull();
    }

    [Fact]
    public async Task A_collaborator_added_by_hand_is_removed_and_a_rule_changed_by_hand_is_put_back()
    {
        var stranger = await world.Rights.AddAsync("stranger", GlobalRoles.Viewer);
        var cave = await world.Rights.CreateCaveAsync();
        var owner = await world.GitAccountAsync("owner");
        var other = await world.GitAccountAsync("stranger");
        var repository = world.Unique("by-hand");
        await world.HostedLinkAsync(cave, repository);
        await world.SyncAsync();
        (await world.PushersAsync(repository)).ShouldBe([owner]);

        await world.Server.SetCollaboratorAsync(repository, other, GitCollaboration.Write, None);
        await world.Server.SetBranchRuleAsync(repository, "main", [other], None);
        (await world.PushersAsync(repository)).ShouldBe([other], "the fixture: the hand-made list holds the stranger alone");
        await world.SyncAsync();

        (await world.LevelAsync(repository, "stranger")).ShouldBe(GitCollaboration.None);
        (await world.PushersAsync(repository)).ShouldBe([owner]);

        await world.Server.RemoveBranchRuleAsync(repository, "main", None);
        await world.SyncAsync();
        (await world.PushersAsync(repository)).ShouldBe([owner]);
        _ = stranger;
    }

    [Fact]
    public async Task A_writer_without_edit_source_on_every_link_of_a_branch_is_taken_off_its_push_list_entries_removed_before_added()
    {
        // Neither is on the club's roster. Edit-source is Write on the link and on its cave; an editor
        // writes a cave unless a rule denies it: the newcomer is denied the first cave until the
        // change, and the writer the second from it.
        var writer = await world.Rights.AddAsync("writer", GlobalRoles.Editor);
        var newcomer = await world.Rights.AddAsync("newcomer", GlobalRoles.Editor);
        var caveA = await world.Rights.CreateCaveAsync();
        var caveB = await world.Rights.CreateCaveAsync();
        await world.Rights.GrantOnCaveAsync(caveA, (writer.Id, "read, write", "allow"), (newcomer.Id, "write", "deny"));
        await world.Rights.GrantOnCaveAsync(caveB, (writer.Id, "read, write", "allow"), (newcomer.Id, "read, write", "allow"));

        await world.GitAccountAsync("owner");
        var writerId = await world.GitAccountAsync("writer");
        var newcomerId = await world.GitAccountAsync("newcomer");
        var repository = world.Unique("push-list");
        var first = await world.HostedLinkAsync(caveA, repository);
        var second = await world.HostedLinkAsync(caveB, repository, existing: true);
        await world.Rights.GrantOnLinkAsync(first, (writer.Id, PipelineRightsWorld.AllLinkActions));
        await world.Rights.GrantOnLinkAsync(second, (writer.Id, PipelineRightsWorld.AllLinkActions));
        await world.SyncAsync();
        (await world.PushersAsync(repository)).ShouldNotBeNull().ShouldContain(writerId);
        (await world.PushersAsync(repository)).ShouldNotBeNull().ShouldNotContain(newcomerId, "the fixture: not yet a pusher");

        // The writer keeps edit-source on the first link only: still a writer of the repository, no
        // longer a pusher of the branch both links build. The newcomer gains it on both.
        await world.Rights.GrantOnCaveAsync(caveA, (writer.Id, "read, write", "allow"), (newcomer.Id, "read, write", "allow"));
        await world.Rights.GrantOnCaveAsync(caveB, (writer.Id, "write", "deny"), (newcomer.Id, "read, write", "allow"));
        await world.Rights.GrantOnLinkAsync(second, (writer.Id, "read, execute"), (newcomer.Id, PipelineRightsWorld.AllLinkActions));
        await world.Rights.GrantOnLinkAsync(first, (writer.Id, PipelineRightsWorld.AllLinkActions), (newcomer.Id, PipelineRightsWorld.AllLinkActions));
        while (world.Server.RulesSet.TryDequeue(out _))
        {
        }

        await world.SyncAsync();

        (await world.LevelAsync(repository, "writer")).ShouldBe(GitCollaboration.Write);
        var pushers = (await world.PushersAsync(repository)).ShouldNotBeNull();
        pushers.ShouldNotContain(writerId);
        pushers.ShouldContain(newcomerId);
        var set = world.Server.RulesSet.Where(r => r.Repository == repository).Select(r => r.Pushers).ToList();
        set.Count.ShouldBe(2);
        set[0].ShouldNotContain(writerId);
        set[0].ShouldNotContain(newcomerId);
        set[1].ShouldContain(newcomerId);
    }

    [Fact]
    public async Task An_account_renamed_on_the_server_is_renamed_back_and_still_matched_by_its_number()
    {
        var reader = await world.Rights.AddAsync("reader", GlobalRoles.Viewer);
        var cave = await world.Rights.CreateCaveAsync();
        var id = await world.GitAccountAsync("reader");
        var repository = world.Unique("renamed");
        var linkId = await world.HostedLinkAsync(cave, repository);
        await world.Rights.GrantOnLinkAsync(linkId, (reader.Id, "read, execute"));
        await world.SyncAsync();
        var name = (await world.Server.ListUsersAsync(None)).Single(u => u.Id == id).Username;

        await world.Server.RenameUserAsync(id, world.Unique("someone-else"), None);
        await world.SyncAsync();

        (await world.Server.ListUsersAsync(None)).Single(u => u.Id == id).Username.ShouldBe(name);
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.Read);
    }

    [Fact]
    public async Task An_unknown_account_of_silexgis_domain_owning_nothing_is_removed_and_any_other_is_blocked_listed_and_kept()
    {
        await world.GitAccountAsync("owner");
        var leftover = await world.Server.CreateUserAsync(world.Unique("leftover"), world.Unique("leftover") + "@users.git.invalid", "x", None);
        var visitor = await world.Server.CreateUserAsync(world.Unique("visitor"), world.Unique("visitor") + "@example.invalid", "x", None);

        await world.SyncAsync();

        var users = await world.Server.ListUsersAsync(None);
        users.ShouldNotContain(u => u.Id == leftover.Id);
        users.Single(u => u.Id == visitor.Id).SignInAllowed.ShouldBeFalse();
        GitServerFindings.Read((await world.DbAsync(db => db.GitServerStates.SingleAsync())).Findings)
            .UnknownAccounts.ShouldBe([visitor.Username]);
    }

    [Fact]
    public async Task Each_event_queues_one_run_and_not_two()
    {
        var reader = await world.Rights.AddAsync("reader", GlobalRoles.Viewer);
        var cave = await world.Rights.CreateCaveAsync();
        await world.GitAccountAsync("reader");
        await world.DbAsync(db => db.ProcessingJobs.Where(j => j.Kind == ProcessingJobKinds.GitServerSync).ExecuteDeleteAsync());

        var linkId = await world.HostedLinkAsync(cave, world.Unique("events"));
        (await world.QueuedRunsAsync()).ShouldBe(1);
        await world.Rights.GrantOnLinkAsync(linkId, (reader.Id, "read, execute"));
        await world.Rights.GrantOnCaveAsync(cave, (reader.Id, "read", "allow"));
        (await world["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}", HostedWorld.UpdateBody(world.Unique("events"), branch: "trunk")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.QueuedRunsAsync()).ShouldBe(1);

        await world.SyncAsync();
        await world.DbAsync(db => db.ProcessingJobs.Where(j => j.Kind == ProcessingJobKinds.GitServerSync).ExecuteDeleteAsync());
        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{linkId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await world.QueuedRunsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task A_run_that_dies_half_way_is_completed_by_the_next()
    {
        var reader = await world.Rights.AddAsync("reader", GlobalRoles.Viewer);
        var cave = await world.Rights.CreateCaveAsync();
        await world.GitAccountAsync("reader");
        var repository = world.Unique("half-way");
        var linkId = await world.HostedLinkAsync(cave, repository);
        await world.Rights.GrantOnLinkAsync(linkId, (reader.Id, "read, execute"));

        world.Server.Failing[nameof(IGitServer.ListCollaboratorsAsync)] = GitServerFailure.Unreachable;
        await world.SyncAsync();
        var died = await world.DbAsync(db => db.GitServerStates.SingleAsync());
        died.LastSyncError.ShouldBe(GitAccessCodes.ServerUnreachable);
        died.LastSyncOkAt.ShouldBeNull();
        (await world.QueuedRunsAsync()).ShouldBeGreaterThan(0);

        world.Server.Failing.Clear();
        await world.SyncAsync();
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.Read);
        (await world.DbAsync(db => db.GitServerStates.SingleAsync())).LastSyncOkAt.ShouldNotBeNull();
    }
}
