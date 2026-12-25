// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Auth;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Workers;

namespace SilexGis.Api.Tests;

/// <summary>
/// The administrators' build workers, and a worker's check-in: who may issue, change, give a new
/// token to and withdraw which worker; that a token is told once and an old one opens nothing; what
/// each act leaves on record, and that a machine's own calls leave nothing there.
/// </summary>
/// <remarks>
/// <c>keeper</c> is a member of the shipped Administrators group who was given the settings as well:
/// they may change them and are not a full administrator, which is whom the rules of who may keep
/// which worker are about.
/// Every account, cave, repository and machine is invented.
/// </remarks>
public sealed class PipelineWorkerAdminTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PipelineRightsWorld world = null!;

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString, settings: WorkerWorld.On);
        await world.AddAsync("keeper", GlobalRoles.Editor);
        await world.JoinAdministratorsAsync("keeper");
        await GrantSettingsAsync("keeper", AccessAction.Read | AccessAction.Write);
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    /// <summary>
    /// The theft the rule exists for: somebody who may change the settings and may not see a protected
    /// cave asks for a new token of a machine that is sent them, and runs the worker program with it.
    /// </summary>
    [Fact]
    public async Task A_new_token_for_a_worker_that_may_have_protected_caves_is_a_full_administrators_and_the_old_one_works_on()
    {
        var trusted = await world.IssueAsync(exactLocations: true);
        var before = await world.WorkerAsync(trusted.Id);

        var stolen = await PostAsync("keeper", $"/{trusted.Id}/token");

        (await RefusedAsync(stolen)).ShouldBe("403:pipeline_worker.exact_locations_forbidden");
        (await stolen.Content.ReadAsStringAsync()).ShouldNotContain(WorkerTokens.Marker);
        var after = await world.WorkerAsync(trusted.Id);
        after.TokenHash.ShouldBe(before.TokenHash);
        after.TokenSetBy.ShouldBe(world["admin"].Id);
        (await world.HelloAsync(trusted.Token)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The fixture: the same request of a full administrator is answered with a token.
        (await PostAsync("admin", $"/{trusted.Id}/token")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_new_token_for_somebody_elses_worker_or_nobodys_is_a_full_administrators()
    {
        var member = await world.AddAsync("member", GlobalRoles.Editor);
        var theirs = await world.IssueAsync(operatorId: member.Id);
        var nobodys = await world.IssueAsync();
        await world.DbAsync(db => db.PipelineWorkers.Where(w => w.Id == nobodys.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.OperatorUserId, (Guid?)null)));

        foreach (var worker in new[] { theirs, nobodys })
        {
            (await RefusedAsync(await PostAsync("keeper", $"/{worker.Id}/token"))).ShouldBe("403:pipeline_worker.operator_forbidden");
            (await world.HelloAsync(worker.Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // Their own, they renew.
        var own = await world.IssueAsync("keeper");
        (await PostAsync("keeper", $"/{own.Id}/token")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Until it may have protected caves: then it is out of their hands, whoever answers for it.
        (await PatchAsync("admin", own.Id, new { exactLocations = true })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await RefusedAsync(await PostAsync("keeper", $"/{own.Id}/token"))).ShouldBe("403:pipeline_worker.exact_locations_forbidden");
    }

    [Fact]
    public async Task A_new_token_asked_for_while_the_worker_is_being_let_have_protected_caves_waits_and_is_refused()
    {
        var own = await world.IssueAsync("keeper");
        Task<HttpResponseMessage> asked;
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.PipelineWorkers.Where(w => w.Id == own.Id).ExecuteUpdateAsync(s => s.SetProperty(w => w.ExactLocations, true));
            asked = PostAsync("keeper", $"/{own.Id}/token");
            (await Task.WhenAny(asked, Task.Delay(TimeSpan.FromSeconds(2)))).ShouldNotBe(asked, "it waits for the change under way");
            await transaction.CommitAsync();
        }

        (await RefusedAsync(await asked)).ShouldBe("403:pipeline_worker.exact_locations_forbidden");
        (await world.HelloAsync(own.Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Everything_but_switching_off_and_withdrawing_is_refused_on_a_worker_that_is_not_ones_own()
    {
        var member = await world.AddAsync("member", GlobalRoles.Editor);
        var theirs = await world.IssueAsync(operatorId: member.Id, attested: false);
        var trusted = await world.IssueAsync("keeper");
        (await PatchAsync("admin", trusted.Id, new { exactLocations = true })).StatusCode.ShouldBe(HttpStatusCode.OK);
        object[] changes =
        [
            new { enabled = true }, new { capabilities = new[] { "therion" } }, new { sandboxAttested = true }, new { sandboxNote = "mine now" },
            new { name = "another name" }, new { maxConcurrent = 2 }, new { onDemand = true }, new { operatorUserId = world["keeper"].Id },
            // Switching off with something else beside it is not only switching off.
            new { enabled = false, maxConcurrent = 2 },
        ];

        foreach (var change in changes)
        {
            (await RefusedAsync(await PatchAsync("keeper", theirs.Id, change)))
                .ShouldBe("403:pipeline_worker.operator_forbidden", JsonSerializer.Serialize(change));
            (await RefusedAsync(await PatchAsync("keeper", trusted.Id, change)))
                .ShouldBe("403:pipeline_worker.exact_locations_forbidden", JsonSerializer.Serialize(change));
        }

        foreach (var worker in new[] { theirs, trusted })
        {
            var off = await PatchAsync("keeper", worker.Id, new { enabled = false });
            off.StatusCode.ShouldBe(HttpStatusCode.OK, await off.Content.ReadAsStringAsync());
            (await off.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mayEdit").GetBoolean().ShouldBeFalse();
            (await world.WorkerAsync(worker.Id)).Enabled.ShouldBeFalse();

            // And not back on: that gives the trust again.
            (await PatchAsync("keeper", worker.Id, new { enabled = true })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await DeleteAsync("keeper", worker.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }
    }

    [Fact]
    public async Task Naming_another_operator_and_the_switch_for_protected_caves_are_a_full_administrators()
    {
        var member = await world.AddAsync("member", GlobalRoles.Editor);
        (await RefusedAsync(await IssueAsync("keeper", new { name = "b1", capabilities = new[] { "therion" }, operatorUserId = member.Id })))
            .ShouldBe("403:pipeline_worker.operator_forbidden");
        (await RefusedAsync(await IssueAsync("keeper", new { name = "b2", capabilities = new[] { "therion" }, exactLocations = true })))
            .ShouldBe("403:pipeline_worker.exact_locations_forbidden");

        var own = await world.IssueAsync("keeper");
        (await RefusedAsync(await PatchAsync("keeper", own.Id, new { operatorUserId = member.Id })))
            .ShouldBe("403:pipeline_worker.operator_forbidden");
        (await RefusedAsync(await PatchAsync("keeper", own.Id, new { exactLocations = true })))
            .ShouldBe("403:pipeline_worker.exact_locations_forbidden");
        var stored = await world.WorkerAsync(own.Id);
        stored.OperatorUserId.ShouldBe(world["keeper"].Id);
        stored.ExactLocations.ShouldBeFalse();

        // A full administrator does each, and the row says who and when.
        var switched = await PatchAsync("admin", own.Id, new { operatorUserId = member.Id, exactLocations = true });
        switched.StatusCode.ShouldBe(HttpStatusCode.OK, await switched.Content.ReadAsStringAsync());
        stored = await world.WorkerAsync(own.Id);
        stored.OperatorUserId.ShouldBe(member.Id);
        stored.ExactLocations.ShouldBeTrue();
        stored.ExactLocationsSetBy.ShouldBe(world["admin"].Id);
        stored.ExactLocationsSetAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task What_one_may_keep_one_issues_changes_and_reads_back()
    {
        var issued = await IssueAsync("keeper", new { name = "  invented box  ", capabilities = new[] { "therion", "therion" }, sandboxNote = " the shed " });
        issued.StatusCode.ShouldBe(HttpStatusCode.Created, await issued.Content.ReadAsStringAsync());
        var answer = await issued.Content.ReadFromJsonAsync<JsonElement>();
        var token = answer.GetProperty("token").GetString()!;
        WorkerTokens.IsPlausible(token).ShouldBeTrue();
        var shown = answer.GetProperty("worker");
        var id = shown.GetProperty("id").GetGuid();
        issued.Headers.Location!.ToString().ShouldEndWith($"/api/v1/admin/pipeline-workers/{id}");
        shown.GetProperty("name").GetString().ShouldBe("invented box");
        shown.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).ShouldBe(["therion"]);
        shown.GetProperty("operator").GetProperty("id").GetGuid().ShouldBe(world["keeper"].Id);
        shown.GetProperty("operator").GetProperty("displayName").GetString().ShouldNotBeNullOrEmpty();
        shown.GetProperty("tokenSetBy").GetProperty("id").GetGuid().ShouldBe(world["keeper"].Id);
        shown.GetProperty("tokenPrefix").GetString().ShouldBe(token[..WorkerTokens.PrefixLength]);
        shown.GetProperty("operatorActive").GetBoolean().ShouldBeTrue();
        shown.GetProperty("exactLocations").GetBoolean().ShouldBeFalse();
        shown.GetProperty("sandboxNote").GetString().ShouldBe("the shed");
        shown.GetProperty("maxConcurrent").GetInt32().ShouldBe(1);
        shown.GetProperty("online").GetBoolean().ShouldBeFalse();
        shown.GetProperty("mayEdit").GetBoolean().ShouldBeTrue();
        shown.GetProperty("reported").ValueKind.ShouldBe(JsonValueKind.Null);

        // The name is taken, for another machine and for a change.
        (await RefusedAsync(await IssueAsync("keeper", new { name = "invented box", capabilities = new[] { "therion" } })))
            .ShouldBe("409:pipeline_worker.name_taken");
        var other = await world.IssueAsync("keeper", name: "second box");
        (await RefusedAsync(await PatchAsync("keeper", other.Id, new { name = "invented box" }))).ShouldBe("409:pipeline_worker.name_taken");

        var changed = await PatchAsync("keeper", id, new { name = "karst box", maxConcurrent = 3, onDemand = true, sandboxNote = "", sandboxAttested = true });
        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
        var now = await changed.Content.ReadFromJsonAsync<JsonElement>();
        now.GetProperty("name").GetString().ShouldBe("karst box");
        now.GetProperty("maxConcurrent").GetInt32().ShouldBe(3);
        now.GetProperty("onDemand").GetBoolean().ShouldBeTrue();
        now.GetProperty("sandboxNote").ValueKind.ShouldBe(JsonValueKind.Null);
        now.GetProperty("sandboxAttestedBy").GetProperty("id").GetGuid().ShouldBe(world["keeper"].Id);

        // Taking the statement back leaves who took it, and when.
        (await PatchAsync("keeper", id, new { sandboxAttested = false })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var stored = await world.WorkerAsync(id);
        stored.SandboxAttested.ShouldBeFalse();
        stored.SandboxAttestedBy.ShouldBe(world["keeper"].Id);
        stored.SandboxAttestedAt.ShouldNotBeNull();
        stored.TokenHash.ShouldBe(WorkerTokens.Hash(token), "a change of the record is no change of its token");
    }

    [Fact]
    public async Task What_cannot_be_is_refused_by_name()
    {
        var locked = await world.AddAsync("locked", GlobalRoles.Editor);
        await world.DbAsync(db => db.Users.Where(u => u.Id == locked.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.LockoutEnd, DateTimeOffset.UtcNow.AddDays(1))));
        var therion = new[] { "therion" };
        (await RefusedAsync(await IssueAsync("admin", new { name = "b", capabilities = new[] { "therion", "blender" } })))
            .ShouldBe("400:pipeline_worker.capability_unknown");
        (await RefusedAsync(await IssueAsync("admin", new { name = "b", capabilities = therion, operatorUserId = Guid.NewGuid() })))
            .ShouldBe("400:pipeline_worker.operator_unknown");
        (await RefusedAsync(await IssueAsync("admin", new { name = "b", capabilities = therion, operatorUserId = locked.Id })))
            .ShouldBe("400:pipeline_worker.operator_unknown");
        object[] bodies =
        [
            new { name = " ", capabilities = therion }, new { capabilities = therion }, new { name = new string('n', 101), capabilities = therion },
            new { name = "two\nlines", capabilities = therion }, new { name = "b" }, new { name = "b", capabilities = Array.Empty<string>() },
            new { name = "b", capabilities = therion, maxConcurrent = 0 }, new { name = "b", capabilities = therion, maxConcurrent = 9 },
            new { name = "b", capabilities = therion, sandboxNote = new string('n', 501) },
        ];
        foreach (var body in bodies)
        {
            (await RefusedAsync(await IssueAsync("admin", body))).ShouldBe("400:validation.failed", JsonSerializer.Serialize(body));
        }

        var worker = await world.IssueAsync();
        object[] changes = [new { name = "" }, new { capabilities = Array.Empty<string>() }, new { maxConcurrent = 9 }, new { sandboxNote = new string('n', 501) }];
        foreach (var change in changes)
        {
            (await RefusedAsync(await PatchAsync("admin", worker.Id, change))).ShouldBe("400:validation.failed", JsonSerializer.Serialize(change));
        }

        (await RefusedAsync(await PatchAsync("admin", worker.Id, new { capabilities = new[] { "blender" } })))
            .ShouldBe("400:pipeline_worker.capability_unknown");
        (await RefusedAsync(await PatchAsync("admin", worker.Id, new { operatorUserId = locked.Id })))
            .ShouldBe("400:pipeline_worker.operator_unknown");
        (await world.DbAsync(db => db.PipelineWorkers.CountAsync(w => w.Name == "b"))).ShouldBe(0);
    }

    [Fact]
    public async Task The_routes_ask_the_settings_and_a_session()
    {
        await world.AddAsync("administrator", GlobalRoles.Editor);
        await world.JoinAdministratorsAsync("administrator");
        await world.AddAsync("looks", GlobalRoles.Viewer);
        await GrantSettingsAsync("looks", AccessAction.Read);
        var worker = await world.IssueAsync();
        var seen = await AnswerAsync(await world["looks"].Client.GetAsync(WorkerWorld.Admin));
        seen.GetProperty("workers").EnumerateArray().ShouldAllBe(w => !w.GetProperty("mayEdit").GetBoolean());
        foreach (var name in new[] { "administrator", "owner" })
        {
            (await RefusedAsync(await world[name].Client.GetAsync(WorkerWorld.Admin))).ShouldBe("403:access.forbidden");
        }

        foreach (var name in new[] { "administrator", "owner", "looks" })
        {
            (await RefusedAsync(await IssueAsync(name, new { name = "b", capabilities = new[] { "therion" } }))).ShouldBe("403:access.forbidden");
            (await RefusedAsync(await PatchAsync(name, worker.Id, new { enabled = false }))).ShouldBe("403:access.forbidden");
            (await RefusedAsync(await PostAsync(name, $"/{worker.Id}/token"))).ShouldBe("403:access.forbidden");
            (await RefusedAsync(await DeleteAsync(name, worker.Id))).ShouldBe("403:access.forbidden");
        }

        // Nobody signed in, and the worker's own token, which opens the workers' routes and no other.
        foreach (var token in new[] { null, worker.Token })
        {
            using var client = world.Anonymous;
            client.DefaultRequestHeaders.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
            (await client.GetAsync(WorkerWorld.Admin)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await client.PostAsync($"{WorkerWorld.Admin}/{worker.Id}/token", null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await client.DeleteAsync($"{WorkerWorld.Admin}/{worker.Id}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await client.GetAsync("/api/v1/me")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        var nobody = Guid.NewGuid();
        (await RefusedAsync(await PatchAsync("admin", nobody, new { enabled = false }))).ShouldBe("404:pipeline_worker.not_found");
        (await RefusedAsync(await PostAsync("admin", $"/{nobody}/token"))).ShouldBe("404:pipeline_worker.not_found");
        (await RefusedAsync(await DeleteAsync("admin", nobody))).ShouldBe("404:pipeline_worker.not_found");
        (await world.WorkerAsync(worker.Id)).RevokedAt.ShouldBeNull();
    }

    [Fact]
    public async Task A_token_is_told_once_and_a_replaced_or_withdrawn_one_opens_nothing()
    {
        var worker = await world.IssueAsync("keeper");
        (await world.HelloAsync(worker.Token)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var renewed = await PostAsync("keeper", $"/{worker.Id}/token");
        renewed.StatusCode.ShouldBe(HttpStatusCode.OK, await renewed.Content.ReadAsStringAsync());
        var token = (await renewed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        token.ShouldNotBe(worker.Token);
        (await RefusedAsync(await world.HelloAsync(worker.Token))).ShouldBe("401:pipeline_worker.unauthorized");
        (await world.HelloAsync(token)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Neither token is in what is read later.
        var list = await (await world["admin"].Client.GetAsync(WorkerWorld.Admin)).Content.ReadAsStringAsync();
        var patched = await (await PatchAsync("keeper", worker.Id, new { maxConcurrent = 2 })).Content.ReadAsStringAsync();
        foreach (var text in new[] { list, patched })
        {
            text.ShouldContain(token[..WorkerTokens.PrefixLength]);
            text.ShouldNotContain(token);
            text.ShouldNotContain("hash", Case.Insensitive);
        }

        (await DeleteAsync("keeper", worker.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await RefusedAsync(await world.HelloAsync(token))).ShouldBe("401:pipeline_worker.unauthorized");

        // Withdrawn is for good: nothing brings it back, asking again is no error, and its name is free.
        (await RefusedAsync(await PostAsync("admin", $"/{worker.Id}/token"))).ShouldBe("404:pipeline_worker.not_found");
        (await RefusedAsync(await PatchAsync("admin", worker.Id, new { enabled = true }))).ShouldBe("404:pipeline_worker.not_found");
        var first = (await world.WorkerAsync(worker.Id)).RevokedAt.ShouldNotBeNull();
        (await DeleteAsync("keeper", worker.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await world.WorkerAsync(worker.Id)).RevokedAt.ShouldBe(first);
        await world.IssueAsync("keeper", name: worker.Shown.GetProperty("name").GetString());
        var workers = (await world["admin"].Client.GetFromJsonAsync<JsonElement>(WorkerWorld.Admin)).GetProperty("workers");
        var withdrawn = workers.EnumerateArray()
            .Select(w => w.TryGetProperty("revokedAt", out var at) && at.ValueKind != JsonValueKind.Null).ToList();
        withdrawn.SequenceEqual(withdrawn.Order()).ShouldBeTrue("the withdrawn ones are last");
        workers.EnumerateArray().Skip(withdrawn.IndexOf(true)).Select(w => w.GetProperty("id").GetGuid()).ShouldContain(worker.Id);
    }

    [Fact]
    public async Task Withdrawing_takes_back_what_the_worker_holds_and_nothing_of_another()
    {
        var runId = await BuiltAsync();
        var (gone, stays) = (await world.IssueAsync(), await world.IssueAsync());
        var held = await world.HoldAsync(runId, gone.Id);
        var reported = await world.HoldAsync(runId, gone.Id, PipelineWorkerTaskState.Reported);
        var others = await world.HoldAsync(runId, stays.Id);
        var offered = await world.HoldAsync(runId, workerId: null, PipelineWorkerTaskState.Offered);
        Holding(await ListAsync(), gone.Id).ShouldBe(1);

        (await DeleteAsync("admin", gone.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var tasks = await world.DbAsync(db => db.PipelineWorkerTasks.AsNoTracking().ToDictionaryAsync(t => t.Id));
        foreach (var id in new[] { held.Id, reported.Id })
        {
            tasks[id].State.ShouldBe(PipelineWorkerTaskState.Closed);
            tasks[id].ClosedAs.ShouldBe(WorkerTaskClosings.Withdrawn);
            tasks[id].ClosedAt.ShouldNotBeNull();
        }

        tasks[others.Id].State.ShouldBe(PipelineWorkerTaskState.Claimed);
        tasks[offered.Id].State.ShouldBe(PipelineWorkerTaskState.Offered);
        Holding(await ListAsync(), gone.Id).ShouldBe(0);
        Holding(await ListAsync(), stays.Id).ShouldBe(1);

        static int Holding(JsonElement list, Guid id) => list.GetProperty("workers").EnumerateArray()
            .Single(w => w.GetProperty("id").GetGuid() == id).GetProperty("holding").GetInt32();
    }

    [Fact]
    public async Task What_a_withdrawn_worker_built_stands_in_for_nothing_when_that_is_asked_wherever_it_was_copied_to()
    {
        var runId = await BuiltAsync();
        var (gone, stays) = (await world.IssueAsync(name: "the box"), await world.IssueAsync(name: "another box"));
        var steps = await world.DbAsync(async db =>
        {
            var placement = PipelineSteps.Find(PipelineSteps.TherionCompile)!.Placement;
            PipelineStepRun Add(string key, string? worker, PipelineStepRun? from = null, bool reused = false, string? at = null)
            {
                var step = new PipelineStepRun
                {
                    PipelineRunId = runId, StepId = $"invented-{key}", StepType = PipelineSteps.TherionCompile, Status = PipelineStatus.Succeeded,
                    Placement = at ?? placement, Worker = worker, ReuseKey = key, Reused = reused || from is not null, ReusedFromStepRunId = from?.Id,
                };
                db.PipelineStepRuns.Add(step);
                return step;
            }

            // Its name was changed since: the end of the name is what says which worker it was.
            var built = Add("built", WorkerStepName.Of("an earlier name", gone.Id));
            var copy = Add("copy", null, built);
            Add("copy-of-copy", null, copy);
            var theirs = Add("theirs", WorkerStepName.Of("the box", stays.Id));
            Add("their-copy", null, theirs);
            Add("lost-source", null, reused: true);
            Add("lost-source-of-the-servers", null, reused: true, at: StepPlacements.Api);
            Add("the-servers-own", "local");
            await db.SaveChangesAsync();
            return true;
        });
        steps.ShouldBeTrue();

        (await DeleteAsync("admin", gone.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await KeysAsync()).Count.ShouldBe(8, "withdrawing alone leaves what it built");
        (await StoppedAtAsync()).ValueKind.ShouldBe(JsonValueKind.Null, "and the page can offer the rest");

        // Thought of afterwards: asked again of the worker already withdrawn.
        (await world["admin"].Client.DeleteAsync($"{WorkerWorld.Admin}/{gone.Id}?stopReuse=true")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await KeysAsync()).ShouldBe(["lost-source-of-the-servers", "the-servers-own", "their-copy", "theirs"], ignoreOrder: true);
        (await StoppedAtAsync()).ValueKind.ShouldBe(JsonValueKind.String);

        async Task<JsonElement> StoppedAtAsync() => (await world["admin"].Client.GetFromJsonAsync<JsonElement>(WorkerWorld.Admin))
            .GetProperty("workers").EnumerateArray().Single(w => w.GetProperty("id").GetGuid() == gone.Id).GetProperty("reuseStoppedAt");

        Task<List<string>> KeysAsync() => world.DbAsync(db => db.PipelineStepRuns.AsNoTracking()
            .Where(s => s.PipelineRunId == runId && s.StepId.StartsWith("invented-") && s.ReuseKey != null)
            .Select(s => s.ReuseKey!).ToListAsync());
    }

    /// <summary>
    /// The two moments in which a result could slip past the question: its step is being closed while
    /// the worker is withdrawn, and an earlier result is being copied into another build.
    /// </summary>
    [Fact]
    public async Task What_is_stored_or_copied_while_its_worker_is_withdrawn_stands_in_for_nothing_either()
    {
        var runId = await BuiltAsync();
        var gone = await world.IssueAsync();
        var name = WorkerStepName.Of("the box", gone.Id);
        await using var mine = world.Factory.Services.CreateAsyncScope();
        var db = mine.ServiceProvider.GetRequiredService<SilexGisDbContext>();

        // A step's close asks while a withdrawal is under way: it is answered once that is over.
        await using (var withdrawal = await db.Database.BeginTransactionAsync())
        {
            await WorkerTasksSql.LockWorkerAsync(db, gone.Id, CancellationToken.None);
            var closing = AskAsync(name);
            await LockWaits.UntilParkedAsync(db, 1, closing, "the close of a step the worker ran");
            await db.PipelineWorkers.Where(w => w.Id == gone.Id).ExecuteUpdateAsync(s => s.SetProperty(w => w.RevokedAt, DateTimeOffset.UtcNow));
            await withdrawal.CommitAsync();
            (await closing).ShouldBeTrue();
        }

        (await AskAsync(WorkerStepName.Of("the box", (await world.IssueAsync()).Id))).ShouldBeFalse();
        (await AskAsync("in-process")).ShouldBeFalse();

        // A build copies the result while what the worker built is being stopped.
        var project = await db.PipelineRuns.Where(r => r.Id == runId).Select(r => r.PipelineProjectId).SingleAsync();
        PipelineStepRun Step(string id) => new()
        {
            PipelineRunId = runId, StepId = id, StepType = PipelineSteps.TherionCompile, Status = PipelineStatus.Succeeded,
            Placement = PipelineSteps.Find(PipelineSteps.TherionCompile)!.Placement, ReuseKey = "invented-key",
        };
        var built = Step("invented-built");
        built.Worker = name;
        db.PipelineStepRuns.Add(built);
        await db.SaveChangesAsync();
        await using (var copying = await db.Database.BeginTransactionAsync())
        {
            (await PipelineRunsSql.FindReusableAsync(db, project, "invented-key", CancellationToken.None)).ShouldBe([built.Id]);
            var withdrawn = world["admin"].Client.DeleteAsync($"{WorkerWorld.Admin}/{gone.Id}?stopReuse=true");
            await LockWaits.UntilParkedAsync(db, 1, withdrawn, "stopping the reuse of what is being copied");
            var copy = Step("invented-copy");
            copy.Reused = true;
            copy.ReusedFromStepRunId = built.Id;
            db.PipelineStepRuns.Add(copy);
            await db.SaveChangesAsync();
            await copying.CommitAsync();
            (await withdrawn).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        (await world.DbAsync(d => d.PipelineStepRuns.CountAsync(s => s.PipelineRunId == runId && s.StepId.StartsWith("invented-") && s.ReuseKey != null)))
            .ShouldBe(0);

        async Task<bool> AskAsync(string worker)
        {
            await using var scope = world.Factory.Services.CreateAsyncScope();
            var theirs = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await using var transaction = await theirs.Database.BeginTransactionAsync();
            return await WorkerTasksSql.WithdrawnAsync(theirs, worker, CancellationToken.None);
        }
    }

    [Fact]
    public async Task Every_act_of_a_person_is_on_record_under_their_name_and_a_machines_calls_are_not()
    {
        var member = await world.AddAsync("member", GlobalRoles.Editor);
        var worker = await world.IssueAsync("keeper", attested: false);
        await SameAsync("keeper", worker.Id, [("token", null, Prefix(worker.Token)), ("operatorUserId", null, world["keeper"].Id.ToString())]);

        (await PatchAsync("keeper", worker.Id, new { sandboxAttested = true })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await SameAsync("keeper", worker.Id, [("sandboxAttested", "false", "true"), ("token", Prefix(worker.Token), Prefix(worker.Token))]);

        (await PatchAsync("admin", worker.Id, new { exactLocations = true, operatorUserId = member.Id })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await SameAsync("admin", worker.Id,
            [("exactLocations", "false", "true"), ("operatorUserId", world["keeper"].Id.ToString(), member.Id.ToString()),
             ("token", Prefix(worker.Token), Prefix(worker.Token))]);

        var renewed = await PostAsync("admin", $"/{worker.Id}/token");
        var token = (await renewed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        await SameAsync("admin", worker.Id, [("token", Prefix(worker.Token), Prefix(token))]);

        // An ordinary change is in the history and is no change of permission.
        (await PatchAsync("admin", worker.Id, new { maxConcurrent = 4 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await PermissionAsync(worker.Id)).Count.ShouldBe(4);
        var changes = (await AuditAsync(worker.Id)).Where(a => a.Action == AuditActions.Updated).ToList();
        changes.Count.ShouldBe(4);
        changes[^1].Changes!.ShouldContain("axConcurrent");
        changes[^1].UserId.ShouldBe(world["admin"].Id);

        // Saying what already is, is no act.
        var before = (await AuditAsync(worker.Id)).Count;
        (await PatchAsync("admin", worker.Id, new { exactLocations = true, operatorUserId = member.Id, sandboxAttested = true, maxConcurrent = 4 }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AuditAsync(worker.Id)).Count.ShouldBe(before);

        // A machine's calls are kept on its row and write no history.
        (await world.HelloAsync(token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.WorkerAsync(worker.Id)).LastSeenAt.ShouldNotBeNull();
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            var registry = scope.ServiceProvider.GetRequiredService<WorkerRegistry>();
            var row = await world.WorkerAsync(worker.Id);
            await registry.SeenAsync(row, CancellationToken.None);
            await registry.NotOfferedAsync(row, [new WorkerNotOffered("exact_locations_off", 2)], CancellationToken.None);
        }

        (await AuditAsync(worker.Id)).Count.ShouldBe(before);

        (await DeleteAsync("keeper", worker.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var all = await AuditAsync(worker.Id);
        all.Count.ShouldBe(before + 1);
        all[^1].UserId.ShouldBe(world["keeper"].Id);

        // No row holds a token or the hash of one, however it might have been written.
        foreach (var secret in new[] { worker.Token, token })
        {
            var hash = WorkerTokens.Hash(secret);
            foreach (var form in new[] { secret, Convert.ToHexString(hash), Convert.ToHexStringLower(hash), Convert.ToBase64String(hash) })
            {
                all.ShouldAllBe(a => a.Changes == null || !a.Changes.Contains(form));
            }
        }

        static string Prefix(string text) => text[..WorkerTokens.PrefixLength];

        async Task SameAsync(string by, Guid id, (string Member, string? Old, string? New)[] expected)
        {
            var entry = (await PermissionAsync(id))[^1];
            entry.UserId.ShouldBe(world[by].Id);
            using var document = JsonDocument.Parse(entry.Changes!);
            document.RootElement.EnumerateObject()
                .Select(m => (m.Name, m.Value.GetProperty("old").GetString(), m.Value.GetProperty("new").GetString()))
                .ShouldBe(expected, ignoreOrder: true);
        }
    }

    [Fact]
    public async Task A_check_in_is_kept_and_answered_with_what_the_worker_can_be_offered_and_no_more()
    {
        var worker = await world.IssueAsync(attested: false, exactLocations: false);
        Shown(await ListAsync()).GetProperty("offers")[0].GetProperty("reason").GetString().ShouldBe("step_type_not_announced");

        var first = await AnswerAsync(await world.HelloAsync(worker.Token));
        first.GetProperty("protocol").GetInt32().ShouldBe(1);
        first.GetProperty("server").GetString()!.ShouldStartWith("SilexGIS ");
        first.GetProperty("leaseSeconds").GetInt32().ShouldBe(60);
        first.GetProperty("heartbeatSeconds").GetInt32().ShouldBe(10);
        first.GetProperty("claimHoldSeconds").GetInt32().ShouldBe(20);
        first.GetProperty("worker").EnumerateObject().Select(m => m.Name).ShouldBe(["name", "capabilities", "maxConcurrent", "onDemand"]);
        Offer(first).ShouldBe("sandbox_not_attested");

        var stored = await world.WorkerAsync(worker.Id);
        stored.Software.ShouldBe("silexgis-worker 0.1.0");
        stored.Protocol.ShouldBe(1);
        stored.LastSeenAt.ShouldNotBeNull();
        WorkerTrust.AnnouncementOf(stored)!.Steps.ShouldHaveSingleItem().TimeoutSeconds.ShouldBe(3600);

        (await PatchAsync("admin", worker.Id, new { sandboxAttested = true })).StatusCode.ShouldBe(HttpStatusCode.OK);
        Offer(await AnswerAsync(await world.HelloAsync(worker.Token))).ShouldBeNull();
        var shown = Shown(await ListAsync());
        shown.GetProperty("online").GetBoolean().ShouldBeTrue();
        shown.GetProperty("offers")[0].GetProperty("offered").GetBoolean().ShouldBeTrue();
        shown.GetProperty("reported").GetProperty("runner").GetProperty("confined").GetBoolean().ShouldBeTrue();
        shown.GetProperty("reported").GetProperty("steps")[0].GetProperty("type").GetString().ShouldBe(PipelineSteps.TherionCompile);

        // Its operator's account locked, or gone: offered nothing, and told so.
        await LockAsync(world["admin"].Id, DateTimeOffset.UtcNow.AddDays(1));
        Offer(await AnswerAsync(await world.HelloAsync(worker.Token))).ShouldBe("operator_missing");
        await LockAsync(world["admin"].Id, null);

        // Switched off, it still signs in, and is told so.
        (await PatchAsync("admin", worker.Id, new { enabled = false })).StatusCode.ShouldBe(HttpStatusCode.OK);
        Offer(await AnswerAsync(await world.HelloAsync(worker.Token))).ShouldBe("disabled");

        JsonElement Shown(JsonElement list) =>
            list.GetProperty("workers").EnumerateArray().Single(w => w.GetProperty("id").GetGuid() == worker.Id);

        static string? Offer(JsonElement answer)
        {
            var offer = answer.GetProperty("offers").EnumerateArray().ShouldHaveSingleItem();
            offer.GetProperty("capability").GetString().ShouldBe("therion");
            offer.GetProperty("offered").GetBoolean().ShouldBe(offer.GetProperty("reason").ValueKind == JsonValueKind.Null);
            return offer.GetProperty("reason").GetString();
        }

        Task LockAsync(Guid id, DateTimeOffset? until) => world.DbAsync(db => db.Users.Where(u => u.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.LockoutEnd, until)));
    }

    [Fact]
    public async Task A_call_with_no_workers_token_is_one_answer_whatever_it_carried_and_nothing_is_said_of_its_message()
    {
        var withdrawn = await world.IssueAsync();
        (await DeleteAsync("admin", withdrawn.Id)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var node = await world["admin"].Client.PostAsJsonAsync("/api/v1/admin/render-nodes", new { name = "invented node" });
        node.StatusCode.ShouldBe(HttpStatusCode.Created, await node.Content.ReadAsStringAsync());
        var nodeToken = (await node.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        nodeToken.ShouldStartWith("sgn_");
        var key = await AuthHelper.CreateAccessKeyAsync(world["admin"].Client);
        var session = world["admin"].Client.DefaultRequestHeaders.Authorization!.Parameter;

        var bodies = new HashSet<string>();
        foreach (var token in new[] { null, "", "sgw_", WorkerTokens.Mint().Token, withdrawn.Token, nodeToken, key, session, "sgw_" + new string('a', 500) })
        {
            foreach (var message in new[] { "{}", "not json" })
            {
                var answer = await world.HelloAsync(token, new StringContent(message, Encoding.UTF8, "application/json"));
                (await RefusedAsync(answer)).ShouldBe("401:pipeline_worker.unauthorized", token);
                bodies.Add(WithoutTrace(await answer.Content.ReadAsStringAsync()));
            }
        }

        bodies.ShouldHaveSingleItem();

        // A row whose hash is a render node's token's is still not one: the marker is asked first.
        await world.DbAsync(db => db.PipelineWorkers.Where(w => w.Id == withdrawn.Id).ExecuteUpdateAsync(s => s
            .SetProperty(w => w.RevokedAt, (DateTimeOffset?)null)
            .SetProperty(w => w.TokenHash, WorkerTokens.Hash(nodeToken))));
        (await RefusedAsync(await world.HelloAsync(nodeToken))).ShouldBe("401:pipeline_worker.unauthorized");

        static string WithoutTrace(string body)
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject();
            node.Remove("traceId");
            return node.ToJsonString();
        }
    }

    [Fact]
    public async Task A_message_that_is_not_one_is_refused_by_one_code_and_an_unknown_protocol_by_its_own()
    {
        var worker = await world.IssueAsync();
        var newer = WorkerWorld.Announcement();
        newer["protocol"] = 2;
        newer.Remove("runner");
        var unsupported = await world.HelloAsync(worker.Token, newer);
        (await RefusedAsync(unsupported)).ShouldBe("400:pipeline_worker.protocol_unsupported");
        var told = await unsupported.Content.ReadFromJsonAsync<JsonElement>();
        told.GetProperty("protocolMin").GetInt32().ShouldBe(1);
        told.GetProperty("protocolMax").GetInt32().ShouldBe(1);

        var noRunner = WorkerWorld.Announcement();
        noRunner.Remove("runner");
        var zero = WorkerWorld.Announcement();
        zero["software"] = "invented\0worker";
        var textual = WorkerWorld.Announcement();
        textual["protocol"] = "1";
        var large = WorkerWorld.Announcement();
        large["steps"] = new System.Text.Json.Nodes.JsonArray([.. Enumerable.Range(0, 64).Select(i => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
        {
            // Six bytes for each character once it is escaped, which is how it is kept.
            ["type"] = $"invented.step@{i + 1}", ["toolVersion"] = new string('é', 200), ["timeoutSeconds"] = 1,
        })]);
        string[] messages =
        [
            noRunner.ToJsonString(), zero.ToJsonString(), textual.ToJsonString(), large.ToJsonString(), "", "[]", "null", "{", "{}",
            WorkerWorld.Announcement().ToJsonString().Replace("silexgis-worker", "\\ud800", StringComparison.Ordinal),
            new string(' ', WorkerProtocol.MaxMessageBytes) + "{}",
            // A name given twice, at the top or within, also when one of them is written another way.
            With("\"runner\":null"), With("\"\\u0072unner\":null"), With("\"later\":{\"one\":1,\"one\":1}"),
            WorkerWorld.Announcement().ToJsonString().Replace("\"cancelStep\":true", "\"cancelStep\":true,\"cancelStep\":false", StringComparison.Ordinal),
            // A name in another case is another name, so the one that is asked for is missing.
            WorkerWorld.Announcement().ToJsonString().Replace("\"runner\"", "\"RUNNER\"", StringComparison.Ordinal),
        ];
        foreach (var message in messages)
        {
            var answer = await world.HelloAsync(worker.Token, new StringContent(message, Encoding.UTF8, "application/json"));
            (await RefusedAsync(answer)).ShouldBe("400:pipeline_worker.invalid_message", message.Length > 200 ? message[..200] : message);
        }

        var notText = new ByteArrayContent([.. "{\"software\":\""u8, 0xFF, .. "\"}"u8]);
        (await RefusedAsync(await world.HelloAsync(worker.Token, notText))).ShouldBe("400:pipeline_worker.invalid_message");
        (await world.WorkerAsync(worker.Id)).LastSeenAt.ShouldBeNull("nothing of a message that was refused is kept");

        // One it does not know a member of is a message all the same.
        var open = WorkerWorld.Announcement();
        open["later"] = true;
        (await world.HelloAsync(worker.Token, open)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // One such member may be another's name in capitals: it is not read as that one.
        var capitals = new StringContent(With("\"RUNNER\":null"), Encoding.UTF8, "application/json");
        (await world.HelloAsync(worker.Token, capitals)).StatusCode.ShouldBe(HttpStatusCode.OK);
        WorkerTrust.AnnouncementOf(await world.WorkerAsync(worker.Id)).ShouldNotBeNull().Runner.Confined.ShouldBeTrue();
        (await world["admin"].Client.GetAsync(WorkerWorld.Admin)).StatusCode.ShouldBe(HttpStatusCode.OK);

        static string With(string member) => WorkerWorld.Announcement().ToJsonString()[..^1] + "," + member + "}";
    }

    [Theory]
    [InlineData("\"nonsense\"")]
    [InlineData("[]")]
    [InlineData("runner")]
    [InlineData("steps")]
    public async Task An_announcement_that_was_kept_and_cannot_be_used_counts_as_none(string broken)
    {
        await world.ForgetWorkersAsync();
        var worker = await world.IssueAsync();
        (await world.HelloAsync(worker.Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var kept = WorkerWorld.Announcement();
        kept[broken == "steps" ? "steps" : "runner"] = broken == "steps" ? new System.Text.Json.Nodes.JsonArray((System.Text.Json.Nodes.JsonNode?)null) : null;
        await world.DbAsync(db => db.PipelineWorkers.Where(w => w.Id == worker.Id).ExecuteUpdateAsync(
            s => s.SetProperty(w => w.Announcement, broken is "runner" or "steps" ? kept.ToJsonString() : broken)));

        var page = await world["admin"].Client.GetFromJsonAsync<JsonElement>(WorkerWorld.Admin);
        var shown = page.GetProperty("workers").EnumerateArray().Single(w => w.GetProperty("id").GetGuid() == worker.Id);
        shown.GetProperty("reported").ValueKind.ShouldBe(JsonValueKind.Null);
        shown.GetProperty("offers").EnumerateArray().ShouldAllBe(o => !o.GetProperty("offered").GetBoolean());

        // Whoever else's build is planned meanwhile is not stopped by it.
        var run = await world.BuildAsync((await world.LinkAsync(await world.CreateCaveAsync(), world.Repository().Url)).GetProperty("id").GetGuid());
        await world.RunBuildAsync(run);
        (await world.DbAsync(db => db.PipelineRuns.Where(r => r.Id == run).Select(r => r.Status).SingleAsync())).ShouldBe(PipelineStatus.Succeeded);
    }

    [Fact]
    public async Task With_workers_switched_off_one_is_prepared_and_none_is_answered()
    {
        await using var off = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString);
        var worker = await off.IssueAsync();
        var list = await off["admin"].Client.GetFromJsonAsync<JsonElement>(WorkerWorld.Admin);
        list.GetProperty("enabled").GetBoolean().ShouldBeFalse();
        list.GetProperty("prefer").GetString().ShouldBe("local");
        list.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).ShouldBe(["therion"]);

        foreach (var token in new[] { worker.Token, WorkerTokens.Mint().Token, null })
        {
            foreach (var message in new[] { WorkerWorld.Announcement().ToJsonString(), "not json" })
            {
                (await RefusedAsync(await off.HelloAsync(token, new StringContent(message, Encoding.UTF8, "application/json"))))
                    .ShouldBe("404:pipeline_worker.disabled");
            }
        }

        (await off.WorkerAsync(worker.Id)).LastSeenAt.ShouldBeNull();
    }

    [Fact]
    public async Task A_workers_last_call_is_kept_to_the_ten_seconds_and_what_it_was_not_offered_as_counts()
    {
        var worker = await world.IssueAsync();
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var registry = scope.ServiceProvider.GetRequiredService<WorkerRegistry>();
        var row = await world.WorkerAsync(worker.Id);

        await registry.SeenAsync(row, CancellationToken.None);
        var first = (await world.WorkerAsync(worker.Id)).LastSeenAt.ShouldNotBeNull();
        await registry.SeenAsync(row, CancellationToken.None);
        (await world.WorkerAsync(worker.Id)).LastSeenAt.ShouldBe(first);
        await world.DbAsync(db => db.PipelineWorkers.Where(w => w.Id == worker.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.LastSeenAt, w => w.LastSeenAt!.Value.AddSeconds(-11))));
        await registry.SeenAsync(row, CancellationToken.None);
        (await world.WorkerAsync(worker.Id)).LastSeenAt!.Value.ShouldBeGreaterThan(first.AddSeconds(-1));

        await registry.NotOfferedAsync(row, [new WorkerNotOffered("operator_may_not_hold", 3)], CancellationToken.None);
        var shown = (await ListAsync()).GetProperty("workers").EnumerateArray().Single(w => w.GetProperty("id").GetGuid() == worker.Id);
        var reason = shown.GetProperty("notOffered").EnumerateArray().ShouldHaveSingleItem();
        reason.GetProperty("reason").GetString().ShouldBe("operator_may_not_hold");
        reason.GetProperty("count").GetInt32().ShouldBe(3);
        await registry.NotOfferedAsync(row, [], CancellationToken.None);
        (await world.WorkerAsync(worker.Id)).NotOffered.ShouldBeNull();
    }

    /// <summary>A build of a repository of one open cave, run here to its end.</summary>
    private async Task<Guid> BuiltAsync()
    {
        var link = await world.LinkAsync(await world.CreateCaveAsync(), world.Repository().Url);
        var runId = await world.BuildAsync(link.GetProperty("id").GetGuid());
        await world.RunBuildAsync(runId);
        return runId;
    }

    /// <summary>Gives an account the settings by a rule of its own, as an administrator's permissions page would.</summary>
    private Task GrantSettingsAsync(string name, AccessAction actions) => world.DbAsync(async db =>
    {
        db.AccessEntries.Add(new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User,
            SubjectId = world[name].Id,
            Effect = AccessEffect.Allow,
            Actions = actions,
            ScopeKind = AccessScopeKind.All,
            Domain = AccessDomain.Settings,
        });
        await db.SaveChangesAsync();
    });

    private Task<JsonElement> ListAsync() => world["admin"].Client.GetFromJsonAsync<JsonElement>(WorkerWorld.Admin);

    private Task<HttpResponseMessage> IssueAsync(string by, object body) => world[by].Client.PostAsJsonAsync(WorkerWorld.Admin, body);

    private Task<HttpResponseMessage> PatchAsync(string by, Guid id, object body) =>
        world[by].Client.PatchAsJsonAsync($"{WorkerWorld.Admin}/{id}", body);

    private Task<HttpResponseMessage> PostAsync(string by, string path) => world[by].Client.PostAsync(WorkerWorld.Admin + path, null);

    private Task<HttpResponseMessage> DeleteAsync(string by, Guid id) => world[by].Client.DeleteAsync($"{WorkerWorld.Admin}/{id}");

    private Task<List<AuditEntry>> AuditAsync(Guid id) => world.DbAsync(db => db.AuditEntries.AsNoTracking()
        .Where(a => a.EntityType == nameof(PipelineWorker) && a.EntityId == id.ToString()).OrderBy(a => a.Id).ToListAsync());

    private async Task<List<AuditEntry>> PermissionAsync(Guid id) =>
        [.. (await AuditAsync(id)).Where(a => a.Action == AuditActions.PermissionChanged)];

    private static async Task<string> RefusedAsync(HttpResponseMessage response) =>
        $"{(int)response.StatusCode}:{await PipelineRightsWorld.CodeAsync(response)}";

    private static async Task<JsonElement> AnswerAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
