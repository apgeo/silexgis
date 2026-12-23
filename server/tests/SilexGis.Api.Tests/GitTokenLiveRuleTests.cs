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
/// One rule says which of a person's tokens are live, and the cap, the label and the list all ask
/// it: a token that ended, or one the git server never made, holds neither a place in the cap nor
/// its label — the person sees no such token, and has none to revoke.
/// </summary>
/// <remarks>Every account and token is invented; the git server is a stand-in.</remarks>
public sealed class GitTokenLiveRuleTests : IDisposable, IClassFixture<PostgresFixture>
{
    private const int Cap = 3;
    private readonly GitAccessWorld world;

    public GitTokenLiveRuleTests(PostgresFixture postgres) => world = new GitAccessWorld(
        postgres.ConnectionString,
        new Dictionary<string, string?> { ["Pipeline:GitServer:MaxTokensPerAccount"] = Cap.ToString(System.Globalization.CultureInfo.InvariantCulture) });

    [Fact]
    public async Task An_ended_tokens_label_is_taken_again_the_same_day()
    {
        var (id, client, _) = await world.PersonWithAccountAsync("live-label@test.local", "live-label");
        await GitAccessWorld.TokenAsync(client, "laptop");
        await EndAllAsync(id);

        var again = await client.PostAsJsonAsync("/api/v1/me/git-tokens", new { name = "laptop", access = "read" });

        again.StatusCode.ShouldBe(HttpStatusCode.Created, await again.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Ended_tokens_do_not_fill_the_cap()
    {
        var (id, client, _) = await world.PersonWithAccountAsync("live-cap@test.local", "live-cap");
        for (var i = 0; i < Cap; i++)
        {
            await GitAccessWorld.TokenAsync(client, $"old-{i}");
        }

        (await PipelineRightsWorld.CodeAsync(await client.PostAsJsonAsync("/api/v1/me/git-tokens", new { name = "one-more", access = "read" })))
            .ShouldBe(GitAccessCodes.TokenLimit, "the fixture: the cap holds while they live");
        await EndAllAsync(id);

        (await client.PostAsJsonAsync("/api/v1/me/git-tokens", new { name = "one-more", access = "read" })).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_token_the_server_did_not_make_leaves_its_label_free_at_once()
    {
        var (_, client, remoteId) = await world.PersonWithAccountAsync("live-failed@test.local", "live-failed");
        world.Server.Failing[nameof(IGitServer.CreateTokenAsync)] = GitServerFailure.Unreachable;
        (await client.PostAsJsonAsync("/api/v1/me/git-tokens", new { name = "desktop", access = "write" })).StatusCode
            .ShouldBe(HttpStatusCode.ServiceUnavailable);
        world.Server.Failing.Clear();

        var again = await client.PostAsJsonAsync("/api/v1/me/git-tokens", new { name = "desktop", access = "write" });

        again.StatusCode.ShouldBe(HttpStatusCode.Created, await again.Content.ReadAsStringAsync());
        (await world.Server.ListTokensAsync(remoteId, default)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task The_reconciliation_marks_an_ended_token_so_it_leaves_the_live_rows()
    {
        var (id, client, remoteId) = await world.PersonWithAccountAsync("live-sync@test.local", "live-sync");
        await GitAccessWorld.TokenAsync(client, "phone");
        await world.DbAsync(db => db.GitTokens.Where(t => t.UserId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.CreatedAt, DateTimeOffset.UtcNow.AddDays(-2)).SetProperty(t => t.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-5))));

        await world.SyncAsync();

        (await world.Server.ListTokensAsync(remoteId, default)).ShouldBeEmpty();
        (await world.DbAsync(db => db.GitTokens.CountAsync(t => t.UserId == id && t.RevokedAt == null))).ShouldBe(0);
    }

    public void Dispose() => world.Dispose();

    private Task EndAllAsync(Guid userId) => world.DbAsync(db => db.GitTokens.Where(t => t.UserId == userId)
        .ExecuteUpdateAsync(s => s.SetProperty(t => t.CreatedAt, DateTimeOffset.UtcNow.AddDays(-2)).SetProperty(t => t.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-5))));
}
