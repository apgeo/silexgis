// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Api.Tests;

/// <summary>
/// A link to a repository on the installation's own git server: made with the link, or attached by
/// whoever may change the source of a link that builds it; one answer for a name that cannot be used,
/// whatever the reason; nothing left behind when a step fails; its source fixed once made; its branch
/// protected before the request returns; archived when its last link goes.
/// </summary>
/// <remarks>Every account, cave and repository is invented; the git server is a stand-in.</remarks>
public sealed class HostedLinkTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private HostedWorld world = null!;

    public async ValueTask InitializeAsync() => world = await HostedWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task A_link_made_with_a_repository_has_it_private_on_the_server_its_branch_protected_its_cave_recorded_and_a_run_queued()
    {
        var cave = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("made");

        var response = await world.PostHostedAsync(cave, repository);

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var hosted = body.GetProperty("hosted");
        hosted.GetProperty("name").GetString().ShouldBe(repository);
        hosted.GetProperty("cloneUrl").GetString().ShouldBe(HostedWorld.CloneUrl(repository));
        hosted.GetProperty("protectBranch").GetBoolean().ShouldBeFalse();
        body.GetProperty("repositoryUrl").GetString().ShouldBe(HostedWorld.CloneUrl(repository));
        (await world.Server.ListAllRepositoriesAsync(None)).Single(r => r.Name == repository).Private.ShouldBeTrue();
        (await world.PushersAsync(repository)).ShouldNotBeNull("the branch's rule is there when the request returns").ShouldBeEmpty();
        (await world.DbAsync(db => db.GitHostedRepositoryCaves.Where(c => c.RepositoryName == repository).Select(c => c.CaveFeatureId).ToListAsync()))
            .ShouldBe([cave]);
        var row = await world.DbAsync(db => db.PipelineProjects.SingleAsync(p => p.HostedRepository == repository));
        row.Username.ShouldBeNull();
        row.ProtectedToken.ShouldBeNull();
        (await world.QueuedRunsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Whoever_makes_a_repository_may_push_to_it_when_the_request_returns_and_nobody_else_is_added_by_it()
    {
        await world.Rights.AddAsync("helper", GlobalRoles.Editor);
        await world.GitAccountAsync("owner");
        await world.GitAccountAsync("helper");
        var cave = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("first-push");

        await world.HostedLinkAsync(cave, repository);

        // No reconciliation has run: it is only queued.
        (await world.LevelAsync(repository, "owner")).ShouldBe(GitCollaboration.Write);
        (await world.PushersAsync(repository)).ShouldNotBeNull().Count.ShouldBe(1);
        (await world.Server.ListCollaboratorsAsync(repository, None)).Count.ShouldBe(1);
        (await world.QueuedRunsAsync()).ShouldBe(1);

        // The run leaves the maker as the request did.
        await world.SyncAsync();
        (await world.LevelAsync(repository, "owner")).ShouldBe(GitCollaboration.Write);
    }

    [Theory]
    [InlineData(nameof(IGitServer.CreateRepositoryAsync))]
    [InlineData(nameof(IGitServer.SetBranchRuleAsync))]
    public async Task A_run_that_falls_between_the_repository_and_its_link_leaves_both_alone(string after)
    {
        // Making a git account queues a run, and whoever has just made one links a repository next.
        await world.GitAccountAsync("owner");
        var cave = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("between");
        world.Server.Meanwhile[after] = world.SyncAsync;

        await world.HostedLinkAsync(cave, repository);

        world.Server.Meanwhile.ShouldBeEmpty("the run fell where it was meant to");
        (await world.Server.RepositoryAsync(repository, None)).Archived.ShouldBeFalse("an archived repository refuses the first push");
        (await world.LevelAsync(repository, "owner")).ShouldBe(GitCollaboration.Write);
        (await world.PushersAsync(repository)).ShouldNotBeNull().Count.ShouldBe(1);
        var row = await world.DbAsync(db => db.GitHostedRepositories.AsNoTracking().SingleAsync(r => r.Name == repository));
        row.State.ShouldBe(GitHostedRepositoryState.Active);
        row.RemoteId.ShouldNotBeNull("the number is saved with the link");
    }

    [Fact]
    public async Task A_repository_left_without_its_link_is_closed_once_no_request_can_still_be_making_it()
    {
        await world.SyncAsync(); // the server is empty, so it is taken as this installation's own
        var repository = world.Unique("left-over");
        await world.Server.CreateRepositoryAsync(repository, "main", None);
        await world.DbAsync(async db =>
        {
            db.GitHostedRepositories.Add(new GitHostedRepository { Name = repository, Generation = 1 });
            await db.SaveChangesAsync();
        });

        await world.SyncAsync();
        (await world.Server.RepositoryAsync(repository, None)).Archived.ShouldBeFalse();

        var longAgo = DateTimeOffset.UtcNow - GitServerAccessSync.BeingMadeFor - TimeSpan.FromMinutes(1);
        await world.DbAsync(db => db.GitHostedRepositories
            .Where(r => r.Name == repository).ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedAt, longAgo)));
        await world.SyncAsync();
        (await world.Server.RepositoryAsync(repository, None)).Archived.ShouldBeTrue();
    }

    [Fact]
    public async Task A_maker_the_server_could_not_let_in_at_once_is_let_in_by_the_run()
    {
        await world.GitAccountAsync("owner");
        var cave = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("later");
        world.Server.Failing[nameof(IGitServer.SetCollaboratorAsync)] = GitServerFailure.Unreachable;

        await world.HostedLinkAsync(cave, repository);
        (await world.LevelAsync(repository, "owner")).ShouldBe(GitCollaboration.None);

        world.Server.Failing.Clear();
        await world.SyncAsync();
        (await world.LevelAsync(repository, "owner")).ShouldBe(GitCollaboration.Write);
    }

    [Fact]
    public async Task Attaching_is_404_without_edit_source_on_a_link_that_builds_the_repository_and_for_a_name_nobody_builds()
    {
        // Not on the club's roster: what the reader holds on the link is what its rules give.
        var reader = await world.Rights.AddAsync("reader", GlobalRoles.Editor);
        var cave = await world.Rights.CreateCaveAsync();
        var readersCave = await world.Rights.CreateCaveAsync(by: "reader", inClub: false);
        await world.Rights.GrantOnCaveAsync(cave, (reader.Id, "write", "deny"));
        var repository = world.Unique("attach");
        var linkId = await world.HostedLinkAsync(cave, repository);
        await world.Rights.GrantOnLinkAsync(linkId, (reader.Id, "read, execute"));

        (await PipelineRightsWorld.CodeAsync(await world.PostHostedAsync(readersCave, repository, by: "reader", existing: true)))
            .ShouldBe(GitAccessCodes.RepositoryNotFound);
        (await PipelineRightsWorld.CodeAsync(await world.PostHostedAsync(readersCave, world.Unique("nobody"), by: "reader", existing: true)))
            .ShouldBe(GitAccessCodes.RepositoryNotFound);

        // Edit-source is Write on the link and on its cave.
        await world.Rights.GrantOnLinkAsync(linkId, (reader.Id, PipelineRightsWorld.AllLinkActions));
        await world.Rights.GrantOnCaveAsync(cave, (reader.Id, "read, write", "allow"));
        (await world.PostHostedAsync(readersCave, repository, by: "reader", existing: true)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await world.Server.ListAllRepositoriesAsync(None)).Count(r => r.Name == repository).ShouldBe(1);
    }

    [Fact]
    public async Task A_taken_name_and_a_name_the_server_refuses_answer_the_one_code()
    {
        var cave = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("taken");
        await world.HostedLinkAsync(cave, repository);
        var byHand = world.Server.AddForeignRepository(FakeGitServer.Organization, world.Unique("by-hand")).Name;

        (await PipelineRightsWorld.CodeAsync(await world.PostHostedAsync(cave, repository))).ShouldBe(GitAccessCodes.RepositoryNameUnavailable);
        (await PipelineRightsWorld.CodeAsync(await world.PostHostedAsync(cave, byHand))).ShouldBe(GitAccessCodes.RepositoryNameUnavailable);
        world.Server.Failing[nameof(IGitServer.CreateRepositoryAsync)] = GitServerFailure.Refused;
        (await PipelineRightsWorld.CodeAsync(await world.PostHostedAsync(cave, world.Unique("refused")))).ShouldBe(GitAccessCodes.RepositoryNameUnavailable);
        world.Server.Failing.Clear();

        (await PipelineRightsWorld.CodeAsync(await world.PostHostedAsync(cave, "Not-Lower"))).ShouldBe(GitAccessCodes.RepositoryNameInvalid);
        (await world.DbAsync(db => db.GitHostedRepositories.CountAsync())).ShouldBe(1);
        (await world.DbAsync(db => db.PipelineProjects.CountAsync(p => p.CaveFeatureId == cave))).ShouldBe(1);
    }

    [Fact]
    public async Task A_step_that_fails_after_the_repository_was_made_leaves_nothing_behind_on_either_side()
    {
        var cave = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("undone");
        world.Server.Failing[nameof(IGitServer.SetBranchRuleAsync)] = GitServerFailure.Unreachable;

        (await PipelineRightsWorld.CodeAsync(await world.PostHostedAsync(cave, repository))).ShouldBe(GitAccessCodes.ServerUnreachable);

        (await world.Server.ListAllRepositoriesAsync(None)).ShouldNotContain(r => r.Name == repository);
        (await world.DbAsync(db => db.GitHostedRepositories.CountAsync(r => r.Name == repository))).ShouldBe(0);
        (await world.DbAsync(db => db.GitHostedRepositoryCaves.CountAsync(r => r.RepositoryName == repository))).ShouldBe(0);
        (await world.DbAsync(db => db.PipelineProjects.CountAsync(p => p.CaveFeatureId == cave))).ShouldBe(0);

        world.Server.Failing.Clear();
        (await world.PostHostedAsync(cave, repository)).StatusCode.ShouldBe(HttpStatusCode.Created, "the name is free again");
    }

    [Fact]
    public async Task A_hosted_links_source_is_fixed_and_a_link_to_an_address_is_not_turned_into_a_hosted_one()
    {
        var cave = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("fixed");
        var hostedId = await world.HostedLinkAsync(cave, repository);
        var external = world.Rights.Repository();
        var externalId = (await world.Rights.LinkAsync(cave, external.Url)).GetProperty("id").GetGuid();
        var owner = world["owner"].Client;

        (await Code(owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{hostedId}", HostedWorld.HostedBody(world.Unique("other"))))).ShouldBe(GitAccessCodes.HostedSourceFixed);
        (await Code(owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{hostedId}", PipelineRightsWorld.LinkBody(external.Url)))).ShouldBe(GitAccessCodes.HostedSourceFixed);
        (await Code(owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{hostedId}", PipelineRightsWorld.LinkBody(HostedWorld.CloneUrl(repository), token: "invented-token")))).ShouldBe(GitAccessCodes.HostedSourceFixed);
        (await Code(owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{externalId}", HostedWorld.HostedBody(repository)))).ShouldBe(GitAccessCodes.HostedSourceFixed);

        (await owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{hostedId}", HostedWorld.UpdateBody(repository, name: "Renamed"))).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The form sends the link's own repository back, with no address: no change of source.
        var again = await owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{hostedId}", new
        {
            name = "Renamed again",
            repositoryUrl = string.Empty,
            branch = "main",
            definition = DefaultSettings.Document(),
            hosted = new { name = repository, existing = true },
        });
        again.StatusCode.ShouldBe(HttpStatusCode.OK, await again.Content.ReadAsStringAsync());
        var kept = await world.DbAsync(db => db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == hostedId));
        kept.HostedRepository.ShouldBe(repository);
        kept.RepositoryUrl.ShouldBe(HostedWorld.CloneUrl(repository));
        (await world.DbAsync(db => db.GitHostedRepositories.CountAsync())).ShouldBe(1);
    }

    [Fact]
    public async Task A_typed_address_that_names_the_installations_git_server_is_refused()
    {
        var cave = await world.Rights.CreateCaveAsync();
        var external = world.Rights.Repository();
        var externalId = (await world.Rights.LinkAsync(cave, external.Url)).GetProperty("id").GetGuid();
        var typed = HostedWorld.CloneUrl(world.Unique("typed"));
        var owner = world["owner"].Client;

        (await Code(owner.PostAsJsonAsync($"/api/v1/caves/{cave}/pipeline-projects", PipelineRightsWorld.LinkBody(typed)))).ShouldBe(GitAccessCodes.GitServerAddress);
        (await Code(owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{externalId}", PipelineRightsWorld.LinkBody(typed)))).ShouldBe(GitAccessCodes.GitServerAddress);
        (await Code(owner.PostAsJsonAsync($"/api/v1/caves/{cave}/pipeline-projects", new
        {
            name = "Both",
            repositoryUrl = external.Url,
            branch = "main",
            definition = DefaultSettings.Document(),
            hosted = new { name = world.Unique("both") },
        }))).ShouldBe(GitAccessCodes.SourceAmbiguous);
    }

    [Fact]
    public async Task A_changed_branch_moves_the_rule_and_the_last_link_going_archives_the_repository_closed()
    {
        var reader = await world.Rights.AddAsync("reader", GlobalRoles.Viewer);
        var cave = await world.Rights.CreateCaveAsync();
        await world.GitAccountAsync("reader");
        var repository = world.Unique("archived");
        var linkId = await world.HostedLinkAsync(cave, repository);
        await world.Rights.GrantOnLinkAsync(linkId, (reader.Id, "read, execute"));
        await world.SyncAsync();
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.Read);

        (await world["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}", HostedWorld.UpdateBody(repository, branch: "trunk")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.PushersAsync(repository, "trunk")).ShouldNotBeNull();
        (await world.PushersAsync(repository, "main")).ShouldBeNull();

        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{linkId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await world.Server.ListAllRepositoriesAsync(None)).Single(r => r.Name == repository).Archived.ShouldBeTrue();
        (await world.Server.ListCollaboratorsAsync(repository, None)).ShouldBeEmpty();
        (await world.PushersAsync(repository, "trunk")).ShouldBeNull();
        var row = await world.DbAsync(db => db.GitHostedRepositories.SingleAsync(r => r.Name == repository));
        row.State.ShouldBe(GitHostedRepositoryState.Archived);
        row.ArchivedAt.ShouldNotBeNull();
        await world.SyncAsync();
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.None);
        world.Server.Changes.ShouldNotContain(nameof(IGitServer.DeleteRepositoryAsync), "archived, never deleted by itself");
    }

    [Fact]
    public async Task Draft_settings_refuse_protecting_the_branch_without_drafts_and_a_link_to_an_address()
    {
        var cave = await world.Rights.CreateCaveAsync();
        var linkId = await world.HostedLinkAsync(cave, world.Unique("drafts"));
        var externalId = (await world.Rights.LinkAsync(cave, world.Rights.Repository().Url)).GetProperty("id").GetGuid();
        var owner = world["owner"].Client;

        (await Code(owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/draft-settings", new { protectBranch = true }))).ShouldBe(GitAccessCodes.ProtectionNeedsDrafts);
        (await owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/draft-settings", new { protectBranch = false })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Code(owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{externalId}/draft-settings", new { protectBranch = false }))).ShouldBe(GitAccessCodes.NotHosted);
        var viewer = await world.Rights.AddAsync("viewer", GlobalRoles.Viewer);
        (await viewer.Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/draft-settings", new { protectBranch = false }))
            .StatusCode.ShouldBeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Link_options_propose_a_name_from_the_links_name_and_list_the_repositories_the_caller_may_attach()
    {
        var other = await world.Rights.AddAsync("other", GlobalRoles.Viewer);
        var cave = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("listed");
        await world.HostedLinkAsync(cave, repository);

        var options = await world["owner"].Client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/caves/{cave}/pipeline-projects/link-options?name={Uri.EscapeDataString("Peștera Mare survey")}");
        var git = options.GetProperty("gitServer");
        git.GetProperty("available").GetBoolean().ShouldBeTrue();
        git.GetProperty("publicUrl").GetString().ShouldBe(HostedWorld.PublicUrl);
        git.GetProperty("cloneUrlPrefix").GetString().ShouldBe($"{HostedWorld.PublicUrl}/{FakeGitServer.Organization}/");
        (git.GetProperty("cloneUrlPrefix").GetString() + repository + ".git").ShouldBe(HostedWorld.CloneUrl(repository));
        git.GetProperty("proposedName").GetString().ShouldBe("pestera-mare-survey");
        git.GetProperty("attachable").EnumerateArray().Select(a => a.GetProperty("name").GetString()).ShouldBe([repository]);

        var theirs = await other.Client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{cave}/pipeline-projects/link-options");
        theirs.GetProperty("gitServer").GetProperty("attachable").GetArrayLength().ShouldBe(0);
        theirs.GetProperty("gitServer").GetProperty("proposedName").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    private static async Task<string?> Code(Task<HttpResponseMessage> response) => await PipelineRightsWorld.CodeAsync(await response);
}
