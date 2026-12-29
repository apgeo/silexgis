// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.TherionService.Worker;

/// <summary>How long the client waits for an answer and between tries.</summary>
public sealed record WorkerClientSettings
{
    /// <summary>The first pause before a call that nobody answered is made again; each one after it is twice as long.</summary>
    public TimeSpan FirstPause { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest such pause.</summary>
    public TimeSpan LongestPause { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a message may go without an answer; a claim has the time it asked to be held on top.</summary>
    public TimeSpan MessageTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a download may bring nothing before it is given up and asked for again.</summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How a pause is waited out; a test puts its own here.</summary>
    public Func<TimeSpan, CancellationToken, Task> Pause { get; init; } = Task.Delay;
}

/// <summary>
/// The worker's half of the build workers' protocol, over HTTP: one method per route, every answer
/// held to its schema, and every way a call can fail told apart by what the caller has to do about it.
/// </summary>
/// <remarks>
/// <para>
/// The token goes into the header of a request to the server it was made for and nowhere else: a
/// redirect is not followed, so no answer can send it to another address, and no message, log line or
/// exception of this class holds it or a lease.
/// </para>
/// <para>
/// A download, an upload and the two reports are tried again until they are answered or the caller
/// gives up; a check-in as often as the caller says; a claim and a sign of life once, because what
/// they would say has changed by the next time.
/// </para>
/// </remarks>
public sealed class WorkerClient : IDisposable
{
    /// <summary>Below the server's address.</summary>
    public const string BasePath = "/api/v1/pipeline-workers";

    /// <summary>The most of any answer that is read; a task of thousands of input files stays under it.</summary>
    private const int MaxAnswerBytes = 16 * 1024 * 1024;

    /// <summary>How often an upload whose bytes did not arrive as they were sent is sent again.</summary>
    private const int UploadTries = 3;

    private const int BufferSize = 81920;

    private readonly HttpClient http;
    private readonly string baseAddress;
    private readonly AuthenticationHeaderValue authorization;
    private readonly WorkerClientSettings settings;
    private readonly ILogger<WorkerClient> logger;

    /// <param name="server">The installation's address, already checked (<see cref="WorkerOptions.ServerAddress"/>).</param>
    /// <param name="token">The worker's token.</param>
    /// <param name="handler">What carries the requests: <see cref="Handler"/>, or a test's server. Disposed with the client.</param>
    /// <param name="settings">Waits and pauses.</param>
    /// <param name="logger">Where a call that has to be made again is said.</param>
    public WorkerClient(Uri server, string token, HttpMessageHandler handler, WorkerClientSettings settings, ILogger<WorkerClient> logger)
    {
        ArgumentNullException.ThrowIfNull(server);
        baseAddress = server.GetLeftPart(UriPartial.Path).TrimEnd('/') + BasePath;
        authorization = new AuthenticationHeaderValue("Bearer", token);
        this.settings = settings;
        this.logger = logger;
        // Each call has a deadline of its own; a transfer has none but its stall.
        http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>
    /// The connections a worker calls its server over: redirects not followed, no cookies kept, the
    /// server's certificate checked as any client checks it, the machine's proxy variables honoured.
    /// </summary>
    public static HttpMessageHandler Handler() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        // A server that moved to another address is found again.
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };

    /// <summary>Checks in. Tried <paramref name="tries"/> times when nobody answers.</summary>
    /// <exception cref="WorkerEndException">The token was refused, or the server speaks another protocol.</exception>
    public async Task<WorkerHelloAnswer> HelloAsync(WorkerAnnouncement announcement, CancellationToken ct, int tries = int.MaxValue)
    {
        var json = WorkerProtocol.ToJson(announcement);
        var answer = await RetryAsync(
            c => AskAsync<WorkerHelloAnswer>("/hello", json, WorkerSchemas.HelloAnswer, settings.MessageTimeout, c), "check in", ct, tries);
        if (answer.ProtocolMin > WorkerProtocol.Version || answer.ProtocolMax < WorkerProtocol.Version)
        {
            throw OtherProtocol(answer.ProtocolMin, answer.ProtocolMax);
        }

        return answer;
    }

    /// <summary>Asks for a task; null when there is none. One try.</summary>
    public async Task<WorkerTaskOffer?> ClaimAsync(WorkerClaim claim, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(claim);
        using var response = await SendAsync(
            () => Message(HttpMethod.Post, "/claim", WorkerProtocol.ToJson(claim)),
            settings.MessageTimeout + TimeSpan.FromSeconds(claim.WaitSeconds), aboutTask: false, ct);
        return response.StatusCode == HttpStatusCode.NoContent
            ? null
            : (await ReadAsync<WorkerClaimAnswer>(response, WorkerSchemas.ClaimAnswer, ct)).Task with { TraceParent = TraceOf(response) };
    }

    /// <summary>How many steps wait that this worker could claim. Tried <paramref name="tries"/> times when nobody answers.</summary>
    public Task<WorkerWaitingAnswer> WaitingAsync(CancellationToken ct, int tries = int.MaxValue) => RetryAsync(
        c => AskAsync<WorkerWaitingAnswer>("/waiting", null, WorkerSchemas.WaitingAnswer, settings.MessageTimeout, c), "ask what waits", ct, tries);

    /// <summary>
    /// Downloads one input of a task to <paramref name="destination"/>, asking again while the
    /// connection breaks off.
    /// </summary>
    /// <exception cref="WorkerInputMismatchException">What arrived whole is not the file the task names.</exception>
    /// <exception cref="WorkerTaskGoneException">The task is not this worker's any more.</exception>
    public Task DownloadAsync(WorkerTaskOffer task, WorkerTaskInput input, string destination, CancellationToken ct) => RetryAsync(
        async c =>
        {
            using var response = await SendAsync(
                () => OfTask(HttpMethod.Get, task, $"/inputs/{input.Sha256}"), settings.MessageTimeout, aboutTask: true, c);
            await SaveAsync(response, input, destination, c);
            return true;
        },
        "download an input", ct);

    /// <summary>Sends a sign of life. One try, answered within <paramref name="within"/> or not at all.</summary>
    public Task<WorkerHeartbeatAnswer> HeartbeatAsync(WorkerTaskOffer task, WorkerHeartbeat heartbeat, TimeSpan within, CancellationToken ct) =>
        TellAsync<WorkerHeartbeatAnswer>(task, "/heartbeat", WorkerProtocol.ToJson(heartbeat), WorkerSchemas.HeartbeatAnswer, within, ct);

    /// <summary>
    /// Uploads one output, an open file read from its start, trying again until it is in place.
    /// </summary>
    /// <exception cref="WorkerRefusedException">The server will not have it: its path, its size, or one too many.</exception>
    /// <exception cref="WorkerTaskGoneException">The task is not this worker's any more.</exception>
    public async Task UploadAsync(WorkerTaskOffer task, string path, Stream content, string sha256, CancellationToken ct)
    {
        for (var tries = 1; ; tries++)
        {
            try
            {
                await RetryAsync(
                    async c =>
                    {
                        using var response = await SendAsync(
                            () =>
                            {
                                var request = OfTask(HttpMethod.Put, task, "/outputs?path=" + Uri.EscapeDataString(path));
                                request.Headers.TryAddWithoutValidation(WorkerProtocol.ContentHashHeader, sha256);
                                request.Content = new OpenFileContent(content);
                                return request;
                            },
                            timeout: null, aboutTask: true, c);
                        return await ReadAsync<WorkerOutputAnswer>(response, WorkerSchemas.OutputAnswer, c);
                    },
                    "upload an output", ct);
                return;
            }
            catch (WorkerRefusedException e) when (e.Code == WorkerProtocol.ChecksumMismatch && tries < UploadTries)
            {
                logger.LogWarning("An output did not arrive as it was sent; it is sent again");
            }
        }
    }

    /// <summary>Says the step ended, trying again until that is taken.</summary>
    public Task CompleteAsync(WorkerTaskOffer task, WorkerComplete complete, CancellationToken ct)
    {
        var json = WorkerProtocol.ToJson(complete);
        if (Encoding.UTF8.GetByteCount(json) > WorkerProtocol.MaxCompleteBytes)
        {
            throw new WorkerRefusedException(
                (int)HttpStatusCode.RequestEntityTooLarge, WorkerProtocol.OutputTooLarge, "The step's result is larger than a report may be.");
        }

        return RetryAsync(
            c => TellAsync<WorkerAcknowledgement>(task, "/complete", json, WorkerSchemas.Acknowledgement, settings.MessageTimeout, c),
            "report the step's end", ct);
    }

    /// <summary>Says the step could not be run, trying again until that is taken.</summary>
    public Task FailAsync(WorkerTaskOffer task, WorkerFail fail, CancellationToken ct)
    {
        var json = WorkerProtocol.ToJson(fail);
        return RetryAsync(
            c => TellAsync<WorkerAcknowledgement>(task, "/fail", json, WorkerSchemas.Acknowledgement, settings.MessageTimeout, c),
            "report the failure", ct);
    }

    /// <summary>
    /// Makes a call again while nobody answers it, after a pause that doubles from the first to the
    /// longest, moved a little at random so that workers a server lost together do not all come back
    /// in one moment. Any other failure is the caller's.
    /// </summary>
    public async Task<T> RetryAsync<T>(Func<CancellationToken, Task<T>> call, string what, CancellationToken ct, int tries = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(call);
        var backoff = new WorkerBackoff(settings);
        for (var made = 1; ; made++)
        {
            try
            {
                return await call(ct);
            }
            catch (WorkerUnreachableException e) when (made < tries)
            {
                var pause = backoff.Next();
                logger.LogWarning("Could not {What}: {Reason} Trying again in {Seconds:0.#} seconds", what, e.Message, pause.TotalSeconds);
                await settings.Pause(pause, ct);
            }
        }
    }

    public void Dispose() => http.Dispose();

    private async Task<T> AskAsync<T>(string path, string? json, string schema, TimeSpan timeout, CancellationToken ct)
        where T : class
    {
        using var response = await SendAsync(
            () => Message(json is null ? HttpMethod.Get : HttpMethod.Post, path, json), timeout, aboutTask: false, ct);
        return await ReadAsync<T>(response, schema, ct);
    }

    private async Task<T> TellAsync<T>(WorkerTaskOffer task, string path, string json, string schema, TimeSpan timeout, CancellationToken ct)
        where T : class
    {
        using var response = await SendAsync(
            () =>
            {
                var request = OfTask(HttpMethod.Post, task, path);
                request.Content = JsonContent(json);
                return request;
            },
            timeout, aboutTask: true, ct);
        return await ReadAsync<T>(response, schema, ct);
    }

    private HttpRequestMessage Message(HttpMethod method, string path, string? json)
    {
        var request = new HttpRequestMessage(method, new Uri(baseAddress + path));
        request.Headers.Authorization = authorization;
        if (json is not null)
        {
            request.Content = JsonContent(json);
        }

        return request;
    }

    private HttpRequestMessage OfTask(HttpMethod method, WorkerTaskOffer task, string path)
    {
        var request = Message(method, $"/tasks/{task.Id:D}{path}", null);
        request.Headers.TryAddWithoutValidation(WorkerProtocol.LeaseHeader, task.Lease);
        if (task.TraceParent is { } trace)
        {
            // Set here rather than left to the runtime, which would send a trace of this program's own.
            request.Headers.TryAddWithoutValidation(WorkerProtocol.TraceParentHeader, trace);
        }

        return request;
    }

    /// <summary>The trace the answer names, when it is one; anything else is as good as none.</summary>
    private static string? TraceOf(HttpResponseMessage response) =>
        response.Headers.TryGetValues(WorkerProtocol.TraceHeader, out var said)
        && said.FirstOrDefault() is { } trace
        && ActivityContext.TryParse(trace, null, out _)
            ? trace
            : null;

    private static StringContent JsonContent(string json) => new(json, Encoding.UTF8, "application/json");

    /// <summary>Sends one request and answers its response when it succeeded; every other end is one of the worker's exceptions.</summary>
    private async Task<HttpResponseMessage> SendAsync(
        Func<HttpRequestMessage> make, TimeSpan? timeout, bool aboutTask, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var request = make();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeout is { } most)
        {
            deadline.CancelAfter(most);
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            throw new WorkerUnreachableException(e is OperationCanceledException ? "The server did not answer in time." : Reason(e), e);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            throw await RefusalAsync(response, aboutTask, ct);
        }
    }

    /// <summary>What an answer that is not a success means to the caller.</summary>
    private async Task<Exception> RefusalAsync(HttpResponseMessage response, bool aboutTask, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        if (status == 401)
        {
            return new WorkerEndException(
                WorkerExitCodes.Unauthorized, "The server refused this worker's token: it was replaced or withdrawn, or is another server's.");
        }

        if (status is >= 500 or 408 or 429)
        {
            return new WorkerUnreachableException($"The server answered {status}.");
        }

        if (status is >= 300 and < 400)
        {
            return new WorkerRefusedException(
                status, null, $"The server answered with a redirect ({status}), which a worker does not follow: set the address it leads to.");
        }

        var problem = await ProblemAsync(response, ct);
        switch (problem.Code)
        {
            case WorkerProtocol.ProtocolUnsupported:
                return OtherProtocol(problem.ProtocolMin, problem.ProtocolMax);
            case WorkerProtocol.TooManyUploads:
                // An earlier try of this upload that broke off here may still be open there.
                return new WorkerUnreachableException("The server is still busy with an earlier upload of this task.");
        }

        // Whatever a 404 or a 409 about a task says besides these, the task is not this worker's to
        // go on with: its row is gone, its lease is another's, workers were switched off.
        var stillHeld = problem.Code is WorkerProtocol.InputNotListed or WorkerProtocol.TooManyOutputs;
        if (aboutTask && status is 404 or 409 && !stillHeld)
        {
            return new WorkerTaskGoneException($"The server says the task is not this worker's any more ({problem.Code ?? status.ToString(CultureInfo.InvariantCulture)}).");
        }

        return new WorkerRefusedException(
            status,
            problem.Code,
            problem.Code == WorkerProtocol.Disabled
                ? "The server does not take build workers: they are switched off there."
                : $"The server answered {status}{(problem.Code is null ? "" : $", {problem.Code}")}.");
    }

    private static WorkerEndException OtherProtocol(int? min, int? max) => new(
        WorkerExitCodes.Protocol,
        $"The server speaks another protocol than this worker ({WorkerProtocol.Version}"
        + (min is null || max is null ? "" : $"; the server {min} to {max}")
        + "): update the worker and the server to one version.");

    private async Task<(string? Code, int? ProtocolMin, int? ProtocolMax)> ProblemAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var document = JsonDocument.Parse(await BodyAsync(response, ct));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return default;
            }

            var code = root.TryGetProperty("code", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString() : null;
            // Only a code of the protocol's form is repeated into a log.
            return (code is { Length: <= 100 } && code.Contains('.', StringComparison.Ordinal) && code.All(c => char.IsAsciiLetterLower(c) || c is '.' or '_') ? code : null,
                Number(root, "protocolMin"), Number(root, "protocolMax"));
        }
        catch (Exception e) when (e is JsonException or WorkerUnreachableException)
        {
            return default;
        }

        static int? Number(JsonElement root, string name) =>
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;
    }

    /// <summary>
    /// An answer read as the message it should be. One that is not — a proxy's page answered with 200,
    /// a body that broke off — is nobody's answer.
    /// </summary>
    private async Task<T> ReadAsync<T>(HttpResponseMessage response, string schema, CancellationToken ct)
        where T : class
    {
        var body = await BodyAsync(response, ct);
        try
        {
            using var document = JsonDocument.Parse(body);
            if (PipelineSchemaValidation.Validate(schema, document.RootElement).Count == 0 && WorkerProtocol.Parse<T>(body) is { } message)
            {
                return message;
            }
        }
        catch (JsonException)
        {
            // Said below.
        }

        throw new WorkerUnreachableException("What answered did not answer as the server's build-worker routes do.");
    }

    private async Task<string> BodyAsync(HttpResponseMessage response, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(settings.MessageTimeout);
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var held = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, deadline.Token)) > 0)
            {
                if (held.Length + read > MaxAnswerBytes)
                {
                    throw new WorkerUnreachableException("The answer is larger than any message of the protocol.");
                }

                held.Write(buffer, 0, read);
            }

            return Encoding.UTF8.GetString(held.GetBuffer(), 0, (int)held.Length);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            throw new WorkerUnreachableException("The answer broke off: " + Reason(e), e);
        }
    }

    /// <summary>Writes a download beside its place, hashing it, and puts it there once it is the file the task names.</summary>
    private async Task SaveAsync(HttpResponseMessage response, WorkerTaskInput input, string destination, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var part = destination + ".part";
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long length = 0;
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            await using var written = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);
            while (await ReadPieceAsync(stream, buffer, ct) is > 0 and var read)
            {
                length += read;
                if (length > input.Bytes)
                {
                    break;
                }

                hash.AppendData(buffer, 0, read);
                await written.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        if (length != input.Bytes || Convert.ToHexStringLower(hash.GetHashAndReset()) != input.Sha256)
        {
            File.Delete(part);
            throw new WorkerInputMismatchException("An input the server sent is not the file its task names.");
        }

        File.Move(part, destination, overwrite: true);
    }

    /// <summary>One read of a download. Only this can break off for the network; a disk that is full is not the server's silence.</summary>
    private async Task<int> ReadPieceAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(settings.StallTimeout);
        try
        {
            return await stream.ReadAsync(buffer, stall.Token);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            throw new WorkerUnreachableException("The download broke off: " + Reason(e), e);
        }
    }

    // The framework's own words name an address at most. A failed handshake says why only inside.
    private static string Reason(Exception e) =>
        e.InnerException is { } inner && e is HttpRequestException ? $"{e.Message} {inner.Message}" : e.Message;

    /// <summary>An open file as a request's body, sent from its start each time and left open; its length is declared.</summary>
    private sealed class OpenFileContent(Stream file) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            file.Position = 0;
            await file.CopyToAsync(stream, BufferSize);
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            file.Position = 0;
            await file.CopyToAsync(stream, BufferSize, cancellationToken);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = file.Length;
            return true;
        }
    }
}

/// <summary>The pauses between tries: each twice the one before, up to a longest, moved by a fifth either way at random.</summary>
public sealed class WorkerBackoff(WorkerClientSettings settings)
{
    private int tries;

    public TimeSpan Next()
    {
        var doubled = settings.FirstPause.TotalMilliseconds * Math.Pow(2, Math.Min(tries++, 20));
        var moved = Math.Min(doubled, settings.LongestPause.TotalMilliseconds) * (0.8 + (0.4 * Random.Shared.NextDouble()));
        return TimeSpan.FromMilliseconds(Math.Min(moved, settings.LongestPause.TotalMilliseconds));
    }

    public void Reset() => tries = 0;
}
