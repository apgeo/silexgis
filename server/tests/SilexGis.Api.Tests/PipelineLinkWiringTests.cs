// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Events;

namespace SilexGis.Api.Tests;

/// <summary>
/// A link's wiring to outside addresses: written by its settings when the definition is kept in
/// SilexGIS — saving is the allowing — and by planning when it is read from the repository, which
/// asks and never allows; allowing what a repository's file asks for, once, by whoever may change the
/// link; and what each named key's state is.
/// </summary>
/// <remarks>
/// Builds run through the real engine with the stand-in compiler, publications through the route
/// and the job against stand-in writers. Nothing is sent. Every repository, cave, address and account
/// is invented.
/// </remarks>
public sealed class PipelineLinkWiringTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string FileNamingTheAddress =
        "version: 1\nkind: therion-project\ninputs:\n  thconfig: thconfig\nafter-build:\n  - uses: webhook\n    with:\n      endpoint: club-site\n";

    private PublishingWorld world = null!;

    private PipelineRightsWorld World => world.World;

    public async ValueTask InitializeAsync()
    {
        world = await PublishingWorld.CreateAsync(postgres.ConnectionString);

        // The class's tests share one database, and an address's key is unique over it.
        await World.DbAsync(db => db.PipelineWebhookEndpoints.ExecuteDeleteAsync());
        await World.DbAsync(db => DataOutTestData.EndpointAsync(db, "club-site"));
        string[] both = [PipelineEventTypes.RunFinished, PipelineEventTypes.ReleasePublished];
        await World.DbAsync(db => db.PipelineWebhookEndpoints.ExecuteUpdateAsync(s => s.SetProperty(e => e.Events, both)));
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task The_settings_route_writes_the_wiring_and_allows_it_so_a_publication_with_no_build_is_heard()
    {
        await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));

        // An address added in the form, then Publish on the standing release: no build in between.
        await PipelineEventWriterTests.SaveSettingsAsync(World, world.LinkId, afterPublish: ["club-site", "not-here"]);
        var wiring = LinkEventWiring.Read((await world.LinkRowAsync()).EventEndpoints);
        wiring.Publish.ShouldBe(["club-site", "not-here"]);
        wiring.Build.ShouldBeEmpty();

        // A key no address here holds is written and not allowed: an address defined under it later
        // is not heard from this link until somebody chooses it.
        wiring.AllowedPublish.ShouldBe(["club-site"]);
        wiring.AllowedBuild.ShouldBeEmpty();
        var audit = await AllowingsAsync(world.LinkId);
        audit.ShouldHaveSingleItem().UserId.ShouldBe(World["owner"].Id);
        audit[0].Changes!.ShouldContain("club-site");

        await world.PublishAsync(1);
        (await EventsAsync(world.LinkId)).Select(e => e.Type).ShouldBe([PipelineEventTypes.ReleasePublished]);

        // Saving the same again allows nothing anew; taking the key out of the form leaves it allowed.
        await PipelineEventWriterTests.SaveSettingsAsync(World, world.LinkId, afterPublish: ["club-site"]);
        await PipelineEventWriterTests.SaveSettingsAsync(World, world.LinkId);
        (await AllowingsAsync(world.LinkId)).Count.ShouldBe(1);
        wiring = LinkEventWiring.Read((await world.LinkRowAsync()).EventEndpoints);
        wiring.Publish.ShouldBeEmpty();
        wiring.AllowedPublish.ShouldBe(["club-site"]);
    }

    [Fact]
    public async Task A_commit_that_names_an_address_sends_nothing_until_somebody_with_edit_allows_it_and_then_sends()
    {
        var caveId = await World.CreateCaveAsync();
        var repository = World.Repository();
        var linkId = (await World.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        repository.Commit((PipelineDefinition.FileName, FileNamingTheAddress));

        var first = await World.BuildAsync(linkId);
        (await World.RunBuildAsync(first)).ShouldNotBeNull();
        var wiring = await WiringAsync(linkId);
        wiring.Build.ShouldBe(["club-site"]);
        wiring.AllowedBuild.ShouldBeEmpty();
        (await EventsAsync(linkId)).ShouldBeEmpty();

        var states = await StatesAsync(linkId);
        states.GetProperty("fromRepository").GetBoolean().ShouldBeTrue();
        Named(states).ShouldBe([("build", "club-site", "asked")]);

        // The settings do not write the wiring while the repository's file is what builds read.
        await PipelineEventWriterTests.SaveSettingsAsync(World, linkId, afterPublish: ["club-site"]);
        (await WiringAsync(linkId)).ToJson().ShouldBe(wiring.ToJson());

        var allowed = await World["owner"].Client.PostAsync($"/api/v1/pipeline-projects/{linkId}/webhooks/club-site/allow?event=build", null);
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK, await allowed.Content.ReadAsStringAsync());
        Named(await allowed.Content.ReadFromJsonAsync<JsonElement>()).ShouldBe([("build", "club-site", "ok")]);
        (await AllowingsAsync(linkId)).ShouldHaveSingleItem().UserId.ShouldBe(World["owner"].Id);

        // The next build is heard; planning leaves what was allowed as it was.
        var second = await World.BuildAsync(linkId);
        await World.RunBuildAsync(second);
        var events = await EventsAsync(linkId);
        events.ShouldHaveSingleItem().Type.ShouldBe(PipelineEventTypes.RunFinished);
        JsonDocument.Parse(events[0].Facts).RootElement.GetProperty("runId").GetGuid().ShouldBe(second);
        (await WiringAsync(linkId)).AllowedBuild.ShouldBe(["club-site"]);

        // Taken back: audited, and the next build is not heard.
        var back = await World["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{linkId}/webhooks/club-site/allow?event=build");
        back.StatusCode.ShouldBe(HttpStatusCode.OK);
        Named(await back.Content.ReadFromJsonAsync<JsonElement>()).ShouldBe([("build", "club-site", "asked")]);
        (await AllowingsAsync(linkId)).Count.ShouldBe(2);
        var third = await World.BuildAsync(linkId);
        await World.RunBuildAsync(third);
        (await EventsAsync(linkId)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task An_address_allowed_after_builds_is_asked_again_when_a_commit_names_it_after_publications()
    {
        var caveId = await World.CreateCaveAsync();
        var repository = World.Repository();
        var linkId = (await World.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        repository.Commit((PipelineDefinition.FileName, FileNamingTheAddress));
        await World.RunBuildAsync(await World.BuildAsync(linkId));
        var allowed = await World["owner"].Client.PostAsync($"/api/v1/pipeline-projects/{linkId}/webhooks/club-site/allow?event=build", null);
        allowed.StatusCode.ShouldBe(HttpStatusCode.OK, await allowed.Content.ReadAsStringAsync());

        // A later commit names the same address after publications too: what a publication tells —
        // its files, their sizes and hashes — was never allowed to go there, so it is asked.
        repository.Commit((PipelineDefinition.FileName, FileNamingTheAddress + "after-publish:\n  - uses: webhook\n    with:\n      endpoint: club-site\n"));
        await World.RunBuildAsync(await World.BuildAsync(linkId));
        Named(await StatesAsync(linkId)).ShouldBe([("build", "club-site", "ok"), ("publish", "club-site", "asked")]);
        (await WiringAsync(linkId)).AllowedFor(PipelineEventTypes.ReleasePublished).ShouldBeEmpty();

        var publishing = await World["owner"].Client.PostAsync($"/api/v1/pipeline-projects/{linkId}/webhooks/club-site/allow?event=publish", null);
        publishing.StatusCode.ShouldBe(HttpStatusCode.OK, await publishing.Content.ReadAsStringAsync());
        Named(await publishing.Content.ReadFromJsonAsync<JsonElement>()).ShouldBe([("build", "club-site", "ok"), ("publish", "club-site", "ok")]);
        (await AllowingsAsync(linkId)).Count.ShouldBe(2);

        // An allowing names the event it is for; one that names none is refused.
        (await World["owner"].Client.PostAsync($"/api/v1/pipeline-projects/{linkId}/webhooks/club-site/allow", null))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Allowing_asks_edit_and_an_address_that_does_not_admit_the_link_is_not_found()
    {
        // Read on the link alone: the account sees it and may not change it. (A member of the link's
        // club would hold Write over it through the club.)
        await World.AddAsync("viewer", GlobalRoles.Viewer);
        await World.GrantOnLinkAsync(world.LinkId, (World["viewer"].Id, "read"));
        var club = await World["admin"].Client.PostAsJsonAsync("/api/v1/caving-groups", new
        {
            name = "Another invented club " + Guid.NewGuid().ToString("N")[..6],
            description = (string?)null,
            website = (string?)null,
        });
        club.StatusCode.ShouldBe(HttpStatusCode.Created, await club.Content.ReadAsStringAsync());
        var otherClub = (await club.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await World.DbAsync(db => DataOutTestData.EndpointAsync(db, "other-club", cavingGroupId: otherClub));
        await World.DbAsync(db => DataOutTestData.EndpointAsync(db, "own-club", cavingGroupId: World.ClubId));
        var route = $"/api/v1/pipeline-projects/{world.LinkId}/webhooks";

        var owner = World["owner"].Client;
        (await owner.PostAsync($"{route}/other-club/allow?event=build", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var unknown = await owner.PostAsync($"{route}/nobody/allow?event=build", null);
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PipelineRightsWorld.CodeAsync(unknown)).ShouldBe(DataOutCodes.Webhook.NotFound);
        (await owner.PostAsync($"{route}/Not%20A%20Key/allow?event=build", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // The club's own address and the installation's are what the link is offered; the other club's is not.
        var listed = await owner.GetFromJsonAsync<JsonElement>(route);
        listed.GetProperty("available").EnumerateArray().Select(a => a.GetProperty("key").GetString()).ShouldBe(["club-site", "own-club"]);

        // A member who sees the link and may not change it is refused, and changes nothing.
        (await World["viewer"].Client.GetAsync(route)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await World["viewer"].Client.PostAsync($"{route}/club-site/allow?event=build", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await World.Anonymous.GetAsync(route)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await AllowingsAsync(world.LinkId)).ShouldBeEmpty();

        (await owner.PostAsync($"{route}/own-club/allow?event=build", null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await WiringAsync(world.LinkId)).AllowedBuild.ShouldBe(["own-club"]);
        var row = (await AllowingsAsync(world.LinkId)).ShouldHaveSingleItem();
        row.EntityType.ShouldBe(nameof(PipelineProject));
        row.EntityId.ShouldBe(world.LinkId.ToString());
    }

    [Fact]
    public async Task Each_named_key_says_what_becomes_of_its_events()
    {
        await World.DbAsync(db => DataOutTestData.EndpointAsync(db, "paused-site"));
        await World.DbAsync(db => DataOutTestData.EndpointAsync(db, "switched-off", active: false));
        await World.DbAsync(db => db.PipelineWebhookEndpoints.Where(e => e.Key == "paused-site")
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.PausedCode, DataOutCodes.Webhook.Gone)));
        await world.UpdateLinkAsync(p => p.EventEndpoints = new LinkEventWiring(
            ["club-site", "asked-site"],
            ["paused-site", "switched-off", "nobody"],
            ["club-site", "paused-site", "switched-off", "nobody"],
            ["club-site", "paused-site", "switched-off", "nobody"]).ToJson());
        await World.DbAsync(db => DataOutTestData.EndpointAsync(db, "asked-site"));
        string[] both = [PipelineEventTypes.RunFinished, PipelineEventTypes.ReleasePublished];
        await World.DbAsync(db => db.PipelineWebhookEndpoints.ExecuteUpdateAsync(s => s.SetProperty(e => e.Events, both)));

        var states = await StatesAsync(world.LinkId);
        states.GetProperty("fromRepository").GetBoolean().ShouldBeFalse();
        Named(states).ShouldBe(
        [
            ("build", "club-site", "ok"),
            ("build", "asked-site", "asked"),
            ("publish", "paused-site", "paused"),
            ("publish", "switched-off", "unavailable"),
            ("publish", "nobody", "unavailable"),
        ]);
        var counts = (await World["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{world.CaveId}/pipeline-projects"))
            .EnumerateArray().Single(l => l.GetProperty("id").GetGuid() == world.LinkId).GetProperty("webhooks");
        counts.GetProperty("named").GetInt32().ShouldBe(5);
        counts.GetProperty("asked").GetInt32().ShouldBe(1);
        counts.GetProperty("unavailable").GetInt32().ShouldBe(2);

        // A link that covers a protected cave sends nothing, whatever was allowed.
        var protectedCave = await World.CreateCaveAsync(locationProtected: true);
        var linkId = (await World.LinkAsync(protectedCave, World.Repository().Url)).GetProperty("id").GetGuid();
        await World.DbAsync(db => db.PipelineProjects.Where(p => p.Id == linkId).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.EventEndpoints, new LinkEventWiring(["club-site"], [], ["club-site"], ["club-site"]).ToJson())));
        Named(await StatesAsync(linkId)).ShouldBe([("build", "club-site", "protectedCave")]);
    }

    [Fact]
    public async Task A_trial_writes_no_wiring_and_tells_nobody()
    {
        await using var trials = await PipelineRightsWorld.CreateAsync(
            postgres.ConnectionString, compiler: new FakeSurveyCompiler { MapsFitFrom = 2000 });
        var caveId = await trials.CreateCaveAsync();
        var linkId = (await trials.LinkAsync(caveId, trials.Repository().Url,
            definition: PipelineEventWriterTests.Settings(afterBuild: ["club-site"]).Also(d => d["inputs"]!["scale"] = 500)))
            .GetProperty("id").GetGuid();
        var first = await trials.BuildAsync(linkId);
        await trials.RunBuildAsync(first);
        var told = await trials.DbAsync(db => db.PipelineEvents.CountAsync(e => e.PipelineProjectId == linkId));
        told.ShouldBe(1);

        // What an ordinary build would rewrite, the trial must leave as it is.
        var sentinel = new LinkEventWiring(["something-else"], [], ["club-site"], ["club-site"]).ToJson();
        await trials.DbAsync(db => db.PipelineProjects.Where(p => p.Id == linkId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.EventEndpoints, sentinel)));
        var asked = await trials["owner"].Client.PostAsJsonAsync($"/api/v1/pipeline-runs/{first}/trial", new { scale = 2000 });
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
        var trial = (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await trials.RunBuildAsync(trial);

        (await trials.DbAsync(db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == trial))).Status.ShouldBe(PipelineStatus.Succeeded);
        LinkEventWiring.Read(await trials.DbAsync(db => db.PipelineProjects.AsNoTracking().Where(p => p.Id == linkId).Select(p => p.EventEndpoints).SingleAsync()))
            .ToJson().ShouldBe(sentinel);
        (await trials.DbAsync(db => db.PipelineEvents.CountAsync(e => e.PipelineProjectId == linkId))).ShouldBe(told);
    }

    private Task<LinkEventWiring> WiringAsync(Guid linkId) => World.DbAsync(async db =>
        LinkEventWiring.Read(await db.PipelineProjects.AsNoTracking().Where(p => p.Id == linkId).Select(p => p.EventEndpoints).SingleAsync()));

    private Task<List<PipelineEvent>> EventsAsync(Guid linkId) =>
        World.DbAsync(db => db.PipelineEvents.AsNoTracking().Where(e => e.PipelineProjectId == linkId).OrderBy(e => e.Id).ToListAsync());

    private Task<List<AuditEntry>> AllowingsAsync(Guid linkId) =>
        World.DbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.LinkWebhookAllowed && a.EntityId == linkId.ToString())
            .OrderBy(a => a.Id).ToListAsync());

    private async Task<JsonElement> StatesAsync(Guid linkId)
    {
        var response = await World["owner"].Client.GetAsync($"/api/v1/pipeline-projects/{linkId}/webhooks");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static List<(string, string, string)> Named(JsonElement states) =>
        [.. states.GetProperty("named").EnumerateArray().Select(n => (
            n.GetProperty("kind").GetString()!, n.GetProperty("key").GetString()!, n.GetProperty("state").GetString()!))];
}

internal static class JsonObjectChanges
{
    /// <summary>Changes <paramref name="node"/> in place and answers it, for a document built in one expression.</summary>
    public static T Also<T>(this T node, Action<T> change)
    {
        change(node);
        return node;
    }
}
