// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;

namespace SilexGis.Api.Tests;

/// <summary>
/// A person's own account on the installation's git server: made under a name they choose and
/// nothing else of theirs, refused for a name the server does not take, closed with its tokens, and
/// left half-made by a failure only as a row the next reconciliation settles.
/// </summary>
public sealed class GitAccountEndpointsTests(PostgresFixture postgres) : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly GitAccessWorld world = new(postgres.ConnectionString);

    [Fact]
    public async Task An_account_is_made_under_the_chosen_name_with_a_no_reply_address_and_nothing_else_of_the_person()
    {
        var (id, client) = await world.PersonAsync("git-make@test.local");

        var before = await client.GetFromJsonAsync<JsonElement>("/api/v1/me/git-account");
        before.GetProperty("enabled").GetBoolean().ShouldBeTrue();
        before.GetProperty("account").ValueKind.ShouldBe(JsonValueKind.Null);
        before.GetProperty("publicUrl").GetString().ShouldBe(GitAccessWorld.PublicUrl);

        var made = await client.PostAsJsonAsync("/api/v1/me/git-account", new { username = "invented-caver" });
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        var body = await made.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("account").GetProperty("username").GetString().ShouldBe("invented-caver");
        body.GetProperty("account").GetProperty("state").GetString().ShouldBe("active");
        body.GetProperty("account").GetProperty("suspended").GetBoolean().ShouldBeFalse();

        var row = await world.DbAsync(db => db.GitAccounts.SingleAsync(a => a.UserId == id));
        row.State.ShouldBe(GitAccountState.Active);
        var remote = (await world.Server.ListUsersAsync(default)).Single(u => u.Id == row.RemoteId);
        remote.Username.ShouldBe("invented-caver");
        remote.Email.ShouldBe("invented-caver@users.git.invalid", "the sign-in address is not copied to the git server");
        remote.Administrator.ShouldBeFalse();

        (await client.PostAsJsonAsync("/api/v1/me/git-account", new { username = "another-name" }))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("explore")]
    [InlineData("silexgis-service")]
    [InlineData("Upper-Case")]
    [InlineData("two--hyphens")]
    [InlineData("-leading")]
    public async Task A_name_the_git_server_does_not_take_is_422_and_never_500(string username)
    {
        var (id, client) = await world.PersonAsync($"git-name-{Math.Abs(username.GetHashCode(StringComparison.Ordinal))}@test.local");

        var refused = await client.PostAsJsonAsync("/api/v1/me/git-account", new { username });

        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync());
        (await CodeAsync(refused)).ShouldBe(GitAccessCodes.AccountNameInvalid);
        (await world.DbAsync(db => db.GitAccounts.AnyAsync(a => a.UserId == id))).ShouldBeFalse();
        world.Server.Calls.ShouldNotContain(nameof(FakeGitServer.CreateUserAsync));
    }

    [Fact]
    public async Task A_name_taken_on_the_server_is_409_and_leaves_no_row()
    {
        // Taken after the first look, which would otherwise read the account as the server being in use.
        await world.SyncAsync();
        await world.Server.CreateUserAsync("taken-there", "taken-there@elsewhere.invalid", "x", default);
        var (id, client) = await world.PersonAsync("git-taken@test.local");

        var refused = await client.PostAsJsonAsync("/api/v1/me/git-account", new { username = "taken-there" });

        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(refused)).ShouldBe(GitAccessCodes.AccountNameTaken);
        (await world.DbAsync(db => db.GitAccounts.AnyAsync(a => a.UserId == id))).ShouldBeFalse();
    }

    [Fact]
    public async Task A_failure_between_the_row_and_the_server_leaves_a_pending_row_the_next_reconciliation_removes()
    {
        var (id, client) = await world.PersonAsync("git-lost@test.local");
        await world.SyncAsync();
        world.Server.Down = true;

        var failed = await client.PostAsJsonAsync("/api/v1/me/git-account", new { username = "lost-on-the-way" });

        failed.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await CodeAsync(failed)).ShouldBe(GitAccessCodes.ServerUnreachable);
        (await world.DbAsync(db => db.GitAccounts.SingleAsync(a => a.UserId == id))).State.ShouldBe(GitAccountState.Pending);

        world.Server.Down = false;
        await world.SyncAsync();
        (await world.DbAsync(db => db.GitAccounts.AnyAsync(a => a.UserId == id))).ShouldBeTrue("a pending row younger than a minute is left");

        await world.AgeAsync("git_accounts", "user_id", id);
        await world.SyncAsync();
        (await world.DbAsync(db => db.GitAccounts.AnyAsync(a => a.UserId == id))).ShouldBeFalse();
    }

    [Fact]
    public async Task A_pending_row_whose_account_was_made_is_finished_by_the_next_reconciliation()
    {
        var (id, client) = await world.PersonAsync("git-half@test.local");
        await world.SyncAsync();
        world.Server.Down = true;
        (await client.PostAsJsonAsync("/api/v1/me/git-account", new { username = "made-unanswered" }))
            .StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        world.Server.Down = false;

        // The account was made; only the answer was lost.
        var made = await world.Server.CreateUserAsync("made-unanswered", "made-unanswered@users.git.invalid", "x", default);
        await world.AgeAsync("git_accounts", "user_id", id);
        await world.SyncAsync();

        var row = await world.DbAsync(db => db.GitAccounts.SingleAsync(a => a.UserId == id));
        row.State.ShouldBe(GitAccountState.Active);
        row.RemoteId.ShouldBe(made.Id);
        (await world.Server.ListUsersAsync(default)).ShouldContain(u => u.Id == made.Id);
    }

    [Fact]
    public async Task Closing_revokes_every_token_and_removes_the_account_from_the_server()
    {
        var (id, client, remoteId) = await world.PersonWithAccountAsync("git-close@test.local", "closing-caver");
        await GitAccessWorld.TokenAsync(client, "laptop");

        (await client.DeleteAsync("/api/v1/me/git-account")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await world.DbAsync(db => db.GitAccounts.AnyAsync(a => a.UserId == id))).ShouldBeFalse();
        (await world.Server.ListUsersAsync(default)).ShouldNotContain(u => u.Id == remoteId);
        (await client.DeleteAsync("/api/v1/me/git-account")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Closing_while_the_server_is_away_leaves_a_closing_row_the_reconciliation_finishes()
    {
        var (id, client, remoteId) = await world.PersonWithAccountAsync("git-close-later@test.local", "closing-later");
        await GitAccessWorld.TokenAsync(client, "laptop");
        world.Server.Down = true;

        (await client.DeleteAsync("/api/v1/me/git-account")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await world.DbAsync(db => db.GitAccounts.SingleAsync(a => a.UserId == id))).State.ShouldBe(GitAccountState.Closing);
        (await world.DbAsync(db => db.GitTokens.AllAsync(t => t.UserId != id || t.RevokedAt != null))).ShouldBeTrue();

        world.Server.Down = false;
        await world.SyncAsync();
        (await world.DbAsync(db => db.GitAccounts.AnyAsync(a => a.UserId == id))).ShouldBeFalse();
        (await world.Server.ListUsersAsync(default)).ShouldNotContain(u => u.Id == remoteId);
    }

    [Fact]
    public async Task A_server_found_in_use_answers_every_route_but_the_two_reads_with_its_code()
    {
        var (_, client) = await world.PersonAsync("git-in-use@test.local");
        await world.Server.CreateUserAsync("somebody-elses", "somebody@elsewhere.invalid", "x", default);
        await world.SyncAsync();
        world.Server.Calls.Clear();

        var refused = await client.PostAsJsonAsync("/api/v1/me/git-account", new { username = "too-late" });
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CodeAsync(refused)).ShouldBe(GitAccessCodes.ServerInUse);
        (await client.GetAsync("/api/v1/me/git-account")).StatusCode.ShouldBe(HttpStatusCode.OK);
        world.Server.Calls.ShouldNotContain(nameof(FakeGitServer.CreateUserAsync));
    }

    [Fact]
    public async Task Nobody_signed_out_reaches_them()
    {
        using var anonymous = world.Factory.CreateClient();
        (await anonymous.GetAsync("/api/v1/me/git-account")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsJsonAsync("/api/v1/me/git-account", new { username = "nobody-here" }))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.DeleteAsync("/api/v1/me/git-account")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task No_route_of_the_git_server_answers_or_takes_a_password()
    {
        using var client = world.Factory.CreateClient();
        var document = await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        var gitPaths = document.GetProperty("paths").EnumerateObject()
            .Where(p => p.Name.Contains("git", StringComparison.OrdinalIgnoreCase))
            .ToList();

        gitPaths.ShouldNotBeEmpty();
        foreach (var path in gitPaths)
        {
            path.Name.ShouldNotContain("password", Case.Insensitive);
            path.Value.GetRawText().ShouldNotContain("password", Case.Insensitive, path.Name);
        }

        foreach (var schema in document.GetProperty("components").GetProperty("schemas").EnumerateObject()
            .Where(s => s.Name.StartsWith("Git", StringComparison.Ordinal)))
        {
            schema.Value.GetRawText().ShouldNotContain("password", Case.Insensitive, schema.Name);
        }
    }

    [Fact]
    public async Task The_account_export_carries_the_git_account_and_the_tokens_names_and_never_a_token()
    {
        var (id, client, _) = await world.PersonWithAccountAsync("git-export@test.local", "exported-caver");
        var (_, secret) = await GitAccessWorld.TokenAsync(client, "export-laptop");

        var requested = await client.PostAsync("/api/v1/me/data-export/", null);
        var exportId = JsonDocument.Parse(await requested.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();
        var jobId = await world.DbAsync(db => db.ProcessingJobs
            .Where(j => j.Kind == ProcessingJobKinds.AccountDataExport && j.RequestedBy == id)
            .OrderByDescending(j => j.Id).Select(j => j.Id).FirstAsync());
        await QueuedJob.RunAsync(world.Factory.Services, jobId);

        var download = await client.GetAsync($"/api/v1/me/data-export/{exportId}/download");
        download.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var archive = new ZipArchive(await download.Content.ReadAsStreamAsync());
        var entry = archive.GetEntry("git-access.json").ShouldNotBeNull();
        using var reader = new StreamReader(entry.Open());
        var text = await reader.ReadToEndAsync();
        text.ShouldContain("exported-caver");
        text.ShouldContain("export-laptop");
        text.ShouldNotContain(secret);
    }

    public void Dispose() => world.Dispose();

    private static async Task<string?> CodeAsync(HttpResponseMessage answer) =>
        (await answer.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var code) ? code.GetString() : null;
}
