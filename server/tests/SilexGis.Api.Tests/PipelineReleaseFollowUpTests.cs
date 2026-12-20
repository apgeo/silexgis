// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// The follow-up of a release runs as its own job, after the build that recorded it has ended: a
/// build ends although nothing can be published yet, a release handed on again does nothing once it
/// is Live, a release that waited behind a publication is tried when that publication ends, and the
/// people who may publish are told once per release that one waits.
/// </summary>
/// <remarks>
/// The builds are the queue's own over invented steps; the releases are written into the tables as
/// the build that records one would. Every account, cave and file is invented.
/// </remarks>
public sealed class PipelineReleaseFollowUpTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";

    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-followup-{Guid.NewGuid():N}");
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

    private static async Task<T> DbAsync<T>(QueuePipeline pipeline, Func<SilexGisDbContext, Task<T>> read)
    {
        await using var scope = pipeline.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    /// <summary>The run told it recorded <paramref name="releaseId"/> before it ends, as a record step that made or reused it would.</summary>
    private static Task RecordedAsync(QueuePipeline pipeline, Guid runId, Guid releaseId) =>
        DbAsync(pipeline, db => db.PipelineRuns.Where(r => r.Id == runId).ExecuteUpdateAsync(s => s.SetProperty(r => r.ReleaseId, releaseId)));

    private static Task<List<ProcessingJob>> QueuedAsync(QueuePipeline pipeline, Guid releaseId) =>
        DbAsync(pipeline, async db => (await db.ProcessingJobs.AsNoTracking()
                .Where(j => j.Kind == ProcessingJobKinds.PipelineReleaseFollowUp && j.Status == ProcessingJobStatus.Queued)
                .ToListAsync())
            .Where(j => JsonSerializer.Deserialize<ReleaseFollowUpPayload>(j.Payload, JsonSerializerOptions.Web)!.ReleaseId == releaseId)
            .ToList());

    /// <summary>Runs a queued follow-up job's handler as the publish lane would, and answers what it decided.</summary>
    private static async Task<ReleaseFollowUpOutcome> RunFollowUpAsync(IServiceProvider services, Guid releaseId)
    {
        await using var scope = services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetServices<IProcessingJobHandler>().OfType<ReleaseFollowUpHandler>().Single();
        return await handler.FollowUpAsync(releaseId, CancellationToken.None);
    }

    /// <summary>The follow-up jobs a test leaves are removed: no lane of these hosts takes them, and the next test counts them.</summary>
    private static Task ClearAsync(QueuePipeline pipeline) =>
        DbAsync(pipeline, db => db.ProcessingJobs.Where(j => j.Kind == ProcessingJobKinds.PipelineReleaseFollowUp).ExecuteDeleteAsync());

    [Fact]
    public async Task A_build_ends_although_its_release_cannot_be_published_because_a_publication_of_the_link_applies()
    {
        await using var pipeline = await PipelineAsync();
        await ClearAsync(pipeline);

        // The link publishes automatically after an approval, and a publication of an earlier release applies.
        var earlier = await DbAsync(pipeline, db => PublishingTestData.ReleaseAsync(
            db, pipeline.Services.GetRequiredService<PipelineArtefactStore>(), pipeline.ProjectId,
            [new MadeUpOutput("main", "atlas", "document", [1])], [pipeline.CaveId]));
        await DbAsync(pipeline, db => PublishingTestData.PublicationAsync(db, earlier, pipeline.OwnerId, status: PipelinePublicationStatus.Applying));
        await DbAsync(pipeline, db => db.PipelineProjects.Where(p => p.Id == pipeline.ProjectId).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.PublishMode, PipelinePublishMode.AfterApproval)
            .SetProperty(p => p.AutoPublishBy, pipeline.OwnerId)
            .SetProperty(p => p.AutoPublishSince, DateTimeOffset.UtcNow)
            .SetProperty(p => p.LastSeenCommit, Commit)));

        var runId = await pipeline.StartAsync(Commit);
        var release = await DbAsync(pipeline, db => PublishingTestData.ReleaseAsync(
            db, pipeline.Services.GetRequiredService<PipelineArtefactStore>(), pipeline.ProjectId,
            [new MadeUpOutput("main", "atlas", "document", [2])], [pipeline.CaveId]));
        await DbAsync(pipeline, db => db.PipelineReleases.Where(r => r.Id == release.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Origin, PipelineReleaseOrigin.Approved)));
        await RecordedAsync(pipeline, runId, release.Id);
        await pipeline.DrainAsync();

        // The build has ended; what becomes of its release is decided by the job it left, not inside its end.
        (await pipeline.ReadAsync(runId)).Status.ShouldBe(PipelineStatus.Succeeded);
        (await QueuedAsync(pipeline, release.Id)).Count.ShouldBe(1);
        (await DbAsync(pipeline, db => db.PipelinePublications.CountAsync(p => p.PipelineProjectId == pipeline.ProjectId))).ShouldBe(1);

        // The job, run, meets the publication that applies and waits behind it; the build is untouched.
        (await RunFollowUpAsync(pipeline.Services, release.Id)).ShouldBe(ReleaseFollowUpOutcome.WaitsBehindPublication);
        (await DbAsync(pipeline, db => db.PipelinePublications.CountAsync(p => p.PipelineProjectId == pipeline.ProjectId))).ShouldBe(1);
        (await pipeline.ReadAsync(runId)).Status.ShouldBe(PipelineStatus.Succeeded);
        await ClearAsync(pipeline);
    }

    [Fact]
    public async Task A_release_handed_on_again_by_a_reused_record_step_queues_its_job_and_the_job_does_nothing_once_it_is_live()
    {
        await using var pipeline = await PipelineAsync();
        await ClearAsync(pipeline);
        var release = await DbAsync(pipeline, db => PublishingTestData.ReleaseAsync(
            db, pipeline.Services.GetRequiredService<PipelineArtefactStore>(), pipeline.ProjectId,
            [new MadeUpOutput("main", "atlas", "document", [3])], [pipeline.CaveId]));
        await DbAsync(pipeline, db => PublishingTestData.PublicationAsync(db, release, pipeline.OwnerId));
        await DbAsync(pipeline, db => db.PipelineProjects.Where(p => p.Id == pipeline.ProjectId).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.PublishMode, PipelinePublishMode.AfterApproval)
            .SetProperty(p => p.AutoPublishBy, pipeline.OwnerId)
            .SetProperty(p => p.AutoPublishSince, DateTimeOffset.UtcNow)
            .SetProperty(p => p.LastSeenCommit, Commit)));

        // A build of the same commit whose record step reuses the release the build before recorded.
        var runId = await pipeline.StartAsync(Commit);
        await RecordedAsync(pipeline, runId, release.Id);
        await pipeline.DrainAsync();

        (await pipeline.ReadAsync(runId)).Status.ShouldBe(PipelineStatus.Succeeded);
        (await QueuedAsync(pipeline, release.Id)).Count.ShouldBe(1);
        (await RunFollowUpAsync(pipeline.Services, release.Id)).ShouldBe(ReleaseFollowUpOutcome.NothingNewer);
        (await DbAsync(pipeline, db => db.PipelinePublications.CountAsync(p => p.PipelineProjectId == pipeline.ProjectId))).ShouldBe(1);
        (await DbAsync(pipeline, db => db.Notifications.CountAsync(n => n.TemplateKey == MessageTemplateCatalog.NotifyPipelineReleaseWaiting
            && n.TargetId == pipeline.CaveId))).ShouldBe(0);
        await ClearAsync(pipeline);
    }

    [Fact]
    public async Task A_release_that_waited_behind_a_publication_is_tried_when_that_publication_ends_with_no_new_commit()
    {
        await using var world = await PublishingWorld.CreateAsync(
            postgres.ConnectionString,
            services => services.PostConfigure<PipelineOptions>(o => o.PublishEveryBuildOffered = true));
        await world.UpdateLinkAsync(p => p.LastSeenCommit = Commit);
        await world.SetModeOkAsync("everyBuild");

        // A publication by hand applies when the next release's follow-up runs.
        await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("a1")));
        var byHand = await world.AskAcceptedAsync(1);
        var waiting = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("a2")));
        (await world.FollowUpAsync(waiting)).ShouldBe(ReleaseFollowUpOutcome.WaitsBehindPublication);
        (await world.QueuedFollowUpsAsync(waiting)).ShouldBeEmpty();

        // Its end hands the waiting release on, once, and that job publishes it.
        var (end, failure) = await world.RunAsync(byHand);
        end.ShouldBe(PublishRunEnd.Succeeded, failure?.ToString());
        (await world.QueuedFollowUpsAsync(waiting)).Count.ShouldBe(1);
        (await world.FollowUpAsync(waiting)).ShouldBe(ReleaseFollowUpOutcome.Published);
        var automatic = (await world.AutomaticPublicationsAsync()).ShouldHaveSingleItem();
        (await world.RunAsync(automatic.Number)).End.ShouldBe(PublishRunEnd.Succeeded);
        (await world.LiveAsync()).ShouldBe(new Dictionary<string, int> { ["main"] = 2 });

        // A publication that fails hands the waiting release on as well.
        var third = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("a3")));
        var failing = await world.AskAcceptedAsync(third.Number);
        var fourth = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("a4")));
        (await world.FollowUpAsync(fourth)).ShouldBe(ReleaseFollowUpOutcome.WaitsBehindPublication);
        world.Fakes.FailWrite = _ => new InvalidOperationException("an invented failure");
        (await world.RunAsync(failing)).End.ShouldNotBe(PublishRunEnd.Succeeded);
        world.Fakes.FailWrite = null;
        (await world.PublicationAsync(failing)).Status.ShouldBe(PipelinePublicationStatus.Failed);
        (await world.QueuedFollowUpsAsync(fourth)).Count.ShouldBe(1);
        (await world.FollowUpAsync(fourth)).ShouldBe(ReleaseFollowUpOutcome.Published);
    }

    [Fact]
    public async Task Ready_to_publish_is_sent_once_per_release_however_often_its_follow_up_runs()
    {
        await using var world = await PublishingWorld.CreateAsync(postgres.ConnectionString);
        await world.UpdateLinkAsync(p => p.LastSeenCommit = Commit);
        await world.SetModeOkAsync("afterApproval");

        var first = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("a1")));
        (await world.FollowUpAsync(first)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        (await world.FollowUpAsync(first)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        (await world.ToldAsync(MessageTemplateCatalog.NotifyPipelineReleaseWaiting)).ShouldBe([world.PublisherId]);

        var second = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("a2")));
        (await world.FollowUpAsync(second)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        (await world.ToldAsync(MessageTemplateCatalog.NotifyPipelineReleaseWaiting)).ShouldBe([world.PublisherId, world.PublisherId]);
        (await world.NoticesAsync(MessageTemplateCatalog.NotifyPipelineReleaseWaiting))
            .Select(n => JsonSerializer.Deserialize<Dictionary<string, string>>(n.Placeholders)!["releaseNumber"])
            .ShouldBe(["1", "2"]);
    }
}
