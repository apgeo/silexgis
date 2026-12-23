// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Events;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Events;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// A publishing world whose installation may send to a local receiver: the development switch is on
/// so that <c>http</c> and <c>127.0.0.1</c> are allowed, the application's log is captured, and the
/// outbox's service is driven by hand — the worker never runs in tests.
/// </summary>
internal sealed class WebhookDeliveryWorld : IAsyncDisposable
{
    public const string Route = "/api/v1/admin/pipelines/webhooks";

    /// <summary>A path and a query that stand for a credential a receiver carries in its address.</summary>
    public const string SecretPath = "/hook/path-credential-never-logged";

    public const string SecretQuery = "token=query-credential-never-logged";

    private WebhookDeliveryWorld(PublishingWorld publishing, LocalWebhookReceiver receiver, LogCapture logs)
    {
        Publishing = publishing;
        Receiver = receiver;
        Logs = logs;
    }

    public PublishingWorld Publishing { get; }

    public PipelineRightsWorld World => Publishing.World;

    public LocalWebhookReceiver Receiver { get; }

    public LogCapture Logs { get; }

    public HttpClient Admin => World["admin"].Client;

    public string Address => Receiver.BaseUrl + SecretPath + "?" + SecretQuery;

    public static async Task<WebhookDeliveryWorld> CreateAsync(string connectionString)
    {
        var receiver = await LocalWebhookReceiver.StartAsync();
        var logs = new LogCapture();
        var publishing = await PublishingWorld.CreateAsync(connectionString, services =>
        {
            services.PostConfigure<PipelineOptions>(o => o.WebhookAllowInternalAddresses = true);
            services.AddSingleton<Serilog.Core.ILogEventSink>(logs);
        });
        var world = new WebhookDeliveryWorld(publishing, receiver, logs);

        // The class's tests share one database: each starts with no address and no outbox.
        await world.World.DbAsync(async db =>
        {
            await db.PipelineEvents.ExecuteDeleteAsync();
            await db.PipelineWebhookEndpoints.ExecuteDeleteAsync();
        });
        return world;
    }

    /// <summary>Defines an address of the whole installation through the route; answers its id and the secret shown once.</summary>
    public async Task<(Guid Id, string Secret)> EndpointAsync(string key, Guid? club = null, string? url = null)
    {
        var response = await Admin.PostAsJsonAsync(Route, new
        {
            key,
            name = "Invented site " + key,
            url = url ?? Address,
            events = new[] { PipelineEventTypes.RunFinished, PipelineEventTypes.ReleasePublished },
            scope = club is null ? "installation" : "club",
            cavingGroupId = club,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (created.GetProperty("endpoint").GetProperty("id").GetGuid(), created.GetProperty("secret").GetString()!);
    }

    /// <summary>Names and allows the keys for both kinds of event on the world's link.</summary>
    public Task WireAsync(params string[] keys) =>
        Publishing.UpdateLinkAsync(p => p.EventEndpoints = new LinkEventWiring(keys, keys, keys, keys).ToJson());

    /// <summary>
    /// Sends a check through the route; answers its delivery's id. The address's earlier checks are
    /// moved back past the interval between two checks first: a test that sends several is not
    /// about that interval, which has a test of its own.
    /// </summary>
    public async Task<Guid> PingAsync(Guid endpointId)
    {
        await World.DbAsync(db => db.PipelineEvents
            .Where(e => e.EndpointId == endpointId && e.Type == PipelineEventTypes.Ping)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.CreatedAt, e => e.CreatedAt - WebhookEndpointRules.CheckInterval)));
        var response = await Admin.PostAsync($"{Route}/{endpointId}/test", null);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deliveryId").GetGuid();
    }

    /// <summary>Runs one unit of the outbox's work in a scope of its own, as the worker does.</summary>
    public async Task<T> ServiceAsync<T>(Func<PipelineEventDeliveryService, Task<T>> work)
    {
        using var scope = Publishing.Services.CreateScope();
        return await work(scope.ServiceProvider.GetRequiredService<PipelineEventDeliveryService>());
    }

    /// <summary>Routes everything waiting to be routed.</summary>
    public async Task RouteAsync()
    {
        while (await ServiceAsync(s => s.RouteAsync(CancellationToken.None)) > 0)
        {
        }
    }

    /// <summary>Sends every delivery due now, one at a time; answers how many were taken.</summary>
    public async Task<int> DeliverDueAsync()
    {
        var taken = 0;
        while (await ServiceAsync(s => s.DeliverOneAsync(CancellationToken.None)))
        {
            taken++;
        }

        return taken;
    }

    /// <summary>Makes every pending delivery due now, as if its wait had passed.</summary>
    public Task MakeDueAsync() => World.DbAsync(db => db.PipelineWebhookDeliveries
        .Where(d => d.Status == PipelineWebhookDeliveryStatus.Pending)
        .ExecuteUpdateAsync(s => s.SetProperty(d => d.NotBefore, DateTimeOffset.UtcNow.AddSeconds(-1))));

    public Task<PipelineWebhookDelivery> DeliveryAsync(Guid id) =>
        World.DbAsync(db => db.PipelineWebhookDeliveries.AsNoTracking().SingleAsync(d => d.Id == id));

    public Task<List<PipelineWebhookDelivery>> DeliveriesAsync(Guid endpointId) =>
        World.DbAsync(db => db.PipelineWebhookDeliveries.AsNoTracking()
            .Where(d => d.PipelineWebhookEndpointId == endpointId).OrderBy(d => d.CreatedAt).ThenBy(d => d.Id).ToListAsync());

    public Task<PipelineWebhookEndpoint> EndpointRowAsync(Guid id) =>
        World.DbAsync(db => db.PipelineWebhookEndpoints.AsNoTracking().SingleAsync(e => e.Id == id));

    public Task ChangeEndpointAsync(Guid id, Action<PipelineWebhookEndpoint> change) => World.DbAsync(async db =>
    {
        var row = await db.PipelineWebhookEndpoints.SingleAsync(e => e.Id == id);
        change(row);
        await db.SaveChangesAsync();
    });

    /// <summary>Publishes an invented file once more; answers the publication's number.</summary>
    public async Task<int> PublishOnceAsync(string label)
    {
        var release = await Publishing.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes(label)));
        var published = await Publishing.PublishAsync(release.Number);
        return published.GetProperty("number").GetInt32();
    }

    public async ValueTask DisposeAsync()
    {
        await Publishing.DisposeAsync();
        await Receiver.DisposeAsync();
    }
}
