// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Api.Tests;

/// <summary>
/// Every token on the git server is one SilexGIS has a live row for: the tokens there are read
/// against the rows, and every one no confirmed, unrevoked, unexpired row names is deleted — at the
/// next reconciliation, at the hourly sweep, and all at once when an administrator revokes a
/// person's tokens.
/// </summary>
public sealed class GitTokenReconcileTests(PostgresFixture postgres) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly GitAccessWorld world = new(postgres.ConnectionString);

    [Fact]
    public async Task A_token_made_on_the_server_that_no_row_names_is_deleted_at_the_next_run_and_counted()
    {
        var (_, client, remoteId) = await world.PersonWithAccountAsync("reconcile-stray@test.local", "stray-holder");
        var (kept, _) = await GitAccessWorld.TokenAsync(client, "laptop");
        var stray = await world.Server.CreateTokenAsync(remoteId, "made-some-other-way", GitTokenAccess.Write, default);
        var restored = await world.Server.CreateTokenAsync(remoteId, GitTokenRules.RemoteName(Guid.CreateVersion7()), GitTokenAccess.Read, default);

        await world.SyncAsync();

        var left = await world.Server.ListTokensAsync(remoteId, default);
        left.ShouldHaveSingleItem().Name.ShouldBe(GitTokenRules.RemoteName(kept));
        left.ShouldNotContain(t => t.Id == stray.Id || t.Id == restored.Id);
        var state = await world.DbAsync(db => db.GitServerStates.SingleAsync());
        GitServerFindings.Read(state.Findings).TokensRemoved.ShouldBe(2);
        state.LastSyncOkAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_token_whose_row_is_pending_and_young_is_left()
    {
        var (id, _, remoteId) = await world.PersonWithAccountAsync("reconcile-young@test.local", "young-holder");
        var row = new GitToken { UserId = id, Name = "being-made", CreatedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddDays(30) };
        await world.DbAsync(async db => { db.GitTokens.Add(row); await db.SaveChangesAsync(); });
        await world.Server.CreateTokenAsync(remoteId, GitTokenRules.RemoteName(row.Id), GitTokenAccess.Read, default);

        await world.SyncAsync();

        (await world.Server.ListTokensAsync(remoteId, default)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task An_administrator_revoking_a_persons_tokens_deletes_every_token_of_the_account_rows_or_no_rows()
    {
        var (id, client, remoteId) = await world.PersonWithAccountAsync("reconcile-all@test.local", "revoked-holder");
        await GitAccessWorld.TokenAsync(client, "laptop");
        await GitAccessWorld.TokenAsync(client, "phone");
        await world.Server.CreateTokenAsync(remoteId, "made-some-other-way", GitTokenAccess.Write, default);
        var (_, member) = await world.PersonAsync("reconcile-member@test.local");
        var (_, admin) = await world.PersonAsync("reconcile-admin@test.local", GlobalRoles.Admin);

        (await member.PostAsync($"/api/v1/admin/git-server/accounts/{id}/revoke-tokens", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await world.Server.ListTokensAsync(remoteId, default)).Count.ShouldBe(3);

        (await admin.PostAsync($"/api/v1/admin/git-server/accounts/{id}/revoke-tokens", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await world.Server.ListTokensAsync(remoteId, default)).ShouldBeEmpty();
        (await world.DbAsync(db => db.GitTokens.Where(t => t.UserId == id).AllAsync(t => t.RevokedAt != null))).ShouldBeTrue();
        (await world.DbAsync(db => db.Notifications.CountAsync(n => n.RecipientUserId == id
            && n.TemplateKey == SilexGis.Domain.Messaging.MessageTemplateCatalog.NotifyGitTokenRevoked))).ShouldBe(2);
        (await admin.PostAsync($"/api/v1/admin/git-server/accounts/{Guid.CreateVersion7()}/revoke-tokens", null))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_sweep_ends_a_token_on_its_date_deletes_a_revoked_one_left_behind_and_clears_old_rows()
    {
        var (id, client, remoteId) = await world.PersonWithAccountAsync("reconcile-sweep@test.local", "swept-holder");
        var (expiring, _) = await GitAccessWorld.TokenAsync(client, "expiring");
        var (revoked, _) = await GitAccessWorld.TokenAsync(client, "revoked-while-away");
        var (live, _) = await GitAccessWorld.TokenAsync(client, "live");

        // One reaches its date; one is revoked while the server is away, so only its mark is made.
        await world.DbAsync(db => db.GitTokens.Where(t => t.Id == expiring)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        world.Server.Down = true;
        (await client.DeleteAsync($"/api/v1/me/git-tokens/{revoked}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        world.Server.Down = false;
        (await world.Server.ListTokensAsync(remoteId, default)).Count.ShouldBe(3);

        await world.SweepAsync();

        (await world.Server.ListTokensAsync(remoteId, default)).ShouldHaveSingleItem().Name.ShouldBe(GitTokenRules.RemoteName(live));

        // Rows of tokens ended more than ninety days ago go.
        await world.DbAsync(db => db.GitTokens.Where(t => t.Id == revoked)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.RevokedAt, DateTimeOffset.UtcNow.AddDays(-91))));
        await world.DbAsync(db => db.GitTokens.Where(t => t.Id == expiring)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.ExpiresAt, DateTimeOffset.UtcNow.AddDays(-91))));
        await world.SweepAsync();
        (await world.DbAsync(db => db.GitTokens.Where(t => t.UserId == id).Select(t => t.Id).ToListAsync())).ShouldBe([live]);
    }

    public void Dispose() => world.Dispose();
}
