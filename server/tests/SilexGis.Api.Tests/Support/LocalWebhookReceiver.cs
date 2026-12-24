// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace SilexGis.Api.Tests.Support;

/// <summary>One message as the receiver took it.</summary>
internal sealed record ReceivedWebhook(string PathAndQuery, IReadOnlyDictionary<string, string> Headers, string Body, DateTimeOffset At);

/// <summary>What the receiver answers to the message numbered <c>n</c> (from one).</summary>
internal sealed record ReceiverAnswer(int Status, TimeSpan Delay = default, string? Location = null);

/// <summary>
/// A listener for outside messages, on <c>127.0.0.1</c> only and on a port of the system's choosing,
/// reachable from the application under test only because the test sets the development switch that
/// lets messages go to addresses inside the server's network. It records what it took and answers as
/// the test says.
/// </summary>
internal sealed class LocalWebhookReceiver : IAsyncDisposable
{
    private readonly WebApplication app;
    private readonly List<ReceivedWebhook> received = [];
    private int count;

    private LocalWebhookReceiver(WebApplication app) => this.app = app;

    /// <summary>The answer to each message; 200 at once unless the test says otherwise.</summary>
    public Func<int, ReceiverAnswer> Answer { get; set; } = _ => new ReceiverAnswer(200);

    /// <summary>Its base address, <c>http://127.0.0.1:&lt;port&gt;</c>.</summary>
    public string BaseUrl { get; private set; } = "";

    public IReadOnlyList<ReceivedWebhook> Received
    {
        get
        {
            lock (received)
            {
                return [.. received];
            }
        }
    }

    public static async Task<LocalWebhookReceiver> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        var receiver = new LocalWebhookReceiver(app);
        app.Run(receiver.HandleAsync);
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        receiver.BaseUrl = address.TrimEnd('/');
        return receiver;
    }

    private async Task HandleAsync(HttpContext context)
    {
        using var reader = new StreamReader(context.Request.Body);
        var body = await reader.ReadToEndAsync();
        var n = Interlocked.Increment(ref count);
        lock (received)
        {
            received.Add(new ReceivedWebhook(
                context.Request.Path + context.Request.QueryString,
                context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase),
                body,
                DateTimeOffset.UtcNow));
        }

        var answer = Answer(n);
        if (answer.Delay > TimeSpan.Zero)
        {
            await Task.Delay(answer.Delay);
        }

        if (answer.Location is not null)
        {
            context.Response.Headers.Location = answer.Location;
        }

        context.Response.StatusCode = answer.Status;
    }

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
    }
}
