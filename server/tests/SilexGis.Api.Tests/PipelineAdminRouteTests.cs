// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The administrators' routes for the queue and repository builds: who may read the queue, who may
/// read the builds across every cave, the clean-up asked for by hand, and what each answer names.
/// </summary>
/// <remarks>Every cave and repository here is invented, and named with a marker the test looks for.</remarks>
public sealed class PipelineAdminRouteTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Queue = "/api/v1/admin/pipelines/queue";
    private const string Builds = "/api/v1/admin/pipelines/builds";
    private const string Retention = "/api/v1/admin/pipelines/retention";

    private readonly PostgresFixture postgres;
    private readonly string filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-pipeadm-{Guid.NewGuid():N}");
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly SilexGisApiFactory factory;

    private HttpClient admin = null!;
    private HttpClient editor = null!;
    private HttpClient jobsReader = null!;
    private HttpClient jobsRunner = null!;

    public PipelineAdminRouteTests(PostgresFixture postgres)
    {
        this.postgres = postgres;
        factory = Host(enabled: true);
    }

    private SilexGisApiFactory Host(bool enabled, ISurveyCompiler? compiler = null) => new(
        postgres.ConnectionString,
        new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
            ["Pipeline:Enabled"] = enabled ? "true" : "false",
            ["Pipeline:AllowLocalRepositories"] = "true",
            ["Pipeline:StoreMinFreeBytes"] = "1048576",
        },
        s =>
        {
            JobWorkers.RemoveFrom(s);
            foreach (var scheduler in s.Where(d => d.ImplementationType == typeof(PipelineScheduler)).ToList())
            {
                s.Remove(scheduler);
            }

            s.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(compiler ?? new FakeSurveyCompiler()));
        });

    public async ValueTask InitializeAsync()
    {
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"pipe-adm-a-{suffix}@t.local");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"pipe-adm-e-{suffix}@t.local");
        var readerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"pipe-adm-r-{suffix}@t.local");
        var runnerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"pipe-adm-x-{suffix}@t.local");
        await GrantAsync(readerId, AccessAction.Read);
        await GrantAsync(runnerId, AccessAction.Read | AccessAction.Execute);
        admin = await AuthHelper.BearerClientAsync(factory, $"pipe-adm-a-{suffix}@t.local");
        editor = await AuthHelper.BearerClientAsync(factory, $"pipe-adm-e-{suffix}@t.local");
        jobsReader = await AuthHelper.BearerClientAsync(factory, $"pipe-adm-r-{suffix}@t.local");
        jobsRunner = await AuthHelper.BearerClientAsync(factory, $"pipe-adm-x-{suffix}@t.local");
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        factory.Dispose();
        UntrustedFiles.DeleteTree(filesRoot);
    }

    [Fact]
    public async Task The_queue_says_how_the_compiler_confines_its_compiles_as_the_compiler_says_it()
    {
        var compiler = new FakeSurveyCompiler
        {
            Confinement = new ConfinementFacts(
                ConfinementFacts.Landlock, 6, [SilexGis.Domain.Pipelines.StepConfinement.ScopeSignal, SilexGis.Domain.Pipelines.StepConfinement.ScopeAbstractUnixSocket, SilexGis.Domain.Pipelines.StepConfinement.ScopeTcp, "invented"]),
            MeasuresResources = true,
            IsolatesCompiles = true,
            PathModeInUse = true,
            Slots = 2,
        };
        using var host = Host(enabled: true, compiler);
        using var client = await AuthHelper.BearerClientAsync(host, $"pipe-adm-a-{suffix}@t.local");

        var answer = await client.GetFromJsonAsync<JsonElement>(Queue);

        var said = answer.GetProperty("compiler");
        said.GetProperty("confinement").GetString().ShouldBe(ConfinementFacts.Landlock);
        said.GetProperty("landlockAbi").GetInt32().ShouldBe(6);
        said.GetProperty("scopes").EnumerateArray().Select(e => e.GetString())
            .ShouldBe([SilexGis.Domain.Pipelines.StepConfinement.ScopeSignal, SilexGis.Domain.Pipelines.StepConfinement.ScopeAbstractUnixSocket, SilexGis.Domain.Pipelines.StepConfinement.ScopeTcp]);
        said.GetProperty("launcher").GetBoolean().ShouldBeTrue();
        said.GetProperty("isolatesCompiles").GetBoolean().ShouldBeTrue();
        said.GetProperty("pathMode").GetBoolean().ShouldBeTrue();
        said.GetProperty("slots").GetInt32().ShouldBe(2);
        said.GetProperty("turns").GetInt32().ShouldBe(1, "the application's own setting holds it to one");

        // A compiler that says nothing of itself is answered as confined by nothing, one at a time.
        var plain = await admin.GetFromJsonAsync<JsonElement>(Queue);
        var quiet = plain.GetProperty("compiler");
        quiet.GetProperty("confinement").GetString().ShouldBe(ConfinementFacts.None);
        quiet.GetProperty("landlockAbi").ValueKind.ShouldBe(JsonValueKind.Null);
        quiet.GetProperty("launcher").GetBoolean().ShouldBeFalse();
        quiet.GetProperty("isolatesCompiles").GetBoolean().ShouldBeFalse();
        quiet.GetProperty("pathMode").GetBoolean().ShouldBeFalse();
        quiet.GetProperty("slots").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task Every_route_needs_an_account_and_its_right()
    {
        using var anonymous = factory.CreateClient();
        (await anonymous.GetAsync(Queue)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync(Builds)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsync(Retention, null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        await ForbiddenAsync(await editor.GetAsync(Queue));
        await ForbiddenAsync(await editor.GetAsync(Builds));
        await ForbiddenAsync(await editor.PostAsync(Retention, null));

        // Read on the jobs reads the queue, and no more: the builds name caves across the installation.
        (await jobsReader.GetAsync(Queue)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await ForbiddenAsync(await jobsReader.GetAsync(Builds));
        await ForbiddenAsync(await jobsReader.PostAsync(Retention, null));
        await ForbiddenAsync(await jobsRunner.GetAsync(Builds));

        (await admin.GetAsync(Builds)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_personal_access_key_opens_none_of_the_three_routes_even_a_full_administrators()
    {
        await EndRetentionJobsAsync();
        var key = await AuthHelper.CreateAccessKeyAsync(admin, $"phone-{suffix}");
        using var device = AuthHelper.AccessKeyClient(factory, key);

        foreach (var answer in new[] { await device.GetAsync(Queue), await device.GetAsync(Builds), await device.PostAsync(Retention, null) })
        {
            var body = await answer.Content.ReadAsStringAsync();
            answer.StatusCode.ShouldBe(HttpStatusCode.Forbidden, body);
            JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().ShouldBe("auth.access_key_not_accepted");
        }

        (await PendingRetentionAsync()).ShouldBeEmpty("a refused request queues nothing");
    }

    [Fact]
    public async Task The_queue_names_no_cave_or_repository_and_the_builds_do()
    {
        var marker = $"zqmark{suffix}";
        var runId = await QueuedBuildAsync(marker);
        var otherId = await QueuedBuildAsync($"{marker}b");
        var running = await StartStepJobOfAsync(otherId);

        var queue = await admin.GetAsync(Queue);
        var queueBody = await queue.Content.ReadAsStringAsync();
        queue.StatusCode.ShouldBe(HttpStatusCode.OK, queueBody);
        queueBody.ShouldNotContain(marker);
        foreach (var id in running.Ids)
        {
            queueBody.ShouldNotContain(id.ToString(), Case.Insensitive);
        }

        var step = JsonDocument.Parse(queueBody).RootElement.GetProperty("runningSteps").EnumerateArray()
            .Single(s => s.GetProperty("jobId").GetInt64() == running.JobId);
        step.GetProperty("stepType").GetString().ShouldNotBeNullOrEmpty();
        step.EnumerateObject().Select(p => p.Name).ShouldBe(
            ["jobId", "attempt", "stepType", "startedAt", "progressCode", "progressFraction"], ignoreOrder: true);
        var answer = JsonDocument.Parse(queueBody).RootElement;
        answer.GetProperty("enabled").GetBoolean().ShouldBeTrue();
        answer.GetProperty("lanes").EnumerateArray().Select(l => l.GetProperty("lane").GetString())
            .ShouldBe(["general", "heavy", "scans", "render-node", "pipeline", "publish", "join"]);
        var pipeline = answer.GetProperty("lanes").EnumerateArray().Single(l => l.GetProperty("lane").GetString() == "pipeline");
        pipeline.GetProperty("queued").GetInt32().ShouldBeGreaterThanOrEqualTo(1);
        pipeline.GetProperty("oldestQueuedSeconds").GetInt32().ShouldBeGreaterThanOrEqualTo(0);
        answer.GetProperty("compiler").GetProperty("available").GetBoolean().ShouldBeTrue();
        answer.GetProperty("compiler").GetProperty("turns").GetInt32().ShouldBe(1);
        answer.GetProperty("runners").GetArrayLength().ShouldBeGreaterThan(0);
        answer.GetProperty("store").GetProperty("minFreeBytes").GetInt64().ShouldBe(1048576);

        var builds = await admin.GetAsync(Builds);
        var buildsBody = await builds.Content.ReadAsStringAsync();
        builds.StatusCode.ShouldBe(HttpStatusCode.OK, buildsBody);
        buildsBody.ShouldContain(marker);
        var active = JsonDocument.Parse(buildsBody).RootElement.GetProperty("active").EnumerateArray()
            .Single(b => b.GetProperty("runId").GetGuid() == runId);
        active.GetProperty("projectName").GetString()!.ShouldContain(marker);
        active.GetProperty("caveName").GetString()!.ShouldContain(marker);
        active.GetProperty("status").GetString().ShouldBe("queued");
        active.GetProperty("currentStepType").GetString().ShouldNotBeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    [InlineData(-1)]
    public async Task A_limit_outside_its_bounds_is_refused(int limit)
    {
        var response = await admin.GetAsync($"{Builds}?limit={limit}");
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_limit_at_its_bounds_is_taken()
    {
        (await admin.GetAsync($"{Builds}?limit=1")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.GetAsync($"{Builds}?limit=200")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_clean_up_is_queued_once_and_a_second_is_told_which_to_follow()
    {
        await EndRetentionJobsAsync();

        var first = await jobsRunner.PostAsync(Retention, null);
        first.StatusCode.ShouldBe(HttpStatusCode.Accepted, await first.Content.ReadAsStringAsync());
        var jobId = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetInt64();

        var second = await admin.PostAsync(Retention, null);
        second.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var refusal = await second.Content.ReadFromJsonAsync<JsonElement>();
        refusal.GetProperty("code").GetString().ShouldBe("job.sweep_in_progress");
        refusal.GetProperty("jobId").GetInt64().ShouldBe(jobId);

        var job = await JobAsync(jobId);
        job.Kind.ShouldBe(ProcessingJobKinds.PipelineRetention);
        job.Status.ShouldBe(ProcessingJobStatus.Queued);
        IsUrgent(job.Payload).ShouldBeTrue("asked for by hand, the clean-up is the urgent one, with the short grace");
        (await PendingRetentionAsync()).Select(j => j.Id).ShouldBe([jobId]);

        var queue = await admin.GetFromJsonAsync<JsonElement>(Queue);
        queue.GetProperty("store").GetProperty("lastRetentionStatus").GetString().ShouldBe("queued");
        await EndRetentionJobsAsync();
    }

    [Fact]
    public async Task A_waiting_daily_clean_up_is_made_urgent_and_answered_as_the_one_queued()
    {
        await EndRetentionJobsAsync();
        var daily = await AddRetentionJobAsync(ProcessingJobStatus.Queued, urgent: false);

        var asked = await jobsRunner.PostAsync(Retention, null);

        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
        (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetInt64().ShouldBe(daily);
        IsUrgent((await JobAsync(daily)).Payload).ShouldBeTrue();
        (await PendingRetentionAsync()).Select(j => j.Id).ShouldBe([daily]);
        await EndRetentionJobsAsync();
    }

    [Fact]
    public async Task A_running_daily_clean_up_is_not_enough_and_an_urgent_one_is_queued_behind_it()
    {
        await EndRetentionJobsAsync();
        var daily = await AddRetentionJobAsync(ProcessingJobStatus.Running, urgent: false);

        var asked = await jobsRunner.PostAsync(Retention, null);

        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
        var jobId = (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetInt64();
        jobId.ShouldNotBe(daily);
        IsUrgent((await JobAsync(jobId)).Payload).ShouldBeTrue();
        IsUrgent((await JobAsync(daily)).Payload).ShouldBeFalse();

        var again = await admin.PostAsync(Retention, null);
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetInt64().ShouldBe(jobId);
        await EndRetentionJobsAsync();
    }

    [Fact]
    public async Task Many_requests_at_once_queue_one_clean_up_and_every_other_is_told_its_id()
    {
        await EndRetentionJobsAsync();
        const int Requests = 12;
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var asked = Enumerable.Range(0, Requests).Select(i => Task.Run(async () =>
        {
            await go.Task;
            var response = await (i % 2 == 0 ? admin : jobsRunner).PostAsync(Retention, null);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            return (response.StatusCode, JobId: body.GetProperty("jobId").GetInt64());
        })).ToList();
        go.SetResult();
        var answers = await Task.WhenAll(asked);

        answers.Count(a => a.StatusCode == HttpStatusCode.Accepted).ShouldBe(1);
        answers.Count(a => a.StatusCode == HttpStatusCode.Conflict).ShouldBe(Requests - 1);
        answers.Select(a => a.JobId).Distinct().ShouldHaveSingleItem();
        (await PendingRetentionAsync()).Select(j => j.Id).ShouldBe([answers[0].JobId]);
        await EndRetentionJobsAsync();
    }

    [Fact]
    public async Task A_request_while_an_urgent_pass_holds_the_store_is_refused_without_waiting_for_it()
    {
        await EndRetentionJobsAsync();
        var running = await AddRetentionJobAsync(ProcessingJobStatus.Running, urgent: true);

        // The pass's hold on the store, as its deletions take it.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using (var held = await db.Database.BeginTransactionAsync())
        {
            await PipelineStoreSql.LockAsync(db, CancellationToken.None);
            var asked = admin.PostAsync(Retention, null);
            var answered = await Task.WhenAny(asked, Task.Delay(TimeSpan.FromSeconds(15)));
            answered.ShouldBe(asked, "the request waited for the pass to let go of the store");
            var response = await asked;
            response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("jobId").GetInt64().ShouldBe(running);
            await held.CommitAsync();
        }

        await EndRetentionJobsAsync();
    }

    [Fact]
    public async Task With_builds_switched_off_the_queue_says_so_and_the_other_two_are_not_found()
    {
        using var off = Host(enabled: false);
        using var client = await AuthHelper.BearerClientAsync(off, $"pipe-adm-a-{suffix}@t.local");

        var queue = await client.GetAsync(Queue);
        queue.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await queue.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("enabled").GetBoolean().ShouldBeFalse();
        (await client.GetAsync(Builds)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.PostAsync(Retention, null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>A build of a repository and a cave both named with <paramref name="marker"/>, queued and left waiting.</summary>
    private async Task<Guid> QueuedBuildAsync(string marker)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var caveTypeId = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().CaveTypes.Select(t => t.Id).FirstAsync();
        var cave = await admin.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Cave {marker}",
            caveTypeId,
            visibility = "private",
            locationProtected = false,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        cave.StatusCode.ShouldBe(HttpStatusCode.Created, await cave.Content.ReadAsStringAsync());
        var caveId = (await cave.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("thconfig", "encoding utf-8\nsource cave.th\n"), ("cave.th", "encoding utf-8\nsurvey invented\nendsurvey\n"));
        var link = await admin.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", new
        {
            name = $"Repository {marker}",
            repositoryUrl = repository.Url,
            branch = "main",
            username = (string?)null,
            token = (string?)null,
            clearToken = false,
            definition = DefaultSettings.Document(),
            watching = false,
        });
        link.StatusCode.ShouldBe(HttpStatusCode.Created, await link.Content.ReadAsStringAsync());
        var projectId = (await link.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var build = await admin.PostAsync($"/api/v1/pipeline-projects/{projectId}/builds", null);
        build.StatusCode.ShouldBe(HttpStatusCode.Accepted, await build.Content.ReadAsStringAsync());
        return (await build.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>
    /// Marks the first step job of a queued build as running, as a worker that claimed it would; its
    /// job id, and the build's, its project's and its cave's ids, which no queue answer may name.
    /// </summary>
    private async Task<(long JobId, List<Guid> Ids)> StartStepJobOfAsync(Guid runId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var run = await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId);
        var caveId = await db.PipelineProjects.AsNoTracking().Where(p => p.Id == run.PipelineProjectId).Select(p => p.CaveFeatureId).SingleAsync();
        var stepIds = await db.PipelineStepRuns.AsNoTracking().Where(s => s.PipelineRunId == runId).Select(s => s.Id).ToListAsync();
        var jobs = await db.ProcessingJobs.AsNoTracking()
            .Where(j => j.Kind == ProcessingJobKinds.PipelineStep && j.Status == ProcessingJobStatus.Queued)
            .Select(j => new { j.Id, j.Payload })
            .ToListAsync();
        var job = jobs.First(j => stepIds.Any(id => j.Payload.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase)));
        await db.ProcessingJobs.Where(j => j.Id == job.Id).ExecuteUpdateAsync(x => x
            .SetProperty(j => j.Status, ProcessingJobStatus.Running)
            .SetProperty(j => j.StartedAt, DateTimeOffset.UtcNow));
        return (job.Id, [runId, run.PipelineProjectId, caveId, .. stepIds]);
    }

    private async Task<long> AddRetentionJobAsync(ProcessingJobStatus status, bool urgent)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var job = new ProcessingJob
        {
            Kind = ProcessingJobKinds.PipelineRetention,
            Payload = urgent ? JsonSerializer.Serialize(new PipelineRetentionPayload(true), JsonSerializerOptions.Web) : "{}",
            Status = status,
            StartedAt = status == ProcessingJobStatus.Running ? DateTimeOffset.UtcNow : null,
        };
        db.ProcessingJobs.Add(job);
        await db.SaveChangesAsync();
        return job.Id;
    }

    private async Task<ProcessingJob> JobAsync(long id)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs.AsNoTracking().SingleAsync(j => j.Id == id);
    }

    /// <summary>The clean-ups of the builds waiting or running, oldest first.</summary>
    private async Task<List<ProcessingJob>> PendingRetentionAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs.AsNoTracking()
            .Where(j => j.Kind == ProcessingJobKinds.PipelineRetention
                && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running))
            .OrderBy(j => j.Id)
            .ToListAsync();
    }

    private static bool IsUrgent(string payload) =>
        JsonSerializer.Deserialize<PipelineRetentionPayload>(payload, JsonSerializerOptions.Web)?.Urgent == true;

    private static async Task ForbiddenAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, body);
        JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().ShouldBe("access.forbidden");
    }

    /// <summary>Ends every clean-up of the builds still waiting or running, so a test starts with none under way.</summary>
    private async Task EndRetentionJobsAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs
            .Where(j => j.Kind == ProcessingJobKinds.PipelineRetention
                && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running))
            .ExecuteUpdateAsync(x => x.SetProperty(j => j.Status, ProcessingJobStatus.Succeeded).SetProperty(j => j.CompletedAt, DateTimeOffset.UtcNow));
    }

    private async Task GrantAsync(Guid userId, AccessAction actions)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.AccessEntries.Add(new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User,
            SubjectId = userId,
            Effect = AccessEffect.Allow,
            Domain = AccessDomain.Jobs,
            Actions = actions,
            ScopeKind = AccessScopeKind.All,
        });
        await db.SaveChangesAsync();
    }
}
