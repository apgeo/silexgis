// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Api.Tests;

/// <summary>
/// An account SilexGIS made whose person is gone is a leftover the reconciliation deletes; when the
/// git server will not delete it, its sign-in is forbidden all the same, so its tokens stop working
/// meanwhile.
/// </summary>
/// <remarks>Every account is invented; the git server is a stand-in.</remarks>
public sealed class GitAccountLeftoverTests : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly GitAccessWorld world;

    public GitAccountLeftoverTests(PostgresFixture postgres) => world = new GitAccessWorld(postgres.ConnectionString);

    [Fact]
    public async Task A_leftover_the_server_will_not_delete_is_shut_out()
    {
        var (id, _, remoteId) = await world.PersonWithAccountAsync("leftover@test.local", "leftover-person");
        await world.DbAsync(db => db.GitAccounts.Where(a => a.UserId == id).ExecuteDeleteAsync());
        world.Server.Failing[nameof(IGitServer.DeleteUserAsync)] = GitServerFailure.Refused;

        await world.SyncAsync();

        (await world.Server.ListUsersAsync(default)).Single(u => u.Id == remoteId).SignInAllowed.ShouldBeFalse();
    }

    public void Dispose() => world.Dispose();
}
