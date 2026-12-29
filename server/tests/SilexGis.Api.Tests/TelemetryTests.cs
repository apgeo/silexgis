// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Shouldly;
using SilexGis.Api.Diagnostics;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Pipelines;
using ActivityContext = System.Diagnostics.ActivityContext;

namespace SilexGis.Api.Tests;

/// <summary>
/// The optional OpenTelemetry export: off unless a collector is named, and, when one is, sending
/// traces, metrics and logs with every credential-bearing address already scrubbed.
/// </summary>
/// <remarks>
/// The export is checked at the wire rather than inside the process: a stand-in collector receives
/// what the exporters actually send, and its bytes are searched for the token. A test that
/// inspected spans in memory would pass even if the scrubbing ran after the exporter had been
/// handed the batch; this one sees what a real collector would keep.
/// </remarks>
[Collection(TelemetryCollection.Name)]
public sealed class TelemetryTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    // Shaped like a share token and unknown to the database: the routes answer 404, but the
    // address, which is what this is about, carries it all the same.
    private const string Token = "TelemetryTestTokenQ3v9xZ2mKp7LwR4sYb8nHc";

    [Fact]
    public void Without_an_endpoint_nothing_is_registered()
    {
        using var factory = new SilexGisApiFactory(postgres.ConnectionString);

        factory.Services.GetService<TracerProvider>().ShouldBeNull();
        factory.Services.GetService<MeterProvider>().ShouldBeNull();
    }

    [Fact]
    public async Task With_an_endpoint_all_three_signals_arrive_and_no_token_is_in_any_of_them()
    {
        await using var collector = await StandInCollector.StartAsync();
        var factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>
            {
                ["Telemetry:OtlpEndpoint"] = collector.Address,
                ["Telemetry:OtlpProtocol"] = "HttpProtobuf",
                ["Telemetry:OtlpHeaders"] = "x-test-key=telemetry-tests",
                ["Telemetry:ServiceName"] = "silexgis-telemetry-tests",
            },
            ownHost: true);
        string? buildTrace = null;
        try
        {
            var client = factory.CreateClient();
            (await client.GetAsync($"/api/v1/public/trips/{Token}/live")).StatusCode
                .ShouldBe(System.Net.HttpStatusCode.NotFound);
            await client.GetAsync($"/api/v1/shared/views/{Token}");
            await client.GetAsync("/health/live");

            // The readiness probe runs a database check. Sent with a trace id of the test's own and
            // the "sampled" flag set, so that a database span recorded under the probe would carry
            // that id into the export; beside it, the same kind of request to a route that is
            // traced, so the search below is seen to find an id that is there.
            await SendWithTraceAsync(client, "/health/ready", HealthTraceId);
            await SendWithTraceAsync(client, $"/api/v1/public/trips/{Token}/live", TracedTraceId);

            // An outgoing call shaped like a photo library's picture address, whose path carries
            // a library-wide credential. Nothing listens on port 1: the call fails at once, and
            // its span is recorded all the same.
            try
            {
                // A plain client, as the photo-library clients are in effect: theirs have the
                // client factory's request logging removed, because that log line quotes the whole
                // address. The span is recorded for any client.
                using var outgoing = new HttpClient();
                await outgoing.GetAsync($"http://127.0.0.1:1/api/v1/t/abc123/{Token}/tile_500");
            }
            catch (HttpRequestException)
            {
            }

            // The application's own source reaches the collector too: what a build that is asked for
            // starts its trace with.
            var asked = PipelineTelemetry.Asked(PipelineTrigger.Manual, trial: false);
            buildTrace = PipelineTelemetry.TraceIdOf(asked);

            // A log event that carries an address in one of the properties the request log uses,
            // so the log export is seen to go through the same scrubbing the console does.
            factory.Services.GetRequiredService<ILoggerFactory>().CreateLogger("TelemetryTests")
                .LogWarning("Telemetry test reached {RequestPath}", $"/api/v1/public/trips/{Token}");
        }
        finally
        {
            // Disposing the application shuts the providers down, which flushes every exporter.
            await factory.DisposeAsync();
        }

        await collector.WaitForAsync(["traces", "metrics", "logs"], TimeSpan.FromSeconds(30));

        foreach (var (signal, body) in collector.Bodies())
        {
            var at = body.IndexOf(Token, StringComparison.Ordinal);
            if (at >= 0)
            {
                // What surrounds it names the attribute and the span it was in; the body as a
                // whole is mostly protobuf framing.
                var around = new string(body[Math.Max(0, at - 300)..Math.Min(body.Length, at + Token.Length + 80)]
                    .Select(c => char.IsControl(c) ? '·' : c).ToArray());
                Assert.Fail($"the {signal} export carried the raw token: …{around}…");
            }
        }

        var handle = $"[token:{CredentialUrlScrubber.HandleOf(Token)}]";
        var traces = collector.Text("traces");
        traces.ShouldContain(handle, customMessage: "the request's span should name the link by its handle");
        traces.ShouldContain("silexgis-telemetry-tests");
        traces.ShouldNotContain("/health/live", customMessage: "health probes are left out of the traces");
        collector.Contains("traces", Convert.FromHexString(TracedTraceId)).ShouldBeTrue(
            "the traced request's trace id should be in the export, or the search below proves nothing");
        collector.Contains("traces", Convert.FromHexString(HealthTraceId)).ShouldBeFalse(
            "nothing under a health probe — its database check included — is exported");
        traces.ShouldContain(PipelineTelemetry.QueuedSpan);
        collector.Contains("traces", Convert.FromHexString(buildTrace!)).ShouldBeTrue("a repository build's trace is exported");
        traces.ShouldContain("http://127.0.0.1:1", customMessage: "an outgoing call keeps its origin");
        collector.Text("logs").ShouldContain(handle);
        // The log sink describes the process itself; without the instance identifier the SDK gives
        // traces, a collector shows the logs as a separate source.
        collector.Text("logs").ShouldContain("service.instance.id");
        collector.Text("metrics").ShouldContain("http.server.request.duration");
        collector.Headers("traces").ShouldContain("telemetry-tests");
    }

    [Fact]
    public void Every_route_whose_address_carries_a_token_is_scrubbed()
    {
        // The scrubber's table is a list somebody keeps; the routes are what the application
        // actually serves. Every route with a token among its parameters must come out of the
        // scrubber without it, or the request log and the traces both write that token down.
        using var factory = new SilexGisApiFactory(postgres.ConnectionString);
        var templates = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.Parameters.Any(IsToken))
            .Select(endpoint => endpoint.RoutePattern)
            .ToList();
        templates.Count.ShouldBeGreaterThan(5, "the routes carrying a token were not found");

        var unscrubbed = templates
            .Select(pattern => "/" + string.Join('/', pattern.PathSegments.Select(segment => string.Concat(
                segment.Parts.Select(part => part switch
                {
                    RoutePatternLiteralPart literal => literal.Content,
                    RoutePatternParameterPart parameter when IsToken(parameter) => Token,
                    RoutePatternParameterPart => Guid.Empty.ToString(),
                    _ => "x",
                })))))
            .Where(path => CredentialUrlScrubber.Scrub(path)!.Contains(Token, StringComparison.Ordinal))
            .ToList();
        unscrubbed.ShouldBeEmpty("these routes carry a token the scrubber leaves in place");

        static bool IsToken(RoutePatternParameterPart parameter) =>
            parameter.Name.Contains("token", StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("otel-collector:4317")]
    [InlineData("ftp://otel-collector:4317")]
    [InlineData("/relative")]
    public void An_endpoint_that_is_not_an_http_address_is_refused_at_start(string endpoint)
    {
        var configuration = Configuration(new() { ["Telemetry:OtlpEndpoint"] = endpoint });

        Should.Throw<InvalidOperationException>(() => Telemetry.Read(configuration))
            .Message.ShouldContain("Telemetry:OtlpEndpoint");
    }

    [Fact]
    public void Headers_that_are_not_name_value_pairs_are_refused_without_being_quoted()
    {
        var configuration = Configuration(new()
        {
            ["Telemetry:OtlpEndpoint"] = "http://otel-collector:4317",
            ["Telemetry:OtlpHeaders"] = "secret-key-without-a-name",
        });

        var message = Should.Throw<InvalidOperationException>(() => Telemetry.Read(configuration)).Message;
        message.ShouldContain("Telemetry:OtlpHeaders");
        message.ShouldNotContain("secret-key-without-a-name");
    }

    [Fact]
    public void An_empty_endpoint_reads_as_off_and_a_trailing_slash_is_dropped()
    {
        Telemetry.Read(Configuration(new())).ShouldBeNull();
        Telemetry.Read(Configuration(new() { ["Telemetry:OtlpEndpoint"] = "  " })).ShouldBeNull();
        Telemetry.Read(Configuration(new() { ["Telemetry:OtlpEndpoint"] = "http://collector:4318/" }))!
            .OtlpEndpoint.ShouldBe("http://collector:4318");
    }

    [Fact]
    public void The_processor_scrubs_every_string_attribute_and_the_name_and_leaves_the_rest_alone()
    {
        using var activity = new Activity("test");
        activity.DisplayName = $"GET /shared/view/{Token}";
        activity.SetTag("url.path", $"/api/v1/shared/features/{Token}/geojson");
        activity.SetTag("url.full", $"https://photos.example/api/assets?token={Token}");
        activity.SetTag("some.future.attribute", $"/api/v1/calendar/feed/{Token}.ics");
        const string Route = "/api/v1/caves/{id}";
        activity.SetTag("http.route", Route);
        activity.SetTag("http.response.status_code", 404);
        activity.SetStatus(ActivityStatusCode.Error, $"Calling /shared/view/{Token} failed");

        new CredentialScrubbingActivityProcessor().OnEnd(activity);

        activity.DisplayName.ShouldNotContain(Token);
        foreach (var tag in activity.TagObjects)
        {
            (tag.Value?.ToString() ?? string.Empty).ShouldNotContain(Token, customMessage: tag.Key);
        }

        activity.GetTagItem("url.path").ShouldBe(
            $"/api/v1/shared/features/[token:{CredentialUrlScrubber.HandleOf(Token)}]/geojson");
        activity.GetTagItem("http.route").ShouldBeSameAs(Route);
        activity.GetTagItem("http.response.status_code").ShouldBe(404);
        activity.StatusDescription!.ShouldNotContain(Token);
        activity.Status.ShouldBe(ActivityStatusCode.Error);
    }

    [Fact]
    public void An_outgoing_call_keeps_only_its_origin()
    {
        // Kind is fixed at creation, so the span is made by a source the way an instrumentation's is.
        using var source = new ActivitySource("TelemetryTests.Outgoing");
        using var listener = new ActivityListener
        {
            ShouldListenTo = candidate => candidate == source,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        using var call = source.StartActivity("GET", ActivityKind.Client)!;
        call.SetTag("url.full", $"https://user:secret@photos.example:2342/api/v1/t/abc123/{Token}/tile_500");
        call.SetTag("server.address", "photos.example");

        new CredentialScrubbingActivityProcessor().OnEnd(call);

        call.GetTagItem("url.full").ShouldBe("https://photos.example:2342");
        call.GetTagItem("server.address").ShouldBe("photos.example");
    }

    private const string HealthTraceId = "5e1e9e7a0b0c4d2e8f6a1b2c3d4e5f60";
    private const string TracedTraceId = "7a1b2c3d4e5f60718293a4b5c6d7e8f9";

    private static async Task SendWithTraceAsync(HttpClient client, string path, string traceId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("traceparent", $"00-{traceId}-1122334455667788-01");
        await client.SendAsync(request);
    }

    private static IConfiguration Configuration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    /// <summary>
    /// Accepts OTLP over HTTP on a loopback port and keeps every body it is sent, by signal.
    /// </summary>
    private sealed class StandInCollector : IAsyncDisposable
    {
        private readonly WebApplication app;
        private readonly ConcurrentDictionary<string, ConcurrentQueue<(byte[] Body, string Headers)>> received = new();

        private StandInCollector(WebApplication app) => this.app = app;

        public string Address { get; private set; } = string.Empty;

        public static async Task<StandInCollector> StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            var collector = new StandInCollector(app);
            app.MapPost("/v1/{signal}", async (string signal, HttpRequest request) =>
            {
                using var buffer = new MemoryStream();
                var body = request.Headers.ContentEncoding.ToString().Contains("gzip", StringComparison.OrdinalIgnoreCase)
                    ? new GZipStream(request.Body, CompressionMode.Decompress)
                    : request.Body;
                await body.CopyToAsync(buffer);
                var headers = string.Join('\n', request.Headers.Select(h => $"{h.Key}: {h.Value}"));
                collector.received.GetOrAdd(signal, _ => new()).Enqueue((buffer.ToArray(), headers));
                // An empty protobuf message is a valid "everything accepted" answer to every signal.
                return Results.Bytes([], "application/x-protobuf");
            });
            await app.StartAsync();
            collector.Address = app.Services.GetRequiredService<IServer>()
                .Features.GetRequiredFeature<IServerAddressesFeature>().Addresses.Single();
            return collector;
        }

        public async Task WaitForAsync(string[] signals, TimeSpan timeout)
        {
            var clock = Stopwatch.StartNew();
            while (!signals.All(received.ContainsKey))
            {
                if (clock.Elapsed > timeout)
                {
                    throw new TimeoutException(
                        $"The collector received [{string.Join(", ", received.Keys)}], expected [{string.Join(", ", signals)}].");
                }

                await Task.Delay(100);
            }
        }

        public bool Contains(string signal, byte[] needle) =>
            received.GetValueOrDefault(signal, new()).Any(entry => entry.Body.AsSpan().IndexOf(needle) >= 0);

        public IEnumerable<(string Signal, string Body)> Bodies() =>
            received.SelectMany(signal => signal.Value.Select(entry => (signal.Key, Encoding.UTF8.GetString(entry.Body))));

        // Protobuf writes strings as their UTF-8 bytes, so decoding the whole body as UTF-8 leaves
        // every attribute value searchable as text, among the noise of the framing bytes.
        public string Text(string signal) =>
            string.Join('\n', received.GetValueOrDefault(signal, new()).Select(entry => Encoding.UTF8.GetString(entry.Body)));

        public string Headers(string signal) =>
            string.Join('\n', received.GetValueOrDefault(signal, new()).Select(entry => entry.Headers));

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
