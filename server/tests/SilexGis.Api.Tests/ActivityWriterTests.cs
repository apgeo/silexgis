// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Activity;
using SilexGis.Infrastructure.Activity;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The activity log's writer, driven through its queue: acts land with what they were handed,
/// gather into sittings by person, context and idle time, find a sitting again after a restart,
/// and a batch the database refuses costs that batch and nothing after it.
/// </summary>
public sealed class ActivityWriterTests : IDisposable, IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly PostgresFixture postgres;
    private readonly SilexGisApiFactory factory;

    public ActivityWriterTests(PostgresFixture postgres)
    {
        this.postgres = postgres;
        factory = new SilexGisApiFactory(postgres.ConnectionString);
    }

    [Fact]
    public async Task An_act_is_written_with_what_it_was_handed_and_its_names_are_stored_once()
    {
        var who = SignedIn();
        var where = Browser("Firefox");
        var target = Guid.NewGuid();
        var trace = Guid.NewGuid();
        var changeSet = Guid.NewGuid();
        await WriteAsync(factory,
            new ActivityRecord(Noon, who, where, ActivityKind.Action, "UpdateCave")
            {
                Tab = 3, TargetType = "Cave", TargetId = target, Status = 200, DurationMs = 41,
                TraceId = trace, ChangeSetId = changeSet, Data = """{"count":2}""",
            },
            new ActivityRecord(Noon.AddMinutes(1), who, where, ActivityKind.Refused, "UpdateCave")
            {
                TargetType = "Cave", TargetId = target, Status = 403, ProblemCode = "forbidden",
            });

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var events = await db.ActivityEvents.AsNoTracking().Where(e => e.TargetId == target).OrderBy(e => e.At).ToListAsync();
        events.Count.ShouldBe(2);
        events[0].Kind.ShouldBe(ActivityKind.Action);
        events[0].Tab.ShouldBe((short)3);
        events[0].Status.ShouldBe((short)200);
        events[0].DurationMs.ShouldBe(41);
        events[0].TraceId.ShouldBe(trace);
        events[0].ChangeSetId.ShouldBe(changeSet);
        JsonDocument.Parse(events[0].Data!).RootElement.GetProperty("count").GetInt32().ShouldBe(2);
        events[1].ProblemCode.ShouldBe("forbidden");
        events[1].OperationId.ShouldBe(events[0].OperationId);
        (await db.ActivityOperations.CountAsync(o => o.Name == "UpdateCave")).ShouldBe(1);

        var session = await db.ActivitySessions.AsNoTracking().SingleAsync(s => s.Id == events[0].SessionId);
        events[1].SessionId.ShouldBe(session.Id);
        session.UserId.ShouldBe(who.UserId);
        session.SignInSession.ShouldBe(who.SignInSession);
        session.EventCount.ShouldBe(2);
        session.StartedAt.ShouldBe(Noon);
        session.LastAt.ShouldBe(Noon.AddMinutes(1));
        var context = await db.ActivityContexts.AsNoTracking().SingleAsync(c => c.Id == session.ContextId);
        context.Browser.ShouldBe("Firefox");
        context.Ip.ShouldBe(IPAddress.Parse("192.0.2.10"));
    }

    [Fact]
    public async Task A_sitting_ends_with_another_context_or_half_an_hour_of_nothing()
    {
        var who = SignedIn();
        await WriteAsync(factory,
            new ActivityRecord(Noon, who, Browser("Firefox"), ActivityKind.PageOpened, "OpenCave"),
            new ActivityRecord(Noon.AddMinutes(29), who, Browser("Firefox"), ActivityKind.PageOpened, "OpenCave"),
            new ActivityRecord(Noon.AddMinutes(30), who, Browser("Chrome"), ActivityKind.PageOpened, "OpenCave"),
            new ActivityRecord(Noon.AddMinutes(61), who, Browser("Firefox"), ActivityKind.PageOpened, "OpenCave"));

        var sessions = await SessionsOfAsync(factory, who);
        sessions.Select(s => s.EventCount).ShouldBe([2, 1, 1]);
        sessions.Select(s => s.ContextId).Distinct().Count().ShouldBe(2);
    }

    [Fact]
    public async Task A_node_started_afresh_carries_on_the_sitting_the_table_holds()
    {
        var who = SignedIn();
        await WriteAsync(factory, new ActivityRecord(Noon, who, Browser("Firefox"), ActivityKind.Action, "UpdateCave"));

        using (var restarted = new SilexGisApiFactory(postgres.ConnectionString))
        {
            await WriteAsync(restarted,
                new ActivityRecord(Noon.AddMinutes(10), who, Browser("Firefox"), ActivityKind.Action, "UpdateCave"));
        }

        var sessions = await SessionsOfAsync(factory, who);
        sessions.Count.ShouldBe(1);
        sessions[0].EventCount.ShouldBe(2);
        sessions[0].LastAt.ShouldBe(Noon.AddMinutes(10));
    }

    [Fact]
    public async Task A_visitor_and_the_server_have_sittings_of_their_own()
    {
        var visitor = new ActivityWho(VisitorKey: Guid.NewGuid().ToString("N")[..16]);
        var at = Noon.AddDays(2).AddSeconds(Random.Shared.Next(1000));
        await WriteAsync(factory,
            new ActivityRecord(at, visitor, Browser("Safari"), ActivityKind.Visit, "ReadPublishedTrip"),
            new ActivityRecord(at, ActivityWho.Server, ActivityWhere.ServerItself, ActivityKind.Job, "PruneActivity"));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var visitorSession = await db.ActivitySessions.AsNoTracking().SingleAsync(s => s.VisitorKey == visitor.VisitorKey);
        visitorSession.UserId.ShouldBeNull();
        (await db.ActivitySessions.AsNoTracking().CountAsync(s =>
            s.UserId == null && s.VisitorKey == null && s.SignInSession == null && s.StartedAt == at)).ShouldBe(1);
    }

    [Fact]
    public async Task A_batch_the_database_refuses_is_dropped_and_the_next_one_is_written()
    {
        var who = SignedIn();
        var queue = factory.Services.GetRequiredService<ActivityQueue>();
        queue.Enqueue(new ActivityRecord(Noon, who, Browser("Firefox"), ActivityKind.Action, "UpdateCave")
        {
            Data = "not json",
        });
        await queue.FlushAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30));
        await WriteAsync(factory, new ActivityRecord(Noon.AddMinutes(1), who, Browser("Firefox"), ActivityKind.Action, "UpdateCave"));

        var sessions = await SessionsOfAsync(factory, who);
        sessions.Count.ShouldBe(1);
        sessions[0].EventCount.ShouldBe(1);
        sessions[0].StartedAt.ShouldBe(Noon.AddMinutes(1));
    }

    public void Dispose() => factory.Dispose();

    private static ActivityWho SignedIn() => new(UserId: Guid.NewGuid(), SignInSession: Guid.NewGuid());

    private static ActivityWhere Browser(string name) =>
        new(ActivityClient.Web, IPAddress.Parse("192.0.2.10"), name, "130", "Linux", ActivityDeviceClass.Desktop, null, "ro");

    private static async Task WriteAsync(SilexGisApiFactory host, params ActivityRecord[] records)
    {
        var queue = host.Services.GetRequiredService<ActivityQueue>();
        foreach (var record in records)
        {
            queue.Enqueue(record).ShouldBeTrue();
        }

        await queue.FlushAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static async Task<List<SilexGis.Domain.Entities.ActivitySession>> SessionsOfAsync(
        SilexGisApiFactory host, ActivityWho who)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.ActivitySessions.AsNoTracking()
            .Where(s => s.SignInSession == who.SignInSession).OrderBy(s => s.StartedAt).ToListAsync();
    }
}
