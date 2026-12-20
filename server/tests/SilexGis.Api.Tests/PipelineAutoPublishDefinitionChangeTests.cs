// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Infrastructure.Pipelines.Publishing;

namespace SilexGis.Api.Tests;

/// <summary>
/// A change of what a linked repository builds, while its builds are published automatically in
/// one person's name: made by anybody else, it either switches automatic publishing off or — when
/// the person making it could publish everything themselves — moves the name to them with nothing
/// agreed to; made by that person, it changes nothing. Whoever it ran as is told, and the audit
/// trail keeps the change.
/// </summary>
/// <remarks>
/// Automatic publishing is set on the link's row as its own route will leave it; every change is
/// made through the routes that change a link. Every account, cave and repository is invented.
/// </remarks>
public sealed class PipelineAutoPublishDefinitionChangeTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const int FitsFrom = 2000;

    private static readonly string[] Agreed = ["createDocument", "currentModel"];

    private PipelineRightsWorld world = null!;

    public async ValueTask InitializeAsync() => world = await PipelineRightsWorld.CreateAsync(
        postgres.ConnectionString, compiler: new FakeSurveyCompiler { MapsFitFrom = FitsFrom });

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task An_editor_who_may_not_publish_changes_the_settings_and_automatic_publishing_is_switched_off_and_its_publisher_told()
    {
        var (linkId, caveId, url) = await PublishingAutomaticallyAsAnaAsync();
        var bogdan = await world.AddAsync("bogdan", GlobalRoles.Editor);

        var changed = await bogdan.Client.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{linkId}", Body(url, DefaultSettings.Document(scale: 1000)));

        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
        (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("autoPublish").GetString().ShouldBe("switchedOff");
        var link = await LinkRowAsync(linkId);
        link.PublishMode.ShouldBe(PipelinePublishMode.Manual);
        link.AutoPublishBy.ShouldBeNull();
        link.AutoPublishSince.ShouldBeNull();
        link.AutoPublishPowers.ShouldBeEmpty();
        (await NoticesAsync(world["owner"].Id, caveId)).ShouldBe([MessageTemplateCatalog.NotifyPipelineAutoPublishSwitchedOff]);
        (await NoticesAsync(bogdan.Id, caveId)).ShouldBeEmpty();
        (await AuditAsync(linkId)).ShouldBe([(bogdan.Id, world["owner"].Id.ToString(), (string?)null, "EveryBuild", "Manual")]);
    }

    [Fact]
    public async Task A_second_publisher_changes_the_source_and_becomes_the_name_with_nothing_agreed_to()
    {
        var (linkId, caveId, url) = await PublishingAutomaticallyAsAnaAsync();
        var carmen = await world.AddAsync("carmen", GlobalRoles.Editor);
        await GivePublishAsync(linkId, carmen.Id);
        var before = (await LinkRowAsync(linkId)).AutoPublishSince;

        var changed = await carmen.Client.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{linkId}", Body(url, DefaultSettings.Document(), branch: "other"));

        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
        (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("autoPublish").GetString().ShouldBe("takenOver");
        var link = await LinkRowAsync(linkId);
        link.PublishMode.ShouldBe(PipelinePublishMode.EveryBuild);
        link.AutoPublishBy.ShouldBe(carmen.Id);
        link.AutoPublishSince.ShouldNotBeNull().ShouldBeGreaterThan(before!.Value);
        link.AutoPublishPowers.ShouldBeEmpty();
        (await NoticesAsync(world["owner"].Id, caveId)).ShouldBe([MessageTemplateCatalog.NotifyPipelineAutoPublishTakenOver]);
        (await AuditAsync(linkId)).ShouldBe([(carmen.Id, world["owner"].Id.ToString(), carmen.Id.ToString(), "EveryBuild", "EveryBuild")]);
    }

    [Fact]
    public async Task A_publisher_who_may_not_change_the_cave_changes_the_settings_and_automatic_publishing_is_switched_off()
    {
        // Publish on the link without Write on the cave is not enough to take the name: the name
        // must be somebody who could publish every target.
        var (linkId, caveId, url) = await PublishingAutomaticallyAsAnaAsync();
        var dan = await world.AddAsync("dan", GlobalRoles.Viewer);
        await GivePublishAsync(linkId, dan.Id, "read, write, share");

        var changed = await dan.Client.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{linkId}", Body(url, DefaultSettings.Document(scale: 1000)));

        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
        (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("autoPublish").GetString().ShouldBe("switchedOff");
        (await LinkRowAsync(linkId)).AutoPublishBy.ShouldBeNull();
        (await NoticesAsync(world["owner"].Id, caveId)).ShouldBe([MessageTemplateCatalog.NotifyPipelineAutoPublishSwitchedOff]);
    }

    [Fact]
    public async Task The_publisher_changing_the_settings_themselves_changes_nothing()
    {
        var (linkId, caveId, url) = await PublishingAutomaticallyAsAnaAsync();
        var before = await LinkRowAsync(linkId);

        var changed = await world["owner"].Client.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{linkId}", Body(url, DefaultSettings.Document(scale: 1000), branch: "other"));

        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
        (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("autoPublish").GetString().ShouldBe("unchanged");
        var link = await LinkRowAsync(linkId);
        link.PublishMode.ShouldBe(PipelinePublishMode.EveryBuild);
        link.AutoPublishBy.ShouldBe(world["owner"].Id);
        link.AutoPublishSince.ShouldBe(before.AutoPublishSince);
        link.AutoPublishPowers.ShouldBe(Agreed);
        (await NoticesAsync(world["owner"].Id, caveId)).ShouldBeEmpty();
        (await AuditAsync(linkId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_change_that_leaves_what_is_built_as_it_was_changes_nothing()
    {
        // The name and watching decide nothing of what is built; nor do the same settings sent again.
        var (linkId, caveId, url) = await PublishingAutomaticallyAsAnaAsync();
        var bogdan = await world.AddAsync("bogdan", GlobalRoles.Editor);

        var renamed = await bogdan.Client.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{linkId}", Body(url, DefaultSettings.Document(), name: "Renamed invented repository", watching: true));

        renamed.StatusCode.ShouldBe(HttpStatusCode.OK, await renamed.Content.ReadAsStringAsync());
        (await renamed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("autoPublish").GetString().ShouldBe("unchanged");
        (await LinkRowAsync(linkId)).AutoPublishBy.ShouldBe(world["owner"].Id);
        (await NoticesAsync(world["owner"].Id, caveId)).ShouldBeEmpty();
        (await AuditAsync(linkId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Taking_a_trial_builds_scale_is_a_change_of_the_settings()
    {
        var (linkId, caveId, _) = await PublishingAutomaticallyAsAnaAsync(DefaultSettings.Document(scale: 500));
        var bogdan = await world.AddAsync("bogdan", GlobalRoles.Editor);
        var first = await world.BuildAsync(linkId);
        await world.RunBuildAsync(first);
        var tried = await world["owner"].Client.PostAsJsonAsync($"/api/v1/pipeline-runs/{first}/trial", new { scale = FitsFrom });
        tried.StatusCode.ShouldBe(HttpStatusCode.Accepted, await tried.Content.ReadAsStringAsync());
        var trial = (await tried.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await world.RunBuildAsync(trial);

        var used = await bogdan.Client.PostAsync($"/api/v1/pipeline-runs/{trial}/scale-change", null);

        used.StatusCode.ShouldBe(HttpStatusCode.OK, await used.Content.ReadAsStringAsync());
        (await used.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("autoPublish").GetString().ShouldBe("switchedOff");
        (await LinkRowAsync(linkId)).PublishMode.ShouldBe(PipelinePublishMode.Manual);
        (await NoticesAsync(world["owner"].Id, caveId)).ShouldBe([MessageTemplateCatalog.NotifyPipelineAutoPublishSwitchedOff]);
    }

    [Fact]
    public async Task Publishing_by_hand_a_change_by_anybody_changes_nothing_of_the_mode()
    {
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, repository.Url)).GetProperty("id").GetGuid();
        var bogdan = await world.AddAsync("bogdan", GlobalRoles.Editor);

        var changed = await bogdan.Client.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{linkId}", Body(repository.Url, DefaultSettings.Document(scale: 1000)));

        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
        (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("autoPublish").GetString().ShouldBe("unchanged");
        (await LinkRowAsync(linkId)).PublishMode.ShouldBe(PipelinePublishMode.Manual);
        (await AuditAsync(linkId)).ShouldBeEmpty();
    }

    /// <summary>
    /// A link of the owner, Ana, who was given Publish on it and publishes it automatically, every
    /// build, with two powers agreed to — as switching the mode on leaves the row.
    /// </summary>
    private async Task<(Guid LinkId, Guid CaveId, string Url)> PublishingAutomaticallyAsAnaAsync(
        System.Text.Json.Nodes.JsonObject? settings = null)
    {
        var repository = world.Repository();
        var caveId = await world.CreateCaveAsync();
        var created = await world["owner"].Client.PostAsJsonAsync(
            $"/api/v1/caves/{caveId}/pipeline-projects", Body(repository.Url, settings ?? DefaultSettings.Document()));
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var linkId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await GivePublishAsync(linkId, world["owner"].Id);
        await world.DbAsync(db => db.PipelineProjects.Where(p => p.Id == linkId).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.PublishMode, PipelinePublishMode.EveryBuild)
            .SetProperty(p => p.AutoPublishBy, world["owner"].Id)
            .SetProperty(p => p.AutoPublishSince, DateTimeOffset.UtcNow.AddDays(-1))
            .SetProperty(p => p.AutoPublishPowers, Agreed)));

        // The fixture: the owner was given Publish, and says so.
        var listed = await world["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/pipeline-projects");
        listed.EnumerateArray().Single().GetProperty("can").GetProperty("publish").GetBoolean().ShouldBeTrue();
        return (linkId, caveId, repository.Url);
    }

    /// <summary>
    /// Adds a rule on the link giving <paramref name="userId"/> <paramref name="actions"/>, keeping
    /// the rules already written there — the owner writes it, as the link's access dialog does.
    /// </summary>
    private async Task GivePublishAsync(Guid linkId, Guid userId, string actions = "read, share")
    {
        var existing = await world["owner"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/objects/pipelineProject/{linkId}/access");
        var entries = existing.EnumerateArray()
            .Select(e => (
                Subject: e.GetProperty("subjectId").GetGuid(),
                Actions: e.GetProperty("actions").GetString()!,
                Effect: e.GetProperty("effect").GetString()!))
            .Append((userId, actions, "allow"))
            .ToArray();
        var response = await world.GrantAsync("owner", "pipelineProject", linkId, entries);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static object Body(
        string url, System.Text.Json.Nodes.JsonObject definition, string branch = "main", string name = "Invented repository",
        bool watching = false) => new
        {
            name,
            repositoryUrl = url,
            branch,
            definition,
            watching,
        };

    private Task<PipelineProject> LinkRowAsync(Guid linkId) =>
        world.DbAsync(db => db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == linkId));

    private Task<List<string>> NoticesAsync(Guid recipient, Guid caveId) =>
        world.DbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.RecipientUserId == recipient && n.TargetId == caveId && n.TemplateKey.StartsWith("notify.pipeline-auto-publish"))
            .Select(n => n.TemplateKey)
            .ToListAsync());

    /// <summary>The audit rows of the rule on the link: who, the name before and after, the mode before and after.</summary>
    private async Task<List<(Guid? Actor, string? OldName, string? NewName, string? OldMode, string? NewMode)>> AuditAsync(Guid linkId)
    {
        var rows = await world.DbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == PipelineAutoPublish.AuditEntityType && a.EntityId == linkId.ToString() && a.Changes != null)
            .OrderBy(a => a.Id)
            .Select(a => new { a.UserId, a.Changes })
            .ToListAsync());
        // The link's other audit rows (its visibility, its owner) are told apart by what they changed.
        return [.. rows.Where(r => r.Changes!.Contains("\"autoPublishBy\"", StringComparison.Ordinal)).Select(r =>
        {
            using var changes = JsonDocument.Parse(r.Changes!);
            var by = changes.RootElement.GetProperty("autoPublishBy");
            var mode = changes.RootElement.GetProperty("publishMode");
            return (r.UserId, by.GetProperty("old").GetString(), by.GetProperty("new").GetString(),
                mode.GetProperty("old").GetString(), mode.GetProperty("new").GetString());
        })];
    }
}
