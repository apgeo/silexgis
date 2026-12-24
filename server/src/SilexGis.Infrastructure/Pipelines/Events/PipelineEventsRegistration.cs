// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SilexGis.Infrastructure.Net;
using SilexGis.Infrastructure.Notifications;

namespace SilexGis.Infrastructure.Pipelines.Events;

/// <summary>
/// The services that tell outside addresses about a linked repository: the delivery of its events,
/// the sender, and the worker that drives them.
/// </summary>
public static class PipelineEventsRegistration
{
    public static IServiceCollection AddPipelineEvents(this IServiceCollection services)
    {
        // No redirects: an address that answers "go over there" would otherwise carry a signed
        // message to an address nobody checked. No proxy: the internal-address check runs on the
        // connection the handler opens, which through a proxy is the proxy's. And no logging of
        // the client's own — the address is often a credential, in its path or its query, and the
        // house's clients log every address they send to unless told otherwise.
        services.AddHttpClient(WebhookSender.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(sp => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                ConnectCallback = sp.GetRequiredService<IOptions<PipelineOptions>>().Value.WebhookAllowInternalAddresses
                    ? null
                    : PublicAddressConnector.NotTo(
                        PublicAddressConnector.OwnHost(NotificationLinks.SiteUrl(sp.GetRequiredService<IConfiguration>()))),
            })
            .RemoveAllLoggers();
        services.AddScoped<WebhookSender>();
        services.AddScoped<PipelineEventDeliveryService>();
        services.AddHostedService<PipelineEventWorker>();
        return services;
    }
}
