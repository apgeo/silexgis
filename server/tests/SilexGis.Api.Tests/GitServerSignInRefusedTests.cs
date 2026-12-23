// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Core;
using Serilog.Events;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.GitServer;

namespace SilexGis.Api.Tests;

/// <summary>
/// When the git server refuses SilexGIS's own account — a password changed and an older server
/// volume restored, or the account no longer an administrator — it is said, in one code: the
/// routes answer it rather than failing, the state row and the administration page carry it, and
/// the reconciliation is queued again rather than dying.
/// </summary>
/// <remarks>Every account is invented; the git server is a stand-in.</remarks>
public sealed class GitServerSignInRefusedTests : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly LogCapture logs = new();
    private readonly GitAccessWorld world;

    public GitServerSignInRefusedTests(PostgresFixture postgres)
    {
        var captured = logs;
        world = new GitAccessWorld(postgres.ConnectionString, more: services => services.AddSingleton<ILogEventSink>(captured));
    }

    [Fact]
    public async Task A_refused_service_account_is_answered_with_its_code_written_to_the_state_and_shown_to_administrators()
    {
        var (_, client, _) = await world.PersonWithAccountAsync("refused-person@test.local", "refused-person");
        var (_, admin) = await world.PersonAsync("refused-admin@test.local", SilexGis.Domain.GlobalRoles.Admin);
        (await client.GetAsync("/api/v1/me/git-tokens")).StatusCode.ShouldBe(HttpStatusCode.OK, "the fixture: it answers before");

        // As after a restart: the process holds no token of its own, and the password is refused.
        RefuseServiceAccount();

        var tokens = await client.GetAsync("/api/v1/me/git-tokens");
        tokens.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, await tokens.Content.ReadAsStringAsync());
        (await PipelineRightsWorld.CodeAsync(tokens)).ShouldBe(GitAccessCodes.SignInRefused);
        (await world.DbAsync(db => db.GitServerStates.SingleAsync())).LastSyncError.ShouldBe(GitAccessCodes.SignInRefused);
        var state = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/git-server");
        state.GetProperty("lastSyncError").GetString().ShouldBe(GitAccessCodes.SignInRefused);
    }

    [Fact]
    public async Task The_reconciliation_records_the_refusal_and_is_queued_again()
    {
        await world.PersonWithAccountAsync("refused-sync@test.local", "refused-sync");
        await world.SyncAsync();
        var okBefore = (await world.DbAsync(db => db.GitServerStates.SingleAsync())).LastSyncOkAt;
        await world.DbAsync(db => db.ProcessingJobs.Where(j => j.Kind == ProcessingJobKinds.GitServerSync).ExecuteDeleteAsync());
        RefuseServiceAccount();
        var before = DateTimeOffset.UtcNow;

        await world.SyncAsync();
        await world.SweepAsync();

        var state = await world.DbAsync(db => db.GitServerStates.SingleAsync());
        state.LastSyncError.ShouldBe(GitAccessCodes.SignInRefused);
        state.LastSyncAt.ShouldNotBeNull().ShouldBeGreaterThanOrEqualTo(before.AddSeconds(-1));
        state.LastSyncOkAt.ShouldBe(okBefore);
        (await world.DbAsync(db => db.ProcessingJobs.CountAsync(j => j.Kind == ProcessingJobKinds.GitServerSync && j.Status == ProcessingJobStatus.Queued)))
            .ShouldBe(1);

        world.Server.Unauthorized = false;
        await world.SyncAsync();
        (await world.DbAsync(db => db.GitServerStates.SingleAsync())).LastSyncError.ShouldBeNull();
    }

    [Fact]
    public async Task A_refusal_is_said_once_as_a_warning_while_it_lasts_and_never_as_an_error()
    {
        await world.PersonWithAccountAsync("refused-log@test.local", "refused-log");
        RefuseServiceAccount();
        logs.Clear();

        for (var look = 0; look < 3; look++)
        {
            await using var scope = world.Factory.Services.CreateAsyncScope();
            (await scope.ServiceProvider.GetRequiredService<GitServerBootstrap>().EnsureAsync(CancellationToken.None))
                .ShouldBe(GitServerStanding.SignInRefused);
        }

        await world.SyncAsync();

        logs.Events.ShouldNotContain(e => e.Level >= LogEventLevel.Error);
        logs.Events.Count(e => e.Level == LogEventLevel.Warning && e.RenderMessage().Contains("refused SilexGIS's own account", StringComparison.Ordinal))
            .ShouldBe(1);
    }

    public void Dispose() => world.Dispose();

    private void RefuseServiceAccount()
    {
        world.Factory.Services.GetRequiredService<GitServiceSession>().Forget();
        world.Server.Unauthorized = true;
    }
}
