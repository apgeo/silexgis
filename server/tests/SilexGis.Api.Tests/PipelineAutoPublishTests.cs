// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines.Checks;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Publishing;

namespace SilexGis.Api.Tests;

/// <summary>
/// Publishing automatically: the mode route and who may set each mode; then, release by release,
/// every condition the follow-up of a release holds automatic publishing to — what it publishes,
/// what waits, and what pauses it, once — and the bounds of a standing agreement: nothing created
/// after the first automatic publication, the current mark never taken from a model a person chose,
/// a figure a person typed never overwritten.
/// </summary>
/// <remarks>
/// Releases are written into the tables as no build made them, and their follow-up is run as its
/// job would; publications are applied over the stand-in writers. This server offers publishing
/// every build. Every account, cave and file is invented.
/// </remarks>
public sealed class PipelineAutoPublishTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private const string OlderCommit = "fedcba9876543210fedcba9876543210fedcba98";

    private PublishingWorld world = null!;

    public async ValueTask InitializeAsync()
    {
        world = await PublishingWorld.CreateAsync(
            postgres.ConnectionString,
            services => services.PostConfigure<PipelineOptions>(o => o.PublishEveryBuildOffered = true));
        await world.UpdateLinkAsync(p => p.LastSeenCommit = Commit);
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    private static MadeUpOutput Model(string label, bool current = true) =>
        new("main", "model", "model", PublishingWorld.Bytes(label), "main.lox", current);

    private static MadeUpOutput Atlas(string label, string id = "atlas") =>
        new("main", id, "document", PublishingWorld.Bytes(label));

    [Fact]
    public async Task Publishing_every_build_is_refused_where_the_server_does_not_offer_it_and_set_where_it_does()
    {
        await using (var plain = await PublishingWorld.CreateAsync(postgres.ConnectionString))
        {
            var refused = await plain.SetModeAsync("everyBuild");
            refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await ProblemCodeAsync(refused)).ShouldBe(PublishCodes.ModeNotOffered);
            (await plain.LinkRowAsync()).PublishMode.ShouldBe(PipelinePublishMode.Manual);

            // After an approval is offered everywhere.
            (await plain.SetModeAsync("afterApproval")).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var set = await world.SetModeAsync("everyBuild", [PublishPowers.CurrentModel, PublishPowers.CurrentModel]);
        set.StatusCode.ShouldBe(HttpStatusCode.OK, await set.Content.ReadAsStringAsync());
        var publishing = (await set.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("publishing");
        publishing.GetProperty("mode").GetString().ShouldBe("everyBuild");
        publishing.GetProperty("by").GetProperty("id").GetGuid().ShouldBe(world.PublisherId);
        publishing.GetProperty("powers").EnumerateArray().Select(p => p.GetString()).ShouldBe([PublishPowers.CurrentModel]);

        var link = await world.LinkRowAsync();
        link.PublishMode.ShouldBe(PipelinePublishMode.EveryBuild);
        link.AutoPublishBy.ShouldBe(world.PublisherId);
        link.AutoPublishSince.ShouldNotBeNull();
        link.AutoPublishPowers.ShouldBe([PublishPowers.CurrentModel]);

        // The change is in the audit trail, before and after.
        var audit = await world.World.DbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == PipelineAutoPublish.AuditEntityType && a.EntityId == world.LinkId.ToString())
            .ToListAsync());
        audit = [.. audit.Where(a => a.Changes is not null && a.Changes.Contains("publishMode", StringComparison.Ordinal))];
        var row = audit.ShouldHaveSingleItem();
        row.UserId.ShouldBe(world.PublisherId);
        row.Action.ShouldBe(AuditActions.PermissionChanged);
        row.Changes!.ShouldContain("\"EveryBuild\"");
        row.Changes!.ShouldContain("\"Manual\"");
    }

    [Fact]
    public async Task Switching_automatic_publishing_on_asks_publish_and_every_cave_and_switching_it_off_asks_only_edit()
    {
        // The owner may change the link, but nobody gave them Publish.
        var refused = await world.SetModeAsync("afterApproval", client: world.World["owner"].Client);
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ProblemCodeAsync(refused)).ShouldBe(PublishCodes.PublishRightRequired);

        // Publish without the right to change the cave is not enough either.
        var viewer = await world.World.AddAsync("viewer", GlobalRoles.Viewer);
        await world.AllowOnLinkAsync(viewer.Id, AccessAction.Read | AccessAction.Share);
        var noWrite = await world.SetModeAsync("afterApproval", client: viewer.Client);
        noWrite.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ProblemCodeAsync(noWrite)).ShouldBe(PublishCodes.CaveWriteRequired);

        // An unknown power is refused before anything else.
        var unknown = await world.SetModeAsync("everyBuild", ["everything"]);
        unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ProblemCodeAsync(unknown)).ShouldBe(PublishCodes.AcknowledgeUnknown);

        await world.SetModeOkAsync("everyBuild");
        await world.UpdateLinkAsync(p => { p.PublishPausedCode = PublishCodes.NewPower; p.PublishPausedSince = DateTimeOffset.UtcNow; });

        // Stopping it is the safe direction: the owner, who may change the link, may.
        var off = await world.SetModeAsync("manual", client: world.World["owner"].Client);
        off.StatusCode.ShouldBe(HttpStatusCode.OK, await off.Content.ReadAsStringAsync());
        var link = await world.LinkRowAsync();
        link.PublishMode.ShouldBe(PipelinePublishMode.Manual);
        link.AutoPublishBy.ShouldBeNull();
        link.AutoPublishSince.ShouldBeNull();
        link.AutoPublishPowers.ShouldBeEmpty();
        link.PublishPausedCode.ShouldBeNull();

        // The account it ran as is told that somebody else switched it off.
        (await world.ToldAsync(MessageTemplateCatalog.NotifyPipelineAutoPublishSwitchedOff)).ShouldBe([world.PublisherId]);
    }

    [Fact]
    public async Task Taking_automatic_publishing_over_tells_the_account_it_ran_as()
    {
        await world.SetModeOkAsync("everyBuild");
        var other = await world.World.AddAsync("other", GlobalRoles.Editor);
        await world.AllowOnLinkAsync(other.Id, AccessAction.Read | AccessAction.Share);

        var taken = await world.SetModeAsync("everyBuild", client: other.Client);
        taken.StatusCode.ShouldBe(HttpStatusCode.OK, await taken.Content.ReadAsStringAsync());

        (await world.LinkRowAsync()).AutoPublishBy.ShouldBe(other.Id);
        (await world.ToldAsync(MessageTemplateCatalog.NotifyPipelineAutoPublishTakenOver)).ShouldBe([world.PublisherId]);
    }

    [Fact]
    public async Task The_mode_route_refuses_a_change_made_over_a_version_it_no_longer_holds()
    {
        var first = await world.SetModeAsync("afterApproval");
        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        var seen = first.Headers.ETag.ShouldNotBeNull();

        // Somebody else's change moves the link on.
        (await world.SetModeAsync("everyBuild")).StatusCode.ShouldBe(HttpStatusCode.OK);

        using var stale = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/pipeline-projects/{world.LinkId}/publish-mode")
        {
            Content = JsonContent.Create(new { mode = "manual" }),
        };
        stale.Headers.IfMatch.Add(seen);
        var refused = await world.Publisher.SendAsync(stale);
        refused.StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
        (await world.LinkRowAsync()).PublishMode.ShouldBe(PipelinePublishMode.EveryBuild);
    }

    [Fact]
    public async Task A_release_of_sources_alone_is_published_automatically_like_any_other_and_then_is_live()
    {
        await world.SetModeOkAsync("everyBuild");
        var release = await SourcesAsync();

        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Published);
        var (end, failure) = await world.RunAsync((await world.AutomaticPublicationsAsync()).Single().Number);
        end.ShouldBe(PublishRunEnd.Succeeded, failure?.ToString());
        (await world.PublicationAsync(1)).Status.ShouldBe(PipelinePublicationStatus.Applied);

        // Live now: nothing newer to publish.
        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.NothingNewer);
        (await world.AutomaticPublicationsAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_release_of_sources_alone_that_waits_is_told_to_those_who_may_publish()
    {
        await world.SetModeOkAsync("afterApproval");
        var release = await SourcesAsync();

        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        (await world.ToldAsync(MessageTemplateCatalog.NotifyPipelineReleaseWaiting)).ShouldContain(world.PublisherId);
    }

    [Fact]
    public async Task A_model_a_person_made_current_after_the_release_was_decided_is_not_taken_from_and_pauses()
    {
        await world.SetModeOkAsync("everyBuild", PublishPowers.CurrentModel);
        var release = await world.ReleaseAsync(Model("m1"));
        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Published);

        // Between the decision and the run, somebody uploads a model and makes it current.
        var chosen = await world.World.DbAsync(async db =>
        {
            var id = FakePublishing.AddRows(db, PipelineSlotRole.Model, world.CaveId, world.World["owner"].Id, null);
            db.SurveyModels.Local.Single(m => m.Id == id).IsCurrent = true;
            await db.SaveChangesAsync();
            return id;
        });

        var publication = (await world.AutomaticPublicationsAsync()).Single();
        await world.RunAsync(publication.Number);

        var ended = await world.PublicationAsync(publication.Number);
        ended.Status.ShouldBe(PipelinePublicationStatus.Failed);
        ended.ErrorCode.ShouldBe(PublishCodes.NewPower);
        (await world.LinkRowAsync()).PublishPausedCode.ShouldBe(PublishCodes.NewPower);
        (await world.World.DbAsync(db => db.SurveyModels.AsNoTracking().Where(m => m.Id == chosen).Select(m => m.IsCurrent).SingleAsync()))
            .ShouldBeTrue();
    }

    [Fact]
    public async Task An_automatic_publication_decided_before_automatic_publishing_was_switched_off_is_not_applied()
    {
        await world.SetModeOkAsync("everyBuild");
        var release = await world.ReleaseAsync(Atlas("a1"));
        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Published);
        var publication = (await world.AutomaticPublicationsAsync()).Single();

        (await world.SetModeAsync("manual", client: world.World["owner"].Client)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await world.RunAsync(publication.Number);

        var ended = await world.PublicationAsync(publication.Number);
        ended.Status.ShouldBe(PipelinePublicationStatus.Failed);
        ended.ErrorCode.ShouldBe(PublishCodes.DefinitionChanged);
        (await world.LiveAsync()).ShouldBeEmpty();
        world.Fakes.Things.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(CheckResult.Failed, true, ReleaseFollowUpOutcome.Waits)]
    [InlineData(CheckResult.NotMade, true, ReleaseFollowUpOutcome.Waits)]
    [InlineData(CheckResult.NotMade, false, ReleaseFollowUpOutcome.Published)]
    [InlineData(CheckResult.Warned, true, ReleaseFollowUpOutcome.Published)]
    public async Task A_build_its_checks_hold_back_waits_for_a_person_without_a_pause(string outcome, bool required, ReleaseFollowUpOutcome expected)
    {
        await world.SetModeOkAsync("everyBuild");
        var release = await world.ReleaseAsync(Atlas("a1"));
        await world.World.DbAsync(db => db.PipelineReleases.Where(r => r.Id == release.Id).ExecuteUpdateAsync(s => s.SetProperty(
            r => r.Checks, CheckReport.Write([new CheckResult(PipelineChecks.TherionLog, "main", outcome, [], null, required)]))));

        (await world.FollowUpAsync(release)).ShouldBe(expected);

        (await world.LinkRowAsync()).PublishPausedCode.ShouldBeNull();
        if (expected == ReleaseFollowUpOutcome.Published)
        {
            return;
        }

        (await world.AutomaticPublicationsAsync()).ShouldBeEmpty();
        (await world.ToldAsync(MessageTemplateCatalog.NotifyPipelineReleaseWaiting)).ShouldContain(world.PublisherId);

        // The dialog names the check, and a person may still publish.
        var preview = await world.Publisher.GetFromJsonAsync<JsonElement>(
            $"/api/v1/pipeline-projects/{world.LinkId}/releases/{release.Number}/publish-preview");
        preview.GetProperty("checks")[0].GetProperty("holdsBack").GetBoolean().ShouldBeTrue();
        preview.GetProperty("refusal").ValueKind.ShouldBe(JsonValueKind.Null);
        await world.PublishAsync(release.Number);

        // The next build passes its checks and is published by itself.
        (await world.FollowUpAsync(await world.ReleaseAsync(Atlas("a2")))).ShouldBe(ReleaseFollowUpOutcome.Published);
    }

    [Fact]
    public async Task A_thing_changed_by_hand_is_not_replaced_automatically_and_the_pause_says_why()
    {
        await world.SetModeOkAsync("everyBuild");
        var first = await world.ReleaseAsync(Atlas("a1"));
        (await world.FollowUpAsync(first)).ShouldBe(ReleaseFollowUpOutcome.Published);
        await world.RunAsync((await world.AutomaticPublicationsAsync()).Single().Number);

        // Somebody uploads another revision of the document by hand.
        var thing = world.Fakes.Things.Values.Single();
        thing.Sha256 = new string('f', 64);

        var next = await world.ReleaseAsync(Atlas("a2"));
        (await world.FollowUpAsync(next)).ShouldBe(ReleaseFollowUpOutcome.Waits);

        (await world.LinkRowAsync()).PublishPausedCode.ShouldBe(PublishCodes.ChangedByHand);
        thing.Sha256.ShouldBe(new string('f', 64));
        (await world.AutomaticPublicationsAsync()).Count.ShouldBe(1);
    }

    /// <summary>A release of sources alone, as a server without a compiler records one.</summary>
    private async Task<PipelineRelease> SourcesAsync()
    {
        var release = await world.ReleaseAsync();
        await world.World.DbAsync(db => db.PipelineReleases.Where(r => r.Id == release.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ArchiveOnly, true)));
        release.ArchiveOnly = true;
        return release;
    }

    [Fact]
    public async Task A_release_is_published_automatically_when_nothing_stops_it_and_moves_live_for_its_targets()
    {
        await world.SetModeOkAsync("everyBuild", PublishPowers.CurrentModel);
        var release = await world.ReleaseAsync(Model("m1"), Atlas("a1"));

        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Published);

        var publication = (await world.AutomaticPublicationsAsync()).ShouldHaveSingleItem();
        publication.PublishedBy.ShouldBe(world.PublisherId);
        publication.Targets.ShouldBe(["main"]);
        publication.Acknowledged.ShouldBe([PublishPowers.CurrentModel]);
        var (end, failure) = await world.RunAsync(publication.Number);
        end.ShouldBe(PublishRunEnd.Succeeded, failure?.ToString());
        (await world.LiveAsync()).ShouldBe(new Dictionary<string, int> { ["main"] = 1 });

        // Run again, it has nothing to do: the release is Live.
        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.NothingNewer);
        (await world.AutomaticPublicationsAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task After_an_approval_a_release_nobody_approved_waits_without_a_pause_and_one_approved_is_published()
    {
        await world.SetModeOkAsync("afterApproval", PublishPowers.CurrentModel);
        var outside = await world.ReleaseAsync(Model("m1"));

        (await world.FollowUpAsync(outside)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        (await world.AutomaticPublicationsAsync()).ShouldBeEmpty();
        (await world.LinkRowAsync()).PublishPausedCode.ShouldBeNull();

        var approved = await world.ReleaseAsync(Model("m2"));
        await world.World.DbAsync(db => db.PipelineReleases.Where(r => r.Id == approved.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Origin, PipelineReleaseOrigin.Approved)));
        (await world.FollowUpAsync(approved)).ShouldBe(ReleaseFollowUpOutcome.Published);
    }

    [Fact]
    public async Task A_link_set_to_publish_every_build_on_a_server_that_stopped_offering_it_is_paused_with_its_code()
    {
        await using var plain = await PublishingWorld.CreateAsync(postgres.ConnectionString);
        await plain.UpdateLinkAsync(p =>
        {
            p.LastSeenCommit = Commit;
            p.PublishMode = PipelinePublishMode.EveryBuild;
            p.AutoPublishBy = plain.PublisherId;
            p.AutoPublishSince = DateTimeOffset.UtcNow;
        });
        var release = await plain.ReleaseAsync(Atlas("a1"));

        (await plain.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        (await plain.LinkRowAsync()).PublishPausedCode.ShouldBe(PublishCodes.ModeNotOffered);
        (await plain.AutomaticPublicationsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_build_of_an_older_commit_never_moves_live()
    {
        await world.SetModeOkAsync("everyBuild", PublishPowers.CurrentModel);
        var older = await world.World.DbAsync(db => PublishingTestData.ReleaseAsync(
            db, world.Services.GetRequiredService<SilexGis.Infrastructure.Pipelines.Store.PipelineArtefactStore>(),
            world.LinkId, [Model("m1")], [world.CaveId], commitSha: OlderCommit));

        (await world.FollowUpAsync(older)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        (await world.AutomaticPublicationsAsync()).ShouldBeEmpty();
        (await world.LiveAsync()).ShouldBeEmpty();
        (await world.LinkRowAsync()).PublishPausedCode.ShouldBeNull();
    }

    [Fact]
    public async Task A_release_not_newer_than_live_for_any_target_needs_nothing()
    {
        var release = await world.ReleaseAsync(Atlas("a1"));
        await world.PublishAsync(1);
        await world.SetModeOkAsync("everyBuild");

        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.NothingNewer);
        (await world.NoticesAsync(MessageTemplateCatalog.NotifyPipelineReleaseWaiting)).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_publishing_account_gone_pauses_automatic_publishing_and_fails_nothing()
    {
        await world.SetModeOkAsync("everyBuild");
        await world.UpdateLinkAsync(p => p.AutoPublishBy = null);
        var release = await world.ReleaseAsync(Atlas("a1"));

        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Waits);

        (await world.LinkRowAsync()).PublishPausedCode.ShouldBe(PublishCodes.PublisherGone);
        (await world.AutomaticPublicationsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_publishing_account_no_longer_given_publish_pauses_with_the_code_of_what_it_lacks()
    {
        await world.SetModeOkAsync("everyBuild");
        await world.World.DbAsync(db => db.AccessEntries
            .Where(e => e.Domain == AccessDomain.PipelineProjects && e.SubjectId == world.PublisherId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Actions, AccessAction.Read)));
        var release = await world.ReleaseAsync(Atlas("a1"));

        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        (await world.LinkRowAsync()).PublishPausedCode.ShouldBe(PublishCodes.PublishRightRequired);
    }

    [Fact]
    public async Task A_plan_that_refuses_pauses_with_the_refusal()
    {
        // Two targets of one cave both ask for its current model.
        await world.SetModeOkAsync("everyBuild", PublishPowers.CurrentModel);
        var release = await world.ReleaseAsync(
            Model("m1"),
            new MadeUpOutput("second", "model", "model", PublishingWorld.Bytes("m2"), "second.lox", Current: true));

        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        (await world.LinkRowAsync()).PublishPausedCode.ShouldBe(PublishCodes.CurrentTwice);
    }

    [Fact]
    public async Task A_power_nobody_agreed_to_pauses_once_and_a_publication_by_hand_clears_it()
    {
        await world.SetModeOkAsync("everyBuild");
        var first = await world.ReleaseAsync(Model("m1"));

        (await world.FollowUpAsync(first)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        var link = await world.LinkRowAsync();
        link.PublishPausedCode.ShouldBe(PublishCodes.NewPower);
        var pausedSince = link.PublishPausedSince;
        (await world.ToldAsync(MessageTemplateCatalog.NotifyPipelinePublishPaused)).ShouldBe([world.PublisherId]);

        // The same reason again marks nothing and tells nobody.
        var second = await world.ReleaseAsync(Model("m2"));
        (await world.FollowUpAsync(second)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        (await world.LinkRowAsync()).PublishPausedSince.ShouldBe(pausedSince);
        (await world.ToldAsync(MessageTemplateCatalog.NotifyPipelinePublishPaused)).ShouldBe([world.PublisherId]);

        // Publishing by hand clears it, and the next release that asks nothing new is published.
        await world.PublishAsync(second.Number, acknowledge: [PublishPowers.CurrentModel]);
        (await world.LinkRowAsync()).PublishPausedCode.ShouldBeNull();
        var third = await world.ReleaseAsync(Model("m3", current: false));
        (await world.FollowUpAsync(third)).ShouldBe(ReleaseFollowUpOutcome.Published);
    }

    [Fact]
    public async Task While_paused_a_release_nothing_would_stop_still_waits_for_a_person()
    {
        await world.SetModeOkAsync("everyBuild");
        await world.UpdateLinkAsync(p => { p.PublishPausedCode = PublishCodes.NewPower; p.PublishPausedSince = DateTimeOffset.UtcNow; });
        var release = await world.ReleaseAsync(Atlas("a1"));

        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        (await world.AutomaticPublicationsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task After_the_first_automatic_publication_a_release_that_would_create_anything_waits()
    {
        await world.SetModeOkAsync("everyBuild");
        var first = await world.ReleaseAsync(Atlas("a1"));
        (await world.FollowUpAsync(first)).ShouldBe(ReleaseFollowUpOutcome.Published);
        await world.RunAsync((await world.AutomaticPublicationsAsync()).Single().Number);

        // Changing what is there is fine; a new document would be made in the publisher's name.
        var changed = await world.ReleaseAsync(Atlas("a2"));
        (await world.FollowUpAsync(changed)).ShouldBe(ReleaseFollowUpOutcome.Published);
        await world.RunAsync((await world.AutomaticPublicationsAsync()).Last().Number);

        var renamed = await world.ReleaseAsync(Atlas("a3"), Atlas("x1", "extra"));
        (await world.FollowUpAsync(renamed)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        (await world.LinkRowAsync()).PublishPausedCode.ShouldBe(PublishCodes.NewPower);
        (await world.AutomaticPublicationsAsync()).Count.ShouldBe(2);
    }

    [Fact]
    public async Task The_current_mark_is_not_taken_back_from_a_model_a_person_made_current()
    {
        await world.SetModeOkAsync("everyBuild", PublishPowers.CurrentModel);
        // A model somebody uploaded and chose; no link's slot names it.
        await world.World.DbAsync(async db =>
        {
            var id = FakePublishing.AddRows(db, PipelineSlotRole.Model, world.CaveId, world.World["owner"].Id, null);
            db.SurveyModels.Local.Single(m => m.Id == id).IsCurrent = true;
            await db.SaveChangesAsync();
        });
        var release = await world.ReleaseAsync(Model("m1"));

        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        (await world.LinkRowAsync()).PublishPausedCode.ShouldBe(PublishCodes.NewPower);
        (await world.AutomaticPublicationsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_figure_a_person_typed_is_not_overwritten()
    {
        await world.SetModeOkAsync("everyBuild", PublishPowers.CaveRecord);
        await world.World.DbAsync(db => db.Caves.Where(c => c.Id == world.CaveId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.SurveyedLength, 900m)));
        var release = await world.ReleaseAsync(Atlas("a1"));
        await world.World.DbAsync(db => db.PipelineReleases.Where(r => r.Id == release.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(
                r => r.Figures,
                """{"main":{"lengthM":1234.5,"depthM":67.8,"georeferenced":true,"caveRecord":{"length":"update","depth":"keep"}}}""")));

        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        (await world.LinkRowAsync()).PublishPausedCode.ShouldBe(PublishCodes.NewPower);
        (await world.World.DbAsync(db => db.Caves.AsNoTracking().SingleAsync(c => c.Id == world.CaveId))).SurveyedLength.ShouldBe(900m);
    }

    [Fact]
    public async Task A_model_the_last_publication_wrote_that_could_not_be_read_pauses_automatic_publishing()
    {
        await world.SetModeOkAsync("everyBuild", PublishPowers.CurrentModel);
        var first = await world.ReleaseAsync(Model("m1"));
        (await world.FollowUpAsync(first)).ShouldBe(ReleaseFollowUpOutcome.Published);
        await world.RunAsync((await world.AutomaticPublicationsAsync()).Single().Number);

        // The model the publication wrote, as rows the reading of it marked failed.
        var slot = (await world.SlotsAsync()).Single();
        await world.World.DbAsync(async db =>
        {
            var id = FakePublishing.AddRows(db, PipelineSlotRole.Model, world.CaveId, world.PublisherId, null);
            db.SurveyModels.Local.Single(m => m.Id == id).Status = SurveyModelStatus.Failed;
            await db.SaveChangesAsync();
            await db.PipelineSlots.Where(s => s.Id == slot.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.SurveyModelId, id));
            world.Fakes.Add(id, PipelineSlotRole.Model, slot.LastSha256);
        });

        var next = await world.ReleaseAsync(Model("m2", current: false));
        (await world.FollowUpAsync(next)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        (await world.LinkRowAsync()).PublishPausedCode.ShouldBe(PublishCodes.ModelUnreadable);
    }

    [Fact]
    public async Task A_release_whose_automatic_publication_failed_waits_for_a_person_instead_of_failing_again()
    {
        await world.SetModeOkAsync("everyBuild");
        var release = await world.ReleaseAsync(Atlas("a1"));
        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Published);
        world.Fakes.FailWrite = _ => new InvalidOperationException("an invented failure");
        var (end, _) = await world.RunAsync((await world.AutomaticPublicationsAsync()).Single().Number);
        end.ShouldNotBe(PublishRunEnd.Succeeded);
        world.Fakes.FailWrite = null;

        (await world.FollowUpAsync(release)).ShouldBe(ReleaseFollowUpOutcome.Waits);
        (await world.AutomaticPublicationsAsync()).Count.ShouldBe(1);
    }

    private static Task<string?> ProblemCodeAsync(HttpResponseMessage response) => PipelineRightsWorld.CodeAsync(response);
}
