// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Api.Tests;

/// <summary>
/// The first look at the git server: one that holds an account or a repository SilexGIS has no row
/// for is never taken — every route that would change something there answers that it is in use, and
/// nothing is changed on it, by a route or by a run; an empty one is taken, once.
/// </summary>
/// <remarks>Every account, cave and repository is invented; the git server is a stand-in.</remarks>
public sealed class GitServerBootstrapTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private static readonly CancellationToken None = CancellationToken.None;

    private HostedWorld world = null!;

    public async ValueTask InitializeAsync() => world = await HostedWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_server_holding_what_silexgis_did_not_make_is_refused_by_every_route_and_run_and_nothing_is_changed_on_it(bool account)
    {
        var cave = await world.Rights.CreateCaveAsync();
        if (account)
        {
            await world.Server.CreateUserAsync("somebody", "somebody@example.invalid", "x", None);
        }
        else
        {
            world.Server.AddForeignRepository("somebody", "their-survey");
        }

        world.Server.Calls.Clear();
        var owner = world["owner"].Client;
        var admin = world["admin"].Client;

        (await Code(owner.PostAsJsonAsync("/api/v1/me/git-account", new { username = world.Unique("owner") }))).ShouldBe(GitAccessCodes.ServerInUse);
        (await Code(world.PostHostedAsync(cave, world.Unique("refused")))).ShouldBe(GitAccessCodes.ServerInUse);
        (await Code(admin.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/v1/admin/git-server/repositories/their-survey")
        {
            Content = JsonContent.Create(new { confirm = "their-survey" }),
        }))).ShouldBe(GitAccessCodes.ServerInUse);
        (await Code(admin.PostAsJsonAsync($"/api/v1/admin/git-server/repositories/their-survey/caves/{cave}/remove", new { confirm = "their-survey" })))
            .ShouldBe(GitAccessCodes.ServerInUse);
        (await owner.GetAsync("/api/v1/me/git-account")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/v1/admin/git-server")).GetProperty("inUseByOthers").GetBoolean().ShouldBeTrue();

        await world.SyncAsync();

        world.Server.Changes.ShouldBeEmpty();
        var state = await world.DbAsync(db => db.GitServerStates.SingleAsync());
        state.AdoptedAt.ShouldBeNull();
        state.LastSyncError.ShouldBe(GitAccessCodes.ServerInUse);
        state.LastSyncOkAt.ShouldBeNull();
        (await world.DbAsync(db => db.GitHostedRepositories.CountAsync())).ShouldBe(0);
    }

    [Fact]
    public async Task An_empty_server_is_taken_once_and_the_organisation_made()
    {
        await world.SyncAsync();

        var state = await world.DbAsync(db => db.GitServerStates.SingleAsync());
        var adopted = state.AdoptedAt.ShouldNotBeNull();
        state.LastSyncOkAt.ShouldNotBeNull();
        world.Server.Calls.ShouldContain(nameof(IGitServer.EnsureOrganizationAsync));

        // What is made afterwards by somebody else is the inventory's to close, not a reason to stop.
        world.Server.AddForeignRepository("somebody", "later");
        await world.SyncAsync();
        (await world.DbAsync(db => db.GitServerStates.SingleAsync())).AdoptedAt.ShouldBe(adopted);
        GitServerFindings.Read((await world.DbAsync(db => db.GitServerStates.SingleAsync())).Findings)
            .UnownedRepositories.ShouldBe(["somebody/later"]);
    }

    private static async Task<string?> Code(Task<HttpResponseMessage> response) => await PipelineRightsWorld.CodeAsync(await response);
}
