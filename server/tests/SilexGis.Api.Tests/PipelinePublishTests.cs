// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// Publishing a release: the request and what it refuses, in order; the job that applies it in one
/// transaction — Live moved for the targets it covers, the stage in the cave's history under the
/// publisher's name, the result and its rows — and everything a failure leaves exactly as it was,
/// in the database and in the file store.
/// </summary>
/// <remarks>
/// Run against stand-in writers that keep the cave's things in memory; the survey versions and the
/// cave record are rows of the publication's transaction. Every account, cave and file is invented.
/// </remarks>
public sealed class PipelinePublishTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PublishingWorld world = null!;

    public async ValueTask InitializeAsync() => world = await PublishingWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task A_publication_is_answered_at_once_then_applied_by_its_job_and_moves_live()
    {
        await world.ReleaseAsync(
            new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 1")),
            new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")),
            new MadeUpOutput("main", "log", "none", PublishingWorld.Bytes("log 1")));

        var asked = await world.AskAsync(1);
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
        var answer = await asked.Content.ReadFromJsonAsync<JsonElement>();
        answer.GetProperty("status").GetString().ShouldBe("applying");
        answer.GetProperty("queued").GetBoolean().ShouldBeTrue();
        answer.GetProperty("releaseNumber").GetInt32().ShouldBe(1);
        answer.GetProperty("targets").EnumerateArray().Select(t => t.GetString()).ShouldBe(["main"]);
        (await world.LiveAsync()).ShouldBeEmpty();

        // The link's own answer says a publication of release 1 is queued, and offers nothing as waiting meanwhile.
        var link = await LinkAnswerAsync();
        var applying = link.GetProperty("applying");
        applying.GetProperty("number").GetInt32().ShouldBe(1);
        applying.GetProperty("releaseNumber").GetInt32().ShouldBe(1);
        applying.GetProperty("queued").GetBoolean().ShouldBeTrue();
        link.GetProperty("newestRelease").GetProperty("waiting").GetBoolean().ShouldBeFalse();

        var (end, failure) = await world.RunAsync(1);
        end.ShouldBe(PublishRunEnd.Succeeded, failure?.ToString());
        (await LinkAnswerAsync()).GetProperty("applying").ValueKind.ShouldBe(JsonValueKind.Null);

        var publication = await world.DetailAsync(1);
        publication.GetProperty("status").GetString().ShouldBe("applied");
        publication.GetProperty("queued").GetBoolean().ShouldBeFalse();
        PublishingWorld.Actions(publication).ShouldBe(
        [
            ("main", "plan", "create", null),
            ("main", "atlas", "create", null),
            ("main", "log", "download", null),
        ]);
        (await world.LiveAsync()).ShouldBe(new Dictionary<string, int> { ["main"] = 1 });

        // The slots name what was made and the release's file; the file store holds what they took.
        var slots = await world.SlotsAsync();
        slots.Count.ShouldBe(2);
        var release = await world.World.DbAsync(db => db.PipelineReleases.AsNoTracking().SingleAsync(r => r.PipelineProjectId == world.LinkId));
        var outputs = await world.World.DbAsync(db => db.PipelineReleaseOutputs.AsNoTracking().Where(o => o.PipelineReleaseId == release.Id).ToListAsync());
        foreach (var slot in slots)
        {
            slot.LastReleaseId.ShouldBe(release.Id);
            slot.LastSha256.ShouldBe(outputs.Single(o => o.OutputId == slot.OutputId).Sha256);
            world.Fakes.Things.ShouldContainKey((slot.SurveyModelId ?? slot.DocumentId)!.Value);
        }

        world.StoredFiles.Count.ShouldBe(2);
        (await world.PublicationAsync(1)).Staged.ShouldBe("[]");

        // The output rows and the result say the same, output by output.
        var rows = await world.World.DbAsync(db => db.PipelinePublicationOutputs.AsNoTracking()
            .Where(o => o.PipelinePublicationId == db.PipelinePublications.Single(p => p.PipelineProjectId == world.LinkId).Id)
            .ToListAsync());
        rows.Select(r => (r.OutputId, PublicationResult.OutcomeName(r.Outcome))).OrderBy(r => r.OutputId)
            .ShouldBe([("atlas", "created"), ("log", "download"), ("plan", "created")]);

        // The stage moved, and the cave's history says so in the publisher's name.
        var stage = await world.World.DbAsync(db => db.PipelineStages.AsNoTracking().SingleAsync(s => s.PipelineProjectId == world.LinkId));
        stage.PipelineReleaseId.ShouldBe(release.Id);
        stage.CaveFeatureId.ShouldBe(world.CaveId);
        var history = await world.World.DbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == nameof(PipelineStage) && a.RootEntityId == world.CaveId.ToString())
            .ToListAsync());
        history.ShouldNotBeEmpty();
        history.ShouldAllBe(a => a.UserId == world.PublisherId);
    }

    [Fact]
    public async Task A_published_release_of_sources_alone_is_the_links_live_and_waits_no_more()
    {
        // All an installation without a compiler records: the commit's archive, no target, no output.
        var release = await world.ReleaseAsync();
        await world.World.DbAsync(db => db.PipelineReleases.Where(r => r.Id == release.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.ArchiveOnly, true)));
        var before = await LinkAnswerAsync();
        before.GetProperty("live").ValueKind.ShouldBe(JsonValueKind.Null);
        before.GetProperty("newestRelease").GetProperty("waiting").GetBoolean().ShouldBeTrue();

        var asked = await world.AskAsync(1);
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
        var (end, failure) = await world.RunAsync(1);
        end.ShouldBe(PublishRunEnd.Succeeded, failure?.ToString());

        var after = await LinkAnswerAsync();
        var live = after.GetProperty("live");
        live.GetProperty("releaseNumber").GetInt32().ShouldBe(1);
        live.GetProperty("publicationNumber").GetInt32().ShouldBe(1);
        after.GetProperty("newestRelease").GetProperty("waiting").GetBoolean().ShouldBeFalse();

        // A newer release of sources alone waits again until it is published.
        var newer = await world.ReleaseAsync();
        await world.World.DbAsync(db => db.PipelineReleases.Where(r => r.Id == newer.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.ArchiveOnly, true)));
        var behind = await LinkAnswerAsync();
        behind.GetProperty("newestRelease").GetProperty("waiting").GetBoolean().ShouldBeTrue();
        behind.GetProperty("live").GetProperty("releaseNumber").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task The_request_answers_its_refusals_in_order()
    {
        await world.ReleaseAsync(new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 1"), Path: "plan.lox", Current: true));

        (await PipelineRightsWorld.CodeAsync(await world.AskAsync(1, acknowledge: ["everything"])))
            .ShouldBe(PublishCodes.AcknowledgeUnknown);

        var missing = await world.AskAsync(99, targets: ["nope"]);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PipelineRightsWorld.CodeAsync(missing)).ShouldBe(PublishCodes.ReleaseNotFound);

        var unknown = await world.AskAsync(1, targets: ["nope"]);
        unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await PipelineRightsWorld.CodeAsync(unknown)).ShouldBe(PublishCodes.TargetUnknown);

        var unagreed = await world.AskAsync(1);
        unagreed.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await unagreed.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe(PublishCodes.AcknowledgementRequired);
        problem.GetProperty("powers").EnumerateArray().Select(p => p.GetString()).ShouldBe([PublishPowers.CurrentModel]);

        (await world.AskAsync(1, acknowledge: [PublishPowers.CurrentModel])).StatusCode.ShouldBe(HttpStatusCode.Accepted);

        // While it applies, nothing else of the link is published.
        var second = await world.AskAsync(1, acknowledge: [PublishPowers.CurrentModel]);
        second.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(second)).ShouldBe(PublishCodes.InProgress);
        (await world.World.DbAsync(db => db.PipelinePublications.CountAsync(p => p.PipelineProjectId == world.LinkId))).ShouldBe(1);

        // Nor is the link unlinked under it.
        var unlink = await world.World["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{world.LinkId}");
        unlink.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(unlink)).ShouldBe(PublishCodes.InProgress);
    }

    [Fact]
    public async Task A_power_is_agreed_to_by_each_publication_that_needs_it()
    {
        var release = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        await AskForLengthAsync(release, 1234.5);

        var refused = await world.AskAsync(1);
        (await PipelineRightsWorld.CodeAsync(refused)).ShouldBe(PublishCodes.AcknowledgementRequired);
        await world.PublishAsync(1, acknowledge: [PublishPowers.CaveRecord]);
        (await world.World.DbAsync(db => db.Caves.AsNoTracking().Where(c => c.Id == world.CaveId).Select(c => c.SurveyedLength).SingleAsync()))
            .ShouldBe(1234.5m);

        // The next release measures another length: agreeing once did not agree for good.
        var next = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 2")));
        await AskForLengthAsync(next, 1300);
        (await PipelineRightsWorld.CodeAsync(await world.AskAsync(2))).ShouldBe(PublishCodes.AcknowledgementRequired);
    }

    [Fact]
    public async Task A_figure_this_link_wrote_is_still_known_as_its_own_after_many_publications_that_wrote_none()
    {
        var release = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        await AskForLengthAsync(release, 1234.5);
        await world.PublishAsync(1, acknowledge: [PublishPowers.CaveRecord]);

        // More publications over the cave than any window would read, none of which wrote a figure.
        await world.World.DbAsync(async db =>
        {
            var tracked = await db.PipelineReleases.AsNoTracking().SingleAsync(r => r.Id == release.Id);
            for (var i = 0; i < 25; i++)
            {
                await PublishingTestData.PublicationAsync(db, tracked, world.PublisherId, outcome: PipelinePublishOutcome.Unchanged);
            }
        });

        var next = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 2")));
        await AskForLengthAsync(next, 1300);
        var published = await world.PublishAsync(2, acknowledge: [PublishPowers.CaveRecord]);

        published.GetProperty("caveRecord").EnumerateArray().Single().GetProperty("lastWrittenBy").GetString().ShouldBe("this");
    }

    [Fact]
    public async Task A_failure_inside_the_apply_leaves_live_the_slots_and_the_file_store_as_they_were()
    {
        await world.ReleaseAsync(
            new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 1")),
            new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        await world.PublishAsync(1);
        var slotsBefore = await world.SlotsAsync();
        var filesBefore = world.StoredFiles;
        var surveysBefore = await world.World.DbAsync(db => db.CaveSurveys.CountAsync(s => s.CaveFeatureId == world.CaveId));

        await world.ReleaseAsync(
            new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 2")),
            new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 2")));
        var writesBefore = world.Fakes.WriteCalls;
        world.Fakes.FailWrite = n => n == writesBefore + 2 ? new InvalidOperationException("An invented writer failure.") : null;

        var number = await world.AskAcceptedAsync(2);
        var (end, _) = await world.RunAsync(number);

        end.ShouldBe(PublishRunEnd.Failed);
        world.Fakes.WriteCalls.ShouldBe(writesBefore + 2);
        var failed = await world.PublicationAsync(number);
        failed.Status.ShouldBe(PipelinePublicationStatus.Failed);
        failed.ErrorCode.ShouldBe(PublishCodes.Abandoned);
        failed.Staged.ShouldBe("[]");
        (await world.LiveAsync()).ShouldBe(new Dictionary<string, int> { ["main"] = 1 });
        var stage = await world.World.DbAsync(db => db.PipelineStages.AsNoTracking().SingleAsync(s => s.PipelineProjectId == world.LinkId));
        stage.PipelinePublicationId.ShouldNotBe(failed.Id);
        (await world.SlotsAsync()).Select(s => (s.Id, s.LastSha256, s.LastReleaseId))
            .ShouldBe(slotsBefore.Select(s => (s.Id, s.LastSha256, s.LastReleaseId)));
        (await world.World.DbAsync(db => db.CaveSurveys.CountAsync(s => s.CaveFeatureId == world.CaveId))).ShouldBe(surveysBefore);
        (await world.World.DbAsync(db => db.PipelinePublicationOutputs.CountAsync(o => o.PipelinePublicationId == failed.Id))).ShouldBe(0);
        world.StoredFiles.ShouldBe(filesBefore);
    }

    [Fact]
    public async Task A_failure_after_the_figures_were_written_leaves_the_caves_figures_as_they_were()
    {
        var release = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        await AskForLengthAsync(release, 1234.5);
        await world.PublishAsync(1, acknowledge: [PublishPowers.CaveRecord]);

        var next = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 2")));
        await AskForLengthAsync(next, 1300);
        world.Fakes.OnTend = () => throw new InvalidOperationException("An invented failure after the writes.");

        var number = await world.AskAcceptedAsync(2, acknowledge: [PublishPowers.CaveRecord]);
        var (end, _) = await world.RunAsync(number);

        // The queue records the failure on the context the apply ran on; nothing the apply changed
        // on it may be written with that record.
        end.ShouldBe(PublishRunEnd.Failed);
        var failed = await world.PublicationAsync(number);
        failed.Status.ShouldBe(PipelinePublicationStatus.Failed);
        failed.ErrorCode.ShouldBe(PublishCodes.Abandoned);
        failed.Staged.ShouldBe("[]");
        (await world.World.DbAsync(db => db.Caves.AsNoTracking().Where(c => c.Id == world.CaveId).Select(c => c.SurveyedLength).SingleAsync()))
            .ShouldBe(1234.5m);
        (await world.LiveAsync()).ShouldBe(new Dictionary<string, int> { ["main"] = 1 });
    }

    [Fact]
    public async Task A_writers_typed_refusal_withholds_that_output_and_the_rest_is_applied()
    {
        await world.ReleaseAsync(
            new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 1")),
            new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        world.Fakes.Refuse["atlas"] = PublishCodes.EntityBusy;

        var publication = await world.PublishAsync(1);

        publication.GetProperty("status").GetString().ShouldBe("applied");
        PublishingWorld.Actions(publication).ShouldBe([("main", "plan", "create", null), ("main", "atlas", "withheld", PublishCodes.EntityBusy)]);
        (await world.SlotsAsync()).Select(s => s.OutputId).ShouldBe(["plan"]);
        world.StoredFiles.Count.ShouldBe(1);
        (await world.PublicationAsync(1)).Staged.ShouldBe("[]");
    }

    [Fact]
    public async Task A_cave_every_write_to_which_is_refused_keeps_no_survey_version_of_the_publication()
    {
        await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        world.Fakes.Refuse["atlas"] = PublishCodes.EntityBusy;
        var versionsBefore = await world.World.DbAsync(db => db.SurveyUploads.CountAsync(u => u.CaveFeatureId == world.CaveId));
        var surveysBefore = await world.World.DbAsync(db => db.CaveSurveys.CountAsync(s => s.CaveFeatureId == world.CaveId));

        var publication = await world.PublishAsync(1);

        // The version was made for the write, which needed it, and taken back when the write was refused.
        publication.GetProperty("status").GetString().ShouldBe("applied");
        PublishingWorld.Actions(publication).ShouldBe([("main", "atlas", "withheld", PublishCodes.EntityBusy)]);
        (world.Fakes.VersionsMade, world.Fakes.VersionsWithdrawn).ShouldBe((1, 1));
        (await world.World.DbAsync(db => db.SurveyUploads.CountAsync(u => u.CaveFeatureId == world.CaveId))).ShouldBe(versionsBefore);
        (await world.World.DbAsync(db => db.CaveSurveys.CountAsync(s => s.CaveFeatureId == world.CaveId))).ShouldBe(surveysBefore);
    }

    [Fact]
    public async Task Publishing_one_target_of_two_leaves_the_others_live_where_it_was()
    {
        await world.ReleaseAsync(
            new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("main plan 1")),
            new MadeUpOutput("upper", "plan", "model", PublishingWorld.Bytes("upper plan 1")));
        await world.PublishAsync(1);
        await world.ReleaseAsync(
            new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("main plan 2")),
            new MadeUpOutput("upper", "plan", "model", PublishingWorld.Bytes("upper plan 2")));

        var publication = await world.PublishAsync(2, targets: ["main"]);

        publication.GetProperty("targets").EnumerateArray().Select(t => t.GetString()).ShouldBe(["main"]);
        PublishingWorld.Actions(publication).ShouldBe([("main", "plan", "update", null)]);
        (await world.LiveAsync()).ShouldBe(new Dictionary<string, int> { ["main"] = 2, ["upper"] = 1 });
    }

    [Fact]
    public async Task A_publication_that_changes_nothing_makes_no_survey_version_and_keeps_its_number()
    {
        await world.ReleaseAsync(new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 1")));
        await world.PublishAsync(1);
        var versions = world.Fakes.VersionsMade;
        var jobs = await world.World.DbAsync(db => db.ProcessingJobs.CountAsync());

        var again = await world.PublishAsync(1);

        again.GetProperty("number").GetInt32().ShouldBe(2);
        PublishingWorld.Actions(again).ShouldBe([("main", "plan", "unchanged", null)]);
        world.Fakes.VersionsMade.ShouldBe(versions);
        // The request's own job is the only one added: nothing else was queued by applying it.
        (await world.World.DbAsync(db => db.ProcessingJobs.CountAsync())).ShouldBe(jobs + 1);
    }

    [Fact]
    public async Task An_abandoned_job_fails_its_publication_and_deletes_what_it_staged()
    {
        await world.ReleaseAsync(new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 1")));
        world.Fakes.OnVersion = () => throw new TimeoutException("An invented passing failure.");
        var number = await world.AskAcceptedAsync(1);
        (await world.RunAsync(number)).End.ShouldBe(PublishRunEnd.PutBack);
        world.StoredFiles.Count.ShouldBe(1);
        (await world.PublicationAsync(number)).Staged.ShouldNotBe("[]");

        // The queue gives the job up on its last attempt: the handler closes what it worked on.
        await using (var scope = world.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var jobId = (await world.PublicationAsync(number)).JobId!.Value;
            var job = await db.ProcessingJobs.SingleAsync(j => j.Id == jobId);
            var handler = scope.ServiceProvider.GetServices<IProcessingJobHandler>().Single(h => h.Kind == ProcessingJobKinds.PipelinePublish);
            await handler.AbandonedAsync(job, CancellationToken.None);
            await db.SaveChangesAsync();
        }

        var publication = await world.PublicationAsync(number);
        publication.Status.ShouldBe(PipelinePublicationStatus.Failed);
        publication.ErrorCode.ShouldBe(PublishCodes.Abandoned);
        publication.Staged.ShouldBe("[]");
        world.StoredFiles.ShouldBeEmpty();
        (await world.LiveAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_publisher_losing_write_between_the_request_and_the_job_fails_it_with_its_code()
    {
        await world.ReleaseAsync(new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 1")));
        var number = await world.AskAcceptedAsync(1);

        await world.World.GrantOnCaveAsync(world.CaveId, (world.PublisherId, "write", "deny"));
        var (end, failure) = await world.RunAsync(number);

        end.ShouldBe(PublishRunEnd.Succeeded, failure?.ToString());
        var publication = await world.PublicationAsync(number);
        publication.Status.ShouldBe(PipelinePublicationStatus.Failed);
        publication.ErrorCode.ShouldBe(PublishCodes.CaveWriteRequired);
        world.Fakes.WriteCalls.ShouldBe(0);
        world.StoredFiles.ShouldBeEmpty();
        (await world.LiveAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_publisher_losing_publish_between_the_request_and_the_job_fails_it_with_its_code()
    {
        await world.ReleaseAsync(new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 1")));
        var number = await world.AskAcceptedAsync(1);

        // The rule that gave Publish is narrowed to seeing the link: only the publisher's fitness knows.
        (await world.World.GrantAsync("owner", "pipelineProject", world.LinkId, (world.PublisherId, "read", "allow")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var (end, failure) = await world.RunAsync(number);

        end.ShouldBe(PublishRunEnd.Succeeded, failure?.ToString());
        var publication = await world.PublicationAsync(number);
        publication.Status.ShouldBe(PipelinePublicationStatus.Failed);
        publication.ErrorCode.ShouldBe(PublishCodes.PublishRightRequired);
        world.Fakes.WriteCalls.ShouldBe(0);
        world.StoredFiles.ShouldBeEmpty();
        (await world.LiveAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_job_that_finds_its_publication_applied_succeeds_and_queues_nothing()
    {
        await world.ReleaseAsync(new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 1")));
        await world.PublishAsync(1);
        var writes = world.Fakes.WriteCalls;
        var versions = world.Fakes.VersionsMade;
        var jobs = await world.World.DbAsync(db => db.ProcessingJobs.CountAsync());
        var outputs = await world.World.DbAsync(db => db.PipelinePublicationOutputs.CountAsync());

        // An earlier attempt committed and died before the job was marked done: the queue runs it again.
        var publication = await world.PublicationAsync(1);
        await PublishJob.SetAsync(world.Services, publication.JobId!.Value, ProcessingJobStatus.Queued);
        var (end, failure) = await world.RunAsync(1);

        end.ShouldBe(PublishRunEnd.Succeeded, failure?.ToString());
        (await world.PublicationAsync(1)).Status.ShouldBe(PipelinePublicationStatus.Applied);
        world.Fakes.WriteCalls.ShouldBe(writes);
        world.Fakes.VersionsMade.ShouldBe(versions);
        (await world.World.DbAsync(db => db.ProcessingJobs.CountAsync())).ShouldBe(jobs);
        (await world.World.DbAsync(db => db.PipelinePublicationOutputs.CountAsync())).ShouldBe(outputs);
    }

    [Fact]
    public async Task The_preview_says_what_the_request_would_do_and_changes_nothing()
    {
        await world.ReleaseAsync(
            new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 1"), Path: "plan.lox", Current: true),
            new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));

        var response = await world.Publisher.GetAsync($"/api/v1/pipeline-projects/{world.LinkId}/releases/1/publish-preview");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var preview = await response.Content.ReadFromJsonAsync<JsonElement>();

        preview.GetProperty("releaseNumber").GetInt32().ShouldBe(1);
        preview.GetProperty("refusal").ValueKind.ShouldBe(JsonValueKind.Null);
        preview.GetProperty("actions").EnumerateArray()
            .Select(a => (a.GetProperty("outputId").GetString(), a.GetProperty("outcome").GetString(), a.GetProperty("caveId").GetGuid()))
            .ShouldBe([("plan", "create", world.CaveId), ("atlas", "create", world.CaveId)]);
        preview.GetProperty("powersAsked").EnumerateArray().Select(p => p.GetProperty("name").GetString()).ShouldBe([PublishPowers.CurrentModel]);
        preview.GetProperty("live").EnumerateArray().Single().GetProperty("releaseNumber").ValueKind.ShouldBe(JsonValueKind.Null);

        (await world.World.DbAsync(db => db.PipelinePublications.CountAsync(p => p.PipelineProjectId == world.LinkId))).ShouldBe(0);
        world.StoredFiles.ShouldBeEmpty();

        // An unknown target is the plan's refusal, shown rather than answered as an error.
        var refused = await (await world.Publisher.GetAsync(
            $"/api/v1/pipeline-projects/{world.LinkId}/releases/1/publish-preview?targets=nope")).Content.ReadFromJsonAsync<JsonElement>();
        refused.GetProperty("refusal").GetString().ShouldBe(PublishCodes.TargetUnknown);

        var none = await world.Publisher.GetAsync($"/api/v1/pipeline-projects/{world.LinkId}/releases/9/publish-preview");
        none.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PipelineRightsWorld.CodeAsync(none)).ShouldBe(PublishCodes.ReleaseNotFound);
    }

    [Fact]
    public async Task The_previews_cave_record_power_says_when_the_caves_location_is_protected()
    {
        var release = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        await AskForLengthAsync(release, 412.5);

        (await RecordPowerAsync()).GetProperty("caveProtected").GetBoolean().ShouldBeFalse();

        await ProtectCaveAsync();
        (await RecordPowerAsync()).GetProperty("caveProtected").GetBoolean().ShouldBeTrue(
            "a figure written into a protected cave's record reaches readers who are not shown where it is, and the dialog says so");

        async Task<JsonElement> RecordPowerAsync()
        {
            var response = await world.Publisher.GetAsync($"/api/v1/pipeline-projects/{world.LinkId}/releases/1/publish-preview");
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            var preview = await response.Content.ReadFromJsonAsync<JsonElement>();
            return preview.GetProperty("powersAsked").EnumerateArray().Single(p => p.GetProperty("name").GetString() == PublishPowers.CaveRecord);
        }
    }

    [Fact]
    public async Task A_protected_caves_document_is_said_to_stay_off_the_caves_documents_in_the_preview_and_the_result()
    {
        await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        (await AtlasAsync(await PreviewAsync())).GetProperty("notOnCaveDocuments").GetBoolean().ShouldBeFalse(
            "an open cave's document is added to its documents");
        var applied = await world.PublishAsync(1);
        var number = applied.GetProperty("number").GetInt32();
        (await AtlasAsync(await PublicationAsync(number))).GetProperty("notOnCaveDocuments").GetBoolean().ShouldBeFalse();

        await ProtectCaveAsync();
        (await AtlasAsync(await PreviewAsync())).GetProperty("notOnCaveDocuments").GetBoolean().ShouldBeTrue(
            "the publisher is told a protected cave's plan is not among its documents");
        (await AtlasAsync(await PublicationAsync(number))).GetProperty("notOnCaveDocuments").GetBoolean().ShouldBeTrue();

        async Task<JsonElement> PreviewAsync()
        {
            var response = await world.Publisher.GetAsync($"/api/v1/pipeline-projects/{world.LinkId}/releases/1/publish-preview");
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        async Task<JsonElement> PublicationAsync(int publication)
        {
            var response = await world.Publisher.GetAsync($"/api/v1/pipeline-projects/{world.LinkId}/publications/{publication}");
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        static Task<JsonElement> AtlasAsync(JsonElement answer) =>
            Task.FromResult(answer.GetProperty("actions").EnumerateArray().Single(a => a.GetProperty("outputId").GetString() == "atlas"));
    }

    [Fact]
    public async Task The_list_of_publications_is_newest_first_without_results()
    {
        await world.ReleaseAsync(new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 1")));
        await world.PublishAsync(1);
        await world.PublishAsync(1);

        var page = await (await world.Publisher.GetAsync($"/api/v1/pipeline-projects/{world.LinkId}/publications"))
            .Content.ReadFromJsonAsync<JsonElement>();

        page.GetProperty("totalItems").GetInt32().ShouldBe(2);
        var items = page.GetProperty("items").EnumerateArray().ToList();
        items.Select(i => i.GetProperty("number").GetInt32()).ShouldBe([2, 1]);
        items.ShouldAllBe(i => i.GetProperty("actions").ValueKind == JsonValueKind.Null);
        items[0].GetProperty("previousReleaseNumber").GetInt32().ShouldBe(1);
        items[0].GetProperty("publishedBy").GetProperty("id").GetGuid().ShouldBe(world.PublisherId);

        var gone = await world.Publisher.GetAsync($"/api/v1/pipeline-projects/{world.LinkId}/publications/7");
        gone.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PipelineRightsWorld.CodeAsync(gone)).ShouldBe(PublishCodes.PublicationNotFound);
    }

    /// <summary>Makes the release ask its target's length to be written to the cave's record, as <paramref name="metres"/>.</summary>
    private Task AskForLengthAsync(PipelineRelease release, double metres) =>
        world.World.DbAsync(db => db.PipelineReleases.Where(r => r.Id == release.Id).ExecuteUpdateAsync(s => s.SetProperty(
            r => r.Figures,
            JsonSerializer.Serialize(
                new Dictionary<string, object>
                {
                    ["main"] = new { lengthM = metres, depthM = 50.0, georeferenced = true, caveRecord = new { length = "update" } },
                },
                JsonSerializerOptions.Web))));

    /// <summary>The link as its cave's list of repositories answers it to the publisher.</summary>
    private async Task<JsonElement> LinkAnswerAsync()
    {
        var response = await world.Publisher.GetAsync($"/api/v1/caves/{world.CaveId}/pipeline-projects");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var links = await response.Content.ReadFromJsonAsync<JsonElement>();
        return links.EnumerateArray().Single(l => l.GetProperty("id").GetGuid() == world.LinkId);
    }

    /// <summary>
    /// Protects the cave's location, in the table, and lets the publisher go on placing it: a link
    /// of a protected cave is answered only to those who may see where the cave is.
    /// </summary>
    private async Task ProtectCaveAsync()
    {
        (await world.World.GrantAsync("owner", "feature", world.CaveId, (world.PublisherId, "read, write, viewExactLocation", "allow")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        await world.World.DbAsync(db => db.Features.Where(f => f.Id == world.CaveId).ExecuteUpdateAsync(s => s
            .SetProperty(f => f.LocationProtected, true)
            .SetProperty(f => f.IsProtectedEffective, true)));
    }
}
