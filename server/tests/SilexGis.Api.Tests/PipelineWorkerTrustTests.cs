// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Activity;
using SilexGis.Infrastructure.Pipelines.Workers;

namespace SilexGis.Api.Tests;

/// <summary>
/// Which worker may be sent which build. The rule about a worker's operator is held, cell by cell,
/// to the route that serves a build's files: an account answers for exactly the builds whose
/// snapshot it would be given itself. On top of it, a build of any cave under location protection
/// goes only to a worker that was let have those. Each is asked of the rows as they are at that
/// moment, and every file served is on record under each cave.
/// </summary>
/// <remarks>Every account, cave, repository and machine is invented.</remarks>
public sealed class PipelineWorkerTrustTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Second = "second";

    private PipelineRightsWorld world = null!;

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString, settings: WorkerWorld.On);
        await world.ForgetWorkersAsync();
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task An_operator_answers_for_the_builds_whose_snapshot_the_route_would_give_them_and_the_switch_for_protected_ones()
    {
        var (builds, expected, _, _) = await MatrixAsync();
        foreach (var (account, holds) in expected)
        {
            foreach (var (cave, runId) in builds)
            {
                var may = await AskAsync(t => t.OperatorMayHoldAsync(world[account].Id, runId, CancellationToken.None));
                may.ShouldBe(holds.Contains(cave), $"{account} of {cave}");

                // The oracle. An account that cannot sign in asks the route nothing; a session it still
                // has open is no answer to whether a machine may be sent files in its name from now on.
                if (account != "cannotSignIn")
                {
                    may.ShouldBe(await SnapshotServedAsync(account, runId), $"{account} of {cave}: the route");
                }

                foreach (var exact in new[] { false, true })
                {
                    var isProtected = cave is "protected" or "protectedByAncestor";
                    (await AskAsync(world[account].Id, exact, runId)).ShouldBe(
                        account == "cannotSignIn" ? WorkerRefusal.OperatorMissing
                        : !may ? WorkerRefusal.OperatorMayNotHold
                        : isProtected && !exact ? WorkerRefusal.ExactLocationsOff
                        : WorkerRefusal.None,
                        $"{account} of {cave}, let have protected caves: {exact}");
                }
            }
        }

        foreach (var runId in builds.Values)
        {
            (await AskAsync(null, exact: true, runId)).ShouldBe(WorkerRefusal.OperatorMissing);
            (await AskAsync(Guid.NewGuid(), exact: true, runId)).ShouldBe(WorkerRefusal.OperatorMissing);
        }

        // A build that is gone may be sent to nobody; a step that tells no position needs no switch.
        (await AskAsync(world["admin"].Id, exact: true, Guid.NewGuid())).ShouldBe(WorkerRefusal.OperatorMayNotHold);
        (await AskAsync(world["admin"].Id, exact: false, builds["protected"], f => f with { DisclosesLocation = false }))
            .ShouldBe(WorkerRefusal.None);

        // Before there is a build: the link as it stands.
        foreach (var (cave, runId) in builds)
        {
            var verdict = await AskAsync(async (trust, db) =>
            {
                var project = await db.PipelineRuns.Where(r => r.Id == runId)
                    .Join(db.PipelineProjects.AsNoTracking(), r => r.PipelineProjectId, p => p.Id, (r, p) => p).SingleAsync();
                var worker = Ready(world["places"].Id, exact: false);
                return await trust.MayReceiveAsync(
                    worker, await trust.OperatorAsync(worker, CancellationToken.None), WorkerWorld.Compile(Guid.Empty), project, CancellationToken.None);
            });
            verdict.Refusal.ShouldBe(cave switch
            {
                "open" => WorkerRefusal.None,
                "deleted" => WorkerRefusal.OperatorMayNotHold,
                _ => WorkerRefusal.ExactLocationsOff,
            }, cave);
        }
    }

    [Fact]
    public async Task What_the_workers_own_record_says_is_asked_before_its_operator()
    {
        var runId = await BuiltAsync(await world.CreateCaveAsync());
        var admin = world["admin"].Id;
        (await RefusalAsync(_ => { })).ShouldBe(WorkerRefusal.None);
        (await RefusalAsync(w => w.Enabled = false)).ShouldBe(WorkerRefusal.Disabled);
        (await RefusalAsync(w => w.RevokedAt = DateTimeOffset.UtcNow)).ShouldBe(WorkerRefusal.Disabled);
        (await RefusalAsync(w => w.Capabilities = [])).ShouldBe(WorkerRefusal.CapabilityNotAllowed);
        (await RefusalAsync(w => w.Announcement = null)).ShouldBe(WorkerRefusal.StepTypeNotAnnounced);
        (await RefusalAsync(w => w.SandboxAttested = false)).ShouldBe(WorkerRefusal.SandboxNotAttested);

        Task<WorkerRefusal> RefusalAsync(Action<PipelineWorker> with)
        {
            var worker = Ready(admin, exact: true);
            with(worker);
            return AskAsync(async t => (await t.MayReceiveAsync(worker, WorkerWorld.Compile(runId), CancellationToken.None)).Refusal);
        }
    }

    [Fact]
    public async Task A_build_of_several_caves_goes_by_every_one_of_them()
    {
        var both = await world.AddAsync("both", GlobalRoles.Viewer);
        var one = await world.AddAsync("one", GlobalRoles.Viewer);
        var (open, guarded) = (await world.CreateCaveAsync(), await world.CreateCaveAsync(locationProtected: true));
        await world.GrantOnCaveAsync(guarded, (both.Id, "read, viewExactLocation", "allow"), (one.Id, "read", "deny"));
        var linkId = await LinkAsync(open, (both.Id, "read, execute"), (one.Id, "read, execute"));
        await BindAsync(linkId, guarded);
        var runId = await RunAsync(linkId);

        foreach (var (account, exact, expected) in new[]
        {
            ("both", true, WorkerRefusal.None), ("both", false, WorkerRefusal.ExactLocationsOff),
            ("one", true, WorkerRefusal.OperatorMayNotHold), ("one", false, WorkerRefusal.OperatorMayNotHold),
            ("admin", true, WorkerRefusal.None), ("admin", false, WorkerRefusal.ExactLocationsOff),
        })
        {
            (await AskAsync(world[account].Id, exact, runId)).ShouldBe(expected, $"{account}, {exact}");
            (await AskAsync(t => t.OperatorMayHoldAsync(world[account].Id, runId, CancellationToken.None)))
                .ShouldBe(await SnapshotServedAsync(account, runId), $"{account}: the route");
        }

        // The build is held to the cave it was made over after its target is unbound.
        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{linkId}/targets/{Second}/cave"))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AskAsync(both.Id, exact: false, runId)).ShouldBe(WorkerRefusal.ExactLocationsOff);
        (await AskAsync(one.Id, exact: true, runId)).ShouldBe(WorkerRefusal.OperatorMayNotHold);
    }

    [Fact]
    public async Task What_changes_between_two_questions_is_judged_as_it_is_at_the_second()
    {
        var member = await world.AddAsync("member", GlobalRoles.Viewer);
        var (cave, other) = (await world.CreateCaveAsync(), await world.CreateCaveAsync());
        await world.GrantOnCaveAsync(cave, (member.Id, "read, viewExactLocation", "allow"));
        var linkId = await LinkAsync(cave, (member.Id, "read, execute"));
        var runId = await RunAsync(linkId);
        (await AskAsync(member.Id, exact: false, runId)).ShouldBe(WorkerRefusal.None);

        // Protection switched on after the build was made.
        await ProtectAsync(cave, true);
        (await AskAsync(member.Id, exact: false, runId)).ShouldBe(WorkerRefusal.ExactLocationsOff);
        (await AskAsync(member.Id, exact: true, runId)).ShouldBe(WorkerRefusal.None);
        await ProtectAsync(cave, false);
        (await AskAsync(member.Id, exact: false, runId)).ShouldBe(WorkerRefusal.None);

        // A target bound to a cave the operator does not place.
        await world.GrantOnCaveAsync(other, (member.Id, "read", "deny"));
        await BindAsync(linkId, other);
        (await AskAsync(member.Id, exact: true, runId)).ShouldBe(WorkerRefusal.OperatorMayNotHold);
        (await SnapshotServedAsync("member", runId)).ShouldBeFalse("the route");

        // To one that is protected and in the bin: nobody is asked to place it, and its survey is in the files.
        await ProtectAsync(other, true);
        (await world["owner"].Client.DeleteAsync($"/api/v1/caves/{other}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await SnapshotServedAsync("member", runId)).ShouldBeTrue("the fixture: a bound cave in the bin does not close the link");
        (await AskAsync(member.Id, exact: false, runId)).ShouldBe(WorkerRefusal.ExactLocationsOff);
        (await AskAsync(member.Id, exact: true, runId)).ShouldBe(WorkerRefusal.None);

        // The right on the link taken back.
        await world.GrantOnLinkAsync(linkId, (member.Id, "read"));
        (await AskAsync(member.Id, exact: true, runId)).ShouldBe(WorkerRefusal.OperatorMayNotHold);
    }

    [Fact]
    public async Task A_hosted_repositorys_other_caves_and_a_cave_deleted_for_good_count_as_the_route_counts_them()
    {
        var member = await world.AddAsync("member", GlobalRoles.Viewer);
        var (cave, earlier) = (await world.CreateCaveAsync(), await world.CreateCaveAsync());
        await world.GrantOnCaveAsync(earlier, (member.Id, "read", "deny"));
        var runId = await BuiltAsync(cave, (member.Id, "read, execute"));
        (await AskAsync(member.Id, exact: true, runId)).ShouldBe(WorkerRefusal.None);

        // The repository's history holds a cave an earlier link pushed.
        var repository = $"invented-{Guid.NewGuid():N}"[..20];
        await world.DbAsync(async db =>
        {
            db.GitHostedRepositories.Add(new GitHostedRepository { Name = repository });
            foreach (var held in new[] { cave, earlier })
            {
                db.GitHostedRepositoryCaves.Add(new GitHostedRepositoryCave { RepositoryName = repository, CaveFeatureId = held, AddedAt = DateTimeOffset.UtcNow });
            }

            await db.SaveChangesAsync();
            await db.PipelineRuns.Where(r => r.Id == runId).Join(db.PipelineProjects, r => r.PipelineProjectId, p => p.Id, (r, p) => p)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.HostedRepository, repository));
        });
        (await AskAsync(member.Id, exact: true, runId)).ShouldBe(WorkerRefusal.OperatorMayNotHold);
        (await SnapshotServedAsync("member", runId)).ShouldBeFalse();
        (await AskAsync(world["admin"].Id, exact: false, runId)).ShouldBe(WorkerRefusal.None);

        // An id that names no cave any more: a full administrator alone, and as a protected cave.
        await world.DbAsync(db => db.GitHostedRepositoryCaves.Where(c => c.RepositoryName == repository && c.CaveFeatureId == earlier)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CaveFeatureId, Guid.NewGuid())));
        foreach (var account in new[] { "member", "owner", "admin" })
        {
            var served = await SnapshotServedAsync(account, runId);
            served.ShouldBe(account == "admin", account);
            (await AskAsync(world[account].Id, exact: true, runId)).ShouldBe(served ? WorkerRefusal.None : WorkerRefusal.OperatorMayNotHold, account);
        }

        (await AskAsync(world["admin"].Id, exact: false, runId)).ShouldBe(WorkerRefusal.ExactLocationsOff);
    }

    [Fact]
    public async Task Every_file_served_is_on_record_under_each_cave_each_time_and_outlives_the_build()
    {
        var (open, guarded) = (await world.CreateCaveAsync(), await world.CreateCaveAsync(locationProtected: true));
        var linkId = await LinkAsync(open);
        await BindAsync(linkId, guarded);
        var runId = await RunAsync(linkId);
        var issued = await world.IssueAsync(exactLocations: true);
        (await world.HelloAsync(issued.Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var task = await world.HoldAsync(runId, issued.Id);
        var input = new WorkerTaskInput("source", "in/source/source.tar", new string('a', 64), 2048);

        (await ServeAsync(issued.Id, task, input)).ShouldBe(WorkerRefusal.None);
        (await ServeAsync(issued.Id, task, input)).ShouldBe(WorkerRefusal.None);
        (await ServeAsync(issued.Id, task, input with { Port = "configuration" })).ShouldBe(WorkerRefusal.None);

        // A right taken away between two files stops the second, and what was not served is not on record.
        (await world["admin"].Client.PatchAsJsonAsync($"{WorkerWorld.Admin}/{issued.Id}", new { exactLocations = false }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ServeAsync(issued.Id, task, input)).ShouldBe(WorkerRefusal.ExactLocationsOff);

        var commit = await world.DbAsync(db => db.PipelineRuns.Where(r => r.Id == runId).Select(r => r.CommitSha).SingleAsync());
        await world.DbAsync(db => db.PipelineRuns.Where(r => r.Id == runId).ExecuteDeleteAsync());
        (await world.DbAsync(db => db.PipelineWorkerTasks.CountAsync(t => t.Id == task.Id))).ShouldBe(0, "the fixture: the task went with its build");
        foreach (var (caveId, isProtected) in new[] { (open, false), (guarded, true) })
        {
            var entries = await world.DbAsync(db => db.AuditEntries.AsNoTracking()
                .Where(a => a.EntityType == WorkerDownloadAudit.EntityType && a.EntityId == caveId.ToString())
                .OrderBy(a => a.Id).ToListAsync());
            entries.Count.ShouldBe(3);
            entries.ShouldAllBe(e => e.Action == AuditActions.Exported && e.UserId == null);
            entries.Select(e => WorkerDownloadAudit.Parse(e.Changes)!.Port).ShouldBe(["source", "source", "configuration"]);
            WorkerDownloadAudit.Parse(entries[0].Changes).ShouldBeEquivalentTo(new WorkerDownloadAudit(
                linkId, runId, task.StepRunId, task.AttemptId, task.Id, commit!, issued.Id,
                issued.Shown.GetProperty("name").GetString()!, issued.Token[..12], world["admin"].Id,
                "source", input.Sha256, input.Bytes, isProtected, new List<Guid> { open, guarded }));
        }
    }

    [Fact]
    public async Task A_caves_history_tells_once_for_each_build_and_machine_and_only_who_may_see_the_build()
    {
        var editor = await world.AddAsync("editor", GlobalRoles.Viewer);
        var (open, guarded) = (await world.CreateCaveAsync(), await world.CreateCaveAsync(locationProtected: true));
        foreach (var cave in new[] { open, guarded })
        {
            await world.GrantOnCaveAsync(cave, (editor.Id, "read, write", "allow"));
        }

        var alone = await LinkAsync(guarded);
        var both = await LinkAsync(open);
        await BindAsync(both, guarded);
        foreach (var (linkId, machines) in new[] { (alone, 2), (both, 1) })
        {
            var runId = await RunAsync(linkId);
            for (var i = 0; i < machines; i++)
            {
                var issued = await world.IssueAsync(exactLocations: true);
                (await world.HelloAsync(issued.Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
                var task = await world.HoldAsync(runId, issued.Id);
                var input = new WorkerTaskInput("source", "in/source/source.tar", new string('a', 64), 2048);
                foreach (var file in new[] { input, input, input with { Port = "configuration" } })
                {
                    (await ServeAsync(issued.Id, task, file)).ShouldBe(WorkerRefusal.None);
                }
            }
        }

        // Whoever changes the cave and may not place it — or not another cave of the same repository —
        // is told there is no repository, here as on its own page.
        (await SentLinesAsync("owner", guarded)).ShouldBe(3);
        (await SentLinesAsync("owner", open)).ShouldBe(1);
        (await SentLinesAsync("editor", guarded)).ShouldBe(0);
        (await SentLinesAsync("editor", open)).ShouldBe(0);
        await world.GrantOnCaveAsync(guarded, (editor.Id, "read, write, viewExactLocation", "allow"));
        (await SentLinesAsync("editor", guarded)).ShouldBe(3);
        (await SentLinesAsync("editor", open)).ShouldBe(1);

        async Task<int> SentLinesAsync(string account, Guid cave)
        {
            using var response = await world[account].Client.GetAsync($"/api/v1/history?entityType=feature&entityId={cave}&pageSize=200");
            response.StatusCode.ShouldBe(HttpStatusCode.OK, account);
            var answer = await response.Content.ReadFromJsonAsync<JsonElement>();
            var items = answer.GetProperty("items").EnumerateArray().ToList();
            answer.GetProperty("totalItems").GetInt32().ShouldBe(items.Count);
            return items.Count(e => e.GetProperty("action").GetString() == "exported");
        }
    }

    [Fact]
    public async Task Asking_whether_a_worker_may_have_a_build_is_nobodys_look_at_a_protected_cave()
    {
        var member = await world.AddAsync("member", GlobalRoles.Viewer);
        var cave = await world.CreateCaveAsync(locationProtected: true);
        await world.GrantOnCaveAsync(cave, (member.Id, "read, viewExactLocation", "allow"));
        var runId = await BuiltAsync(cave, (member.Id, "read, execute"));
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var reads = scope.ServiceProvider.GetRequiredService<ProtectedExactReads>();

        (await scope.ServiceProvider.GetRequiredService<WorkerTrust>()
            .MayReceiveAsync(Ready(member.Id, exact: true), WorkerWorld.Compile(runId), CancellationToken.None)).Refusal.ShouldBe(WorkerRefusal.None);

        reads.Count.ShouldBe(0);
    }

    [Fact]
    public async Task A_claim_is_given_exactly_what_the_worker_may_be_sent_and_no_answer_says_what_was_kept_from_it()
    {
        var (builds, expected, caves, addresses) = await MatrixAsync();
        var issued = await world.IssueAsync();
        using var client = new WorkerRoutes(world, issued.Token);
        foreach (var (cave, runId) in builds)
        {
            var task = await world.OfferAsync(runId);
            foreach (var (account, holds) in expected.Append(new("nobody", [])))
            {
                foreach (var exact in new[] { false, true })
                {
                    await SetAsync(issued.Id, account == "nobody" ? null : world[account].Id, exact);
                    var refusal = account is "nobody" or "cannotSignIn" ? "operator_missing"
                        : !holds.Contains(cave) ? "operator_may_not_hold"
                        : cave is "protected" or "protectedByAncestor" && !exact ? "exact_locations_off"
                        : null;
                    var held = await client.ClaimAsync();
                    (held?.Id == task.Id).ShouldBe(refusal is null, $"{account} of {cave}, let have protected caves: {exact}");
                    string.Join(' ', WorkerRegistry.NotOfferedOf(await world.WorkerAsync(issued.Id)).Select(n => $"{n.Reason} {n.Count}"))
                        .ShouldBe(refusal is null ? string.Empty : refusal + " 1", $"{account} of {cave}, {exact}");
                    if (held is null)
                    {
                        continue;
                    }

                    var row = await world.TaskAsync(task.Id);
                    row.ProtectedAtClaim.ShouldBe(cave is "protected" or "protectedByAncestor");

                    // And the build's files are its: each cell's downloads are part of what is looked through.
                    foreach (var sha256 in WorkerOffers.Inputs.Keys)
                    {
                        (await client.InputAsync(held, sha256)).StatusCode.ShouldBe(HttpStatusCode.OK);
                    }

                    await world.DbAsync(db => db.PipelineWorkerTasks.Where(t => t.Id == task.Id)
                        .ExecuteUpdateAsync(s => s.SetProperty(t => t.State, PipelineWorkerTaskState.Offered).SetProperty(t => t.WorkerId, (Guid?)null)));
                }
            }

            await world.DbAsync(db => WorkerTasksSql.CloseAsync(db, task.Id, WorkerTaskClosings.Withdrawn, CancellationToken.None));
        }

        // Every byte this worker was ever answered, headers too.
        var answered = client.Answered.ToString();
        answered.ShouldContain("bd2127646cc9");
        var names = await world.DbAsync(db => db.Features.IgnoreQueryFilters().Where(f => caves.Values.Contains(f.Id)).Select(f => f.Name).ToListAsync());
        names.Count.ShouldBe(4);
        addresses.Count.ShouldBeGreaterThanOrEqualTo(4);
        foreach (var secret in names.Concat(addresses).Concat(caves.Values.Select(c => c.ToString())).Append("exact_locations_off").Append("may_not_hold"))
        {
            secret.ShouldNotBeNullOrWhiteSpace();
            answered.ShouldNotContain(secret, Case.Insensitive);
        }
    }

    [Fact]
    public async Task What_is_asked_at_the_offer_is_asked_again_at_the_claim_and_at_each_download()
    {
        var member = await world.AddAsync("member", GlobalRoles.Viewer);
        var cave = await world.CreateCaveAsync();
        await world.GrantOnCaveAsync(cave, (member.Id, "read, viewExactLocation", "allow"));
        var linkId = await LinkAsync(cave, (member.Id, "read, execute"));
        var runId = await RunAsync(linkId);
        var issued = await world.IssueAsync(operatorId: member.Id);
        using var client = new WorkerRoutes(world, issued.Token);
        (await world.HelloAsync(issued.Token)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var task = await world.OfferAsync(runId);
        (await WaitingAsync()).ShouldBe(1);

        // Protection switched on between the offer and the claim.
        await ProtectAsync(cave, true);
        (await WaitingAsync()).ShouldBe(0);
        (await client.ClaimAsync()).ShouldBeNull();
        await ProtectAsync(cave, false);

        // The statement about the machine taken back: what it says of itself counts for nothing then.
        await world.DbAsync(db => db.PipelineWorkers.Where(w => w.Id == issued.Id).ExecuteUpdateAsync(s => s.SetProperty(w => w.SandboxAttested, false)));
        (await client.ClaimAsync()).ShouldBeNull();
        WorkerRegistry.NotOfferedOf(await world.WorkerAsync(issued.Id)).ShouldBe([new WorkerNotOffered("sandbox_not_attested", 1)]);
        await world.DbAsync(db => db.PipelineWorkers.Where(w => w.Id == issued.Id).ExecuteUpdateAsync(s => s.SetProperty(w => w.SandboxAttested, true)));

        // Another thing it announces with the claim counts, not what it said before.
        var small = WorkerWorld.Announcement();
        small["waitSeconds"] = 0;
        small["steps"]![0]!["timeoutSeconds"] = 60;
        (await client.PostAsync("/claim", null, small)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        WorkerRegistry.NotOfferedOf(await world.WorkerAsync(issued.Id)).ShouldBe([new WorkerNotOffered("limits_too_small", 1)]);

        // Between two files of one task: the second is not served, and the task is taken back.
        var held = (await client.ClaimAsync()).ShouldNotBeNull();
        var files = WorkerOffers.Inputs.Keys.ToList();
        (await client.InputAsync(held, files[0])).StatusCode.ShouldBe(HttpStatusCode.OK);
        await ProtectAsync(cave, true);
        (await client.InputAsync(held, files[0])).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var row = await world.TaskAsync(task.Id);
        (row.State, row.ClosedAs).ShouldBe((PipelineWorkerTaskState.Closed, WorkerTaskClosings.Withdrawn));
        await ProtectAsync(cave, false);
        foreach (var answer in new[]
        {
            await client.InputAsync(held, files[1]), await client.BeatAsync(held), await client.PutAsync(held, "files/one", "x"), await client.CompleteAsync(held),
        })
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await PipelineRightsWorld.CodeAsync(answer)).ShouldBe(WorkerProtocol.NotHeld);
        }

        world.FilesOf(row.AttemptId).ShouldBeEmpty();
        (await world.DbAsync(db => db.AuditEntries.CountAsync(a => a.EntityType == WorkerDownloadAudit.EntityType && a.EntityId == cave.ToString())))
            .ShouldBe(1, "one file was served, whatever was asked for");

        async Task<int> WaitingAsync()
        {
            using var response = await client.SendAsync(HttpMethod.Get, "/waiting");
            using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return answer.RootElement.GetProperty("waiting")[0].GetProperty("count").GetInt32();
        }
    }

    private Task SetAsync(Guid workerId, Guid? operatorId, bool exact) => world.DbAsync(db => db.PipelineWorkers.Where(w => w.Id == workerId)
        .ExecuteUpdateAsync(s => s.SetProperty(w => w.OperatorUserId, operatorId).SetProperty(w => w.ExactLocations, exact)));

    /// <summary>
    /// The accounts and the builds of the matrix: which account may hold the build of which cave, every
    /// cell said here and nothing left to what the code answers; the caves, and the repositories' addresses.
    /// </summary>
    private async Task<(Dictionary<string, Guid> Builds, Dictionary<string, string[]> Expected, Dictionary<string, Guid> Caves, List<string> Addresses)> MatrixAsync()
    {
        var places = await world.AddAsync("places", GlobalRoles.Viewer);
        var cannotPlace = await world.AddAsync("cannotPlace", GlobalRoles.Viewer);
        var reads = await world.AddAsync("reads", GlobalRoles.Viewer);
        await world.AddAsync("nothing", GlobalRoles.Viewer);
        var cannotSignIn = await world.AddAsync("cannotSignIn", GlobalRoles.Viewer);

        var area = await ProtectedAreaAsync();
        var caves = new Dictionary<string, Guid>
        {
            ["open"] = await world.CreateCaveAsync(),
            ["protected"] = await world.CreateCaveAsync(locationProtected: true),
            ["protectedByAncestor"] = await CaveUnderAsync(area),
            ["deleted"] = await world.CreateCaveAsync(),
        };
        await world.GrantOnCaveAsync(area,
            (places.Id, "read, viewExactLocation", "allow"), (reads.Id, "read, viewExactLocation", "allow"),
            (cannotSignIn.Id, "read, viewExactLocation", "allow"));
        var builds = new Dictionary<string, Guid>();
        var addresses = new List<string>();
        foreach (var (name, caveId) in caves)
        {
            await world.GrantOnCaveAsync(caveId,
                (places.Id, "read, viewExactLocation", "allow"), (reads.Id, "read, viewExactLocation", "allow"),
                (cannotPlace.Id, "read", "allow"), (cannotSignIn.Id, "read, viewExactLocation", "allow"));
            builds[name] = await BuiltAsync(caveId,
                (places.Id, "read, execute"), (cannotPlace.Id, "read, execute"), (cannotSignIn.Id, "read, execute"), (reads.Id, "read"));
        }

        addresses.AddRange(await world.DbAsync(db => db.PipelineProjects.Select(p => p.RepositoryUrl).ToListAsync()));
        (await world.DbAsync(db => db.Features.AsNoTracking().Where(f => f.Id == caves["protectedByAncestor"]).Select(f => f.LocationProtected).SingleAsync()))
            .ShouldBeFalse("the fixture: this cave is protected by what it lies in, not by its own flag");
        (await world["owner"].Client.DeleteAsync($"/api/v1/caves/{caves["deleted"]}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await world.DbAsync(db => db.Users.Where(u => u.Id == cannotSignIn.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.LockoutEnd, DateTimeOffset.UtcNow.AddDays(1))));

        return (builds, new Dictionary<string, string[]>
        {
            ["admin"] = ["open", "protected", "protectedByAncestor"],
            ["owner"] = ["open", "protected", "protectedByAncestor"],
            ["places"] = ["open", "protected", "protectedByAncestor"],
            ["cannotPlace"] = ["open"],
            ["reads"] = [],
            ["nothing"] = [],
            ["cannotSignIn"] = [],
        }, caves, addresses);
    }

    /// <summary>A worker that wants for nothing but what the question is about.</summary>
    private static PipelineWorker Ready(Guid? operatorId, bool exact) => new()
    {
        Name = "invented box",
        TokenPrefix = "sgw_invented",
        TokenHash = [1],
        Capabilities = ["therion"],
        OperatorUserId = operatorId,
        ExactLocations = exact,
        SandboxAttested = true,
        Announcement = WorkerWorld.Announcement().ToJsonString(),
    };

    private Task<WorkerRefusal> AskAsync(Guid? operatorId, bool exact, Guid runId, Func<WorkerTaskFacts, WorkerTaskFacts>? with = null)
    {
        var facts = WorkerWorld.Compile(runId);
        return AskAsync(async t => (await t.MayReceiveAsync(Ready(operatorId, exact), with?.Invoke(facts) ?? facts, CancellationToken.None)).Refusal);
    }

    private Task<T> AskAsync<T>(Func<WorkerTrust, Task<T>> ask) => AskAsync((trust, _) => ask(trust));

    private async Task<T> AskAsync<T>(Func<WorkerTrust, SilexGis.Infrastructure.Persistence.SilexGisDbContext, Task<T>> ask)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        return await ask(
            scope.ServiceProvider.GetRequiredService<WorkerTrust>(),
            scope.ServiceProvider.GetRequiredService<SilexGis.Infrastructure.Persistence.SilexGisDbContext>());
    }

    private async Task<WorkerRefusal> ServeAsync(Guid workerId, PipelineWorkerTask task, WorkerTaskInput input)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<WorkerDownloads>()
            .ServeAsync(await world.WorkerAsync(workerId), task, input, CancellationToken.None);
    }

    /// <summary>Whether the route that serves a build's files gives the account, signed in, the build's snapshot.</summary>
    private async Task<bool> SnapshotServedAsync(string account, Guid runId)
    {
        var artefactId = await world.DbAsync(db => db.PipelineArtefacts.AsNoTracking()
            .Where(a => a.PipelineRunId == runId && a.Kind == ArtefactKinds.GitSnapshot).Select(a => a.Id).FirstAsync());
        using var response = await world[account].Client.GetAsync($"/api/v1/pipeline-runs/{runId}/artefacts/{artefactId}");
        response.StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.NotFound, HttpStatusCode.Forbidden);
        return response.StatusCode == HttpStatusCode.OK;
    }

    private async Task<Guid> BuiltAsync(Guid caveId, params (Guid Subject, string Actions)[] onLink) =>
        await RunAsync(await LinkAsync(caveId, onLink));

    private async Task<Guid> LinkAsync(Guid caveId, params (Guid Subject, string Actions)[] onLink)
    {
        var link = await world.LinkAsync(caveId, world.Repository().Url, definition: PipelineSeveralCavesTests.TwoTargets());
        var linkId = link.GetProperty("id").GetGuid();
        if (onLink.Length > 0)
        {
            await world.GrantOnLinkAsync(linkId, onLink);
        }

        return linkId;
    }

    private async Task<Guid> RunAsync(Guid linkId)
    {
        var runId = await world.BuildAsync(linkId);
        await world.RunBuildAsync(runId);
        return runId;
    }

    private async Task BindAsync(Guid linkId, Guid caveId)
    {
        var bound = await world["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/targets/{Second}/cave", new { caveId });
        bound.StatusCode.ShouldBe(HttpStatusCode.OK, await bound.Content.ReadAsStringAsync());
    }

    /// <summary>Puts a cave under protection, or out of it, as the row says it: its flag and what is worked out from it.</summary>
    private Task ProtectAsync(Guid caveId, bool on) => world.DbAsync(db => db.Features.IgnoreQueryFilters().Where(f => f.Id == caveId)
        .ExecuteUpdateAsync(s => s.SetProperty(f => f.LocationProtected, on).SetProperty(f => f.IsProtectedEffective, on)));

    private async Task<Guid> ProtectedAreaAsync()
    {
        var type = await world.DbAsync(db => db.FeatureTypes.Where(t => t.Code == "karst_area").Select(t => t.Id).SingleAsync());
        var response = await world["owner"].Client.PostAsJsonAsync("/api/v1/features", new
        {
            kind = "generic",
            name = $"Invented Area {Guid.NewGuid():N}"[..30],
            featureTypeId = type,
            geometry = (object?)null,
            parents = Array.Empty<object>(),
            locationProtected = true,
            visibility = "authenticated",
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<Guid> CaveUnderAsync(Guid parentId)
    {
        var response = await world["owner"].Client.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Invented Cave {Guid.NewGuid():N}"[..28],
            caveTypeId = world.CaveTypeId,
            visibility = "authenticated",
            locationProtected = false,
            explorationStatus = "Unknown",
            isShowCave = false,
            parentId,
            cavingGroupId = world.ClubId,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
}
