// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Core;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.GitAccess;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Notifications;

namespace SilexGis.Api.Tests;

/// <summary>
/// A person's git tokens: made by the git server and shown once, in one answer and nowhere else;
/// listed without it; revoked; bounded in number and in life; and a failure half-way leaves only
/// a row the sweep clears, with whatever token carries its name.
/// </summary>
public sealed class GitTokenEndpointsTests : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly LogCapture logs = new();
    private readonly GitAccessWorld world;

    public GitTokenEndpointsTests(PostgresFixture postgres)
    {
        var captured = logs;
        world = new GitAccessWorld(
            postgres.ConnectionString,
            new Dictionary<string, string?> { ["Pipeline:GitServer:MaxTokensPerAccount"] = "3" },
            services => services.AddSingleton<ILogEventSink>(captured));
    }

    [Fact]
    public async Task A_token_is_made_with_one_scope_shown_once_and_listed_without_its_secret()
    {
        var (id, client, remoteId) = await world.PersonWithAccountAsync("token-make@test.local", "token-maker");

        var made = await client.PostAsJsonAsync("/api/v1/me/git-tokens", new { name = "laptop", access = "write", expiresInDays = 90 });

        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        made.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var body = await made.Content.ReadFromJsonAsync<JsonElement>();
        var secret = body.GetProperty("secret").GetString()!;
        body.GetProperty("token").GetProperty("lastEight").GetString().ShouldBe(secret[^8..]);
        body.GetProperty("token").GetProperty("access").GetString().ShouldBe("write");

        var onServer = (await world.Server.ListTokensAsync(remoteId, default)).ShouldHaveSingleItem();
        onServer.Scopes.ShouldBe(["write:repository"]);
        onServer.Name.ShouldBe(GitTokenRules.RemoteName(body.GetProperty("token").GetProperty("id").GetGuid()));

        var list = await client.GetAsync("/api/v1/me/git-tokens");
        var listed = await list.Content.ReadAsStringAsync();
        listed.ShouldContain("laptop");
        listed.ShouldNotContain(secret);

        (await world.DbAsync(db => db.Notifications.CountAsync(n => n.RecipientUserId == id
            && n.TemplateKey == MessageTemplateCatalog.NotifyGitTokenCreated
            && n.Category == NotificationCategory.SecurityAlerts))).ShouldBe(1);
    }

    [Fact]
    public async Task The_secret_is_in_its_one_answer_and_in_no_other_answer_no_log_line_no_audit_record_and_no_row()
    {
        var (_, client, _) = await world.PersonWithAccountAsync("token-secret@test.local", "token-keeper");
        logs.Clear();

        var made = await client.PostAsJsonAsync("/api/v1/me/git-tokens", new { name = "workstation", access = "read" });
        var secret = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString()!;
        secret.Length.ShouldBeGreaterThanOrEqualTo(20);

        (await (await client.GetAsync("/api/v1/me/git-tokens")).Content.ReadAsStringAsync()).ShouldNotContain(secret);
        (await (await client.GetAsync("/api/v1/me/git-account")).Content.ReadAsStringAsync()).ShouldNotContain(secret);
        logs.Lines.ShouldNotContain(l => l.Contains(secret, StringComparison.Ordinal));
        logs.Events.SelectMany(e => e.Properties.Values).ShouldNotContain(v => v.ToString().Contains(secret, StringComparison.Ordinal));
        (await world.RowsHoldingAsync(secret)).ShouldBe(0, "no table — rows, notices, audit, activity — holds the secret");
        (await world.RowsHoldingAsync(secret[..16])).ShouldBe(0, "nor any part of it long enough to matter");
    }

    [Fact]
    public async Task A_label_a_lifetime_and_the_number_held_are_bounded()
    {
        var (_, client, _) = await world.PersonWithAccountAsync("token-bounds@test.local", "token-bounded");

        (await client.PostAsJsonAsync("/api/v1/me/git-tokens", new { name = " ", access = "read" }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var lifetime = await client.PostAsJsonAsync("/api/v1/me/git-tokens", new { name = "forever", access = "read", expiresInDays = 3650 });
        lifetime.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await CodeAsync(lifetime)).ShouldBe(GitAccessCodes.TokenLifetimeInvalid);

        await GitAccessWorld.TokenAsync(client, "one");
        var twice = await client.PostAsJsonAsync("/api/v1/me/git-tokens", new { name = "one", access = "read" });
        twice.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(twice)).ShouldBe(GitAccessCodes.TokenNameTaken);

        await GitAccessWorld.TokenAsync(client, "two");
        await GitAccessWorld.TokenAsync(client, "three");
        var over = await client.PostAsJsonAsync("/api/v1/me/git-tokens", new { name = "four", access = "read" });
        over.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(over)).ShouldBe(GitAccessCodes.TokenLimit);
    }

    [Fact]
    public async Task Without_a_git_account_there_is_no_token_to_make()
    {
        var (_, client) = await world.PersonAsync("token-no-account@test.local");

        var refused = await client.PostAsJsonAsync("/api/v1/me/git-tokens", new { name = "laptop", access = "read" });

        refused.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CodeAsync(refused)).ShouldBe(GitAccessCodes.AccountNotFound);
    }

    [Fact]
    public async Task A_token_is_revoked_by_its_holder_and_another_persons_is_not_found()
    {
        var (id, client, remoteId) = await world.PersonWithAccountAsync("token-revoke@test.local", "token-revoker");
        var (_, other, _) = await world.PersonWithAccountAsync("token-other@test.local", "token-other");
        var (tokenId, _) = await GitAccessWorld.TokenAsync(client, "laptop");

        var stranger = await other.DeleteAsync($"/api/v1/me/git-tokens/{tokenId}");
        stranger.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await CodeAsync(stranger)).ShouldBe(GitAccessCodes.TokenNotFound);
        (await world.Server.ListTokensAsync(remoteId, default)).Count.ShouldBe(1);

        (await client.DeleteAsync($"/api/v1/me/git-tokens/{tokenId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await world.Server.ListTokensAsync(remoteId, default)).ShouldBeEmpty();
        (await world.DbAsync(db => db.GitTokens.SingleAsync(t => t.Id == tokenId))).RevokedAt.ShouldNotBeNull();
        (await world.DbAsync(db => db.Notifications.CountAsync(n => n.RecipientUserId == id
            && n.TemplateKey == MessageTemplateCatalog.NotifyGitTokenRevoked))).ShouldBe(1);
    }

    [Fact]
    public async Task A_failure_between_the_row_and_the_server_leaves_a_pending_row_the_sweep_removes_with_its_token()
    {
        var (id, client, remoteId) = await world.PersonWithAccountAsync("token-lost@test.local", "token-lost");
        world.Server.Down = true;

        var failed = await client.PostAsJsonAsync("/api/v1/me/git-tokens", new { name = "lost", access = "write" });
        failed.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        var pending = await world.DbAsync(db => db.GitTokens.SingleAsync(t => t.UserId == id));
        pending.RemoteId.ShouldBeNull();

        // The token was made after all; only the answer was lost.
        world.Server.Down = false;
        await world.Server.CreateTokenAsync(remoteId, GitTokenRules.RemoteName(pending.Id), GitTokenAccess.Write, default);
        await world.SweepAsync();
        (await world.Server.ListTokensAsync(remoteId, default)).Count.ShouldBe(1, "a pending row younger than a minute keeps its token");

        await world.AgeAsync("git_tokens", "id", pending.Id);
        await world.SweepAsync();
        (await world.Server.ListTokensAsync(remoteId, default)).ShouldBeEmpty();
        (await world.DbAsync(db => db.GitTokens.AnyAsync(t => t.UserId == id))).ShouldBeFalse();
    }

    [Fact]
    public async Task Nobody_signed_out_reaches_them()
    {
        using var anonymous = world.Factory.CreateClient();
        (await anonymous.GetAsync("/api/v1/me/git-tokens")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsJsonAsync("/api/v1/me/git-tokens", new { name = "x", access = "read" }))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.DeleteAsync($"/api/v1/me/git-tokens/{Guid.CreateVersion7()}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    public void Dispose() => world.Dispose();

    private static async Task<string?> CodeAsync(HttpResponseMessage answer) =>
        (await answer.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var code) ? code.GetString() : null;
}
