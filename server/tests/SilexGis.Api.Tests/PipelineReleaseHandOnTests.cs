// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// A build that ends with a release hands it on as one job of the publish lane, committed with the
/// build's end; the build has ended whatever that job then does. A build that does not succeed, or
/// has no release, hands nothing on.
/// </summary>
public sealed class PipelineReleaseHandOnTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private const string OtherCommit = "89abcdef0123456789abcdef0123456789abcdef";

    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-handon-{Guid.NewGuid():N}");
    private readonly InMemoryStepRunner runner = new(StepPlacements.Api, ConformanceSteps.Placement);

    private static readonly IStepCatalogue Catalogue = new ListedStepCatalogue(
        PipelineSteps.Find(PipelineSteps.GitFetch)!, ConformanceSteps.Make);

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private Task<QueuePipeline> PipelineAsync() =>
        QueuePipeline.CreateAsync(
            postgres,
            new ConformanceSetup(
                Catalogue,
                runner,
                run => new RunPlan(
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
                    ]),
                Path.Combine(root, "work"),
                Path.Combine(root, "store"),
                TimeSpan.FromSeconds(15),
                null));

    /// <summary>A release of the pipeline's link, and the run told it recorded it before it ends.</summary>
    private static async Task<Guid> ReleaseOfAsync(QueuePipeline pipeline, Guid runId)
    {
        await using var scope = pipeline.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var release = await PublishingTestData.ReleaseAsync(
            db,
            scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>(),
            pipeline.ProjectId,
            [new MadeUpOutput("main", "model", "model", [1, 2, 3], "main.lox", Current: true)],
            coveredCaves: [pipeline.CaveId]);
        await db.PipelineRuns.Where(r => r.Id == runId).ExecuteUpdateAsync(s => s.SetProperty(r => r.ReleaseId, release.Id));
        return release.Id;
    }

    private static async Task<List<ProcessingJob>> HandedOnAsync(QueuePipeline pipeline)
    {
        await using var scope = pipeline.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs.AsNoTracking()
            .Where(j => j.Kind == ProcessingJobKinds.PipelineReleaseFollowUp)
            .ToListAsync();
    }

    /// <summary>
    /// The jobs a test leaves on the publish lane are removed: no lane of these hosts takes them, and
    /// the next test counts them.
    /// </summary>
    private static async Task ClearAsync(QueuePipeline pipeline)
    {
        await using var scope = pipeline.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs
            .Where(j => j.Kind == ProcessingJobKinds.PipelineReleaseFollowUp)
            .ExecuteDeleteAsync();
    }

    [Fact]
    public async Task A_build_that_ends_with_a_release_hands_it_on_as_one_job_and_has_ended_whatever_that_job_does()
    {
        await using var pipeline = await PipelineAsync();
        await ClearAsync(pipeline);
        var runId = await pipeline.StartAsync(Commit);
        var releaseId = await ReleaseOfAsync(pipeline, runId);
        await pipeline.DrainAsync();

        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Succeeded);
        var job = (await HandedOnAsync(pipeline)).ShouldHaveSingleItem();
        job.Status.ShouldBe(ProcessingJobStatus.Queued);
        JsonSerializer.Deserialize<ReleaseFollowUpPayload>(job.Payload, JsonSerializerOptions.Web)!.ReleaseId.ShouldBe(releaseId);

        // The pipeline lane leaves it to the publish lane.
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeFalse();

        // Its handler, run as the publish lane would, does nothing yet and the build stays as it ended.
        await using (var scope = pipeline.Services.CreateAsyncScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs.SingleAsync(j => j.Id == job.Id);
            var handler = scope.ServiceProvider.GetServices<IProcessingJobHandler>()
                .Single(h => h.Kind == ProcessingJobKinds.PipelineReleaseFollowUp);
            await handler.ExecuteAsync(stored, CancellationToken.None);
        }

        (await pipeline.ReadAsync(runId)).Status.ShouldBe(PipelineStatus.Succeeded);
        await ClearAsync(pipeline);
    }

    [Fact]
    public async Task A_build_that_fails_or_records_no_release_hands_nothing_on()
    {
        await using var pipeline = await PipelineAsync();
        await ClearAsync(pipeline);

        var plain = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        (await pipeline.ReadAsync(plain)).Status.ShouldBe(PipelineStatus.Succeeded);
        (await HandedOnAsync(pipeline)).ShouldBeEmpty("a build without a release has nothing to hand on");

        // Another commit, so the failing step is run rather than taken from the build before.
        runner.Scripts["a"] = InMemoryScripts.Fail();
        var failing = await pipeline.StartAsync(OtherCommit);
        await ReleaseOfAsync(pipeline, failing);
        await pipeline.DrainAsync();
        (await pipeline.ReadAsync(failing)).Status.ShouldBe(PipelineStatus.Failed);
        (await HandedOnAsync(pipeline)).ShouldBeEmpty("a release is handed on only by a build that succeeded");
    }
}
