// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Events;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Events;

namespace SilexGis.Api.Tests;

/// <summary>
/// Where an event of a linked repository is written to the outbox: one <c>run.finished</c> for each
/// ended build of its own branch — succeeded, failed, stopped, a plan that failed — and one
/// <c>release.published</c> for each applied publication; none for a trial, a failed publication, a
/// link that names no address or names one nobody allowed, or an installation that never sends; and
/// each row written in, and rolled back with, the transaction of what it tells.
/// </summary>
/// <remarks>
/// Builds run through the real engine with the stand-in compiler; publications through the route and
/// the job, against stand-in writers. Nothing is sent: these are the outbox's rows only. Every
/// repository, cave, address and account is invented.
/// </remarks>
public sealed class PipelineEventWriterTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PublishingWorld world = null!;

    public async ValueTask InitializeAsync()
    {
        world = await PublishingWorld.CreateAsync(postgres.ConnectionString);
        await world.World.DbAsync(db => db.PipelineWebhookEndpoints.ExecuteDeleteAsync());
        await world.World.DbAsync(db => DataOutTestData.EndpointAsync(db, "club-site"));
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task An_applied_publication_writes_one_event_and_a_failed_one_none_though_its_follow_ups_ran()
    {
        await SaveSettingsAsync(world.World, world.LinkId, afterPublish: ["club-site"]);
        await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        await world.PublishAsync(1);

        var events = await EventsAsync(world.World, world.LinkId);
        var one = events.ShouldHaveSingleItem();
        one.Type.ShouldBe(PipelineEventTypes.ReleasePublished);
        one.RoutedAt.ShouldBeNull();
        var facts = JsonDocument.Parse(one.Facts).RootElement;
        var publication = await world.PublicationAsync(1);
        facts.GetProperty("publicationId").GetGuid().ShouldBe(publication.Id);
        facts.GetProperty("publicationNumber").GetInt32().ShouldBe(1);
        facts.GetProperty("kind").GetString().ShouldBe("publish");
        facts.GetProperty("mode").GetString().ShouldBe("manual");
        facts.GetProperty("releaseNumber").GetInt32().ShouldBe(1);
        facts.GetProperty("previousReleaseNumber").ValueKind.ShouldBe(JsonValueKind.Null);
        facts.GetProperty("targets").EnumerateArray().Select(t => t.GetString()).ShouldBe(["main"]);
        one.Facts.ShouldNotContain(world.CaveId.ToString());

        await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 2")));
        world.Fakes.OnTend = () => throw new InvalidOperationException("An invented failure after the writes.");
        var number = await world.AskAcceptedAsync(2);
        (await world.RunAsync(number)).End.ShouldBe(PublishRunEnd.Failed);
        (await world.PublicationAsync(number)).Status.ShouldBe(PipelinePublicationStatus.Failed);
        (await EventsAsync(world.World, world.LinkId)).Count.ShouldBe(1);

        // A rollback is a publication too.
        world.Fakes.OnTend = null;
        await world.PublishAsync(2);
        await world.PublishAsync(1, rollback: true);
        var kinds = (await EventsAsync(world.World, world.LinkId))
            .Select(e => JsonDocument.Parse(e.Facts).RootElement.GetProperty("kind").GetString()).ToList();
        kinds.ShouldBe(["publish", "publish", "rollback"]);
    }

    [Fact]
    public async Task Nothing_is_written_for_a_link_that_names_no_address_or_one_nobody_allowed()
    {
        await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        await world.PublishAsync(1);
        (await EventsAsync(world.World, world.LinkId)).ShouldBeEmpty();

        // Named for the other kind of event only.
        await world.UpdateLinkAsync(p => p.EventEndpoints = new LinkEventWiring(["club-site"], [], ["club-site"], ["club-site"]).ToJson());
        await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 2")));
        await world.PublishAsync(2);
        (await EventsAsync(world.World, world.LinkId)).ShouldBeEmpty();

        // Named, and not allowed: what a repository's file asks for alone.
        await world.UpdateLinkAsync(p => p.EventEndpoints = new LinkEventWiring([], ["club-site"], [], []).ToJson());
        await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 3")));
        await world.PublishAsync(3);
        (await EventsAsync(world.World, world.LinkId)).ShouldBeEmpty();

        // Allowed, and not named any more: allowing is not naming.
        await world.UpdateLinkAsync(p => p.EventEndpoints = new LinkEventWiring([], [], ["club-site"], ["club-site"]).ToJson());
        await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 4")));
        await world.PublishAsync(4);
        (await EventsAsync(world.World, world.LinkId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Nothing_is_written_while_delivery_is_switched_off()
    {
        await using var off = await PublishingWorld.CreateAsync(
            postgres.ConnectionString,
            services => services.PostConfigure<PipelineOptions>(o => o.WebhookPollSeconds = 0));
        await SaveSettingsAsync(off.World, off.LinkId, afterBuild: ["club-site"], afterPublish: ["club-site"]);
        (await off.LinkRowAsync()).EventEndpoints.ShouldNotBeNull();

        await off.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        await off.PublishAsync(1);
        var run = await off.World.BuildAsync(off.LinkId);
        (await off.World.RunBuildAsync(run)).ShouldNotBeNull();
        (await EventsAsync(off.World, off.LinkId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Every_ended_build_of_the_branch_writes_one_run_finished()
    {
        var caveId = await world.World.CreateCaveAsync();
        var repository = world.World.Repository();
        var linkId = (await world.World.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        await SaveSettingsAsync(world.World, linkId, afterBuild: ["club-site"]);

        // Succeeded, with the release it recorded.
        var succeeded = await world.World.BuildAsync(linkId);
        var releaseId = await world.World.RunBuildAsync(succeeded);
        releaseId.ShouldNotBeNull();

        // Stopped before a step started.
        var stopped = await world.World.BuildAsync(linkId);
        (await world.World["owner"].Client.PostAsync($"/api/v1/pipeline-runs/{stopped}/cancel", null))
            .StatusCode.ShouldBe(HttpStatusCode.Accepted);

        // A plan that failed: the repository's own file is one the planner refuses, so the link's
        // wiring stays what its settings said. (A file it accepted would be the newest definition,
        // and one that names nobody tells nobody.)
        repository.Commit((PipelineDefinition.FileName, "version: 1\nkind: therion-project\ninputs:\n  thconfig: thconfig\nsurprise: true\n"));
        var refused = await world.World.BuildAsync(linkId);
        await world.World.RunBuildAsync(refused);

        var runs = await world.World.DbAsync(db => db.PipelineRuns.AsNoTracking().Where(r => r.PipelineProjectId == linkId).ToListAsync());
        runs.Single(r => r.Id == succeeded).Status.ShouldBe(PipelineStatus.Succeeded);
        runs.Single(r => r.Id == stopped).Status.ShouldBe(PipelineStatus.Cancelled);
        var failedRun = runs.Single(r => r.Id == refused);
        failedRun.Status.ShouldBe(PipelineStatus.Failed);

        var events = await EventsAsync(world.World, linkId);
        events.ShouldAllBe(e => e.Type == PipelineEventTypes.RunFinished);
        var byRun = events.Select(e => JsonDocument.Parse(e.Facts).RootElement)
            .ToDictionary(f => f.GetProperty("runId").GetGuid());
        byRun.Count.ShouldBe(3);
        events.Count.ShouldBe(3);
        byRun[succeeded].GetProperty("status").GetString().ShouldBe("succeeded");
        byRun[succeeded].GetProperty("trigger").GetString().ShouldBe("manual");
        byRun[succeeded].GetProperty("sourceRef").GetString().ShouldBe(GitRemote.RefOf("main"));
        byRun[succeeded].GetProperty("releaseNumber").GetInt32().ShouldBe(1);
        byRun[succeeded].GetProperty("releaseUnchanged").GetBoolean().ShouldBeFalse();
        byRun[stopped].GetProperty("status").GetString().ShouldBe("cancelled");
        byRun[refused].GetProperty("status").GetString().ShouldBe("failed");
        byRun[refused].GetProperty("errorCode").GetString().ShouldBe(failedRun.ErrorCode);

        // The message never keeps the run's sentence: it can quote a log.
        events.ShouldAllBe(e => !e.Facts.Contains("errorMessage", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_trial_or_a_build_of_another_ref_writes_nothing()
    {
        var project = await world.LinkRowAsync();
        project.EventEndpoints = new LinkEventWiring(["club-site"], [], ["club-site"], ["club-site"]).ToJson();
        await world.World.DbAsync(async db =>
        {
            foreach (var run in new[]
            {
                Ended(project, trialScale: 500),
                Ended(project, reference: GitRemote.RefOf("draft-branch")),
                Ended(project, reference: project.Branch),
                Ended(project, status: PipelineStatus.Running),
            })
            {
                await PipelineEventWriter.RunFinishedAsync(db, project, run, deliveryOn: true, CancellationToken.None);
            }

            db.ChangeTracker.Entries<PipelineEvent>().ShouldBeEmpty();

            // The same link and the same build of its branch, ended: one row — so the three above
            // were refused for what they are, not for the wiring.
            await PipelineEventWriter.RunFinishedAsync(db, project, Ended(project), deliveryOn: true, CancellationToken.None);
            db.ChangeTracker.Entries<PipelineEvent>().Count().ShouldBe(1);
        });
    }

    [Fact]
    public async Task An_ended_build_writes_nothing_for_a_link_that_names_no_address_or_one_nobody_allowed()
    {
        var project = await world.LinkRowAsync();
        await world.World.DbAsync(async db =>
        {
            foreach (var wiring in new[]
            {
                null,
                LinkEventWiring.None.ToJson(),
                new LinkEventWiring([], ["club-site"], ["club-site"], ["club-site"]).ToJson(),
                new LinkEventWiring(["club-site"], [], [], []).ToJson(),
                new LinkEventWiring([], [], ["club-site"], ["club-site"]).ToJson(),
            })
            {
                project.EventEndpoints = wiring;
                await PipelineEventWriter.RunFinishedAsync(db, project, Ended(project), deliveryOn: true, CancellationToken.None);
            }

            db.ChangeTracker.Entries<PipelineEvent>().ShouldBeEmpty();

            // Named after a build and allowed: one row, so the five above were refused for their wiring.
            project.EventEndpoints = new LinkEventWiring(["club-site"], [], ["club-site"], ["club-site"]).ToJson();
            await PipelineEventWriter.RunFinishedAsync(db, project, Ended(project), deliveryOn: true, CancellationToken.None);
            db.ChangeTracker.Entries<PipelineEvent>().Count().ShouldBe(1);
        });
    }

    [Fact]
    public async Task The_rows_are_written_in_the_callers_transaction_and_go_with_it()
    {
        await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        await world.PublishAsync(1);
        var publication = await world.PublicationAsync(1);
        var project = await world.LinkRowAsync();
        project.EventEndpoints = new LinkEventWiring(["club-site"], ["club-site"], ["club-site"], ["club-site"]).ToJson();

        await world.World.DbAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await PipelineEventWriter.RunFinishedAsync(db, project, Ended(project), deliveryOn: true, CancellationToken.None);
            await PipelineEventWriter.ReleasePublishedAsync(db, project, publication, deliveryOn: true, CancellationToken.None);
            await db.SaveChangesAsync();
            (await db.PipelineEvents.CountAsync(e => e.PipelineProjectId == project.Id)).ShouldBe(2);
            await transaction.RollbackAsync();
        });

        (await EventsAsync(world.World, world.LinkId)).ShouldBeEmpty();
    }

    private static PipelineRun Ended(
        PipelineProject project, int? trialScale = null, string? reference = null, PipelineStatus status = PipelineStatus.Succeeded) => new()
        {
            PipelineProjectId = project.Id,
            Ref = reference ?? GitRemote.RefOf(project.Branch),
            Status = status,
            TrialScale = trialScale,
            FinishedAt = DateTimeOffset.UtcNow,
        };

    private static Task<List<PipelineEvent>> EventsAsync(PipelineRightsWorld world, Guid linkId) =>
        world.DbAsync(db => db.PipelineEvents.AsNoTracking().Where(e => e.PipelineProjectId == linkId).OrderBy(e => e.Id).ToListAsync());

    /// <summary>Saves the link's settings through its route as its owner, naming the addresses given.</summary>
    internal static async Task SaveSettingsAsync(
        PipelineRightsWorld world, Guid linkId, string[]? afterBuild = null, string[]? afterPublish = null, string by = "owner")
    {
        var url = await world.DbAsync(db => db.PipelineProjects.AsNoTracking().Where(p => p.Id == linkId).Select(p => p.RepositoryUrl).SingleAsync());
        var response = await world[by].Client.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{linkId}", PipelineRightsWorld.LinkBody(url, definition: Settings(afterBuild, afterPublish)));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    /// <summary>The default settings, with the two lists of addresses when given.</summary>
    internal static JsonObject Settings(string[]? afterBuild = null, string[]? afterPublish = null)
    {
        var document = DefaultSettings.Document();
        if (afterBuild is not null)
        {
            document[PipelineFileRules.AfterBuildKey] = Steps(afterBuild);
        }

        if (afterPublish is not null)
        {
            document[PipelineFileRules.AfterPublishKey] = Steps(afterPublish);
        }

        return document;
    }

    private static JsonArray Steps(IEnumerable<string> keys) =>
        [.. keys.Select(k => (JsonNode)new JsonObject { ["uses"] = "webhook", ["with"] = new JsonObject { ["endpoint"] = k } })];
}
