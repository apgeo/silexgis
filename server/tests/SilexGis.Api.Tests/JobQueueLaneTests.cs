// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Scans;

namespace SilexGis.Api.Tests;

/// <summary>
/// The queue's two lanes against a real database: which worker is allowed to take which row.
///
/// <para>
/// The claim statement is the only thing that divides the table. Locking does not: skipping locked
/// rows keeps two workers from taking the same row, and says nothing at all about the wrong worker
/// taking a row meant for the other one. So each test here drives the claim itself rather than a
/// handler — every other suite in this project runs handlers by hand and never touches the claim,
/// which means a predicate written backwards would pass all of them while a build measured in
/// hours quietly stood in front of every conversion and reading queued behind it.
/// </para>
/// <para>
/// Each refusal is paired, in the same test, with the claim that succeeds: a lane that claimed
/// nothing at all would otherwise look exactly like a lane that correctly passed a row over.
/// </para>
/// </summary>
public sealed class JobQueueLaneTests : IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;

    // This class claims rows itself, so nothing else may be claiming beside it: the queue is one
    // table shared by every suite in the collection, and a drain running in this host would take
    // the rows these tests are reasoning about.
    public JobQueueLaneTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            configureServices: JobWorkers.RemoveFrom);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_kind_belongs_to_exactly_one_lane(bool sheetsOnTheHeavyLane)
    {
        var configured = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["GeoreferencedMaps:SheetJobsOnHeavyLane"] = sheetsOnTheHeavyLane ? "true" : "false",
            })
            .Build();
        var kinds = typeof(ProcessingJobKinds)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();
        kinds.Count.ShouldBeGreaterThan(20);

        // Every lane there is, found rather than listed, so that one added later is held to this as
        // well; the two an installation configures are taken as it configures them.
        var lanes = typeof(JobLane)
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(p => p.PropertyType == typeof(JobLane))
            .ToDictionary(p => p.Name, p => (JobLane)p.GetValue(null)!);
        lanes.Keys.ShouldContain(nameof(JobLane.Scans));
        if (!sheetsOnTheHeavyLane)
        {
            ShouldDivide(lanes);
        }

        lanes[nameof(JobLane.General)] = JobLane.GeneralFor(configured);
        lanes[nameof(JobLane.Terrain)] = JobLane.TerrainFor(configured);
        ShouldDivide(lanes);

        void ShouldDivide(Dictionary<string, JobLane> among)
        {
            foreach (var kind in kinds)
            {
                among.Where(l => l.Value.Kinds.Contains(kind) != l.Value.Excluded).Select(l => l.Key)
                    .ShouldHaveSingleItem($"the lanes that claim {kind}");
            }
        }
    }

    /// <summary>
    /// Eight scans may be named, and a release's comparisons are queued before the publication's own
    /// reading of its model: neither that, nor what a person asked for, waits behind them.
    /// </summary>
    [Fact]
    public async Task What_nobody_asked_for_of_a_release_is_measured_after_everything_somebody_waits_for()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        await AloneInTheQueueAsync(db);
        for (var i = 0; i < 8; i++)
        {
            ScanComparisons.Queue(db, Guid.CreateVersion7(), asked: false);
            await db.SaveChangesAsync();
        }

        var reading = Queued(ProcessingJobKinds.SurveyGraph);
        db.ProcessingJobs.Add(reading);
        await db.SaveChangesAsync();
        ScanComparisons.Queue(db, Guid.CreateVersion7(), asked: true);
        await db.SaveChangesAsync();
        var asked = await db.ProcessingJobs.SingleAsync(j => j.Kind == ProcessingJobKinds.ScanComparison && j.Status == ProcessingJobStatus.Queued);

        (await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None)).ShouldBe(reading.Id);
        (await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None)).ShouldBe(asked.Id);
        var next = await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None);
        (await db.ProcessingJobs.AsNoTracking().SingleAsync(j => j.Id == next)).Kind.ShouldBe(ProcessingJobKinds.ReleaseScanComparison);
    }

    [Fact]
    public async Task The_general_worker_steps_over_a_terrain_job()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        await AloneInTheQueueAsync(db);

        // The terrain row is written first and therefore has the lower id, which is the order the
        // claim reads in: the general worker meets it before anything it may have, and has to
        // pass over it rather than stop at it.
        var terrain = Queued(ProcessingJobKinds.TerrainBuild);
        var ordinary = Queued(ProcessingJobKinds.TextExtraction);
        db.ProcessingJobs.Add(terrain);
        await db.SaveChangesAsync();
        db.ProcessingJobs.Add(ordinary);
        await db.SaveChangesAsync();
        terrain.Id.ShouldBeLessThan(ordinary.Id);

        var claimed = await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None);

        claimed.ShouldBe(ordinary.Id);
        await db.Entry(terrain).ReloadAsync();
        terrain.Status.ShouldBe(ProcessingJobStatus.Queued);

        // Nothing else is left for that lane, so the terrain row is not merely later in the queue.
        (await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task The_terrain_worker_takes_terrain_and_nothing_else()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        await AloneInTheQueueAsync(db);

        // The ordinary row is the older one this time, so the terrain worker has to reach past it.
        var ordinary = Queued(ProcessingJobKinds.DocumentConversion);
        var terrain = Queued(ProcessingJobKinds.TerrainBuild);
        db.ProcessingJobs.Add(ordinary);
        await db.SaveChangesAsync();
        db.ProcessingJobs.Add(terrain);
        await db.SaveChangesAsync();
        ordinary.Id.ShouldBeLessThan(terrain.Id);

        (await JobsSql.ClaimNextAsync(db, JobLane.Terrain, Lease, CancellationToken.None))
            .ShouldBe(terrain.Id);

        // With its own kind taken, the terrain worker sees an empty queue although a job is
        // sitting in it — and that job is claimable, which is what proves the refusal was about
        // the lane rather than about the row.
        (await JobsSql.ClaimNextAsync(db, JobLane.Terrain, Lease, CancellationToken.None)).ShouldBeNull();
        (await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None))
            .ShouldBe(ordinary.Id);
    }

    [Fact]
    public async Task Neither_in_process_worker_takes_a_render_nodes_job_and_the_nodes_take_nothing_else()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        await AloneInTheQueueAsync(db);

        // The render is the oldest row, so both in-process lanes meet it first and must pass it.
        var render = Queued(ProcessingJobKinds.BlenderRender);
        var ordinary = Queued(ProcessingJobKinds.TextExtraction);
        var terrain = Queued(ProcessingJobKinds.TerrainBuild);
        db.ProcessingJobs.Add(render);
        await db.SaveChangesAsync();
        db.ProcessingJobs.AddRange(ordinary, terrain);
        await db.SaveChangesAsync();

        // Both predicates are built from the one list of the nodes' kinds, the configured ones too.
        var configured = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["GeoreferencedMaps:SheetJobsOnHeavyLane"] = "true" })
            .Build();
        JobLane.GeneralFor(configured).Kinds.ShouldContain(ProcessingJobKinds.BlenderRender);
        JobLane.TerrainFor(configured).Kinds.ShouldNotContain(ProcessingJobKinds.BlenderRender);

        (await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None)).ShouldBe(ordinary.Id);
        (await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None)).ShouldBeNull();
        (await JobsSql.ClaimNextAsync(db, JobLane.Terrain, Lease, CancellationToken.None)).ShouldBe(terrain.Id);
        (await JobsSql.ClaimNextAsync(db, JobLane.Terrain, Lease, CancellationToken.None)).ShouldBeNull();
        await db.Entry(render).ReloadAsync();
        render.Status.ShouldBe(ProcessingJobStatus.Queued);

        // The render is claimable — by the nodes' lane, which takes it and nothing else.
        (await JobsSql.ClaimNextAsync(db, JobLane.RenderNode, Lease, CancellationToken.None)).ShouldBe(render.Id);
        (await JobsSql.ClaimNextAsync(db, JobLane.RenderNode, Lease, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task The_pipeline_worker_takes_pipeline_steps_and_no_other_lane_takes_them()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        await AloneInTheQueueAsync(db);

        // The step is the oldest row, so every other lane meets it first and has to pass it.
        var step = Queued(ProcessingJobKinds.PipelineStep);
        var ordinary = Queued(ProcessingJobKinds.TextExtraction);
        var terrain = Queued(ProcessingJobKinds.TerrainBuild);
        db.ProcessingJobs.Add(step);
        await db.SaveChangesAsync();
        db.ProcessingJobs.AddRange(ordinary, terrain);
        await db.SaveChangesAsync();

        var configured = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["GeoreferencedMaps:SheetJobsOnHeavyLane"] = "true" })
            .Build();
        JobLane.GeneralFor(configured).Kinds.ShouldContain(ProcessingJobKinds.PipelineStep);
        JobLane.TerrainFor(configured).Kinds.ShouldNotContain(ProcessingJobKinds.PipelineStep);

        (await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None)).ShouldBe(ordinary.Id);
        (await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None)).ShouldBeNull();
        (await JobsSql.ClaimNextAsync(db, JobLane.Terrain, Lease, CancellationToken.None)).ShouldBe(terrain.Id);
        (await JobsSql.ClaimNextAsync(db, JobLane.Terrain, Lease, CancellationToken.None)).ShouldBeNull();
        (await JobsSql.ClaimNextAsync(db, JobLane.RenderNode, Lease, CancellationToken.None)).ShouldBeNull();
        await db.Entry(step).ReloadAsync();
        step.Status.ShouldBe(ProcessingJobStatus.Queued);

        // The step is claimable — by the pipeline lane, which takes it and nothing else.
        (await JobsSql.ClaimNextAsync(db, JobLane.Pipeline, Lease, CancellationToken.None)).ShouldBe(step.Id);
        (await JobsSql.ClaimNextAsync(db, JobLane.Pipeline, Lease, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task The_publish_worker_takes_publications_and_release_follow_ups_and_no_other_lane_takes_them()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        await AloneInTheQueueAsync(db);

        // The two are the oldest rows, so every other lane meets them first and has to pass them.
        var publish = Queued(ProcessingJobKinds.PipelinePublish);
        var followUp = Queued(ProcessingJobKinds.PipelineReleaseFollowUp);
        db.ProcessingJobs.AddRange(publish, followUp);
        await db.SaveChangesAsync();
        var ordinary = Queued(ProcessingJobKinds.TextExtraction);
        var step = Queued(ProcessingJobKinds.PipelineStep);
        db.ProcessingJobs.AddRange(ordinary, step);
        await db.SaveChangesAsync();

        var configured = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["GeoreferencedMaps:SheetJobsOnHeavyLane"] = "true" })
            .Build();
        JobLane.GeneralFor(configured).Kinds.ShouldContain(ProcessingJobKinds.PipelinePublish);
        JobLane.GeneralFor(configured).Kinds.ShouldContain(ProcessingJobKinds.PipelineReleaseFollowUp);
        JobLane.TerrainFor(configured).Kinds.ShouldNotContain(ProcessingJobKinds.PipelinePublish);

        (await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None)).ShouldBe(ordinary.Id);
        (await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None)).ShouldBeNull();
        (await JobsSql.ClaimNextAsync(db, JobLane.Terrain, Lease, CancellationToken.None)).ShouldBeNull();
        (await JobsSql.ClaimNextAsync(db, JobLane.RenderNode, Lease, CancellationToken.None)).ShouldBeNull();
        (await JobsSql.ClaimNextAsync(db, JobLane.Pipeline, Lease, CancellationToken.None)).ShouldBe(step.Id);
        (await JobsSql.ClaimNextAsync(db, JobLane.Pipeline, Lease, CancellationToken.None)).ShouldBeNull();

        // Both are claimable — by the publish lane, which takes them and nothing else.
        var claimed = new[]
        {
            await JobsSql.ClaimNextAsync(db, JobLane.Publish, Lease, CancellationToken.None),
            await JobsSql.ClaimNextAsync(db, JobLane.Publish, Lease, CancellationToken.None),
        };
        claimed.ShouldBe([publish.Id, followUp.Id], ignoreOrder: true);
        (await JobsSql.ClaimNextAsync(db, JobLane.Publish, Lease, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task The_karstnet_worker_takes_the_checks_that_wait_for_it_and_no_other_lane_takes_them()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        await AloneInTheQueueAsync(db);

        // The check is the oldest row, so every other lane meets it first and has to pass it.
        var check = Queued(ProcessingJobKinds.KarstReferenceReading);
        db.ProcessingJobs.Add(check);
        await db.SaveChangesAsync();
        var ordinary = Queued(ProcessingJobKinds.TextExtraction);
        var sweep = Queued(ProcessingJobKinds.KarstReferenceBackfill);
        db.ProcessingJobs.AddRange(ordinary, sweep);
        await db.SaveChangesAsync();

        // The lane as an installation configures it leaves the check alone too.
        var configured = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["GeoreferencedMaps:SheetJobsOnHeavyLane"] = "true" })
            .Build();
        JobLane.GeneralFor(configured).Kinds.ShouldContain(ProcessingJobKinds.KarstReferenceReading);

        foreach (var lane in new[] { JobLane.Terrain, JobLane.RenderNode, JobLane.Pipeline, JobLane.Publish, JobLane.GitServer })
        {
            (await JobsSql.ClaimNextAsync(db, lane, Lease, CancellationToken.None)).ShouldBeNull();
        }

        // The sweep only queues checks, so it is the general worker's.
        (await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None)).ShouldBe(ordinary.Id);
        (await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None)).ShouldBe(sweep.Id);
        (await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None)).ShouldBeNull();
        (await JobsSql.ClaimNextAsync(db, JobLane.Karstnet, Lease, CancellationToken.None)).ShouldBe(check.Id);
        (await JobsSql.ClaimNextAsync(db, JobLane.Karstnet, Lease, CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task Restarting_one_worker_leaves_the_other_lanes_running_job_alone()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        await AloneInTheQueueAsync(db);

        var terrain = Running(ProcessingJobKinds.TerrainBuild);
        var ordinary = Running(ProcessingJobKinds.ArchiveExpansion);
        db.ProcessingJobs.AddRange(terrain, ordinary);
        await db.SaveChangesAsync();

        // A worker puts back whatever its own lane was in the middle of when the process died.
        // Unfiltered it would also put back what the other lane's worker is doing right now, and
        // that job would then be run a second time alongside the first.
        await JobsSql.ReturnStaleAsync(db, JobLane.General, JobRetry.MaxAttempts, "interrupted", CancellationToken.None);

        await db.Entry(ordinary).ReloadAsync();
        ordinary.Status.ShouldBe(ProcessingJobStatus.Queued);
        ordinary.StartedAt.ShouldBeNull();
        await db.Entry(terrain).ReloadAsync();
        terrain.Status.ShouldBe(ProcessingJobStatus.Running);

        await JobsSql.ReturnStaleAsync(db, JobLane.Terrain, JobRetry.MaxAttempts, "interrupted", CancellationToken.None);
        await db.Entry(terrain).ReloadAsync();
        terrain.Status.ShouldBe(ProcessingJobStatus.Queued);
    }

    [Fact]
    public async Task Two_workers_polling_together_do_not_take_the_same_row()
    {
        // Committed rather than held in a transaction: the second worker polls on a connection of
        // its own, and one connection cannot see another's uncommitted rows.
        await using var seedScope = factory.Services.CreateAsyncScope();
        var seedDb = seedScope.ServiceProvider.GetRequiredService<SilexGisDbContext>();

        // A terrain row left queued by an interrupted run would be the oldest in the lane and
        // would be claimed instead of this one. Only the lane tests write terrain rows, so this
        // clears exactly what it names.
        await seedDb.ProcessingJobs
            .Where(j => j.Kind == ProcessingJobKinds.TerrainBuild
                && j.Status == ProcessingJobStatus.Queued)
            .ExecuteDeleteAsync();

        var job = Queued(ProcessingJobKinds.TerrainBuild);
        seedDb.ProcessingJobs.Add(job);
        await seedDb.SaveChangesAsync();

        try
        {
            await using var firstScope = factory.Services.CreateAsyncScope();
            var first = firstScope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await using var held = await first.Database.BeginTransactionAsync();
            (await JobsSql.ClaimNextAsync(first, JobLane.Terrain, Lease, CancellationToken.None))
                .ShouldBe(job.Id);

            await using var secondScope = factory.Services.CreateAsyncScope();
            var second = secondScope.ServiceProvider.GetRequiredService<SilexGisDbContext>();

            // The row is claimed but not yet committed. A second worker must step over it and
            // answer "nothing to do"; without that it would sit waiting on the first worker's
            // lock for as long as the job takes — hours, for a terrain build — so a claim that
            // does not answer promptly is a failure rather than a slow pass.
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            long? secondClaim = null;
            var waited = false;
            try
            {
                secondClaim = await JobsSql.ClaimNextAsync(second, JobLane.Terrain, Lease, patience.Token);
            }
            catch (OperationCanceledException)
            {
                waited = true;
            }

            waited.ShouldBeFalse("the second worker waited on the row the first worker holds");
            secondClaim.ShouldBeNull();

            await held.RollbackAsync();
        }
        finally
        {
            await using var cleanupScope = factory.Services.CreateAsyncScope();
            var cleanup = cleanupScope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await cleanup.ProcessingJobs.Where(j => j.Id == job.Id).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task A_job_nobody_is_waiting_on_waits_behind_one_somebody_is()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        await AloneInTheQueueAsync(db);

        // The sweep over every stored file was queued first; the confirmation somebody is
        // watching was queued after it, and is taken first.
        var backfill = Queued(ProcessingJobKinds.TextExtractionBackfill);
        db.ProcessingJobs.Add(backfill);
        await db.SaveChangesAsync();
        var confirmation = Queued(ProcessingJobKinds.ImportCommit);
        db.ProcessingJobs.Add(confirmation);
        await db.SaveChangesAsync();
        backfill.Id.ShouldBeLessThan(confirmation.Id);

        (await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None)).ShouldBe(confirmation.Id);
        // Behind, not dropped: it is the next one taken.
        (await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None)).ShouldBe(backfill.Id);
    }

    [Fact]
    public async Task A_job_waiting_out_a_retry_delay_is_not_taken_until_it_is_due()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();
        await AloneInTheQueueAsync(db);

        var waiting = Queued(ProcessingJobKinds.SurveyMesh);
        waiting.NotBefore = DateTimeOffset.UtcNow.AddHours(1);
        var due = Queued(ProcessingJobKinds.SurveyMesh);
        due.NotBefore = DateTimeOffset.UtcNow.AddMinutes(-1);
        due.ProgressDone = 7;
        due.ProgressTotal = 9;
        db.ProcessingJobs.AddRange(waiting, due);
        await db.SaveChangesAsync();

        (await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None)).ShouldBe(due.Id);
        (await JobsSql.ClaimNextAsync(db, JobLane.General, Lease, CancellationToken.None)).ShouldBeNull();

        // A claimed job starts afresh: no delay left on it and no progress from an earlier attempt.
        await db.Entry(due).ReloadAsync();
        due.NotBefore.ShouldBeNull();
        due.ProgressDone.ShouldBeNull();
        due.ProgressTotal.ShouldBeNull();
    }

    /// <summary>
    /// Empties the queue inside the caller's transaction, which is rolled back at the end of the
    /// test. The claim takes the oldest row of its lane whoever wrote it, and this table is shared
    /// with every other suite in the collection, so the only way to say exactly which row a worker
    /// should have taken is to be the only writer for the length of the test — and the only way to
    /// do that without destroying another suite's rows is to undo it afterwards.
    /// </summary>
    private static Task AloneInTheQueueAsync(SilexGisDbContext db) =>
        db.ProcessingJobs.ExecuteDeleteAsync();

    private static ProcessingJob Queued(string kind) => new()
    {
        Kind = kind,
        Status = ProcessingJobStatus.Queued,
    };

    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    private static ProcessingJob Running(string kind) => new()
    {
        Kind = kind,
        Status = ProcessingJobStatus.Running,
        StartedAt = DateTimeOffset.UtcNow,
        Attempts = 1,
    };

    public void Dispose() => factory.Dispose();
}
