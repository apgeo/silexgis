// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Features.GitAccess;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Pipelines;

namespace SilexGis.Api.Tests;

/// <summary>
/// The git server's administration page: full administrators only; the hosted repositories with
/// the links and caves the administrator may place, the rest counted; what the reconciliation found;
/// each repository's size beside the most a build may fetch; and a repository deleted only when it is
/// archived, unused and its name typed.
/// </summary>
/// <remarks>Every account, cave and repository is invented; the git server is a stand-in.</remarks>
public sealed class GitServerAdminEndpointsTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Route = "/api/v1/admin/git-server";
    private static readonly CancellationToken None = CancellationToken.None;

    private HostedWorld world = null!;

    public async ValueTask InitializeAsync() => world = await HostedWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task Everybody_but_a_full_administrator_is_refused()
    {
        await world.Rights.AddAsync("delegate", SilexGis.Domain.GlobalRoles.Editor);
        await world.Rights.JoinAdministratorsAsync("delegate");

        foreach (var name in new[] { "owner", "delegate" })
        {
            (await world[name].Client.GetAsync(Route)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, name);
            (await world[name].Client.SendAsync(Delete("anything", "anything"))).StatusCode.ShouldBe(HttpStatusCode.Forbidden, name);
        }

        (await world["admin"].Client.GetAsync(Route)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Links_and_caves_the_administrator_cannot_place_are_counted_and_not_named()
    {
        var caveA = await world.Rights.CreateCaveAsync();
        var caveB = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("counted");
        var linkId = await world.HostedLinkAsync(caveA, repository, definition: PipelineSeveralCavesTests.TwoTargets());
        (await world["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/targets/second/cave", new { caveId = caveB }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var shown = Repository(await StateAsync(), repository);
        shown.GetProperty("links").GetArrayLength().ShouldBe(1, "the fixture: shown while every cave is placed");
        shown.GetProperty("caves").GetArrayLength().ShouldBe(2);

        // In the bin, a cave is placed by nobody, full administrators included.
        (await world["owner"].Client.DeleteAsync($"/api/v1/caves/{caveB}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var body = await StateAsync();
        var hidden = Repository(body, repository);
        hidden.GetProperty("links").GetArrayLength().ShouldBe(0);
        hidden.GetProperty("hiddenLinks").GetInt32().ShouldBe(1);
        hidden.GetProperty("caves").EnumerateArray().Select(c => c.GetProperty("caveId").GetGuid()).ShouldBe([caveA]);
        hidden.GetProperty("hiddenCaves").GetInt32().ShouldBe(1);
        body.GetRawText().ShouldNotContain(caveB.ToString());
        body.GetRawText().ShouldNotContain(linkId.ToString());
    }

    [Fact]
    public async Task A_repository_is_deleted_only_archived_unused_and_with_its_name_typed()
    {
        var cave = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("deleted");
        var linkId = await world.HostedLinkAsync(cave, repository);
        var admin = world["admin"].Client;

        (await PipelineRightsWorld.CodeAsync(await admin.SendAsync(Delete(repository, repository)))).ShouldBe(GitAccessCodes.RepositoryInUse);
        (await PipelineRightsWorld.CodeAsync(await admin.SendAsync(Delete(world.Unique("nowhere"), "x")))).ShouldBe(GitAccessCodes.RepositoryNotFound);
        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{linkId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await PipelineRightsWorld.CodeAsync(await admin.SendAsync(Delete(repository, repository.ToUpperInvariant())))).ShouldBe(GitAccessCodes.ConfirmationMismatch);
        (await world.Server.ListAllRepositoriesAsync(None)).ShouldContain(r => r.Name == repository);

        (await admin.SendAsync(Delete(repository, repository))).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await world.Server.ListAllRepositoriesAsync(None)).ShouldNotContain(r => r.Name == repository);
        (await world.DbAsync(db => db.GitHostedRepositories.CountAsync(r => r.Name == repository))).ShouldBe(0);
        (await world.DbAsync(db => db.GitHostedRepositoryCaves.CountAsync(r => r.RepositoryName == repository))).ShouldBe(0);
        (await world.DbAsync(db => db.AuditEntries.CountAsync(a =>
            a.EntityType == GitServerAdminEndpoints.HostedRepositoryAuditType && a.EntityId == repository && a.Action == AuditActions.Deleted)))
            .ShouldBe(1);
    }

    [Fact]
    public async Task The_findings_the_sizes_and_the_staleness_are_answered()
    {
        var owner = await world.GitAccountAsync("owner");
        var cave = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("sized");
        await world.HostedLinkAsync(cave, repository);
        var visitor = await world.Server.CreateUserAsync(world.Unique("visitor"), "visitor@example.invalid", "x", None);
        world.Server.AddForeignRepository("visitor-org", "theirs");
        world.Server.Resize(FakeGitServer.Organization, repository, new PipelineOptions().MaxRepositoryBytes + 1);
        await world.Server.CreateTokenAsync(owner, "made-by-hand", GitTokenAccess.Read, None);
        await world.SyncAsync();

        var body = await StateAsync();
        body.GetProperty("unknownAccounts").EnumerateArray().Select(a => a.GetString()).ShouldBe([visitor.Username]);
        body.GetProperty("unownedRepositories").EnumerateArray().Select(a => a.GetString()).ShouldBe(["visitor-org/theirs"]);
        body.GetProperty("tokensRemovedWithoutRow").GetInt32().ShouldBe(1);
        body.GetProperty("stale").GetBoolean().ShouldBeFalse();
        var shown = Repository(body, repository);
        shown.GetProperty("sizeBytes").GetInt64().ShouldBe(new PipelineOptions().MaxRepositoryBytes + 1);
        shown.GetProperty("overFetchLimit").GetBoolean().ShouldBeTrue();
        shown.GetProperty("collaborators").GetInt32().ShouldBe(1);
        shown.GetProperty("state").GetString().ShouldBe("active");

        await world.DbAsync(db => db.GitServerStates.ExecuteUpdateAsync(
            s => s.SetProperty(x => x.LastSyncOkAt, DateTimeOffset.UtcNow.AddDays(-1))));
        (await StateAsync()).GetProperty("stale").GetBoolean().ShouldBeTrue();
    }

    private static HttpRequestMessage Delete(string repository, string confirm) =>
        new(HttpMethod.Delete, $"{Route}/repositories/{repository}") { Content = JsonContent.Create(new { confirm }) };

    private static JsonElement Repository(JsonElement state, string name) =>
        state.GetProperty("repositories").EnumerateArray().Single(r => r.GetProperty("name").GetString() == name);

    private Task<JsonElement> StateAsync() => world["admin"].Client.GetFromJsonAsync<JsonElement>(Route)!;
}
