// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Domain.Messaging;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The alarm when the git server's access has not been made right for three intervals: raised on the
/// age of the last good run whatever the cause — the lane not running at all, the server away, the
/// run failing — told once, and again only after a success; and the reconciliation's lane is its own,
/// so no other work delays it.
/// </summary>
/// <remarks>Every account is invented; the git server is a stand-in.</remarks>
public sealed class GitServerStalenessTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private static readonly TimeSpan Interval = new GitServerOptions().SyncInterval;

    private readonly GitAccessWorld world = new(postgres.ConnectionString);

    public void Dispose() => world.Dispose();

    [Fact]
    public async Task The_alarm_is_raised_with_the_lane_not_running_at_all()
    {
        var (admin, _) = await world.PersonAsync(Email("lane"), GlobalRoles.Admin);
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<GitServerSyncQueue>().NowAsync(CancellationToken.None);
        }

        // Watched for under three intervals: nothing yet.
        (await CheckAsync(DateTimeOffset.UtcNow - (Interval * 2))).ShouldBeFalse();
        (await NoticesAsync(admin)).ShouldBe(0);

        // The run was queued and never taken.
        (await CheckAsync(DateTimeOffset.UtcNow - (Interval * 4))).ShouldBeTrue();
        (await NoticesAsync(admin)).ShouldBe(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_alarm_is_raised_with_the_server_away_or_the_run_failing_once_and_again_only_after_a_success(bool away)
    {
        var (admin, _) = await world.PersonAsync(Email(away ? "away" : "failing"), GlobalRoles.Admin);
        await world.SyncAsync();
        (await State()).LastSyncOkAt.ShouldNotBeNull("the fixture: a good run first");
        await AgeLastGoodRunAsync();
        if (away)
        {
            world.Server.Down = true;
        }
        else
        {
            world.Server.Failing[nameof(IGitServer.ListAllRepositoriesAsync)] = GitServerFailure.Refused;
        }

        await world.SyncAsync();
        (await State()).LastSyncError.ShouldBe(away ? GitAccessCodes.ServerUnreachable : GitServerSyncHandler.FailedCode);
        (await CheckAsync(DateTimeOffset.UtcNow)).ShouldBeTrue();
        (await CheckAsync(DateTimeOffset.UtcNow)).ShouldBeFalse();
        await world.SyncAsync();
        (await NoticesAsync(admin)).ShouldBe(1);

        world.Server.Down = false;
        world.Server.Failing.Clear();
        await world.SyncAsync();
        (await CheckAsync(DateTimeOffset.UtcNow)).ShouldBeFalse();
        (await State()).SyncAlertLevel.ShouldBe((short)0);

        await AgeLastGoodRunAsync();
        (await CheckAsync(DateTimeOffset.UtcNow)).ShouldBeTrue();
        (await NoticesAsync(admin)).ShouldBe(2);
    }

    [Fact]
    public async Task A_busy_publishing_lane_and_a_busy_step_lane_do_not_delay_a_reconciliation()
    {
        await world.DbAsync(async db =>
        {
            var longAgo = DateTimeOffset.UtcNow.AddHours(-1);
            foreach (var kind in ProcessingJobKinds.PipelineLane.Concat(ProcessingJobKinds.PublishLane))
            {
                db.ProcessingJobs.Add(new ProcessingJob { Kind = kind, CreatedAt = longAgo });
            }

            db.ProcessingJobs.Add(new ProcessingJob { Kind = ProcessingJobKinds.GitServerSync });
            await db.SaveChangesAsync();
        });

        var claimed = await world.DbAsync(db => JobsSql.ClaimNextAsync(db, JobLane.GitServer, TimeSpan.FromMinutes(1), CancellationToken.None));

        var kind = await world.DbAsync(db => db.ProcessingJobs.Where(j => j.Id == claimed).Select(j => j.Kind).SingleAsync());
        kind.ShouldBe(ProcessingJobKinds.GitServerSync);
        JobLane.Pipeline.Kinds.ShouldNotContain(ProcessingJobKinds.GitServerSync);
        JobLane.Publish.Kinds.ShouldNotContain(ProcessingJobKinds.GitServerSync);
        JobLane.General.Kinds.ShouldContain(ProcessingJobKinds.GitServerSync, "the general lane leaves it alone");
        await world.DbAsync(db => db.ProcessingJobs
            .Where(j => ProcessingJobKinds.PipelineLane.Contains(j.Kind) || ProcessingJobKinds.PublishLane.Contains(j.Kind)).ExecuteDeleteAsync());
    }

    private static string Email(string stem) => $"stale-{stem}-{Guid.NewGuid():N}"[..30] + "@t.local";

    private async Task<bool> CheckAsync(DateTimeOffset watchedSince)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<GitServerStaleness>().CheckAsync(watchedSince, CancellationToken.None);
    }

    private Task<GitServerState> State() => world.DbAsync(db => db.GitServerStates.AsNoTracking().SingleAsync());

    private Task AgeLastGoodRunAsync() => world.DbAsync(db => db.GitServerStates.ExecuteUpdateAsync(
        s => s.SetProperty(x => x.LastSyncOkAt, DateTimeOffset.UtcNow - (Interval * 4))));

    private Task<int> NoticesAsync(Guid admin) => world.DbAsync(db => db.Notifications
        .CountAsync(n => n.RecipientUserId == admin && n.TemplateKey == MessageTemplateCatalog.NotifyGitServerStale));
}
