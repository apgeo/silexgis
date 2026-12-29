// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Auth;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Workers;

namespace SilexGis.Api.Tests;

/// <summary>
/// The routes a build worker calls, played over HTTP by a client that is no worker program: the
/// recorded conversations, every refusal the protocol names, and what is left on disk and in the rows
/// after each. The rule of who may be sent which build has its own tests.
/// </summary>
/// <remarks>Every repository, cave and machine is invented; the files are the recorded conversations'.</remarks>
public sealed class PipelineWorkerApiTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PipelineRightsWorld world = null!;

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString, settings: WorkerWorld.On);
        await world.ForgetWorkersAsync();
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    public static TheoryData<string> Conversations => [.. WorkerConversation.Names];

    private static readonly (HttpMethod Method, string Path)[] Routes =
    [
        (HttpMethod.Post, "/hello"),
        (HttpMethod.Post, "/claim"),
        (HttpMethod.Get, "/waiting"),
        (HttpMethod.Get, $"/tasks/{Guid.Empty}/inputs/{new string('a', 64)}"),
        (HttpMethod.Post, $"/tasks/{Guid.Empty}/heartbeat"),
        (HttpMethod.Put, $"/tasks/{Guid.Empty}/outputs?path=invented"),
        (HttpMethod.Post, $"/tasks/{Guid.Empty}/complete"),
        (HttpMethod.Post, $"/tasks/{Guid.Empty}/fail"),
    ];

    [Fact]
    public async Task Switched_off_no_route_is_there_and_switched_on_none_is_open_without_a_workers_token()
    {
        var issued = await world.IssueAsync();
        var withdrawn = await world.IssueAsync();
        (await world["admin"].Client.DeleteAsync($"{WorkerWorld.Admin}/{withdrawn.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await using (var off = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString))
        {
            foreach (var token in new[] { null, issued.Token })
            {
                using var client = new WorkerRoutes(off, token);
                foreach (var (method, path) in Routes)
                {
                    using var response = await client.SendAsync(method, path, content: method == HttpMethod.Get ? null : WorkerRoutes.Json("{}"));
                    response.StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
                    (await PipelineRightsWorld.CodeAsync(response)).ShouldBe(WorkerProtocol.Disabled, path);
                }
            }
        }

        var bodies = new HashSet<string>();
        foreach (var token in new[] { null, "not a token", WorkerTokens.Mint().Token, withdrawn.Token, "sgr_" + issued.Token[4..] })
        {
            using var client = new WorkerRoutes(world, token);
            foreach (var (method, path) in Routes)
            {
                using var response = await client.SendAsync(method, path, content: method == HttpMethod.Get ? null : WorkerRoutes.Json("{}"));
                response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, path);
                var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
                body.Remove("traceId");
                bodies.Add(body.ToJsonString());
            }
        }

        // An account's session is no worker's token either.
        using (var response = await world["admin"].Client.GetAsync("/api/v1/pipeline-workers/waiting"))
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        bodies.Count.ShouldBe(1);
        bodies.Single().ShouldContain(WorkerProtocol.Unauthorized);
    }

    [Theory]
    [MemberData(nameof(Conversations))]
    public async Task A_recorded_conversation_goes_here_as_it_was_recorded(string name)
    {
        var member = await world.AddAsync("member", GlobalRoles.Viewer);
        var issued = await world.IssueAsync(operatorId: member.Id);
        using var client = new WorkerRoutes(world, issued.Token);
        var (linkId, runId) = await BuiltAsync(member.Id);
        var recorded = WorkerConversation.Read(name);
        PipelineWorkerTask? task = null;
        PipelineWorkerTask? forbidden = null;
        if (recorded.Exchanges.All(e => e.Meanwhile != "a_task_it_may_have"))
        {
            task = await world.OfferAsync(runId);
        }

        for (var i = 0; i < recorded.Exchanges.Count; i++)
        {
            switch (recorded.Exchanges[i].Meanwhile)
            {
                case null:
                    break;
                case "only_tasks_it_may_not_have":
                    forbidden = await world.OfferAsync((await BuiltAsync()).RunId);
                    break;
                case "a_task_it_may_have":
                    task = await world.OfferAsync(runId);
                    break;
                case "right_withdrawn":
                    await world.GrantOnLinkAsync(linkId, (member.Id, "read"));
                    break;
                case "cancel_requested":
                    await world.DbAsync(db => db.PipelineWorkerTasks.Where(t => t.Id == task!.Id)
                        .ExecuteUpdateAsync(s => s.SetProperty(t => t.CancelRequestedAt, DateTimeOffset.UtcNow)));
                    break;
                case "lease_expired":
                    await world.LoseLeaseAsync(task!.Id);
                    break;
                case var other:
                    throw new InvalidOperationException($"The conversation asks for {other}, which nothing here brings about.");
            }

            if (recorded.Exchanges[i].Answer is null)
            {
                continue;
            }

            for (var time = recorded.Exchanges[i].Repeats ? 2 : 1; time > 0; time--)
            {
                using var response = await SayAsync(client, recorded.Exchanges[i]);
                if (recorded.Exchanges[i].Request.Path == "/claim" && response.StatusCode == HttpStatusCode.OK)
                {
                    using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                    recorded = WorkerConversation.Read(name, new Dictionary<string, string>
                    {
                        ["task"] = task!.Id.ToString(),
                        ["attempt"] = task.AttemptId.ToString(),
                        ["run"] = task.RunId.ToString(),
                        ["lease"] = answer.RootElement.GetProperty("task").GetProperty("lease").GetString()!,
                    });
                }

                await ShouldBeAsync(response, recorded.Exchanges[i]);
            }
        }

        var row = await world.TaskAsync(task!.Id);
        switch (name)
        {
            case "complete":
                row.State.ShouldBe(PipelineWorkerTaskState.Reported);
                row.FirstContactAt.ShouldNotBeNull();
                (row.OutputFiles, row.OutputBytes, row.ReservedBytes, row.UploadsOpen).ShouldBe((3, 114L, 0L, 0));
                world.FilesOf(row.AttemptId).ShouldBe(["out/config/silexgis-build.thconfig", "out/files/invented.lox", "out/result.json", "out/therion.log"]);
                var said = WorkerProtocol.Parse<WorkerOutcome>(row.Outcome!)!;
                (said.ExitCode, said.TimedOut, said.WallSeconds, said.GaveUp).ShouldBe((StepExitCodes.Ok, false, 41.8, null));
                using (var result = JsonDocument.Parse(File.ReadAllText(Path.Combine(world.FoldersOf(row.AttemptId).Output, StepContract.ResultFile))))
                {
                    result.RootElement.GetProperty("attemptId").GetGuid().ShouldBe(row.AttemptId);
                }

                break;
            case "cancelled":
                (row.State, row.CancelDeliveredAt is not null).ShouldBe((PipelineWorkerTaskState.Claimed, true));
                break;
            case "lease-lost":
                row.State.ShouldBe(PipelineWorkerTaskState.Claimed, "a lease that ran out is closed by whoever waits for the step");
                break;
            case "refused":
                (row.State, row.ClosedAs).ShouldBe((PipelineWorkerTaskState.Closed, WorkerTaskClosings.Withdrawn));
                (await world.TaskAsync(forbidden!.Id)).State.ShouldBe(PipelineWorkerTaskState.Offered);
                WorkerRegistry.NotOfferedOf(await world.WorkerAsync(issued.Id)).ShouldBe([new WorkerNotOffered("operator_may_not_hold", 1)]);
                break;
            default:
                throw new InvalidOperationException($"Nothing here says how {name} ends.");
        }
    }

    [Theory]
    [InlineData("00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01")]
    [InlineData(null)]
    public async Task A_claim_is_answered_with_the_builds_trace_beside_the_message_and_only_when_it_has_one(string? trace)
    {
        var (_, runId) = await BuiltAsync();
        await world.DbAsync(db => db.PipelineRuns.Where(r => r.Id == runId).ExecuteUpdateAsync(x => x.SetProperty(r => r.TraceParent, trace)));
        using var client = new WorkerRoutes(world, (await world.IssueAsync()).Token);
        await world.OfferAsync(runId);

        using var response = await client.AskAsync();

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (response.Headers.TryGetValues(WorkerProtocol.TraceHeader, out var said) ? string.Join(",", said) : null).ShouldBe(trace);
        (await response.Content.ReadAsStringAsync()).ShouldNotContain("trace", Case.Insensitive, "an older worker reads the message as before");
    }

    [Fact]
    public async Task Every_refusal_of_a_tasks_routes_has_its_code_and_changes_nothing()
    {
        var (_, runId) = await BuiltAsync();
        using var client = new WorkerRoutes(world, (await world.IssueAsync()).Token);
        using var other = new WorkerRoutes(world, (await world.IssueAsync()).Token);
        await world.OfferAsync(runId);
        var held = (await client.ClaimAsync()).ShouldNotBeNull();
        var input = WorkerOffers.Inputs.Keys.First();
        var before = await world.TaskAsync(held.Id);

        // Not this worker's, and not there at all: one answer.
        foreach (var (who, id) in new[] { (other, held.Id), (client, Guid.NewGuid()) })
        {
            var task = held with { Id = id };
            await RefusedAsync(who.InputAsync(task, input), HttpStatusCode.NotFound, WorkerProtocol.TaskNotFound);
            await RefusedAsync(who.BeatAsync(task), HttpStatusCode.NotFound, WorkerProtocol.TaskNotFound);
            await RefusedAsync(who.PutAsync(task, "invented", "x"), HttpStatusCode.NotFound, WorkerProtocol.TaskNotFound);
            await RefusedAsync(who.CompleteAsync(task), HttpStatusCode.NotFound, WorkerProtocol.TaskNotFound);
            await RefusedAsync(who.FailAsync(task), HttpStatusCode.NotFound, WorkerProtocol.TaskNotFound);
        }

        // Its own, under a lease that is not the present one, or none.
        foreach (var lease in new[] { WorkerTokens.MintLease().Lease, "nonsense", null })
        {
            var stale = held with { Lease = lease! };
            await RefusedAsync(client.InputAsync(stale, input), HttpStatusCode.Conflict, WorkerProtocol.NotHeld);
            await RefusedAsync(client.BeatAsync(stale, 0, ("engine", "x\n")), HttpStatusCode.Conflict, WorkerProtocol.NotHeld);
            await RefusedAsync(client.PutAsync(stale, "invented", "x"), HttpStatusCode.Conflict, WorkerProtocol.NotHeld);
            await RefusedAsync(client.CompleteAsync(stale), HttpStatusCode.Conflict, WorkerProtocol.NotHeld);
            await RefusedAsync(client.FailAsync(stale), HttpStatusCode.Conflict, WorkerProtocol.NotHeld);
        }

        await RefusedAsync(client.InputAsync(held, new string('a', 64)), HttpStatusCode.NotFound, WorkerProtocol.InputNotListed);

        // Messages that are none: each route holds its own to its schema and its size.
        foreach (var route in new[] { "/claim", $"/tasks/{held.Id}/heartbeat", $"/tasks/{held.Id}/complete", $"/tasks/{held.Id}/fail" })
        {
            await RefusedAsync(client.PostAsync(route, held.Lease, "nonsense"), HttpStatusCode.BadRequest, WorkerProtocol.InvalidMessage);
            await RefusedAsync(client.PostAsync(route, held.Lease, """{"protocol":2}"""), HttpStatusCode.BadRequest, WorkerProtocol.ProtocolUnsupported);
            using var invalid = await client.PostAsync(route, held.Lease, """{"protocol":1}""");
            invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest, route);
        }

        // Nor is one that gives a name twice, however deep: which of the two was meant is not guessed.
        foreach (var (route, twice) in new[]
        {
            ("/claim", WorkerWorld.Announcement().ToJsonString()[..^1] + ""","waitSeconds":0,"waitSeconds":0}"""),
            ($"/tasks/{held.Id}/heartbeat", """{"protocol":1,"phase":"running","log":{"offset":0,"offset":9,"parts":[{"stream":"engine","text":"x"}]}}"""),
            ($"/tasks/{held.Id}/heartbeat", """{"protocol":1,"phase":"running","progress":{"fraction":0.1,"fraction":0.2}}"""),
            ($"/tasks/{held.Id}/complete", """{"protocol":1,"exitCode":0,"timedOut":false,"wallSeconds":1,"result":{"later":[{"one":"a","one":"b"}]}}"""),
            ($"/tasks/{held.Id}/complete", """{"protocol":1,"exitCode":0,"exitCode":1,"timedOut":false,"wallSeconds":1}"""),
            ($"/tasks/{held.Id}/fail", """{"protocol":1,"reason":"transient","reason":"refused"}"""),
        })
        {
            await RefusedAsync(client.PostAsync(route, held.Lease, twice), HttpStatusCode.BadRequest, WorkerProtocol.InvalidMessage, twice);
        }

        using (var tooMuch = await client.BeatAsync(held, 0, ("engine", new string('x', WorkerProtocol.MaxLogPieceBytes)), ("tool", "x")))
        {
            tooMuch.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        await RefusedAsync(
            client.SendAsync(HttpMethod.Put, $"/tasks/{held.Id}/outputs?path=invented", held.Lease, new StringContent("x"),
                r => r.Headers.Add(WorkerProtocol.ContentHashHeader, "ABC")),
            HttpStatusCode.BadRequest, WorkerProtocol.InvalidMessage);
        await RefusedAsync(
            client.PutAsync(held, "invented", new BodyOfNoLength("x"), WorkerRoutes.HashOf("x")),
            HttpStatusCode.LengthRequired, WorkerProtocol.InvalidMessage);
        await RefusedAsync(
            client.CompleteAsync(held, new JsonObject { ["invented"] = new string('x', (int)StepContract.MaxResultBytes) }),
            HttpStatusCode.RequestEntityTooLarge, WorkerProtocol.OutputTooLarge);

        var after = await world.TaskAsync(held.Id);
        (after.State, after.LeaseExpiresAt, after.FirstContactAt, after.LogBytes, after.OutputBytes, after.ReservedBytes, after.UploadsOpen)
            .ShouldBe((before.State, before.LeaseExpiresAt, null, 0L, 0L, 0L, 0));
        world.FilesOf(before.AttemptId).ShouldBeEmpty();

        // The lease that has run out is as good as none, on every route.
        await world.LoseLeaseAsync(held.Id);
        await RefusedAsync(client.InputAsync(held, input), HttpStatusCode.Conflict, WorkerProtocol.NotHeld);
        await RefusedAsync(client.BeatAsync(held), HttpStatusCode.Conflict, WorkerProtocol.NotHeld);
        await RefusedAsync(client.PutAsync(held, "invented", "x"), HttpStatusCode.Conflict, WorkerProtocol.NotHeld);
        await RefusedAsync(client.CompleteAsync(held), HttpStatusCode.Conflict, WorkerProtocol.NotHeld);
        await RefusedAsync(client.FailAsync(held), HttpStatusCode.Conflict, WorkerProtocol.NotHeld);
        world.FilesOf(before.AttemptId).ShouldBeEmpty();
        (await SentAsync(before)).ShouldBeEmpty("nothing was served by any of it");
    }

    [Fact]
    public async Task Every_request_for_an_input_is_answered_whole_and_on_record_and_the_record_outlives_the_build()
    {
        var issued = await world.IssueAsync(exactLocations: true);
        using var client = new WorkerRoutes(world, issued.Token);
        var cave = await world.CreateCaveAsync(locationProtected: true);
        var link = (await world.LinkAsync(cave, world.Repository().Url)).GetProperty("id").GetGuid();
        var runId = await RunAsync(link);
        var task = await world.OfferAsync(runId);
        var held = (await client.ClaimAsync()).ShouldNotBeNull();
        var (sha256, content) = WorkerOffers.Inputs.First();

        (await world.TaskAsync(held.Id)).FirstContactAt.ShouldBeNull("a claim alone does not say the answer arrived");
        foreach (var with in new Action<HttpRequestMessage>?[]
        {
            null,
            null,
            r => r.Headers.Range = new RangeHeaderValue(3, 5),
            r => r.Headers.TryAddWithoutValidation("If-None-Match", "*").ShouldBeTrue(),
        })
        {
            using var response = await client.InputAsync(held, sha256, with);
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await response.Content.ReadAsStringAsync()).ShouldBe(content);
            response.Content.Headers.ContentLength.ShouldBe(content.Length);
            response.Headers.CacheControl!.NoStore.ShouldBeTrue();
            response.Headers.AcceptRanges.ShouldBeEmpty();
        }

        (await world.TaskAsync(held.Id)).FirstContactAt.ShouldNotBeNull();
        await world.DbAsync(db => db.PipelineRuns.Where(r => r.Id == runId).ExecuteDeleteAsync());

        var entries = await SentAsync(task, cave);
        entries.Count.ShouldBe(4);
        foreach (var entry in entries)
        {
            (entry.ProjectId, entry.RunId, entry.TaskId, entry.WorkerId, entry.WorkerName).ShouldBe(
                (link, runId, held.Id, issued.Id, issued.Shown.GetProperty("name").GetString()));
            (entry.TokenPrefix, entry.OperatorUserId, entry.Sha256, entry.Protected).ShouldBe(
                (issued.Token[..12], world["admin"].Id, sha256, true));
        }
    }

    [Fact]
    public async Task A_caves_history_tells_who_may_change_it_which_machine_was_sent_its_survey_and_a_reader_nothing()
    {
        var reader = await world.AddAsync("reader", GlobalRoles.Viewer);
        var issued = await world.IssueAsync(operatorId: world["owner"].Id, name: "an invented machine");
        using var client = new WorkerRoutes(world, issued.Token);
        var cave = await world.CreateCaveAsync();
        await world.GrantOnCaveAsync(cave, (reader.Id, "read, viewExactLocation", "allow"));
        var linkId = (await world.LinkAsync(cave, world.Repository().Url)).GetProperty("id").GetGuid();
        await world.OfferAsync(await RunAsync(linkId));
        var held = (await client.ClaimAsync()).ShouldNotBeNull();
        var (ownersBefore, readersBefore) = (await HistoryAsync("owner"), await HistoryAsync("reader"));
        ownersBefore.ShouldAllBe(e => e.GetProperty("action").GetString() != "exported");
        foreach (var sha256 in WorkerOffers.Inputs.Keys)
        {
            (await client.InputAsync(held, sha256)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var told = await HistoryAsync("owner");
        told.Count.ShouldBe(ownersBefore.Count + 1, "two files of one build are one line");
        foreach (var line in told.Take(1))
        {
            line.GetProperty("action").GetString().ShouldBe("exported");
            line.GetProperty("sentTo").GetProperty("machine").GetString().ShouldBe("an invented machine");
            line.GetProperty("sentTo").GetProperty("answersForIt").GetString().ShouldNotBeNullOrWhiteSpace();
            line.GetProperty("userId").ValueKind.ShouldBe(JsonValueKind.Null);

            // The rest of the record — the build, the token's beginning, the file's hash — is the administrators'.
            line.GetProperty("changes").ValueKind.ShouldBe(JsonValueKind.Null);
            line.GetRawText().ShouldNotContain(issued.Token[..12]);
        }

        // Neither the lines nor that there are any: the page and its total are what they were.
        (await HistoryAsync("reader")).Select(e => e.GetRawText()).ShouldBe(readersBefore.Select(e => e.GetRawText()));

        async Task<List<JsonElement>> HistoryAsync(string account)
        {
            using var response = await world[account].Client.GetAsync($"/api/v1/history?entityType=feature&entityId={cave}&pageSize=200");
            response.StatusCode.ShouldBe(HttpStatusCode.OK, account);
            using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var items = answer.RootElement.GetProperty("items").EnumerateArray().Select(e => e.Clone()).ToList();
            answer.RootElement.GetProperty("totalItems").GetInt32().ShouldBe(items.Count);
            return items;
        }
    }

    [Fact]
    public async Task One_input_is_served_so_many_times_for_a_task_and_no_more_and_each_time_is_on_record()
    {
        var (_, runId) = await BuiltAsync();
        using var client = new WorkerRoutes(world, (await world.IssueAsync()).Token);
        var task = await world.OfferAsync(runId);
        var held = (await client.ClaimAsync()).ShouldNotBeNull();
        var (first, other) = (WorkerOffers.Inputs.Keys.First(), WorkerOffers.Inputs.Keys.Last());
        for (var time = 1; time <= WorkerTasks.MaxDownloadsOfInput; time++)
        {
            (await client.InputAsync(held, first)).StatusCode.ShouldBe(HttpStatusCode.OK, $"{time}");
        }

        await RefusedAsync(client.InputAsync(held, first), HttpStatusCode.NotFound, WorkerProtocol.InputNotListed);
        (await SentAsync(task)).Count.ShouldBe(WorkerTasks.MaxDownloadsOfInput, "what was not served is not on record");

        // The task is still its holder's, and its other file still served.
        (await client.InputAsync(held, other)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await SentAsync(task)).Count.ShouldBe(WorkerTasks.MaxDownloadsOfInput + 1);
        await AcceptedAsync(client.FailAsync(held));
    }

    [Fact]
    public async Task A_worker_has_two_claims_held_open_and_one_more_is_answered_at_once_with_nothing()
    {
        var (_, runId) = await BuiltAsync();
        var issued = await world.IssueAsync();
        using var client = new WorkerRoutes(world, issued.Token);
        using var other = new WorkerRoutes(world, (await world.IssueAsync()).Token);
        await world.DbAsync(db => db.PipelineWorkers.Where(w => w.Id == issued.Id).ExecuteUpdateAsync(s => s.SetProperty(w => w.MaxConcurrent, 8)));
        var claims = world.Factory.Services.GetRequiredService<WorkerHeldClaims>();
        var held = new[] { client.ClaimAsync(waitSeconds: 20), client.ClaimAsync(waitSeconds: 20) };
        await UntilAsync(() => Task.FromResult(claims.HeldBy(issued.Id) == WorkerHeldClaims.Most));

        var asked = System.Diagnostics.Stopwatch.StartNew();
        (await client.ClaimAsync(waitSeconds: 20)).ShouldBeNull();
        asked.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(15));
        held.ShouldAllBe(c => !c.IsCompleted);

        // Nobody else's place is taken, and the two are given what comes.
        var elsewhere = other.ClaimAsync(waitSeconds: 1);
        (await elsewhere).ShouldBeNull();
        await world.OfferAsync(runId);
        await world.OfferAsync(runId);
        (await Task.WhenAll(held)).ShouldAllBe(t => t != null);

        // And their places are free again.
        using var one = claims.TryHold(issued.Id);
        using var two = claims.TryHold(issued.Id);
        one.ShouldNotBeNull();
        two.ShouldNotBeNull();
        claims.TryHold(issued.Id).ShouldBeNull();
    }

    [Fact]
    public async Task Steps_a_worker_is_not_let_have_do_not_stand_before_the_one_it_may()
    {
        var (_, runId) = await BuiltAsync();
        using var client = new WorkerRoutes(world, (await world.IssueAsync()).Token);
        for (var i = 0; i < WorkerTasks.TasksLookedAt; i++)
        {
            await world.OfferAsync(runId);
        }

        await world.DbAsync(db => db.PipelineWorkerTasks.ExecuteUpdateAsync(s => s.SetProperty(t => t.Capability, "invented")));
        var task = await world.OfferAsync(runId);
        (await client.ClaimAsync()).ShouldNotBeNull().Id.ShouldBe(task.Id);
    }

    [Fact]
    public async Task An_output_that_cannot_be_put_in_place_is_refused_for_good_and_a_full_disk_is_not_that()
    {
        var (_, runId) = await BuiltAsync();
        using var client = new WorkerRoutes(world, (await world.IssueAsync()).Token);
        var task = await world.OfferAsync(runId);
        var held = (await client.ClaimAsync()).ShouldNotBeNull();

        // Something the uploads know nothing of is in its place.
        Directory.CreateDirectory(Path.Combine(world.FoldersOf(task.AttemptId).Output, "taken", "within"));
        await RefusedAsync(client.PutAsync(held, "taken", "x"), HttpStatusCode.BadRequest, WorkerProtocol.OutputRefused);
        var row = await world.TaskAsync(held.Id);
        (row.State, row.OutputBytes, row.ReservedBytes, row.UploadsOpen).ShouldBe((PipelineWorkerTaskState.Claimed, 0L, 0L, 0));
        world.FilesOf(task.AttemptId).ShouldBeEmpty();
        await AcceptedAsync(client.PutAsync(held, "free", "x"));

        WorkerTasks.IsOfThePath(new IOException("Is a directory.", 21)).ShouldBeTrue();
        WorkerTasks.IsOfThePath(new UnauthorizedAccessException()).ShouldBeTrue();
        WorkerTasks.IsOfThePath(new IOException("No space left on device.", 28)).ShouldBeFalse();
        WorkerTasks.IsOfThePath(new DirectoryNotFoundException()).ShouldBeFalse();
        WorkerTasks.IsOfThePath(new FileNotFoundException()).ShouldBeFalse();
    }

    [Fact]
    public async Task An_upload_that_is_refused_leaves_nothing_behind_and_gives_its_room_back()
    {
        var (_, runId) = await BuiltAsync();
        using var client = new WorkerRoutes(world, (await world.IssueAsync()).Token);
        await world.OfferAsync(runId, maxOutputBytes: 100, maxOutputFiles: 3);
        var held = (await client.ClaimAsync()).ShouldNotBeNull();
        var attemptId = (await world.TaskAsync(held.Id)).AttemptId;

        await RefusedAsync(client.PutAsync(held, "big", new string('x', 101)), HttpStatusCode.RequestEntityTooLarge, WorkerProtocol.OutputTooLarge);
        await RefusedAsync(client.PutAsync(held, "wrong", "what arrives", WorkerRoutes.HashOf("what was meant")),
            HttpStatusCode.UnprocessableEntity, WorkerProtocol.ChecksumMismatch);
        foreach (var path in new[]
        {
            "", "/etc/invented", "../invented", "a/../../invented", "a//b", "./a", "a/", "a\\b", "C:/invented",
            "result.json", "resources.json", "RESULT.json", new string('n', 256), "files/" + new string('ă', 128),
        })
        {
            await RefusedAsync(client.PutAsync(held, path, "x"), HttpStatusCode.BadRequest, WorkerProtocol.OutputRefused, path);
        }

        await AsBeforeAsync(0, 0);
        world.FilesOf(attemptId).ShouldBeEmpty();

        await AcceptedAsync(client.PutAsync(held, "files/one", "0123456789"));
        await RefusedAsync(client.PutAsync(held, "files/one/below", "x"), HttpStatusCode.BadRequest, WorkerProtocol.OutputRefused);
        await RefusedAsync(client.PutAsync(held, "files", "x"), HttpStatusCode.BadRequest, WorkerProtocol.OutputRefused);
        await AsBeforeAsync(1, 10);

        // Sent again it is replaced and counted once, also when only the replacement fits.
        await AcceptedAsync(client.PutAsync(held, "files/one", "0123456789"));
        await AcceptedAsync(client.PutAsync(held, "files/one", new string('y', 98)));
        await AsBeforeAsync(1, 98);
        await AcceptedAsync(client.PutAsync(held, "files/two", string.Empty));
        await AcceptedAsync(client.PutAsync(held, "files/three", "z"));
        await RefusedAsync(client.PutAsync(held, "files/four", "z"), HttpStatusCode.Conflict, WorkerProtocol.TooManyOutputs);
        await RefusedAsync(client.PutAsync(held, "files/two", "zz"), HttpStatusCode.RequestEntityTooLarge, WorkerProtocol.OutputTooLarge);
        await AcceptedAsync(client.PutAsync(held, "files/two", "z"));
        await AsBeforeAsync(3, 100);
        world.FilesOf(attemptId).ShouldBe(["out/files/one", "out/files/three", "out/files/two"]);
        File.ReadAllText(Path.Combine(world.FoldersOf(attemptId).Output, "files", "one")).ShouldBe(new string('y', 98));

        async Task AsBeforeAsync(int files, long bytes)
        {
            var row = await world.TaskAsync(held.Id);
            (row.OutputFiles, row.OutputBytes, row.ReservedBytes, row.UploadsOpen).ShouldBe((files, bytes, 0L, 0));
        }
    }

    [Fact]
    public async Task Uploads_open_at_once_share_the_steps_room_and_are_two_at_most()
    {
        var (_, runId) = await BuiltAsync();
        using var client = new WorkerRoutes(world, (await world.IssueAsync()).Token);
        await world.OfferAsync(runId, maxOutputBytes: 100);
        var held = (await client.ClaimAsync()).ShouldNotBeNull();

        var first = new SlowBody("first ", new string('a', 54));
        var one = client.PutAsync(held, "files/first", first, WorkerRoutes.HashOf(first.Content));
        await OpenAsync(held, 1);
        await RefusedAsync(client.PutAsync(held, "files/second", new string('b', 41)), HttpStatusCode.RequestEntityTooLarge, WorkerProtocol.OutputTooLarge);
        var second = new SlowBody("second ", new string('b', 33));
        var two = client.PutAsync(held, "files/second", second, WorkerRoutes.HashOf(second.Content));
        await OpenAsync(held, 2);
        await RefusedAsync(client.PutAsync(held, "files/third", string.Empty), HttpStatusCode.Conflict, WorkerProtocol.TooManyUploads);

        // They end in another order than they began.
        second.Finish();
        await AcceptedAsync(two);
        first.Finish();
        await AcceptedAsync(one);
        var row = await world.TaskAsync(held.Id);
        (row.OutputFiles, row.OutputBytes, row.ReservedBytes, row.UploadsOpen).ShouldBe((2, 100L, 0L, 0));
    }

    [Fact]
    public async Task A_long_upload_keeps_no_heartbeat_waiting_and_one_that_ends_after_the_task_puts_nothing_in_its_folder()
    {
        var (_, runId) = await BuiltAsync();
        using var client = new WorkerRoutes(world, (await world.IssueAsync()).Token);
        var task = await world.OfferAsync(runId);
        var held = (await client.ClaimAsync()).ShouldNotBeNull();

        var slow = new SlowBody("a long upload, ", "ended");
        var upload = client.PutAsync(held, "files/long", slow, WorkerRoutes.HashOf(slow.Content));
        await OpenAsync(held, 1);
        for (var beat = 0; beat < 3; beat++)
        {
            // As near its end as makes no difference: only the sign of life keeps the task.
            await world.DbAsync(db => db.PipelineWorkerTasks.Where(t => t.Id == held.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.LeaseExpiresAt, DateTimeOffset.UtcNow.AddSeconds(20))));
            using var answer = await client.BeatAsync(held).WaitAsync(TimeSpan.FromSeconds(15));
            answer.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await world.TaskAsync(held.Id)).LeaseExpiresAt!.Value.ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddSeconds(30));
        }

        upload.IsCompleted.ShouldBeFalse();
        world.FilesOf(task.AttemptId).ShouldHaveSingleItem().ShouldStartWith("parts/");
        slow.Finish();
        await AcceptedAsync(upload);
        world.FilesOf(task.AttemptId).ShouldBe(["out/files/long"]);

        // Closed by whoever waits for the step while a file is on its way.
        slow = new SlowBody("another, ", "ended too late");
        upload = client.PutAsync(held, "files/late", slow, WorkerRoutes.HashOf(slow.Content));
        await OpenAsync(held, 1);
        (await world.DbAsync(db => WorkerTasksSql.CloseAsync(db, held.Id, WorkerTaskClosings.Cancelled, CancellationToken.None))).ShouldBeTrue();
        slow.Finish();
        await RefusedAsync(upload, HttpStatusCode.Conflict, WorkerProtocol.NotHeld);
        await RefusedAsync(client.CompleteAsync(held), HttpStatusCode.Conflict, WorkerProtocol.NotHeld);
        world.FilesOf(task.AttemptId).ShouldBe(["out/files/long"]);
        var row = await world.TaskAsync(held.Id);
        (row.State, row.ClosedAs, row.ReservedBytes, row.UploadsOpen, row.Outcome)
            .ShouldBe((PipelineWorkerTaskState.Closed, WorkerTaskClosings.Cancelled, 0L, 0, null));
    }

    [Fact]
    public async Task An_upload_whose_folder_is_gone_or_whose_sender_has_gone_is_over_with_its_reservation()
    {
        var (_, runId) = await BuiltAsync();
        var issued = await world.IssueAsync();
        using var client = new WorkerRoutes(world, issued.Token);
        var task = await world.OfferAsync(runId);
        var held = (await client.ClaimAsync()).ShouldNotBeNull();

        using (var gone = new CancellationTokenSource())
        {
            var slow = new SlowBody("half of it", "and the rest");
            using var http = WorkerRoutes.Streaming(world);
            using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/pipeline-workers/tasks/{held.Id}/outputs?path=files%2Fhalf") { Content = slow };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", issued.Token);
            request.Headers.Add(WorkerProtocol.LeaseHeader, held.Lease);
            request.Headers.Add(WorkerProtocol.ContentHashHeader, WorkerRoutes.HashOf(slow.Content));
            var sent = http.SendAsync(request, gone.Token);
            await OpenAsync(held, 1);
            await gone.CancelAsync();
            await Should.ThrowAsync<OperationCanceledException>(sent);
            slow.Finish();
        }

        await OpenAsync(held, 0);
        world.FilesOf(task.AttemptId).ShouldBeEmpty();

        Directory.Delete(world.FoldersOf(task.AttemptId).Root, recursive: true);
        await RefusedAsync(client.PutAsync(held, "files/one", "x"), HttpStatusCode.Conflict, WorkerProtocol.NotHeld);
        await RefusedAsync(client.CompleteAsync(held), HttpStatusCode.Conflict, WorkerProtocol.NotHeld);
        Directory.Exists(world.FoldersOf(task.AttemptId).Root).ShouldBeFalse();
        await OpenAsync(held, 0);
    }

    [Fact]
    public async Task An_ending_told_twice_is_told_once_and_another_one_after_it_is_refused()
    {
        var (_, runId) = await BuiltAsync();
        using var client = new WorkerRoutes(world, (await world.IssueAsync()).Token);
        var log = Listen(await world.OfferAsync(runId));
        var held = (await client.ClaimAsync()).ShouldNotBeNull();
        await AcceptedAsync(client.CompleteAsync(held, new JsonObject { ["invented"] = 1 }));
        var told = await world.TaskAsync(held.Id);

        // An answer that was lost: sent again, also with something else in it, and after the engine read it.
        await AcceptedAsync(client.CompleteAsync(held, new JsonObject { ["invented"] = 2 }));
        await RefusedAsync(client.PutAsync(held, "files/after", "x"), HttpStatusCode.Conflict, WorkerProtocol.NotHeld);
        await RefusedAsync(client.BeatAsync(held), HttpStatusCode.Conflict, WorkerProtocol.NotHeld);
        (await world.TaskAsync(held.Id)).ShouldBeEquivalentTo(told);
        File.ReadAllText(Path.Combine(world.FoldersOf(told.AttemptId).Output, StepContract.ResultFile)).ShouldBe("""{"invented":1}""");
        await world.DbAsync(db => WorkerTasksSql.CloseAsync(db, held.Id, WorkerTaskClosings.Completed, CancellationToken.None));
        await AcceptedAsync(client.CompleteAsync(held));
        await RefusedAsync(client.FailAsync(held), HttpStatusCode.Conflict, WorkerProtocol.NotHeld);
        await RefusedAsync(client.CompleteAsync(held with { Lease = WorkerTokens.MintLease().Lease }), HttpStatusCode.Conflict, WorkerProtocol.NotHeld);

        // Given up: its words go to the step's log and nowhere else, once.
        log.Clear();
        var second = Listen(await world.OfferAsync(runId));
        held = (await client.ClaimAsync()).ShouldNotBeNull();
        await AcceptedAsync(client.FailAsync(held, WorkerProtocol.FailRefused, "invented words\n"));
        await AcceptedAsync(client.FailAsync(held, WorkerProtocol.FailRefused, "invented words\n"));
        second.ShouldBe([(StepLogStreams.Engine, "invented words\n")]);
        log.ShouldBeEmpty();
        var row = await world.TaskAsync(held.Id);
        row.State.ShouldBe(PipelineWorkerTaskState.Reported);
        WorkerProtocol.Parse<WorkerOutcome>(row.Outcome!)!.GaveUp.ShouldBe(WorkerProtocol.FailRefused);
        row.Outcome!.ShouldNotContain("invented words");
        world.FilesOf(row.AttemptId).ShouldBeEmpty();
        await world.DbAsync(db => WorkerTasksSql.CloseAsync(db, held.Id, WorkerTaskClosings.Failed, CancellationToken.None));

        // A result that is not there takes away one a step wrote as a file: nothing is judged in its place.
        await world.OfferAsync(runId);
        held = (await client.ClaimAsync()).ShouldNotBeNull();
        await AcceptedAsync(client.PostAsync($"/tasks/{held.Id}/complete", held.Lease, """{"protocol":1,"exitCode":70,"timedOut":false,"wallSeconds":0,"resources":{"invented":true}}"""));
        row = await world.TaskAsync(held.Id);
        WorkerProtocol.Parse<WorkerOutcome>(row.Outcome!).ShouldBe(new WorkerOutcome(StepExitCodes.Crashed, false, 0));
        world.FilesOf(row.AttemptId).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_piece_of_log_that_comes_again_is_written_once_and_one_missing_leaves_a_line()
    {
        var (_, runId) = await BuiltAsync();
        using var client = new WorkerRoutes(world, (await world.IssueAsync()).Token);
        var log = Listen(await world.OfferAsync(runId));
        var held = (await client.ClaimAsync()).ShouldNotBeNull();

        (await BeatAsync(0, ("engine", "one\n"), ("tool", "doi ă\n"))).ShouldBe(11);
        log.ShouldBe([(StepLogStreams.Engine, "one\n"), (StepLogStreams.Tool, "doi ă\n")]);
        (await BeatAsync(0, ("engine", "one\n"), ("tool", "doi ă\n"))).ShouldBe(11);
        log.Count.ShouldBe(2, "the same piece again");

        // From the middle of one already there, and past the end of it.
        (await BeatAsync(4, ("tool", "doi ă\n"), ("tool", "three\n"))).ShouldBe(17);
        (await BeatAsync(14, ("tool", "ee\nfour\n"))).ShouldBe(22);
        string.Concat(log.Select(l => l.Text)).ShouldBe("one\ndoi ă\nthree\nfour\n");
        (await BeatAsync(5, ("engine", "x"))).ShouldBe(22);
        log.Count.ShouldBe(4);

        (await BeatAsync(40, ("engine", "after a gap\n"))).ShouldBe(52);
        log.Count.ShouldBe(6);
        log.Last().ShouldBe((StepLogStreams.Engine, "after a gap\n"));
        log.ElementAt(4).Stream.ShouldBe(StepLogStreams.Engine);

        async Task<long> BeatAsync(long offset, params (string Stream, string Text)[] parts)
        {
            using var response = await client.BeatAsync(held, offset, parts);
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return answer.RootElement.GetProperty("logBytes").GetInt64();
        }
    }

    [Fact]
    public async Task A_worker_holds_as_many_as_it_may_the_oldest_first_and_what_was_kept_from_it_is_told_to_nobody_but_its_keepers()
    {
        var (_, runId) = await BuiltAsync();
        var issued = await world.IssueAsync();
        using var client = new WorkerRoutes(world, issued.Token);
        using var other = new WorkerRoutes(world, (await world.IssueAsync()).Token);
        var tasks = new List<PipelineWorkerTask>();
        for (var i = 0; i < 4; i++)
        {
            tasks.Add(await world.OfferAsync(runId));
        }

        // One whose build was asked to stop is nobody's any more.
        await world.DbAsync(db => db.PipelineWorkerTasks.Where(t => t.Id == tasks[0].Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.CancelRequestedAt, DateTimeOffset.UtcNow)));
        (await WaitingAsync(client)).ShouldBe(0, "a machine that never said what it can do can be offered nothing");
        (await world.HelloAsync(issued.Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await WaitingAsync(client)).ShouldBe(3);
        (await client.ClaimAsync())!.Id.ShouldBe(tasks[1].Id);
        (await client.ClaimAsync()).ShouldBeNull();
        WorkerRegistry.NotOfferedOf(await world.WorkerAsync(issued.Id)).ShouldBe([new WorkerNotOffered("busy", 2)]);
        (await WaitingAsync(client)).ShouldBe(2, "that it is busy hides nothing from what starts a second machine");
        (await other.ClaimAsync())!.Id.ShouldBe(tasks[2].Id);

        // Two at once for one place: the second waits for the worker's row, and finds the place taken.
        await world.DbAsync(db => db.PipelineWorkers.Where(w => w.Id == issued.Id).ExecuteUpdateAsync(s => s.SetProperty(w => w.MaxConcurrent, 2)));
        tasks.Add(await world.OfferAsync(runId));
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var mine = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using (var first = await mine.Database.BeginTransactionAsync())
        {
            // Held as a lease itself holds it, by its foreign key: a check-in goes past that, and only
            // what locks the row to decide on it waits.
            await mine.Database.ExecuteSqlAsync($"SELECT 1 FROM pipeline_workers WHERE id = {issued.Id} FOR KEY SHARE");
            var second = client.ClaimAsync();
            await LockWaits.UntilParkedAsync(mine, 1, second, "a claim while its worker is being given another task");
            (await WorkerTasksSql.LeaseAsync(
                mine, tasks[3].Id, issued.Id, WorkerTokens.MintLease().Hash, TimeSpan.FromMinutes(1), false, CancellationToken.None)).ShouldBeTrue();
            await first.CommitAsync();
            (await second).ShouldBeNull();
        }

        (await world.DbAsync(db => db.PipelineWorkerTasks.CountAsync(t => t.WorkerId == issued.Id && t.State == PipelineWorkerTaskState.Claimed))).ShouldBe(2);
        (await WaitingAsync(client)).ShouldBe(1);
    }

    [Fact]
    public async Task A_claim_that_waits_is_given_what_comes_and_hears_that_its_worker_was_switched_off_or_withdrawn()
    {
        var (_, runId) = await BuiltAsync();
        var issued = await world.IssueAsync();
        using var client = new WorkerRoutes(world, issued.Token);
        var waiting = client.ClaimAsync(waitSeconds: 20);
        await HereAsync();
        var task = await world.OfferAsync(runId);
        (await waiting)!.Id.ShouldBe(task.Id);
        await world.DbAsync(db => WorkerTasksSql.CloseAsync(db, task.Id, WorkerTaskClosings.Failed, CancellationToken.None));

        // Switched off while it waits: what comes then is not for it.
        await ForgetAsync();
        waiting = client.ClaimAsync(waitSeconds: 4);
        await HereAsync();
        await world.DbAsync(db => db.PipelineWorkers.Where(w => w.Id == issued.Id).ExecuteUpdateAsync(s => s.SetProperty(w => w.Enabled, false)));
        await world.OfferAsync(runId);
        (await waiting).ShouldBeNull();
        await world.DbAsync(db => db.PipelineWorkers.Where(w => w.Id == issued.Id).ExecuteUpdateAsync(s => s.SetProperty(w => w.Enabled, true)));
        (await client.ClaimAsync()).ShouldNotBeNull();

        // Withdrawn while it waits: it hears so without waiting to the end.
        await ForgetAsync();
        var asked = client.AskAsync(waitSeconds: 20);
        await HereAsync();
        (await world["admin"].Client.DeleteAsync($"{WorkerWorld.Admin}/{issued.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await RefusedAsync(asked.WaitAsync(TimeSpan.FromSeconds(15)), HttpStatusCode.Unauthorized, WorkerProtocol.Unauthorized);

        Task ForgetAsync() => world.DbAsync(db => db.PipelineWorkers.Where(w => w.Id == issued.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.LastSeenAt, (DateTimeOffset?)null)));

        // The claim is on its way once the worker was seen.
        Task HereAsync() => UntilAsync(async () => (await world.WorkerAsync(issued.Id)).LastSeenAt is not null);
    }

    // ---- what the tests share ----------------------------------------------------------------

    private static Task<HttpResponseMessage> SayAsync(WorkerRoutes client, WorkerExchange exchange)
    {
        var request = exchange.Request;
        var body = request.Body?.GetRawText();
        if (body is not null && request.Path == "/claim" && exchange.Answer!.Status == (int)HttpStatusCode.NoContent)
        {
            // The recorded wait is a real one; nothing is to come of it here.
            var shorter = JsonNode.Parse(body)!;
            shorter["waitSeconds"] = 1;
            body = shorter.ToJsonString();
        }

        return client.SendAsync(
            new HttpMethod(request.Method), request.Path, request.Lease,
            request.Content is { } bytes ? new ByteArrayContent(Encoding.UTF8.GetBytes(bytes)) : body is null ? null : WorkerRoutes.Json(body),
            request.ContentSha256 is { } sha256 ? r => r.Headers.Add(WorkerProtocol.ContentHashHeader, sha256) : null);
    }

    /// <summary>The answer is the recorded one, but for the names of the two sides, which are each recording's own.</summary>
    private static async Task ShouldBeAsync(HttpResponseMessage response, WorkerExchange exchange)
    {
        var recorded = exchange.Answer!;
        var text = await response.Content.ReadAsStringAsync();
        ((int)response.StatusCode).ShouldBe(recorded.Status, exchange.What + " " + text);
        if (recorded.Code is not null)
        {
            (await PipelineRightsWorld.CodeAsync(response)).ShouldBe(recorded.Code, exchange.What);
        }

        if (recorded.Content is not null)
        {
            text.ShouldBe(recorded.Content, exchange.What);
        }

        if (recorded.Body is { } body)
        {
            var (said, expected) = (JsonNode.Parse(text)!.AsObject(), JsonNode.Parse(body.GetRawText())!.AsObject());
            foreach (var answer in new[] { said, expected })
            {
                answer.Remove("server");
                (answer["worker"] as JsonObject)?.Remove("name");
                LeaveOutNulls(answer);
            }

            JsonNode.DeepEquals(said, expected).ShouldBeTrue($"{exchange.What}\n{said}\n{expected}");
        }
    }

    /// <summary>A member with no value and one left out say the same: the protocol's schemas take either.</summary>
    private static void LeaveOutNulls(JsonNode? node)
    {
        foreach (var child in node is JsonArray array ? array.ToList() : node is JsonObject members ? [.. members.Select(m => m.Value)] : [])
        {
            LeaveOutNulls(child);
        }

        foreach (var name in (node as JsonObject)?.Where(m => m.Value is null).Select(m => m.Key).ToList() ?? [])
        {
            ((JsonObject)node!).Remove(name);
        }
    }

    private static async Task RefusedAsync(Task<HttpResponseMessage> call, HttpStatusCode status, string code, string? what = null)
    {
        using var response = await call;
        response.StatusCode.ShouldBe(status, $"{what} {await response.Content.ReadAsStringAsync()}");
        (await PipelineRightsWorld.CodeAsync(response)).ShouldBe(code, what);
    }

    private static async Task AcceptedAsync(Task<HttpResponseMessage> call)
    {
        using var response = await call;
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private Task OpenAsync(WorkerRoutes.Held task, int uploads) =>
        UntilAsync(async () => (await world.TaskAsync(task.Id)).UploadsOpen == uploads);

    private static async Task UntilAsync(Func<Task<bool>> happened)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (!await happened())
        {
            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline);
            await Task.Delay(50);
        }
    }

    private static async Task<int> WaitingAsync(WorkerRoutes client)
    {
        using var response = await client.SendAsync(HttpMethod.Get, "/waiting");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var waiting = answer.RootElement.GetProperty("waiting").EnumerateArray().Single();
        waiting.GetProperty("capability").GetString().ShouldBe("therion");
        return waiting.GetProperty("count").GetInt32();
    }

    /// <summary>What was served to machines of a task's build, as each cave's record says.</summary>
    private async Task<List<WorkerDownloadAudit>> SentAsync(PipelineWorkerTask task, Guid? caveId = null)
    {
        var entries = await world.DbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.Exported && a.EntityType == WorkerDownloadAudit.EntityType
                && (caveId == null || a.EntityId == caveId.ToString()))
            .OrderBy(a => a.Id).ToListAsync());
        return [.. entries.Select(e => WorkerDownloadAudit.Parse(e.Changes)!).Where(e => e.TaskId == task.Id)];
    }

    /// <summary>Waits for the task here, as a runner would, and keeps what is said of it.</summary>
    private ConcurrentQueue<(int Stream, string Text)> Listen(PipelineWorkerTask task)
    {
        var folders = world.FoldersOf(task.AttemptId);
        var request = JsonSerializer.Deserialize<StepRequest>(
            File.ReadAllText(Path.Combine(folders.Control, StepContract.RequestFile)), JsonSerializerOptions.Web)!;
        var lines = new Lines();
        world.Factory.Services.GetRequiredService<WorkerStepSinks>().Open(new StepInvocation(request, folders, lines, new Progress<StepProgress>()));
        return lines.Written;
    }

    private sealed class Lines : IStepLogSink
    {
        public ConcurrentQueue<(int Stream, string Text)> Written { get; } = new();

        public void Write(int stream, string text) => Written.Enqueue((stream, text));
    }

    private async Task<(Guid LinkId, Guid RunId)> BuiltAsync(Guid? readerId = null)
    {
        var cave = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(cave, world.Repository().Url)).GetProperty("id").GetGuid();
        if (readerId is { } reader)
        {
            await world.GrantOnCaveAsync(cave, (reader, "read, viewExactLocation", "allow"));
            await world.GrantOnLinkAsync(linkId, (reader, "read, execute"));
        }

        return (linkId, await RunAsync(linkId));
    }

    private async Task<Guid> RunAsync(Guid linkId)
    {
        var runId = await world.BuildAsync(linkId);
        await world.RunBuildAsync(runId);
        return runId;
    }
}
