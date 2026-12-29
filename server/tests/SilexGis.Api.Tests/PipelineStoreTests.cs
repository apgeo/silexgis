// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Storage;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Storage;

namespace SilexGis.Api.Tests;

/// <summary>
/// The build store held within its limits: what a repository's builds and all builds take, counted
/// over what rows name; the oldest ended builds dropped first and the newest kept; a build refused at
/// its first step and only there; the clean-up queued when free space runs short, once, with its short
/// grace; the order the clean-up works in; a reuse that finds its file gone; the storage warning for
/// the store; and the storage report's kind and deletable group.
/// </summary>
/// <remarks>
/// Builds that run are the engine's, on the real queue, with the test's own runner. Builds that only
/// have to exist are rows seeded directly, with invented file names and sizes — the limits count rows,
/// not the disk, so a gigabyte can be named without writing a byte. The class owns its database, and
/// a test that counts every build's files starts by removing the builds an earlier test left.
/// </remarks>
public sealed class PipelineStoreTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private const long MiB = 1024L * 1024;

    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-pipestore-{Guid.NewGuid():N}");
    private readonly InMemoryStepRunner runner = new(StepPlacements.Api, ConformanceSteps.Placement);

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static readonly IStepCatalogue Catalogue = new ListedStepCatalogue(PipelineSteps.Find(PipelineSteps.GitFetch)!, ConformanceSteps.Make);

    /// <summary>The fetch, then one step taking its snapshot: a build whose second step has a dependency.</summary>
    private static RunPlan Linear(PipelineRun run) => new(
        RunPlan.CurrentSchema,
        new RunPlanIdentity(
            run.PipelineProjectId,
            run.Ref,
            run.CommitSha!,
            new string('d', 64),
            Id: run.Id,
            Kind: PipelineDefinition.TherionProjectKind,
            DefinitionSource: "project"),
        [
            ConformancePlans.Step(
                "fetch",
                PipelineSteps.Find(PipelineSteps.GitFetch)!,
                [],
                [],
                new Dictionary<string, object?> { ["ref"] = run.Ref, ["commit"] = run.CommitSha }),
            ConformancePlans.Step("a", ConformanceSteps.Make, ["fetch"], [new("source", "fetch", "source")]),
        ]);

    private Task<QueuePipeline> PipelineAsync(IReadOnlyDictionary<string, string?>? settings = null) =>
        QueuePipeline.CreateAsync(
            postgres,
            new ConformanceSetup(Catalogue, runner, Linear, Path.Combine(root, "work"), Path.Combine(root, "store"), TimeSpan.FromSeconds(15), null),
            settings);

    private static Dictionary<string, string?> Limits(
        long projectCap = 0, long storeCap = 0, int keepNewest = 3, int keepRuns = 50) => new()
    {
        ["Pipeline:ProjectStoreMaxBytes"] = projectCap.ToString(CultureInfo.InvariantCulture),
        ["Pipeline:StoreMaxBytes"] = storeCap.ToString(CultureInfo.InvariantCulture),
        ["Pipeline:KeepNewestRuns"] = keepNewest.ToString(CultureInfo.InvariantCulture),
        ["Pipeline:KeepRuns"] = keepRuns.ToString(CultureInfo.InvariantCulture),
    };

    private static string Sha(string name) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)));

    private static string CommitOf(int n) => n.ToString("x", CultureInfo.InvariantCulture)[0] + Commit[1..];

    // ---- seeding ---------------------------------------------------------------------------

    /// <summary>Removes every build of every project: the tests that count all builds start from none.</summary>
    private static async Task ClearRunsAsync(QueuePipeline pipeline)
    {
        await using var scope = pipeline.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineRuns.ExecuteDeleteAsync();
    }

    /// <summary>Another project of the test's cave.</summary>
    private static async Task<Guid> SeedProjectAsync(QueuePipeline pipeline)
    {
        await using var scope = pipeline.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var project = new PipelineProject
        {
            CaveFeatureId = pipeline.CaveId,
            Name = $"invented-other-{tag}",
            RepositoryUrl = $"https://git.invalid/other-{tag}.git",
            Branch = "main",
            Watching = false,
            CreatedBy = pipeline.OwnerId,
            OwnerUserId = pipeline.OwnerId,
        };
        db.PipelineProjects.Add(project);
        await db.SaveChangesAsync();
        return project.Id;
    }

    /// <summary>
    /// A build as its rows would stand, made <paramref name="minutesAgo"/> minutes ago, naming the
    /// invented stored files given — rows only, no bytes on the disk.
    /// </summary>
    private static async Task<Guid> SeedRunAsync(
        QueuePipeline pipeline, Guid projectId, int minutesAgo, PipelineStatus status, params (string Sha, long Bytes)[] files)
    {
        await using var scope = pipeline.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var ended = PipelineStates.IsTerminal(status);
        var run = new PipelineRun
        {
            PipelineProjectId = projectId,
            Trigger = PipelineTrigger.Manual,
            Ref = "main",
            CommitSha = Commit,
            Status = status,
            FinishedAt = ended ? DateTimeOffset.UtcNow : null,
        };
        db.PipelineRuns.Add(run);
        var step = new PipelineStepRun
        {
            PipelineRunId = run.Id,
            StepId = "fetch",
            StepType = PipelineSteps.GitFetch,
            Status = ended ? PipelineStatus.Succeeded : PipelineStatus.Running,
        };
        db.PipelineStepRuns.Add(step);
        var i = 0;
        foreach (var (sha, bytes) in files)
        {
            db.PipelineArtefacts.Add(new PipelineArtefact
            {
                PipelineRunId = run.Id,
                PipelineStepRunId = step.Id,
                Port = "source",
                Kind = ArtefactKinds.GitSnapshot,
                Path = $"file-{i++}",
                Sha256 = sha,
                SizeBytes = bytes,
            });
        }

        await db.SaveChangesAsync();
        var at = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo);
        await db.PipelineRuns.Where(r => r.Id == run.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedAt, at));
        return run.Id;
    }

    /// <summary>Ended builds of the project, oldest first, each naming one invented file of <paramref name="bytes"/> of its own.</summary>
    private static async Task<List<Guid>> SeedEndedRunsAsync(QueuePipeline pipeline, Guid projectId, int count, long bytes, string tag)
    {
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            ids.Add(await SeedRunAsync(pipeline, projectId, 1000 - i, PipelineStatus.Succeeded, (Sha($"{tag}-{i}"), bytes)));
        }

        return ids;
    }

    private static async Task<List<Guid>> RunsOfAsync(QueuePipeline pipeline, Guid projectId)
    {
        await using var scope = pipeline.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineRuns.AsNoTracking()
            .Where(r => r.PipelineProjectId == projectId).Select(r => r.Id).ToListAsync();
    }

    private static async Task<T> WithScopeAsync<T>(QueuePipeline pipeline, Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = pipeline.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    private static Task<StoreRoom> MakeRoomAsync(QueuePipeline pipeline, Guid projectId) =>
        WithScopeAsync(pipeline, sp => sp.GetRequiredService<PipelineStoreCaps>()
            .MakeRoomAsync(sp.GetRequiredService<SilexGisDbContext>(), projectId, CancellationToken.None));

    private static Task RetentionAsync(QueuePipeline pipeline, bool urgent) =>
        WithScopeAsync(pipeline, async sp =>
        {
            var handler = sp.GetServices<IProcessingJobHandler>().Single(h => h.Kind == ProcessingJobKinds.PipelineRetention);
            var payload = urgent ? JsonSerializer.Serialize(new PipelineRetentionPayload(true), JsonSerializerOptions.Web) : "{}";
            await handler.ExecuteAsync(new ProcessingJob { Kind = ProcessingJobKinds.PipelineRetention, Payload = payload }, CancellationToken.None);
            return 0;
        });

    private static void AgeEveryBlob(PipelineArtefactStore store, TimeSpan age)
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(store.Root, "sha256"), "*", SearchOption.AllDirectories))
        {
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow - age);
        }
    }

    private static Task<List<Notification>> ToldAsync(QueuePipeline pipeline, Guid userId, string templateKey) =>
        WithScopeAsync(pipeline, sp => sp.GetRequiredService<SilexGisDbContext>().Notifications.AsNoTracking()
            .Where(n => n.RecipientUserId == userId && n.TemplateKey == templateKey)
            .OrderBy(n => n.Id)
            .ToListAsync());

    // ---- usage -----------------------------------------------------------------------------

    [Fact]
    public async Task Usage_counts_what_rows_name_and_a_file_two_projects_name_counts_once()
    {
        await using var pipeline = await PipelineAsync();
        await ClearRunsAsync(pipeline);
        var other = await SeedProjectAsync(pipeline);
        var shared = Sha("usage-shared");
        await SeedRunAsync(pipeline, pipeline.ProjectId, 10, PipelineStatus.Succeeded, (shared, 1000), (Sha("usage-own"), 500));
        await SeedRunAsync(pipeline, pipeline.ProjectId, 5, PipelineStatus.Succeeded, (shared, 1000));
        await SeedRunAsync(pipeline, other, 5, PipelineStatus.Failed, (shared, 1000), (Sha("usage-other"), 300));

        await WithScopeAsync(pipeline, async sp =>
        {
            var db = sp.GetRequiredService<SilexGisDbContext>();
            (await PipelineStoreSql.ProjectBytesAsync(db, pipeline.ProjectId, CancellationToken.None)).ShouldBe(1500);
            (await PipelineStoreSql.ProjectBytesAsync(db, other, CancellationToken.None)).ShouldBe(1300);
            (await PipelineStoreSql.TotalBytesAsync(db, CancellationToken.None)).ShouldBe(1800);
            var largest = await PipelineStoreSql.LargestAsync(db, 2, CancellationToken.None);
            largest.ShouldBe([new ProjectStoreUsage(pipeline.ProjectId, 1500, 2), new ProjectStoreUsage(other, 1300, 1)]);
            return 0;
        });
    }

    // ---- the caps --------------------------------------------------------------------------

    [Fact]
    public async Task The_project_cap_drops_the_oldest_builds_keeps_the_newest_three_and_then_refuses_the_build_at_its_fetch()
    {
        // Five builds of a megabyte each under a cap of two and a half: the two oldest go, and the
        // three newest alone are still over it.
        await using var pipeline = await PipelineAsync(Limits(projectCap: 5 * MiB / 2));
        var adminId = await AuthHelper.CreateUserAsync(pipeline.Factory, GlobalRoles.Admin, $"store-admin-{Guid.NewGuid():N}@t.local");
        var seeded = await SeedEndedRunsAsync(pipeline, pipeline.ProjectId, 5, MiB, "project-cap");

        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();

        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.ErrorCode.ShouldBe(PipelineFailureSentences.ProjectStoreFull);
        run.Step("fetch").ErrorCode.ShouldBe(PipelineFailureSentences.ProjectStoreFull);
        runner.Dispatched.ShouldBeEmpty("a refused build runs nothing");
        (await RunsOfAsync(pipeline, pipeline.ProjectId)).ShouldBe([.. seeded[2..], runId], ignoreOrder: true);

        // Whoever asked is told it was refused for space, and so is a full administrator, each once,
        // about the cave as a placed cave; the ordinary failure notice is not sent beside it.
        var asked = (await ToldAsync(pipeline, pipeline.OwnerId, MessageTemplateCatalog.NotifyPipelineRunStoreFull)).ShouldHaveSingleItem();
        asked.TargetKind.ShouldBe(NotificationTargetKind.PlacedCave);
        asked.TargetId.ShouldBe(pipeline.CaveId);
        (await ToldAsync(pipeline, adminId, MessageTemplateCatalog.NotifyPipelineRunStoreFull)).ShouldHaveSingleItem()
            .Category.ShouldBe(NotificationCategory.StorageAlert);
        (await ToldAsync(pipeline, pipeline.OwnerId, MessageTemplateCatalog.NotifyPipelineRunFailed)).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_installation_cap_drops_the_oldest_builds_of_every_project_and_refuses_with_its_own_code()
    {
        await using var pipeline = await PipelineAsync(Limits(storeCap: 6 * MiB));
        await ClearRunsAsync(pipeline);
        var other = await SeedProjectAsync(pipeline);
        var others = await SeedEndedRunsAsync(pipeline, other, 6, MiB, "store-cap-other");
        var own = await SeedEndedRunsAsync(pipeline, pipeline.ProjectId, 2, MiB, "store-cap-own");

        // Eight megabytes under six: what may go is the other project's three oldest — this
        // project's two are among its newest three — and they go.
        (await MakeRoomAsync(pipeline, pipeline.ProjectId)).ShouldBe(StoreRoom.Enough);
        (await RunsOfAsync(pipeline, other)).ShouldBe(others[3..], ignoreOrder: true);
        (await RunsOfAsync(pipeline, pipeline.ProjectId)).ShouldBe(own, ignoreOrder: true);

        // A third project whose newest builds alone fill what is left: every build is among some
        // project's newest three, so a build is refused for the installation.
        var third = await SeedProjectAsync(pipeline);
        await SeedEndedRunsAsync(pipeline, third, 3, MiB, "store-cap-third");
        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        var run = await pipeline.ReadAsync(runId);
        run.ErrorCode.ShouldBe(PipelineFailureSentences.StoreFull);
        (await RunsOfAsync(pipeline, third)).Count.ShouldBe(3);
    }

    [Fact]
    public async Task A_build_that_has_not_ended_is_never_dropped_whatever_the_cap()
    {
        await using var pipeline = await PipelineAsync(Limits(projectCap: MiB, keepNewest: 1));
        await ClearRunsAsync(pipeline);
        var running = await SeedRunAsync(pipeline, pipeline.ProjectId, 2000, PipelineStatus.Running, (Sha("running-big"), 10 * MiB));
        var ended = await SeedEndedRunsAsync(pipeline, pipeline.ProjectId, 2, MiB, "running-ended");

        (await MakeRoomAsync(pipeline, pipeline.ProjectId)).ShouldBe(StoreRoom.ProjectFull);
        (await RunsOfAsync(pipeline, pipeline.ProjectId)).ShouldBe([running, ended[1]], ignoreOrder: true);

        // Asked to drop it by name, the delete leaves it: only what is ended at that moment goes.
        (await WithScopeAsync(pipeline, sp =>
            PipelineStoreSql.DeleteRunsAsync(sp.GetRequiredService<SilexGisDbContext>(), [running], CancellationToken.None))).ShouldBe(0);
    }

    [Fact]
    public async Task Trials_push_out_older_trials_and_never_a_build_of_the_repository()
    {
        await using var pipeline = await PipelineAsync(Limits(projectCap: 4 * MiB, keepNewest: 2, keepRuns: 3));
        await ClearRunsAsync(pipeline);
        var builds = await SeedEndedRunsAsync(pipeline, pipeline.ProjectId, 3, MiB, "beside-trials");
        var trials = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            trials.Add(await SeedRunAsync(pipeline, pipeline.ProjectId, 500 - i, PipelineStatus.Succeeded, (Sha($"trial-{i}"), MiB)));
        }

        await WithScopeAsync(pipeline, async sp =>
        {
            var runs = sp.GetRequiredService<SilexGisDbContext>().PipelineRuns;
            await runs.Where(r => trials.Take(3).Contains(r.Id)).ExecuteUpdateAsync(u => u.SetProperty(r => r.JoinTrial, true));
            return await runs.Where(r => trials.Skip(3).Contains(r.Id)).ExecuteUpdateAsync(u => u.SetProperty(r => r.TrialScale, 500));
        });

        // By count each kind keeps its three newest. For want of room the build beyond the two newest
        // may go, and every trial but the newest one.
        (await WithScopeAsync(pipeline, sp => PipelineRunsSql.DeleteRunsBeyondAsync(sp.GetRequiredService<SilexGisDbContext>(), 3, CancellationToken.None))).ShouldBe(2);
        (await RunsOfAsync(pipeline, pipeline.ProjectId)).ShouldBe([.. builds, .. trials[2..]], ignoreOrder: true);
        (await WithScopeAsync(pipeline, sp => PipelineStoreSql.DroppableAsync(sp.GetRequiredService<SilexGisDbContext>(), 2, CancellationToken.None)))
            .ShouldBe(new DroppableBuilds(3, 3 * MiB));
        (await WithScopeAsync(pipeline, sp => PipelineStoreSql.DroppableRunsAsync(sp.GetRequiredService<SilexGisDbContext>(), pipeline.ProjectId, 2, 100, CancellationToken.None)))
            .ShouldBe([builds[0], trials[2], trials[3]]);
        await MakeRoomAsync(pipeline, pipeline.ProjectId);
        (await RunsOfAsync(pipeline, pipeline.ProjectId)).ShouldContain(builds[2]);
        (await RunsOfAsync(pipeline, pipeline.ProjectId)).ShouldContain(builds[1]);

        // However many builds are kept, no more than so many trials are.
        for (var i = 0; i < 12; i++)
        {
            trials.Add(await SeedRunAsync(pipeline, pipeline.ProjectId, 100 - i, PipelineStatus.Failed));
        }

        await WithScopeAsync(pipeline, sp => sp.GetRequiredService<SilexGisDbContext>().PipelineRuns
            .Where(r => trials.Contains(r.Id)).ExecuteUpdateAsync(u => u.SetProperty(r => r.JoinTrial, true)));
        await WithScopeAsync(pipeline, sp => PipelineRunsSql.DeleteRunsBeyondAsync(sp.GetRequiredService<SilexGisDbContext>(), 1000, CancellationToken.None));
        var left = await RunsOfAsync(pipeline, pipeline.ProjectId);
        left.Intersect(trials).ShouldBe(trials[^10..], ignoreOrder: true);
        left.ShouldContain(builds[2]);
    }

    private static Task KeepAsync(QueuePipeline pipeline, params Guid[] runIds) =>
        WithScopeAsync(pipeline, sp => sp.GetRequiredService<SilexGisDbContext>().PipelineRuns
            .Where(r => runIds.Contains(r.Id))
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.KeptAt, DateTimeOffset.UtcNow).SetProperty(r => r.KeptNote, "invented note")));

    [Fact]
    public async Task Kept_builds_outlive_the_count_kept_and_the_space_limit_and_a_repository_they_fill_is_refused()
    {
        // Five ended builds of a megabyte each; the two oldest kept. Two builds kept by count, the
        // newest one always, two and a half megabytes of room.
        await using var pipeline = await PipelineAsync(Limits(projectCap: 5 * MiB / 2, keepNewest: 1, keepRuns: 2));
        await ClearRunsAsync(pipeline);
        var seeded = await SeedEndedRunsAsync(pipeline, pipeline.ProjectId, 5, MiB, "kept");
        await KeepAsync(pipeline, seeded[0], seeded[1]);

        // The storage report offers only what may go: neither the newest nor a kept build.
        (await WithScopeAsync(pipeline, sp => PipelineStoreSql.DroppableAsync(sp.GetRequiredService<SilexGisDbContext>(), 1, CancellationToken.None)))
            .ShouldBe(new DroppableBuilds(2, 2 * MiB));

        // The count drops the third newest, not the two kept beyond it; the space limit then drops
        // the second newest and stops, over its limit, at the newest and the two kept.
        await RetentionAsync(pipeline, urgent: false);
        (await RunsOfAsync(pipeline, pipeline.ProjectId)).ShouldBe([seeded[0], seeded[1], seeded[4]], ignoreOrder: true);

        (await MakeRoomAsync(pipeline, pipeline.ProjectId)).ShouldBe(StoreRoom.ProjectFull);
        (await RunsOfAsync(pipeline, pipeline.ProjectId)).Count.ShouldBe(3);
        PipelineFailureSentences.For(PipelineFailureSentences.ProjectStoreFull).ShouldContain("kept builds");

        // Asked to drop a kept build by name — kept after it was listed — the delete leaves it.
        (await WithScopeAsync(pipeline, sp =>
            PipelineStoreSql.DeleteRunsAsync(sp.GetRequiredService<SilexGisDbContext>(), [seeded[0]], CancellationToken.None))).ShouldBe(0);
    }

    [Fact]
    public async Task Kept_builds_count_against_the_limit_of_all_repositories_together_and_outlive_it()
    {
        await using var pipeline = await PipelineAsync(Limits(storeCap: MiB, keepNewest: 1));
        await ClearRunsAsync(pipeline);
        var seeded = await SeedEndedRunsAsync(pipeline, pipeline.ProjectId, 3, MiB, "kept-all");
        await KeepAsync(pipeline, seeded[0], seeded[1]);

        (await MakeRoomAsync(pipeline, pipeline.ProjectId)).ShouldBe(StoreRoom.StoreFull);
        (await RunsOfAsync(pipeline, pipeline.ProjectId)).ShouldBe(seeded, ignoreOrder: true);
    }

    [Fact]
    public async Task A_limit_set_on_the_link_stands_in_for_the_installations_limit_of_one_repository()
    {
        await using var pipeline = await PipelineAsync(Limits(projectCap: 10 * MiB, keepNewest: 1));
        await ClearRunsAsync(pipeline);
        var seeded = await SeedEndedRunsAsync(pipeline, pipeline.ProjectId, 4, MiB, "link-cap");
        (await MakeRoomAsync(pipeline, pipeline.ProjectId)).ShouldBe(StoreRoom.Enough);
        (await RunsOfAsync(pipeline, pipeline.ProjectId)).Count.ShouldBe(4);

        await WithScopeAsync(pipeline, sp => sp.GetRequiredService<SilexGisDbContext>().PipelineProjects
            .Where(p => p.Id == pipeline.ProjectId)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.StoreMaxBytes, 2 * MiB)));
        // Builds are dropped a batch at a time, oldest first, so all but the newest go at once.
        (await MakeRoomAsync(pipeline, pipeline.ProjectId)).ShouldBe(StoreRoom.Enough);
        (await RunsOfAsync(pipeline, pipeline.ProjectId)).ShouldBe([seeded[3]]);

        // The daily pass holds every repository to its own limit, without a build.
        await SeedEndedRunsAsync(pipeline, pipeline.ProjectId, 2, MiB, "link-cap-more");
        await WithScopeAsync(pipeline, sp => sp.GetRequiredService<PipelineStoreCaps>()
            .MakeRoomEverywhereAsync(sp.GetRequiredService<SilexGisDbContext>(), CancellationToken.None));
        (await RunsOfAsync(pipeline, pipeline.ProjectId)).ShouldBe([seeded[3]]);
    }

    [Fact]
    public async Task The_cap_is_asked_before_a_builds_fetch_and_not_before_its_later_steps()
    {
        // Within the cap at the fetch; over it, with nothing it may drop, by the time the next step
        // starts. The build goes on: a build that has started is not stopped by a cap.
        await using var pipeline = await PipelineAsync(Limits(projectCap: 2 * MiB));
        runner.Scripts["fetch"] = async call =>
        {
            await SeedEndedRunsAsync(pipeline, pipeline.ProjectId, 3, MiB, $"later-{Guid.NewGuid():N}");
            return await InMemoryScripts.Succeed()(call);
        };

        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();

        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode);
        run.Step("a").Status.ShouldBe(PipelineStatus.Succeeded);
    }

    [Fact]
    public async Task Two_makings_of_room_and_a_clean_up_at_once_end_without_an_error_and_drop_each_build_once()
    {
        await using var pipeline = await PipelineAsync(Limits(projectCap: 3 * MiB));
        await ClearRunsAsync(pipeline);
        var seeded = await SeedEndedRunsAsync(pipeline, pipeline.ProjectId, 13, MiB, "together");

        var first = MakeRoomAsync(pipeline, pipeline.ProjectId);
        var second = MakeRoomAsync(pipeline, pipeline.ProjectId);
        var cleanUp = RetentionAsync(pipeline, urgent: false);
        await Task.WhenAll(first, second, cleanUp).WaitAsync(TimeSpan.FromMinutes(1));

        (await first).ShouldBe(StoreRoom.Enough);
        (await second).ShouldBe(StoreRoom.Enough);
        (await RunsOfAsync(pipeline, pipeline.ProjectId)).ShouldBe(seeded[^3..], ignoreOrder: true);
    }

    // ---- short of free space ---------------------------------------------------------------

    [Fact]
    public async Task Short_of_free_space_a_step_queues_one_urgent_clean_up_and_is_tried_again_until_there_is_room()
    {
        await using var pipeline = await PipelineAsync();
        await WithScopeAsync(pipeline, sp => sp.GetRequiredService<SilexGisDbContext>().ProcessingJobs
            .Where(j => j.Kind == ProcessingJobKinds.PipelineRetention)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, ProcessingJobStatus.Succeeded)));

        // Asked by two workers at the same moment: one clean-up between them.
        var asked = await Task.WhenAll(
            WithScopeAsync(pipeline, sp => PipelineRetentionHandler.QueueUrgentAsync(sp.GetRequiredService<SilexGisDbContext>(), CancellationToken.None)),
            WithScopeAsync(pipeline, sp => PipelineRetentionHandler.QueueUrgentAsync(sp.GetRequiredService<SilexGisDbContext>(), CancellationToken.None)));
        asked.Count(a => a.Queued).ShouldBe(1);
        asked.Select(a => a.JobId).Distinct().ShouldHaveSingleItem();
        (await PendingRetentionAsync(pipeline)).ShouldBe([true]);

        // Short on the first look, room on the next: the step waits for the queue, not failing.
        var looks = 0;
        pipeline.Observer.FreeBytes = () => Interlocked.Increment(ref looks) == 1 ? 0 : long.MaxValue;
        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Succeeded, run.ErrorCode);
        run.Step("fetch").Attempts.Count.ShouldBe(2);
        (await PendingRetentionAsync(pipeline)).ShouldBe([true], "the urgent clean-up waiting already is not joined by a second");

        // Short on every look: the last attempt the queue allows fails as the store being full.
        await WithScopeAsync(pipeline, sp => sp.GetRequiredService<SilexGisDbContext>().ProcessingJobs
            .Where(j => j.Kind == ProcessingJobKinds.PipelineRetention)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, ProcessingJobStatus.Succeeded)));
        pipeline.Observer.FreeBytes = () => 0;
        var shortId = await pipeline.StartAsync(CommitOf(2));
        await pipeline.DrainAsync();
        var refused = await pipeline.ReadAsync(shortId);
        refused.ErrorCode.ShouldBe(PipelineFailureSentences.StoreFull);
        refused.Step("fetch").Attempts.Count.ShouldBe(JobRetry.MaxAttempts);
        (await PendingRetentionAsync(pipeline)).ShouldBe([true]);
    }

    [Fact]
    public async Task The_schedule_queues_its_daily_clean_up_under_the_store_s_lock_and_none_beside_an_urgent_one_queued_meanwhile()
    {
        await using var pipeline = await PipelineAsync();
        await WithScopeAsync(pipeline, sp => sp.GetRequiredService<SilexGisDbContext>().ProcessingJobs
            .Where(j => j.Kind == ProcessingJobKinds.PipelineRetention)
            .ExecuteDeleteAsync());
        var scheduler = new PipelineScheduler(
            pipeline.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new PipelineOptions { Enabled = true, PollInterval = TimeSpan.Zero }),
            NullLogger<PipelineScheduler>.Instance);

        // Another caller holds the store's lock and queues an urgent clean-up under it while the
        // schedule's first tick comes: the tick waits, then finds that one and queues none of its own.
        await using var scope = pipeline.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var held = await db.Database.BeginTransactionAsync();
        await PipelineStoreSql.LockAsync(db, CancellationToken.None);
        await scheduler.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            (await PendingRetentionAsync(pipeline)).ShouldBeEmpty("the schedule queued its clean-up past a holder of the store's lock");

            db.ProcessingJobs.Add(new ProcessingJob
            {
                Kind = ProcessingJobKinds.PipelineRetention,
                Payload = JsonSerializer.Serialize(new PipelineRetentionPayload(true), JsonSerializerOptions.Web),
            });
            await db.SaveChangesAsync();
            await held.CommitAsync();

            await Task.Delay(TimeSpan.FromSeconds(2));
            (await PendingRetentionAsync(pipeline)).ShouldBe([true], "one clean-up between the tick and the other caller");
        }
        finally
        {
            await scheduler.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>Whether each retention job waiting or running is an urgent one.</summary>
    private static Task<List<bool>> PendingRetentionAsync(QueuePipeline pipeline) =>
        WithScopeAsync(pipeline, async sp => (await sp.GetRequiredService<SilexGisDbContext>().ProcessingJobs.AsNoTracking()
                .Where(j => j.Kind == ProcessingJobKinds.PipelineRetention
                    && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running))
                .Select(j => j.Payload)
                .ToListAsync())
            .Select(p => p.Contains("\"urgent\": true", StringComparison.Ordinal) || p.Contains("\"urgent\":true", StringComparison.Ordinal))
            .ToList());

    [Fact]
    public async Task The_urgent_clean_up_takes_an_unnamed_file_two_hours_old_and_the_daily_one_does_not()
    {
        await using var pipeline = await PipelineAsync();
        var store = pipeline.Services.GetRequiredService<PipelineArtefactStore>();
        var old = await store.PutAsync(new MemoryStream(Encoding.UTF8.GetBytes($"two hours {Guid.NewGuid()}")), MiB, CancellationToken.None);
        var recent = await store.PutAsync(new MemoryStream(Encoding.UTF8.GetBytes($"five minutes {Guid.NewGuid()}")), MiB, CancellationToken.None);
        File.SetLastWriteTimeUtc(store.BlobPath(old.Sha256), DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(store.BlobPath(recent.Sha256), DateTime.UtcNow.AddMinutes(-5));

        await RetentionAsync(pipeline, urgent: false);
        store.Exists(old.Sha256).ShouldBeTrue("the daily clean-up keeps an unnamed file for a day");

        await RetentionAsync(pipeline, urgent: true);
        store.Exists(old.Sha256).ShouldBeFalse();
        store.Exists(recent.Sha256).ShouldBeTrue("an hour's grace keeps a file five minutes old");
    }

    [Fact]
    public async Task One_urgent_clean_up_drops_the_builds_beyond_the_count_and_then_takes_the_files_only_they_named()
    {
        await using var pipeline = await PipelineAsync(Limits(keepNewest: 1, keepRuns: 1));
        var runs = new List<Guid>();
        for (var n = 1; n <= 3; n++)
        {
            runs.Add(await pipeline.StartAsync(CommitOf(n)));
            await pipeline.DrainAsync();
        }

        var read = new List<ConformanceRun>();
        foreach (var id in runs)
        {
            read.Add(await pipeline.ReadAsync(id));
        }

        read.ShouldAllBe(r => r.Status == PipelineStatus.Succeeded);
        var store = pipeline.Services.GetRequiredService<PipelineArtefactStore>();
        AgeEveryBlob(store, TimeSpan.FromHours(2));

        await RetentionAsync(pipeline, urgent: true);

        (await RunsOfAsync(pipeline, pipeline.ProjectId)).ShouldBe([runs[^1]]);
        read[..2].SelectMany(r => r.Artefacts).ShouldAllBe(a => !store.Exists(a.Sha256));
        read[^1].Artefacts.ShouldAllBe(a => store.Exists(a.Sha256));
    }

    // ---- reuse and the collector -----------------------------------------------------------

    [Fact]
    public async Task A_touch_says_whether_the_file_was_there_and_a_reuse_passes_over_a_candidate_whose_file_is_gone()
    {
        await using var pipeline = await PipelineAsync();
        var store = pipeline.Services.GetRequiredService<PipelineArtefactStore>();
        store.Touch(Sha("never stored")).ShouldBeFalse();

        var first = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        var made = (await pipeline.ReadAsync(first)).Artefacts.Single(a => a.StepId == "a");
        store.Touch(made.Sha256).ShouldBeTrue();
        File.Delete(store.BlobPath(made.Sha256));

        var second = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        var again = await pipeline.ReadAsync(second);
        again.Status.ShouldBe(PipelineStatus.Succeeded, again.ErrorCode);
        again.Step("a").ReusedFrom.ShouldBeNull("its candidate's file was gone, so the step ran");
        store.Exists(made.Sha256).ShouldBeTrue("running it again stored the file again");
    }

    // ---- the storage warning and the report ------------------------------------------------

    [Fact]
    public async Task The_storage_report_lists_the_build_store_and_offers_the_builds_beyond_the_newest_which_it_drops()
    {
        await using var pipeline = await PipelineAsync();
        await ClearRunsAsync(pipeline);
        var adminId = await AuthHelper.CreateUserAsync(pipeline.Factory, GlobalRoles.Admin, $"store-report-{Guid.NewGuid():N}@t.local");
        var store = pipeline.Services.GetRequiredService<PipelineArtefactStore>();
        var onDisk = new List<StoredBlob>();
        foreach (var text in new[] { "one stored file", "and another, a little longer" })
        {
            onDisk.Add(await store.PutAsync(new MemoryStream(Encoding.UTF8.GetBytes($"{text} {Guid.NewGuid()}")), MiB, CancellationToken.None));
        }

        // Five ended builds; the oldest also names a file the newest names, which stays named.
        var shared = Sha("report-shared");
        var seeded = new List<Guid>
        {
            await SeedRunAsync(pipeline, pipeline.ProjectId, 50, PipelineStatus.Succeeded, (Sha("report-0"), 1000), (shared, 4000)),
            await SeedRunAsync(pipeline, pipeline.ProjectId, 40, PipelineStatus.Failed, (Sha("report-1"), 1000)),
            await SeedRunAsync(pipeline, pipeline.ProjectId, 30, PipelineStatus.Succeeded, (Sha("report-2"), 1000)),
            await SeedRunAsync(pipeline, pipeline.ProjectId, 20, PipelineStatus.Succeeded, (Sha("report-3"), 1000)),
            await SeedRunAsync(pipeline, pipeline.ProjectId, 10, PipelineStatus.Succeeded, (Sha("report-4"), 1000), (shared, 4000)),
        };
        await WithScopeAsync(pipeline, sp => sp.GetRequiredService<SilexGisDbContext>().ProcessingJobs
            .Where(j => j.Kind == ProcessingJobKinds.PipelineRetention)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, ProcessingJobStatus.Succeeded)));

        var report = await WithScopeAsync(pipeline, sp => sp.GetRequiredService<StorageReportService>().MeasureAsync());
        var kind = report.ByFileKind.Single(k => k.Kind == StorageReportService.PipelineStoreKind);
        kind.Files.ShouldBe(2);
        kind.Bytes.ShouldBe(onDisk.Sum(b => b.SizeBytes));
        report.Reclaimable.Single(g => g.Group == StorageReclaimGroups.PipelineBuilds)
            .ShouldBe(new StorageReclaimable(StorageReclaimGroups.PipelineBuilds, 2, 2000));

        var result = await WithScopeAsync(pipeline, sp => sp.GetRequiredService<StorageReportService>()
            .ReclaimAsync(StorageReclaimGroups.PipelineBuilds, adminId));
        result.ShouldBe(new StorageReclaimResult(StorageReclaimGroups.PipelineBuilds, 2, 2000));
        (await RunsOfAsync(pipeline, pipeline.ProjectId)).ShouldBe(seeded[2..], ignoreOrder: true);
        (await PendingRetentionAsync(pipeline)).ShouldBe([true], "the files only they named go with an urgent clean-up");
    }

    [Fact]
    public async Task Administrators_are_told_once_per_crossing_as_all_builds_fill_their_limit()
    {
        const long cap = 1000;
        await using var pipeline = await PipelineAsync(Limits(storeCap: cap));
        await ClearRunsAsync(pipeline);
        var adminId = await AuthHelper.CreateUserAsync(pipeline.Factory, GlobalRoles.Admin, $"store-alert-{Guid.NewGuid():N}@t.local");
        var editorId = await AuthHelper.CreateUserAsync(pipeline.Factory, GlobalRoles.Editor, $"store-alert-ed-{Guid.NewGuid():N}@t.local");
        var told = 0;

        async Task<List<Notification>> PassAsync(long bytes)
        {
            await ClearRunsAsync(pipeline);
            if (bytes > 0)
            {
                await SeedRunAsync(pipeline, pipeline.ProjectId, 1, PipelineStatus.Succeeded, (Sha($"alert-{bytes}"), bytes));
            }

            await WithScopeAsync(pipeline, sp => sp.GetRequiredService<StorageAlerts>().CheckAsync());
            return await ToldAsync(pipeline, adminId, MessageTemplateCatalog.NotifyStoragePipelineCap);
        }

        (await PassAsync(700)).Count.ShouldBe(told);
        var notice = await PassAsync(800);
        notice.Count.ShouldBe(++told);
        Placeholders(notice[^1])["percent"].ShouldBe("80");
        (await PassAsync(850)).Count.ShouldBe(told, "still past the notice: nothing new");

        var warning = await PassAsync(920);
        warning.Count.ShouldBe(++told);
        Placeholders(warning[^1])["percent"].ShouldBe("92");
        Placeholders(warning[^1])["url"].ShouldBe(StorageAlerts.ReportPage);
        warning[^1].Category.ShouldBe(NotificationCategory.StorageAlert);
        (await LevelAsync(pipeline)).ShouldBe(StorageLevel.Warning);

        (await PassAsync(1000)).Count.ShouldBe(++told, "full is a crossing of its own");
        (await PassAsync(500)).Count.ShouldBe(told, "a fall back is remembered, not told");
        (await PassAsync(950)).Count.ShouldBe(++told, "climbing past the warning again is a new crossing");

        (await ToldAsync(pipeline, editorId, MessageTemplateCatalog.NotifyStoragePipelineCap)).ShouldBeEmpty();
        await ClearRunsAsync(pipeline);
        await WithScopeAsync(pipeline, sp => sp.GetRequiredService<StorageAlerts>().CheckAsync());
    }

    private static Task<StorageLevel?> LevelAsync(QueuePipeline pipeline) =>
        WithScopeAsync(pipeline, sp => sp.GetRequiredService<SilexGisDbContext>().StorageAlertStates.AsNoTracking()
            .Where(s => s.LimitKind == StorageLimitKind.PipelineStore)
            .Select(s => (StorageLevel?)s.Level)
            .SingleOrDefaultAsync());

    private static Dictionary<string, string> Placeholders(Notification notification) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(notification.Placeholders, JsonSerializerOptions.Web)!;
}
