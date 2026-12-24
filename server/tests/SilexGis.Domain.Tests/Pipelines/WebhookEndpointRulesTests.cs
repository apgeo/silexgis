// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Events;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>
/// Whether an outside address may be told about a link's event: there and switched on, taking the
/// type, admitting the link by its scope, and no judged cave protected — the last held closed by a
/// constant whatever the address's own column says. A pause is not asked here.
/// </summary>
public sealed class WebhookEndpointRulesTests
{
    private static readonly Guid Club = Guid.CreateVersion7();
    private static readonly Guid OtherClub = Guid.CreateVersion7();

    private static PipelineProject Link(Guid? club = null) =>
        new() { Name = "invented survey", RepositoryUrl = "", Branch = "main", CavingGroupId = club };

    private static PipelineWebhookEndpoint Endpoint(
        PipelineWebhookScope scope = PipelineWebhookScope.Club, Guid? club = null, bool active = true, string[]? events = null) =>
        new()
        {
            Key = "club-site",
            Name = "Invented club site",
            Url = "https://203.0.113.10/hook",
            ProtectedSecret = "protected",
            Scope = scope,
            CavingGroupId = scope == PipelineWebhookScope.Club ? club ?? Club : null,
            Active = active,
            Events = events ?? [PipelineEventTypes.RunFinished, PipelineEventTypes.ReleasePublished],
        };

    [Fact]
    public void Each_of_the_four_conditions_is_asked()
    {
        var link = Link(Club);
        WebhookEndpointRules.Admits(Endpoint(), link, PipelineEventTypes.ReleasePublished, false).ShouldBeTrue();

        WebhookEndpointRules.Admits(null, link, PipelineEventTypes.ReleasePublished, false).ShouldBeFalse();
        WebhookEndpointRules.Admits(Endpoint(active: false), link, PipelineEventTypes.ReleasePublished, false).ShouldBeFalse();
        WebhookEndpointRules.Admits(Endpoint(events: [PipelineEventTypes.RunFinished]), link, PipelineEventTypes.ReleasePublished, false).ShouldBeFalse();
        WebhookEndpointRules.Admits(Endpoint(club: OtherClub), link, PipelineEventTypes.ReleasePublished, false).ShouldBeFalse();
        WebhookEndpointRules.Admits(Endpoint(), link, PipelineEventTypes.ReleasePublished, true).ShouldBeFalse();
    }

    [Fact]
    public void A_link_with_no_club_is_admitted_by_an_address_of_the_whole_installation_only()
    {
        var link = Link(null);
        WebhookEndpointRules.ScopeAdmits(Endpoint(), link).ShouldBeFalse();
        WebhookEndpointRules.ScopeAdmits(Endpoint(PipelineWebhookScope.Installation), link).ShouldBeTrue();
        WebhookEndpointRules.ScopeAdmits(Endpoint(PipelineWebhookScope.Installation), Link(OtherClub)).ShouldBeTrue();
    }

    [Fact]
    public void A_protected_cave_is_never_admitted_while_nothing_offers_it_whatever_the_column_says()
    {
        WebhookEndpointRules.ProtectedCaveEndpointsOffered.ShouldBeFalse();
        var trusted = Endpoint();
        trusted.ProtectedCaves = true;
        WebhookEndpointRules.Admits(trusted, Link(Club), PipelineEventTypes.RunFinished, coversProtectedCave: true).ShouldBeFalse();
        WebhookEndpointRules.ProtectionAdmits(trusted, true).ShouldBeFalse();
        WebhookEndpointRules.ProtectionAdmits(trusted, false).ShouldBeTrue();
    }

    [Fact]
    public void A_paused_address_is_admitted_because_the_pause_is_the_routers_to_judge()
    {
        var paused = Endpoint();
        paused.PausedCode = "pipeline_webhook.gone";
        paused.PausedSince = DateTimeOffset.UnixEpoch;
        WebhookEndpointRules.Admits(paused, Link(Club), PipelineEventTypes.ReleasePublished, false).ShouldBeTrue();
    }

    [Fact]
    public void A_check_is_taken_by_every_address_whatever_its_events()
    {
        WebhookEndpointRules.Takes(Endpoint(events: [PipelineEventTypes.RunFinished]), PipelineEventTypes.Ping).ShouldBeTrue();
        WebhookEndpointRules.Takes(Endpoint(events: []), PipelineEventTypes.ReleasePublished).ShouldBeFalse();
    }
}
