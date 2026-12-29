// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Events;

namespace SilexGis.Api.Tests;

/// <summary>
/// Nothing is told to an outside address about a repository of a protected cave: a link that covers
/// one is withheld — even with the address's own column set — and so is a delivery whose cave was
/// protected between routing and its next attempt, a build planned while the link covered a protected
/// cave it has since been unbound from, and a build whose list names a cave that is gone. An address
/// of another club gets no row at all. The deliveries page names the repository, and why a delivery
/// was withheld, only to a caller who may see the repository.
/// </summary>
/// <remarks>Every cave, repository, address and account is invented; the receiver is on this machine.</remarks>
public sealed class PipelineWebhookProtectionTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private WebhookDeliveryWorld w = null!;

    public async ValueTask InitializeAsync() => w = await WebhookDeliveryWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await w.DisposeAsync();

    [Fact]
    public async Task A_link_that_covers_a_protected_cave_is_withheld_whatever_the_addresss_column_says()
    {
        var (id, _) = await w.EndpointAsync("club-site");
        await w.ChangeEndpointAsync(id, e => e.ProtectedCaves = true);
        await w.WireAsync("club-site");
        await w.PublishOnceAsync("atlas 1");
        await ProtectAsync(w.Publishing.CaveId);

        await w.RouteAsync();
        await w.DeliverDueAsync();

        w.Receiver.Received.ShouldBeEmpty();
        var row = (await w.DeliveriesAsync(id)).ShouldHaveSingleItem();
        row.Status.ShouldBe(PipelineWebhookDeliveryStatus.Withheld);
        row.ErrorCode.ShouldBe(DataOutCodes.Webhook.CaveProtected);
        row.Body.ShouldBeNull();
    }

    [Fact]
    public async Task A_cave_protected_between_routing_and_a_retry_withholds_the_delivery_and_clears_its_message()
    {
        var (id, _) = await w.EndpointAsync("club-site");
        await w.WireAsync("club-site");
        await w.PublishOnceAsync("atlas 1");
        await w.RouteAsync();
        w.Receiver.Answer = _ => new ReceiverAnswer(503);
        await w.DeliverDueAsync();
        var waiting = (await w.DeliveriesAsync(id)).ShouldHaveSingleItem();
        waiting.Status.ShouldBe(PipelineWebhookDeliveryStatus.Pending);
        waiting.Body.ShouldNotBeNull();

        await ProtectAsync(w.Publishing.CaveId);
        await w.MakeDueAsync();
        w.Receiver.Answer = _ => new ReceiverAnswer(200);
        await w.DeliverDueAsync();

        w.Receiver.Received.Count.ShouldBe(1);
        var row = await w.DeliveryAsync(waiting.Id);
        row.Status.ShouldBe(PipelineWebhookDeliveryStatus.Withheld);
        row.ErrorCode.ShouldBe(DataOutCodes.Webhook.CaveProtected);
        row.Body.ShouldBeNull();
        row.Attempts.ShouldBe(1);
    }

    [Fact]
    public async Task A_build_planned_while_the_link_covered_a_protected_cave_it_has_since_left_is_withheld()
    {
        var (id, _) = await w.EndpointAsync("club-site");
        await w.WireAsync("club-site");
        var protectedCave = await w.World.CreateCaveAsync(locationProtected: true);
        await FinishedBuildAsync(coveredBesides: protectedCave);

        await w.RouteAsync();
        await w.DeliverDueAsync();

        w.Receiver.Received.ShouldBeEmpty();
        var row = (await w.DeliveriesAsync(id)).ShouldHaveSingleItem();
        row.Status.ShouldBe(PipelineWebhookDeliveryStatus.Withheld);
        row.ErrorCode.ShouldBe(DataOutCodes.Webhook.CaveProtected);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cave_another_link_brought_into_a_hosted_repository_counts_as_the_links_own_do(bool locationProtected)
    {
        var (id, _) = await w.EndpointAsync("club-site");
        await w.WireAsync("club-site");
        await FinishedBuildAsync(coveredBesides: null);
        var other = await w.World.CreateCaveAsync(locationProtected: locationProtected);
        var name = $"shared-{Guid.NewGuid():N}";
        await w.World.DbAsync(async db =>
        {
            db.GitHostedRepositories.Add(new GitHostedRepository { Name = name });
            db.GitHostedRepositoryCaves.Add(new GitHostedRepositoryCave { RepositoryName = name, CaveFeatureId = w.Publishing.CaveId });
            db.GitHostedRepositoryCaves.Add(new GitHostedRepositoryCave { RepositoryName = name, CaveFeatureId = other });
            await db.SaveChangesAsync();
        });
        await w.Publishing.UpdateLinkAsync(p => p.HostedRepository = name);

        await w.RouteAsync();
        await w.DeliverDueAsync();

        w.Receiver.Received.Count.ShouldBe(locationProtected ? 0 : 1);
        var row = (await w.DeliveriesAsync(id)).ShouldHaveSingleItem();
        row.Status.ShouldBe(locationProtected ? PipelineWebhookDeliveryStatus.Withheld : PipelineWebhookDeliveryStatus.Delivered);
        row.ErrorCode.ShouldBe(locationProtected ? DataOutCodes.Webhook.CaveProtected : null);
    }

    [Fact]
    public async Task A_build_whose_list_names_a_cave_that_is_gone_is_withheld()
    {
        var (id, _) = await w.EndpointAsync("club-site");
        await w.WireAsync("club-site");
        await FinishedBuildAsync(coveredBesides: Guid.CreateVersion7());

        await w.RouteAsync();
        await w.DeliverDueAsync();

        w.Receiver.Received.ShouldBeEmpty();
        (await w.DeliveriesAsync(id)).ShouldHaveSingleItem().ErrorCode.ShouldBe(DataOutCodes.Webhook.CaveProtected);
    }

    [Fact]
    public async Task A_build_of_a_link_of_open_caves_only_is_told()
    {
        // The positive half of the three above: the same build with nothing protected goes.
        var (id, _) = await w.EndpointAsync("club-site");
        await w.WireAsync("club-site");
        await FinishedBuildAsync(coveredBesides: null);

        await w.RouteAsync();
        await w.DeliverDueAsync();

        w.Receiver.Received.ShouldHaveSingleItem().Headers["X-SilexGIS-Event"].ShouldBe(PipelineEventTypes.RunFinished);
        (await w.DeliveriesAsync(id)).ShouldHaveSingleItem().Status.ShouldBe(PipelineWebhookDeliveryStatus.Delivered);
    }

    [Fact]
    public async Task An_address_of_another_club_gets_no_row()
    {
        var created = await w.Admin.PostAsJsonAsync("/api/v1/caving-groups", new
        {
            name = $"Other Invented Club {Guid.NewGuid():N}"[..30],
            description = (string?)null,
            website = (string?)null,
        });
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var otherClub = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var (theirs, _) = await w.EndpointAsync("their-site", club: otherClub);
        var (ours, _) = await w.EndpointAsync("our-site", club: w.World.ClubId);
        await w.Publishing.UpdateLinkAsync(p => p.CavingGroupId = w.World.ClubId);
        await w.WireAsync("their-site", "our-site");
        await w.PublishOnceAsync("atlas 1");

        await w.RouteAsync();

        (await w.DeliveriesAsync(theirs)).ShouldBeEmpty();
        (await w.DeliveriesAsync(ours)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task The_deliveries_page_names_the_repository_and_why_only_to_a_caller_who_may_see_it()
    {
        var (id, _) = await w.EndpointAsync("club-site");
        await w.WireAsync("club-site");
        await w.PublishOnceAsync("atlas 1");
        await ProtectAsync(w.Publishing.CaveId);
        await w.RouteAsync();
        var check = await w.PingAsync(id);

        var reader = await w.World.AddAsync("settings-reader", GlobalRoles.Viewer);
        await w.World.DbAsync(async db =>
        {
            db.AccessEntries.Add(new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User,
                SubjectId = reader.Id,
                Effect = AccessEffect.Allow,
                Domain = AccessDomain.Settings,
                Actions = AccessAction.Read,
                ScopeKind = AccessScopeKind.All,
            });
            await db.SaveChangesAsync();
        });

        var full = await PageAsync(w.Admin, id);
        var withheld = full.Single(d => d.GetProperty("eventType").GetString() == PipelineEventTypes.ReleasePublished);
        withheld.GetProperty("status").GetString().ShouldBe("withheld");
        withheld.GetProperty("errorCode").GetString().ShouldBe(DataOutCodes.Webhook.CaveProtected);
        withheld.GetProperty("projectId").GetGuid().ShouldBe(w.Publishing.LinkId);
        withheld.GetProperty("projectName").GetString().ShouldNotBeNullOrEmpty();

        var limited = await PageAsync(reader.Client, id);
        limited.Count.ShouldBe(2);
        var hidden = limited.Single(d => d.GetProperty("eventType").GetString() == PipelineEventTypes.ReleasePublished);
        hidden.GetProperty("status").GetString().ShouldBe("withheld");
        hidden.GetProperty("errorCode").ValueKind.ShouldBe(JsonValueKind.Null);
        hidden.GetProperty("projectId").ValueKind.ShouldBe(JsonValueKind.Null);
        hidden.GetProperty("projectName").ValueKind.ShouldBe(JsonValueKind.Null);
        limited.Single(d => d.GetProperty("eventType").GetString() == PipelineEventTypes.Ping)
            .GetProperty("id").GetGuid().ShouldBe(check);

        // A reader of the settings may read; one without them may not.
        var stranger = await w.World.AddAsync("stranger", GlobalRoles.Viewer);
        (await stranger.Client.GetAsync($"{WebhookDeliveryWorld.Route}/{id}/deliveries")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await w.Admin.GetAsync($"{WebhookDeliveryWorld.Route}/{Guid.NewGuid()}/deliveries")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private static async Task<List<JsonElement>> PageAsync(HttpClient client, Guid endpointId)
    {
        var response = await client.GetAsync($"{WebhookDeliveryWorld.Route}/{endpointId}/deliveries");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var page = await response.Content.ReadFromJsonAsync<JsonElement>();
        return [.. page.GetProperty("items").EnumerateArray()];
    }

    /// <summary>Protects a cave's location as its own root.</summary>
    private Task ProtectAsync(Guid caveId) => w.World.DbAsync(db => db.Features.Where(f => f.Id == caveId)
        .ExecuteUpdateAsync(s => s.SetProperty(f => f.LocationProtected, true).SetProperty(f => f.IsProtectedEffective, true)));

    /// <summary>
    /// A build of the link that ended, with <paramref name="coveredBesides"/> on its own list of caves
    /// beside the link's — as if it was planned while the link covered that cave too.
    /// </summary>
    private async Task FinishedBuildAsync(Guid? coveredBesides)
    {
        // Named in the link's settings, which is what a build plans from: wiring written straight
        // into the row would be replaced by the definition's own lists when the build is planned.
        await PipelineEventWriterTests.SaveSettingsAsync(w.World, w.Publishing.LinkId, afterBuild: ["club-site"]);
        var run = await w.World.BuildAsync(w.Publishing.LinkId);
        await w.World.RunBuildAsync(run);
        if (coveredBesides is { } extra)
        {
            await w.World.DbAsync(db => db.PipelineRuns.Where(r => r.Id == run)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.CoveredCaves, new[] { w.Publishing.CaveId, extra })));
        }

        (await w.World.DbAsync(db => db.PipelineEvents.AsNoTracking()
                .CountAsync(e => e.PipelineProjectId == w.Publishing.LinkId && e.Type == PipelineEventTypes.RunFinished)))
            .ShouldBe(1);
    }
}
