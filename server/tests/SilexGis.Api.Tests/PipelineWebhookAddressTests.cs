// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Events;
using SilexGis.Infrastructure.Net;
using SilexGis.Infrastructure.Pipelines.Events;

namespace SilexGis.Api.Tests;

/// <summary>
/// Where a message may go: the connection step refuses a name that resolves inside the server's
/// network — tested at its own seam, with a resolver the test gives, so no name is looked up — and an
/// address inside is refused at send by the real client even when it was stored; <c>http</c> is
/// refused without the development switch, at save and at send.
/// </summary>
/// <remarks>Every address is a literal of a documentation range or of this machine, or a name the test's resolver answers.</remarks>
public sealed class PipelineWebhookAddressTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Route = "/api/v1/admin/pipelines/webhooks";
    private PipelineRightsWorld world = null!;

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString);
        await world.DbAsync(async db =>
        {
            await db.PipelineEvents.ExecuteDeleteAsync();
            await db.PipelineWebhookEndpoints.ExecuteDeleteAsync();
        });
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Theory]
    [InlineData("10.1.2.3")]
    [InlineData("169.254.169.254")]
    [InlineData("192.0.0.170")]
    [InlineData("198.18.0.1")]
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2")]
    [InlineData("fd00::1")]
    public async Task The_connection_step_refuses_a_name_that_resolves_inside(string inside)
    {
        var asked = new List<string>();
        Task<IPAddress[]> Resolve(string host, CancellationToken ct)
        {
            asked.Add(host);
            return Task.FromResult(new[] { IPAddress.Parse("203.0.113.10"), IPAddress.Parse(inside) });
        }

        await Should.ThrowAsync<InternalAddressException>(async () =>
            await PublicAddressConnector.ConnectAsync(new DnsEndPoint("hooks.invented.test", 443), Resolve, CancellationToken.None));
        asked.ShouldBe(["hooks.invented.test"]);
    }

    [Fact]
    public async Task The_connection_step_refuses_a_name_that_resolves_to_nothing_and_a_literal_inside_without_asking()
    {
        await Should.ThrowAsync<InternalAddressException>(async () =>
            await PublicAddressConnector.ConnectAsync(
                new DnsEndPoint("hooks.invented.test", 443), (_, _) => Task.FromResult(Array.Empty<IPAddress>()), CancellationToken.None));
        await Should.ThrowAsync<InternalAddressException>(async () =>
            await PublicAddressConnector.ConnectAsync(
                new DnsEndPoint("127.0.0.1", 443), (_, _) => throw new InvalidOperationException("a literal is not looked up"), CancellationToken.None));
    }

    [Fact]
    public async Task An_address_inside_that_was_stored_is_refused_at_send_by_the_real_client()
    {
        await using var receiver = await LocalWebhookReceiver.StartAsync();
        var endpoint = await world.DbAsync(db => DataOutTestData.EndpointAsync(db, "inside-site", url: "https://203.0.113.10/hook"));
        await world.DbAsync(db => db.PipelineWebhookEndpoints.Where(e => e.Id == endpoint.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Url, receiver.BaseUrl.Replace("http://", "https://", StringComparison.Ordinal) + "/hook")
                .SetProperty(e => e.ProtectedSecret, Protector().Protect(WebhookSecrets.New()))));
        var delivery = await PingAsync(endpoint.Id);

        await DeliverAsync();

        receiver.Received.ShouldBeEmpty();
        var row = await world.DbAsync(db => db.PipelineWebhookDeliveries.AsNoTracking().SingleAsync(d => d.Id == delivery));
        row.Status.ShouldBe(PipelineWebhookDeliveryStatus.Dead);
        row.ErrorCode.ShouldBe(DataOutCodes.Webhook.AddressInternal);
    }

    [Fact]
    public async Task Http_is_refused_without_the_development_switch_at_save_and_at_send()
    {
        var saved = await world["admin"].Client.PostAsJsonAsync(Route, new
        {
            key = "plain-site",
            name = "Plain site",
            url = "http://203.0.113.10/hook",
            events = new[] { PipelineEventTypes.ReleasePublished },
            scope = "installation",
        });
        saved.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe(DataOutCodes.Webhook.AddressInvalid);

        // Stored while the switch was on, and the switch is off now: not sent.
        var endpoint = await world.DbAsync(db => DataOutTestData.EndpointAsync(db, "plain-site", url: "http://203.0.113.10/hook"));
        await world.DbAsync(db => db.PipelineWebhookEndpoints.Where(e => e.Id == endpoint.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.ProtectedSecret, Protector().Protect(WebhookSecrets.New()))));
        var delivery = await PingAsync(endpoint.Id);
        await DeliverAsync();
        var row = await world.DbAsync(db => db.PipelineWebhookDeliveries.AsNoTracking().SingleAsync(d => d.Id == delivery));
        row.Status.ShouldBe(PipelineWebhookDeliveryStatus.Dead);
        row.ErrorCode.ShouldBe(DataOutCodes.Webhook.AddressInvalid);
    }

    [Fact]
    public async Task The_installations_own_public_address_is_refused_by_name_and_by_what_it_resolves_to()
    {
        // The installation's own name, in any case and with a trailing dot, is its own address; so is
        // another name, or a literal, that reaches an address the installation's own name resolves to.
        Task<IPAddress[]> Resolve(string host, CancellationToken ct) => Task.FromResult(host switch
        {
            "silexgis.invented.test" => new[] { IPAddress.Parse("203.0.113.7") },
            "alias.invented.test" => [IPAddress.Parse("203.0.113.9"), IPAddress.Parse("203.0.113.7")],
            _ => [IPAddress.Parse("203.0.113.10")],
        });
        const string Own = "silexgis.invented.test";

        (await PublicAddressConnector.PointsAtOwnAsync("SILEXGIS.invented.test.", Own, Resolve, CancellationToken.None)).ShouldBeTrue();
        (await PublicAddressConnector.PointsAtOwnAsync("alias.invented.test", Own, Resolve, CancellationToken.None)).ShouldBeTrue();
        (await PublicAddressConnector.PointsAtOwnAsync("203.0.113.7", Own, Resolve, CancellationToken.None)).ShouldBeTrue();
        (await PublicAddressConnector.PointsAtOwnAsync("hooks.invented.test", Own, Resolve, CancellationToken.None)).ShouldBeFalse();
        (await PublicAddressConnector.PointsAtOwnAsync("hooks.invented.test", null, Resolve, CancellationToken.None)).ShouldBeFalse();

        await Should.ThrowAsync<InternalAddressException>(async () =>
            await PublicAddressConnector.ConnectAsync(new DnsEndPoint("alias.invented.test", 443), Resolve, Own, CancellationToken.None));
        await Should.ThrowAsync<InternalAddressException>(async () =>
            await PublicAddressConnector.ConnectAsync(new DnsEndPoint("203.0.113.7", 443), Resolve, Own, CancellationToken.None));
    }

    private IWebhookSecretProtector Protector() => world.Factory.Services.GetRequiredService<IWebhookSecretProtector>();

    private async Task<Guid> PingAsync(Guid endpointId)
    {
        var response = await world["admin"].Client.PostAsync($"{Route}/{endpointId}/test", null);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deliveryId").GetGuid();
    }

    private async Task DeliverAsync()
    {
        using var scope = world.Factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<PipelineEventDeliveryService>();
        while (await service.DeliverOneAsync(CancellationToken.None))
        {
        }
    }
}
