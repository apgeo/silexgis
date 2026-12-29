// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Reflection;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Sinks.OpenTelemetry;

namespace SilexGis.Api.Diagnostics;

/// <summary>The wire format an OpenTelemetry collector is spoken to in.</summary>
public enum TelemetryProtocol
{
    /// <summary>OTLP over gRPC — conventionally port 4317 on a collector.</summary>
    Grpc,

    /// <summary>OTLP as protobuf over plain HTTP — conventionally port 4318 on a collector.</summary>
    HttpProtobuf,
}

/// <summary>
/// Where, if anywhere, the application sends its traces, metrics and logs as OpenTelemetry.
/// </summary>
/// <remarks>
/// Off unless an endpoint is given: an installation that runs no collector pays nothing for this —
/// no exporter, no instrumentation, no listener on any activity source — and its logs go to the
/// console exactly as before. Given one, all three signals go to it.
/// </remarks>
public sealed class TelemetryOptions
{
    public const string SectionName = "Telemetry";

    /// <summary>
    /// The collector's address, e.g. <c>http://otel-collector:4317</c>. Empty — the default —
    /// turns telemetry off. For <see cref="TelemetryProtocol.HttpProtobuf"/> give the base address
    /// (<c>http://otel-collector:4318</c>); the per-signal paths are added here.
    /// </summary>
    public string OtlpEndpoint { get; set; } = string.Empty;

    /// <summary>Which OTLP transport the collector at <see cref="OtlpEndpoint"/> speaks.</summary>
    public TelemetryProtocol OtlpProtocol { get; set; } = TelemetryProtocol.Grpc;

    /// <summary>
    /// Headers sent with every export, as <c>name=value</c> pairs separated by commas — the form
    /// the OpenTelemetry specification uses for <c>OTEL_EXPORTER_OTLP_HEADERS</c>. For a collector
    /// that wants an API key, e.g. <c>x-otlp-api-key=…</c>.
    /// </summary>
    public string OtlpHeaders { get; set; } = string.Empty;

    /// <summary>
    /// The <c>service.name</c> every signal carries. Two installations sending to one collector
    /// are told apart by giving each its own.
    /// </summary>
    public string ServiceName { get; set; } = "silexgis-api";

    /// <summary>
    /// Whether the application's log events go to the collector as well as to the console. Traces
    /// and metrics always go when an endpoint is set; logs can be kept to the console for a
    /// collector that already gathers them from the container runtime.
    /// </summary>
    public bool ExportLogs { get; set; } = true;
}

/// <summary>
/// Wires OpenTelemetry in when — and only when — an installation names a collector.
/// </summary>
/// <remarks>
/// <para>
/// <b>What is sent.</b> Traces: one span per HTTP request the application serves (health probes
/// left out — a container runtime asks every few seconds and the answer is always the same), one
/// per HTTP call it makes, and one per database command, with the statement's text and never its
/// parameter values; and one trace per repository build, with a span per step. Metrics: the framework's own request, connection, rate-limiter and
/// authentication meters, the HTTP client's, the database driver's, the runtime's (memory, GC,
/// thread pool), and every meter this application defines under its own <c>SilexGis.</c> prefix.
/// Logs: the same events the console gets, after the same scrubbing.
/// </para>
/// <para>
/// <b>What is kept out.</b> Every address a span carries goes through
/// <see cref="CredentialScrubbingActivityProcessor"/>, so a share or follow link's token reaches
/// the collector as the same short handle the request log shows. Query strings are replaced by
/// the instrumentations' own redaction, which is on by default and left on. The collector is
/// still a place where the shape of the installation's traffic is written down — which routes,
/// which record identifiers, how often — so it belongs inside the installation's trust boundary:
/// on the same machine or network, not a hosted service, unless the operator has decided that is
/// acceptable.
/// </para>
/// </remarks>
public static class Telemetry
{
    /// <summary>
    /// The configured telemetry settings, or <see langword="null"/> when no endpoint is set.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The endpoint is not an absolute http or https address, or the headers are not a list of
    /// <c>name=value</c> pairs. Refused at start rather than left to fail quietly on the first
    /// export, which would look like a collector that receives nothing.
    /// </exception>
    public static TelemetryOptions? Read(IConfiguration configuration)
    {
        var options = configuration.GetSection(TelemetryOptions.SectionName).Get<TelemetryOptions>()
            ?? new TelemetryOptions();
        if (string.IsNullOrWhiteSpace(options.OtlpEndpoint))
        {
            return null;
        }

        if (!Uri.TryCreate(options.OtlpEndpoint.Trim(), UriKind.Absolute, out var endpoint)
            || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(
                "Telemetry:OtlpEndpoint must be an absolute http:// or https:// address, "
                + "e.g. http://otel-collector:4317, or empty to turn telemetry off.");
        }

        _ = ParseHeaders(options.OtlpHeaders);

        if (string.IsNullOrWhiteSpace(options.ServiceName))
        {
            throw new InvalidOperationException("Telemetry:ServiceName must not be empty.");
        }

        options.OtlpEndpoint = endpoint.ToString().TrimEnd('/');
        return options;
    }

    /// <summary>
    /// Registers tracing and metrics with an OTLP exporter. Does nothing when
    /// <paramref name="options"/> is <see langword="null"/>.
    /// </summary>
    public static IServiceCollection AddSilexGisTelemetry(this IServiceCollection services, TelemetryOptions? options)
    {
        if (options is null)
        {
            return services;
        }

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(
                serviceName: options.ServiceName,
                serviceVersion: Version(),
                autoGenerateServiceInstanceId: false,
                serviceInstanceId: InstanceId))
            .WithTracing(tracing => tracing
                // Every request is recorded whatever the caller's traceparent says: the default
                // follows a remote caller's "sampled" flag, which would let any caller — an
                // anonymous one on a public route included — switch tracing off for its own
                // requests by sending the flag unset. The caller's trace id is still used, so a
                // trace started in front of the application still joins up. A parent inside the
                // process is still obeyed, and that is what keeps the health probes out: the
                // filter below leaves a probe's request span unrecorded, and its database check
                // must not then come out as a stream of orphaned spans every few seconds.
                .SetSampler(new ParentBasedSampler(
                    new AlwaysOnSampler(),
                    remoteParentSampled: new AlwaysOnSampler(),
                    remoteParentNotSampled: new AlwaysOnSampler(),
                    localParentSampled: new AlwaysOnSampler(),
                    localParentNotSampled: new AlwaysOffSampler()))
                .AddAspNetCoreInstrumentation(aspnet =>
                    aspnet.Filter = context => !context.Request.Path.StartsWithSegments("/health"))
                .AddHttpClientInstrumentation()
                .AddNpgsql()
                // The application's own sources, by the prefix its meters have too: the trace of a
                // repository build and its steps.
                .AddSource("SilexGis.*")
                // Before the exporter, so the batch it is handed is already scrubbed: processors
                // run in the order they were added.
                .AddProcessor(new CredentialScrubbingActivityProcessor())
                .AddOtlpExporter(exporter => Configure(exporter, options, "traces")))
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddNpgsqlInstrumentation()
                // Rate limiting, authentication, routing and the rest the framework measures
                // under its own names, beyond the request and connection meters above.
                .AddMeter("Microsoft.AspNetCore.*")
                // Built into the runtime since .NET 9: memory, collections, thread pool, exceptions.
                .AddMeter("System.Runtime")
                .AddMeter("SilexGis.*")
                .AddOtlpExporter(exporter => Configure(exporter, options, "metrics")));

        return services;
    }

    /// <summary>
    /// Adds the OTLP log sink to a Serilog configuration. Does nothing when
    /// <paramref name="options"/> is <see langword="null"/> or logs are kept to the console.
    /// </summary>
    /// <remarks>
    /// The enrichers of the configuration run before any sink, so what this sends has already been
    /// through the credential scrubbing the console output has.
    /// </remarks>
    public static LoggerConfiguration WriteToTelemetry(this LoggerConfiguration configuration, TelemetryOptions? options)
    {
        if (options is not { ExportLogs: true })
        {
            return configuration;
        }

        return configuration.WriteTo.OpenTelemetry(
            sink =>
        {
            // The base address for both transports: the sink adds /v1/logs itself over HTTP.
            sink.Endpoint = options.OtlpEndpoint;
            sink.Protocol = options.OtlpProtocol == TelemetryProtocol.HttpProtobuf
                ? OtlpProtocol.HttpProtobuf
                : OtlpProtocol.Grpc;
            foreach (var (name, value) in ParseHeaders(options.OtlpHeaders))
            {
                sink.Headers[name] = value;
            }

            sink.ResourceAttributes["service.name"] = options.ServiceName;
            sink.ResourceAttributes["service.version"] = Version();
            sink.ResourceAttributes["service.instance.id"] = InstanceId;
            // The sink's own HTTP or gRPC calls would otherwise be traced by the HttpClient
            // instrumentation, and each export of a batch of logs would produce a span of its own.
            sink.OnBeginSuppressInstrumentation = SuppressInstrumentationScope.Begin;
        },
            // The sink would otherwise let the standard OTEL_EXPORTER_OTLP_* variables override
            // what is set above, while the trace and metric exporters keep the configured
            // address — logs going one place and traces another, with nothing saying so.
            ignoreEnvironment: true);
    }

    /// <summary>
    /// One identifier for this run of the process, on every signal. The log sink and the SDK each
    /// describe the process to the collector on their own; given different instance identifiers —
    /// or one with and one without — a collector shows the logs as coming from a different source
    /// than the traces and metrics, and a log line cannot be followed to its process's traces.
    /// </summary>
    private static readonly string InstanceId = Guid.NewGuid().ToString();

    private static void Configure(OtlpExporterOptions exporter, TelemetryOptions options, string signal)
    {
        if (options.OtlpProtocol == TelemetryProtocol.HttpProtobuf)
        {
            exporter.Protocol = OtlpExportProtocol.HttpProtobuf;
            // An endpoint set in code is used as given for HTTP, unlike one from the standard
            // environment variable, so the signal's path is added here.
            exporter.Endpoint = new Uri($"{options.OtlpEndpoint}/v1/{signal}");
        }
        else
        {
            exporter.Protocol = OtlpExportProtocol.Grpc;
            exporter.Endpoint = new Uri(options.OtlpEndpoint);
        }

        if (!string.IsNullOrWhiteSpace(options.OtlpHeaders))
        {
            // Already checked by Read; the exporter takes the same comma-separated form and
            // percent-decodes it itself, as the specification's form says.
            exporter.Headers = options.OtlpHeaders;
        }

        // A client of its own rather than one from the application's client factory, which the
        // exporter would otherwise use: the factory's clients write four Information lines per
        // request, so every export would put lines in the console log — and, with logs exported,
        // send them back out as log records describing the export.
        var timeout = TimeSpan.FromMilliseconds(exporter.TimeoutMilliseconds);
        exporter.HttpClientFactory = () => new HttpClient { Timeout = timeout };
    }

    private static List<(string Name, string Value)> ParseHeaders(string headers)
    {
        var parsed = new List<(string Name, string Value)>();
        foreach (var pair in headers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equals = pair.IndexOf('=');
            if (equals <= 0)
            {
                // The pair is not quoted in the message: it may hold a key.
                throw new InvalidOperationException(
                    "Telemetry:OtlpHeaders must be name=value pairs separated by commas.");
            }

            // Percent-decoded, as the specification's form is and as the trace and metric
            // exporters read the same string; the log sink takes the decoded value.
            parsed.Add((Uri.UnescapeDataString(pair[..equals].Trim()), Uri.UnescapeDataString(pair[(equals + 1)..].Trim())));
        }

        return parsed;
    }

    private static string Version() =>
        typeof(Telemetry).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown";
}
