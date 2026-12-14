// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Activity;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Activity;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The activity log's pruning pass: each kind goes when its own time is up, a sitting goes with
/// its last act, and a context with its last sitting — while what is still within its time stays.
/// </summary>
public sealed class ActivityPruneTests : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;

    public ActivityPruneTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString,
            new Dictionary<string, string?> { ["ActivityLog:KeepPagesDays"] = "30" });

    [Fact]
    public async Task Each_kind_goes_when_its_time_is_up_and_what_named_only_it_goes_with_it()
    {
        var now = DateTimeOffset.UtcNow;
        var old = new ActivityWho(UserId: Guid.NewGuid(), SignInSession: Guid.NewGuid());
        var recent = new ActivityWho(UserId: Guid.NewGuid(), SignInSession: Guid.NewGuid());
        var oldPlace = new ActivityWhere(ActivityClient.Web, IPAddress.Parse("198.51.100.7"), $"Old {Guid.NewGuid():N}"[..30]);
        var place = new ActivityWhere(ActivityClient.Web, IPAddress.Parse("198.51.100.8"));

        var queue = factory.Services.GetRequiredService<ActivityQueue>();
        queue.Enqueue(new ActivityRecord(now.AddDays(-400), old, oldPlace, ActivityKind.Action, "caverCreate"));
        queue.Enqueue(new ActivityRecord(now.AddDays(-40), recent, place, ActivityKind.PageOpened, "OpenCave"));
        queue.Enqueue(new ActivityRecord(now.AddDays(-40), recent, place, ActivityKind.Action, "caverUpdate"));
        await queue.FlushAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var handler = scope.ServiceProvider.GetServices<IProcessingJobHandler>()
                .Single(h => h.Kind == ProcessingJobKinds.ActivityLogPrune);
            await handler.ExecuteAsync(new ProcessingJob { Kind = ProcessingJobKinds.ActivityLogPrune },
                TestContext.Current.CancellationToken);
        }

        await using var read = factory.Services.CreateAsyncScope();
        var db = read.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        (await db.ActivitySessions.AnyAsync(s => s.SignInSession == old.SignInSession)).ShouldBeFalse();
        (await db.ActivityContexts.AnyAsync(c => c.Browser == oldPlace.Browser)).ShouldBeFalse();

        var kept = await db.ActivitySessions.SingleAsync(s => s.SignInSession == recent.SignInSession);
        (await db.ActivityEvents.Where(e => e.SessionId == kept.Id).Select(e => e.Kind).ToListAsync())
            .ShouldBe([ActivityKind.Action]);
    }

    public void Dispose() => factory.Dispose();
}
