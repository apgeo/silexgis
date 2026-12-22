// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.Identity;

namespace SilexGis.Api.Tests;

/// <summary>
/// A person's standing in SilexGIS reaches their git account: a temporary lock suspends it — sign-in
/// refused, tokens kept, restored as it was when the lock ends — and a closure (an administrator's
/// lock, a deleted account) ends it, its tokens deleted on the server and their rows revoked.
/// </summary>
public sealed class AccountStandingGitTests(PostgresFixture postgres) : IDisposable, IClassFixture<PostgresFixture>
{
    private const string Login = "/api/v1/auth/login";

    private readonly GitAccessWorld world = new(postgres.ConnectionString);

    [Fact]
    public async Task Five_wrong_passwords_suspend_the_git_account_and_the_lock_ending_restores_it_with_its_tokens()
    {
        const string email = "standing-lockout@test.local";
        var (id, client, remoteId) = await world.PersonWithAccountAsync(email, "locked-out");
        var (token, _) = await GitAccessWorld.TokenAsync(client, "laptop");
        using var anonymous = world.Factory.CreateClient();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await anonymous.PostAsJsonAsync(Login, new { email, password = "not-the-password-1" });
        }

        (await LockoutEndAsync(id)).ShouldNotBeNull().ShouldBeGreaterThan(DateTimeOffset.UtcNow);

        await world.SyncAsync();

        var user = (await world.Server.ListUsersAsync(default)).Single(u => u.Id == remoteId);
        user.SignInAllowed.ShouldBeFalse();
        (await world.Server.ListTokensAsync(remoteId, default)).ShouldHaveSingleItem().Name.ShouldBe(GitTokenRules.RemoteName(token));
        (await world.DbAsync(db => db.GitTokens.SingleAsync(t => t.Id == token))).RevokedAt.ShouldBeNull();

        await SetLockoutEndAsync(id, DateTimeOffset.UtcNow.AddSeconds(-1));
        await world.SyncAsync();

        (await world.Server.ListUsersAsync(default)).Single(u => u.Id == remoteId).SignInAllowed.ShouldBeTrue();
        (await world.Server.ListTokensAsync(remoteId, default)).ShouldHaveSingleItem().Name.ShouldBe(GitTokenRules.RemoteName(token));
    }

    [Fact]
    public async Task An_administrators_lock_closes_the_git_account_deleting_its_tokens_and_queues_the_run_itself()
    {
        var (id, client, remoteId) = await world.PersonWithAccountAsync("standing-closed@test.local", "closed-out");
        var (token, _) = await GitAccessWorld.TokenAsync(client, "laptop");
        var (_, admin) = await world.PersonAsync("standing-admin@test.local", GlobalRoles.Admin);

        (await admin.PutAsJsonAsync($"/api/v1/users/{id}", new { locked = true })).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await QueuedSyncsAsync()).ShouldBe(1);
        await world.SyncAsync();

        (await world.Server.ListUsersAsync(default)).Single(u => u.Id == remoteId).SignInAllowed.ShouldBeFalse();
        (await world.Server.ListTokensAsync(remoteId, default)).ShouldBeEmpty();
        (await world.DbAsync(db => db.GitTokens.SingleAsync(t => t.Id == token))).RevokedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_deleted_account_has_its_git_account_deleted_by_the_run_its_deletion_queues()
    {
        var (id, _, remoteId) = await world.PersonWithAccountAsync("standing-deleted@test.local", "deleted-out");
        var (_, admin) = await world.PersonAsync("standing-deleter@test.local", GlobalRoles.Admin);

        (await admin.DeleteAsync($"/api/v1/users/{id}")).IsSuccessStatusCode.ShouldBeTrue();

        (await QueuedSyncsAsync()).ShouldBe(1);
        await world.SyncAsync();

        (await world.Server.ListUsersAsync(default)).ShouldNotContain(u => u.Id == remoteId);
    }

    [Theory]
    [InlineData(23, true)]
    [InlineData(25, false)]
    public async Task A_lock_of_up_to_a_day_is_a_suspension_and_a_longer_one_a_closure(int hours, bool tokensKept)
    {
        var (id, client, remoteId) = await world.PersonWithAccountAsync($"standing-{hours}h@test.local", $"locked-{hours}h");
        await GitAccessWorld.TokenAsync(client, "laptop");
        await SetLockoutEndAsync(id, DateTimeOffset.UtcNow.AddHours(hours));

        await world.SyncAsync();

        (await world.Server.ListUsersAsync(default)).Single(u => u.Id == remoteId).SignInAllowed.ShouldBeFalse();
        (await world.Server.ListTokensAsync(remoteId, default)).Count.ShouldBe(tokensKept ? 1 : 0);
    }

    public void Dispose() => world.Dispose();

    private Task<int> QueuedSyncsAsync() => world.DbAsync(db => db.ProcessingJobs.CountAsync(j =>
        j.Kind == ProcessingJobKinds.GitServerSync && j.Status == ProcessingJobStatus.Queued));

    private Task<DateTimeOffset?> LockoutEndAsync(Guid id) => world.DbAsync(async db => (await db.Users.SingleAsync(u => u.Id == id)).LockoutEnd);

    private async Task SetLockoutEndAsync(Guid id, DateTimeOffset end)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SilexGisUser>>();
        var user = (await users.FindByIdAsync(id.ToString()))!;
        (await users.SetLockoutEndDateAsync(user, end)).Succeeded.ShouldBeTrue();
    }
}
