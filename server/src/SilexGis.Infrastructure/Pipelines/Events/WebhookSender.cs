// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using SilexGis.Domain.Pipelines.Events;
using SilexGis.Infrastructure.Net;

namespace SilexGis.Infrastructure.Pipelines.Events;

/// <summary>One message, ready to send: where, what, and the headers that go with it.</summary>
/// <param name="Url">The outside address, whole.</param>
/// <param name="Body">The rendered message.</param>
/// <param name="EventType">The event's type, for its header.</param>
/// <param name="EventId">The event's id, for its header.</param>
/// <param name="DeliveryId">The delivery's id, the same at every attempt.</param>
/// <param name="Signature">The signature header's value.</param>
public sealed record WebhookRequest(string Url, string Body, string EventType, Guid EventId, Guid DeliveryId, string Signature);

/// <summary>How an attempt ended: the answer's status, or the failure when there was no answer.</summary>
public sealed record WebhookSendResult(int? Status, WebhookFailure Failure);

/// <summary>
/// Sends one message to an outside address and reports only the answer's status, or why there was
/// none. The answer's body is not read: nothing an outside server says is kept.
/// </summary>
/// <remarks>
/// The client it uses is registered with no redirects, no proxy, the public-address connector, and
/// <b>no logging of its own</b>: an outside address is often a credential — many receivers carry their
/// secret in the path or the query — and the house's clients otherwise log every address they send to.
/// The caller writes the one line the delivery needs, with the address's host only.
/// </remarks>
public sealed class WebhookSender(IHttpClientFactory clients)
{
    /// <summary>The name of the client, registered with its handler beside the events' other services.</summary>
    public const string HttpClientName = "pipeline-webhooks";

    /// <summary>What every message says it was sent by.</summary>
    public const string UserAgent = "SilexGIS-Webhook/1";

    public async Task<WebhookSendResult> SendAsync(WebhookRequest request, TimeSpan timeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(timeout);
        using var message = new HttpRequestMessage(HttpMethod.Post, request.Url)
        {
            Content = new StringContent(request.Body, Encoding.UTF8, new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" }),
        };
        message.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        message.Headers.TryAddWithoutValidation("X-SilexGIS-Event", request.EventType);
        message.Headers.TryAddWithoutValidation("X-SilexGIS-Event-Id", request.EventId.ToString());
        message.Headers.TryAddWithoutValidation("X-SilexGIS-Delivery", request.DeliveryId.ToString());
        message.Headers.TryAddWithoutValidation(WebhookSignature.Header, request.Signature);
        try
        {
            var client = clients.CreateClient(HttpClientName);
            client.Timeout = Timeout.InfiniteTimeSpan;
            using var answer = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, budget.Token);
            return new WebhookSendResult((int)answer.StatusCode, WebhookFailure.None);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new WebhookSendResult(null, WebhookFailure.Timeout);
        }
        catch (HttpRequestException e)
        {
            return new WebhookSendResult(null, FailureOf(e));
        }
    }

    /// <summary>Which failure an exception of the send was, by what it carries inside.</summary>
    internal static WebhookFailure FailureOf(Exception e)
    {
        for (Exception? inner = e; inner is not null; inner = inner.InnerException)
        {
            switch (inner)
            {
                case InternalAddressException:
                    return WebhookFailure.AddressInternal;
                case AuthenticationException:
                    return WebhookFailure.Tls;
                case SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain }:
                    return WebhookFailure.Dns;
            }
        }

        return e is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError }
            ? WebhookFailure.Dns
            : e is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }
                ? WebhookFailure.Tls
                : WebhookFailure.Connect;
    }
}
