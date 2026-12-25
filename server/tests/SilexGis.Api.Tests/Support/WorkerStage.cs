// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.TherionService.Worker;

namespace SilexGis.Api.Tests.Support;

/// <summary>One request of a build worker, as the server it called took it.</summary>
/// <param name="Path">The path below the workers' routes, with its query.</param>
internal sealed record WorkerCall(
    string Method, string Path, string? Authorization, string? Lease, string? ContentSha256, long? Length, byte[] Body)
{
    public string Text => Encoding.UTF8.GetString(Body);

    public JsonElement Json => JsonSerializer.Deserialize<JsonElement>(Body);

    /// <summary>The last part of the path, without its query: <c>claim</c>, <c>heartbeat</c>, <c>complete</c>.</summary>
    public string Route => Path.Contains("/inputs/", StringComparison.Ordinal) ? "inputs" : Path.Split('?')[0].Split('/')[^1];

    /// <summary>The path an upload names; null for anything else.</summary>
    public string? OutputPath => Route == "outputs" ? Uri.UnescapeDataString(Path[(Path.IndexOf("path=", StringComparison.Ordinal) + 5)..]) : null;
}

/// <summary>The server as a worker's HTTP client meets it, with no socket between them.</summary>
internal abstract class WorkerServerHandler : HttpMessageHandler
{
    public const string Token = "sgw_invented-token-0123456789-0123456789-0123456789";

    private const string Routes = "/api/v1/pipeline-workers";

    private readonly ConcurrentQueue<WorkerCall> calls = new();

    /// <summary>Every request so far, in the order they arrived.</summary>
    public IReadOnlyList<WorkerCall> Calls => [.. calls];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var path = request.RequestUri!.PathAndQuery;
        var call = new WorkerCall(
            request.Method.Method,
            path.StartsWith(Routes, StringComparison.Ordinal) ? path[Routes.Length..] : "outside the workers' routes: " + path,
            request.Headers.Authorization?.ToString(),
            Header(request, WorkerProtocol.LeaseHeader),
            Header(request, WorkerProtocol.ContentHashHeader),
            request.Content?.Headers.ContentLength,
            body);
        calls.Enqueue(call);
        return await AnswerAsync(call, cancellationToken);
    }

    protected abstract Task<HttpResponseMessage> AnswerAsync(WorkerCall call, CancellationToken ct);

    public static HttpResponseMessage Says(object message) => Json(200, WorkerProtocol.ToJson(message));

    public static HttpResponseMessage Refuses(int status, string? code = null, int? protocolMin = null, int? protocolMax = null) =>
        Json(status, JsonSerializer.Serialize(new { title = "Refused", status, code, protocolMin, protocolMax }), "application/problem+json");

    public static HttpResponseMessage Json(int status, string json, string type = "application/json") =>
        new((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, type) };

    /// <summary>Waits as long as the caller does.</summary>
    protected static async Task<HttpResponseMessage> HoldAsync(CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new InvalidOperationException("Never reached.");
    }

    private static string? Header(HttpRequestMessage request, string name) =>
        request.Headers.TryGetValues(name, out var values) ? values.Single() : null;
}

/// <summary>
/// Plays the server's half of a recorded conversation: each request must be the next one of the
/// recording, in every part, and is answered as recorded. What is not is a problem the test reads.
/// </summary>
/// <remarks>
/// Uploads that stand one after another in a recording may come in any order: which of a step's
/// outputs goes first is the worker's choice. After the last exchange a claim is held open, and
/// anything else is something sent that should not have been.
/// </remarks>
internal sealed class ReplayingWorkerServer(WorkerConversation conversation) : WorkerServerHandler
{
    private readonly Lock gate = new();
    private readonly List<WorkerExchange> left = [.. conversation.Exchanges];
    private readonly ConcurrentQueue<string> problems = new();
    private readonly TaskCompletionSource again = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IReadOnlyList<string> Problems => [.. problems];

    /// <summary>What of the recording was not played, repeated exchanges aside.</summary>
    public IReadOnlyList<string> NotPlayed
    {
        get
        {
            lock (gate)
            {
                return [.. left.Where(e => !e.Repeats).Select(e => e.What)];
            }
        }
    }

    /// <summary>Ends when the worker asks for its next task after the recording's end, or did something it should not have.</summary>
    public Task AskedAgain => again.Task;

    protected override async Task<HttpResponseMessage> AnswerAsync(WorkerCall call, CancellationToken ct)
    {
        WorkerExchange? played;
        lock (gate)
        {
            played = Next(call);
        }

        if (played is null)
        {
            again.TrySetResult();
            return call.Path == "/claim" && problems.IsEmpty
                ? await HoldAsync(ct)
                // Ends the program: a worker that went another way is not to be waited for.
                : Refuses(401, WorkerProtocol.Unauthorized);
        }

        return played.Answer switch
        {
            null => throw new HttpRequestException("Nobody answers."),
            { Content: { } content } answer => new HttpResponseMessage((HttpStatusCode)answer.Status) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(content)) },
            { Body: { } body } answer => Json(answer.Status, body.GetRawText()),
            { Code: { } code } answer => Refuses(answer.Status, code),
            var answer => new HttpResponseMessage((HttpStatusCode)answer.Status),
        };
    }

    private WorkerExchange? Next(WorkerCall call)
    {
        string? why = null;
        for (var i = 0; i < left.Count; i++)
        {
            var difference = Difference(left[i].Request, call);
            if (difference is null)
            {
                var played = left[i];
                left.RemoveRange(0, played.Repeats ? i : 0);
                if (!played.Repeats)
                {
                    left.Remove(played);
                }

                return played;
            }

            why ??= $"{left[i].What} Expected {left[i].Request.Method} {left[i].Request.Path}: {difference}";
            var skipped = left[i].Repeats || (left[i].Request.Method == "PUT" && i + 1 < left.Count && left[i + 1].Request.Method == "PUT" && call.Method == "PUT");
            if (!skipped)
            {
                break;
            }
        }

        if (left.Any(e => !e.Repeats) || call.Path != "/claim")
        {
            problems.Enqueue($"{call.Method} {call.Path} {(call.Method == "PUT" ? "" : call.Text)} — {why ?? "after the end."}");
        }

        return null;
    }

    private static string? Difference(WorkerExchangeRequest expected, WorkerCall call)
    {
        if (call.Method != expected.Method || call.Path != expected.Path)
        {
            return "another request.";
        }

        if (call.Authorization != "Bearer " + Token)
        {
            return "not the worker's token.";
        }

        if (call.Lease != expected.Lease)
        {
            return $"the lease is {call.Lease ?? "missing"}.";
        }

        if (call.ContentSha256 != expected.ContentSha256)
        {
            return $"the content's hash is {call.ContentSha256 ?? "missing"}.";
        }

        if (expected.Content is { } content && call.Text != content)
        {
            return "another content.";
        }

        return expected.Body is { } body && !JsonElement.DeepEquals(call.Json, body) ? "another body: " + body.GetRawText() : null;
    }
}

/// <summary>
/// A server that gives one task and takes whatever comes of it, for what no recording has; a test
/// changes the task or answers a request itself. Every message it takes must meet its schema.
/// </summary>
internal sealed class WorkerServerStandIn : WorkerServerHandler
{
    private readonly Dictionary<string, byte[]> files = [];
    private readonly ConcurrentQueue<string> problems = new();
    private readonly TaskCompletionSource again = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int claims;

    public WorkerServerStandIn()
    {
        var recorded = WorkerConversation.Read("complete").Exchanges;
        Offer = JsonNode.Parse(recorded.First(e => e.Request.Path == "/claim").Answer!.Body!.Value.GetProperty("task").GetRawText())!.AsObject();
        foreach (var download in recorded.Where(e => e.Answer?.Content is not null))
        {
            var bytes = Encoding.UTF8.GetBytes(download.Answer!.Content!);
            files[Convert.ToHexStringLower(SHA256.HashData(bytes))] = bytes;
        }
    }

    /// <summary>The task it gives, as JSON a test may change before the first claim.</summary>
    public JsonObject Offer { get; }

    /// <summary>How many claims are answered "nothing" before the task is given; all of them when negative.</summary>
    public int EmptyClaims { get; set; }

    /// <summary>Answers a request in its place; null leaves it to the stand-in. May throw, for one nobody answers.</summary>
    public Func<WorkerCall, HttpResponseMessage?>? Instead { get; set; }

    /// <summary>Awaited before a request is answered.</summary>
    public Func<WorkerCall, Task>? Before { get; set; }

    public IReadOnlyList<string> Problems => [.. problems];

    /// <summary>Ends when the worker asks for its next task.</summary>
    public Task AskedAgain => again.Task;

    /// <summary>The requests about the task, by their route, without the timed signs of life.</summary>
    public IReadOnlyList<string> Order => [.. Calls.Where(c => c.Route is not ("hello" or "claim" or "heartbeat")).Select(c => c.Route)];

    public WorkerCall? Last(string route) => Calls.LastOrDefault(c => c.Route == route);

    public static WorkerHelloAnswer Hello(params WorkerCapabilityOffer[] offers) => new(
        1, 1, 1, "SilexGIS 0.1.0", new WorkerSelf("invented-box", ["therion"], 1, false),
        offers is [] ? [new WorkerCapabilityOffer("therion", true)] : offers, 60, 10, 0);

    protected override async Task<HttpResponseMessage> AnswerAsync(WorkerCall call, CancellationToken ct)
    {
        Check(call);
        if (Before is { } before)
        {
            await before(call).WaitAsync(ct);
        }

        if (Instead?.Invoke(call) is { } answer)
        {
            return answer;
        }

        switch (call.Route)
        {
            case "hello":
                return Says(Hello());
            case "claim":
                var claim = Interlocked.Increment(ref claims);
                if (EmptyClaims < 0 || claim <= EmptyClaims)
                {
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                }

                if (claim == EmptyClaims + 1)
                {
                    return Json(200, new JsonObject { ["protocol"] = 1, ["task"] = Offer.DeepClone() }.ToJsonString());
                }

                again.TrySetResult();
                return await HoldAsync(ct);
            case "inputs":
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(files[call.Path.Split('/')[^1]]) };
            case "heartbeat":
                return Says(new WorkerHeartbeatAnswer(1, WorkerProtocol.ActionContinue, null, Offer["leaseSeconds"]!.GetValue<int>(), 0));
            case "outputs":
                return Says(new WorkerOutputAnswer(1, call.OutputPath!, call.ContentSha256!, call.Body.Length));
            case "complete" or "fail":
                return Says(new WorkerAcknowledgement(1));
            case "waiting":
                return Says(new WorkerWaitingAnswer(1, [new WorkerWaiting("therion", 0)]));
            default:
                return Refuses(404);
        }
    }

    private void Check(WorkerCall call)
    {
        if (call.Authorization != "Bearer " + Token)
        {
            problems.Enqueue($"{call.Path}: not the worker's token.");
        }

        var (schema, bound) = call.Route switch
        {
            "hello" => (WorkerSchemas.Hello, WorkerProtocol.MaxMessageBytes),
            "claim" => (WorkerSchemas.Claim, WorkerProtocol.MaxMessageBytes),
            "heartbeat" => (WorkerSchemas.Heartbeat, WorkerProtocol.MaxHeartbeatBytes),
            "complete" => (WorkerSchemas.Complete, WorkerProtocol.MaxCompleteBytes),
            "fail" => (WorkerSchemas.Fail, WorkerProtocol.MaxMessageBytes),
            _ => (null, 0),
        };
        if (schema is not null && (call.Body.Length > bound || PipelineSchemaValidation.Validate(schema, call.Json) is { Count: > 0 }))
        {
            problems.Enqueue($"{call.Path}: not a message of the protocol: {call.Text[..Math.Min(call.Text.Length, 500)]}");
        }

        if (call.Path.StartsWith("/tasks/", StringComparison.Ordinal) && call.Lease != Offer["lease"]!.GetValue<string>())
        {
            problems.Enqueue($"{call.Path}: not the task's lease.");
        }
    }
}

/// <summary>
/// A worker's runner whose step is what a test says, handing its result back in one of the two ways
/// a runner may: as an object, or as a file it writes.
/// </summary>
internal sealed class ScriptedWorkerRunner(bool resultAsObject, Func<ScriptedWorkerStep, Task<StepLaunchOutcome>> script) : IStepRunner
{
    private CancellationTokenSource cancel = new();
    private int cancels;

    public string Name => "scripted";

    public TimeSpan StopAllowance { get; init; } = TimeSpan.Zero;

    public RunnerCapabilities Capabilities { get; set; } = new(
        CancelStep: true, LiveLogs: false, NetworkIsolation: true, ResourceLimits: true, Confined: true, PerJobIsolation: true,
        ResourceMetrics: true, RunnerCapabilities.CopyInputs, 268435456, 536870912, "6.3.4", "9f2c61d0a7b34e58");

    /// <summary>The step it was last given; null before the first.</summary>
    public StepInvocation? Given { get; private set; }

    public int Cancels => cancels;

    /// <summary>When the step says it has begun; at its dispatch when not given.</summary>
    public Task? Begun { get; init; }

    public bool Serves(string placement) => placement == StepPlacements.TherionWorker;

    public Task<StepExecution> DispatchAsync(StepInvocation step, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Given = step;
        cancel = new CancellationTokenSource();
        var given = new ScriptedWorkerStep(step, resultAsObject, cancel.Token, ct);
        return Task.FromResult(new StepExecution(step.Request.AttemptId, Task.Run(() => script(given), CancellationToken.None), Begun));
    }

    public Task CancelAsync(StepExecution execution, CancellationToken ct)
    {
        Interlocked.Increment(ref cancels);
        cancel.Cancel();
        return Task.CompletedTask;
    }
}

/// <summary>One run of a scripted step.</summary>
internal sealed class ScriptedWorkerStep(StepInvocation invocation, bool resultAsObject, CancellationToken cancelled, CancellationToken aborted)
{
    public StepInvocation Invocation => invocation;

    public StepRequest Request => invocation.Request;

    /// <summary>The step was asked to stop.</summary>
    public CancellationToken Cancelled => cancelled;

    /// <summary>The worker stopped waiting for it.</summary>
    public CancellationToken Aborted => aborted;

    public string Out(string path) => Path.Combine([invocation.Folders.Output, .. path.Split('/')]);

    /// <summary>Writes an output, and answers how a result names it.</summary>
    public StepResultOutput Write(string port, string path, string content, string? outputId = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Out(path))!);
        File.WriteAllText(Out(path), content);
        return Named(port, path, content, outputId);
    }

    public static StepResultOutput Named(string port, string path, string content, string? outputId = null)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        return new StepResultOutput(port, path, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length, outputId);
    }

    /// <summary>The step's end, its result handed back in the runner's own way.</summary>
    public StepLaunchOutcome End(int exitCode, string status, IReadOnlyList<StepResultOutput> outputs, string? errorCode = null, bool unsettled = false)
    {
        var result = new StepResult(
            StepContract.ResultSchema, Request.AttemptId, status, errorCode, null, outputs, new StepTool("therion", "6.3.4", "9f2c61d0a7b34e58"), null);
        var resources = new StepResourceSummary(
            StepContract.ResourcesSchema, StepResourceSummary.SourceWait4, 41800, null, null, null, null, null, null, null, 0, null, null, null, null, null,
            null, null, null);
        if (!resultAsObject)
        {
            File.WriteAllText(Path.Combine(invocation.Folders.Output, StepContract.ResultFile), StepContract.ToJson(result));
        }

        return new StepLaunchOutcome(
            exitCode, false, resultAsObject ? result : null, "scripted", "6.3.4", 41.8, resources, unsettled);
    }

    public StepLaunchOutcome Succeed(params StepResultOutput[] outputs) => End(StepExitCodes.Ok, StepContract.StatusOk, outputs);

    /// <summary>Runs until it is asked to stop, and ends then.</summary>
    public async Task<StepLaunchOutcome> UntilStoppedAsync()
    {
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var asked = cancelled.Register(() => stopped.TrySetResult());
        await stopped.Task;
        return End(StepExitCodes.NotSeen, StepContract.StatusCancelled, []);
    }
}

/// <summary>Signs of life sent when a test says, instead of on a timer.</summary>
internal sealed class WorkerBeats
{
    /// <summary>
    /// How long a test waits for what must happen before it says that it did not. It is no part of
    /// what is tested: a machine full of other tests takes minutes for what takes a second alone.
    /// </summary>
    public static readonly TimeSpan Guard = TimeSpan.FromMinutes(10);

    private readonly SemaphoreSlim due = new(0);
    private int waiting;

    /// <summary>What the loop waits with between two signs of life.</summary>
    public async Task PauseAsync(TimeSpan pause, CancellationToken ct)
    {
        Interlocked.Increment(ref waiting);
        await due.WaitAsync(ct);
    }

    /// <summary>Has one sent, and returns once it has been answered and the next is waited for, or <paramref name="ended"/>.</summary>
    public async Task SendAsync(CancellationToken ended)
    {
        await UntilAsync(() => Volatile.Read(ref waiting) > 0, ended);
        var before = Volatile.Read(ref waiting);
        due.Release();
        await UntilAsync(() => Volatile.Read(ref waiting) > before, ended);
    }

    public static async Task UntilAsync(Func<bool> met, CancellationToken ended = default, Func<string>? otherwise = null)
    {
        var until = DateTime.UtcNow + Guard;
        while (!met() && !ended.IsCancellationRequested)
        {
            if (DateTime.UtcNow > until)
            {
                throw new TimeoutException(otherwise?.Invoke() ?? "What the test waits for did not happen.");
            }

            await Task.Delay(5, CancellationToken.None);
        }
    }
}

/// <summary>A worker's compiler that is there or not, as a test says.</summary>
internal sealed class FakeWorkerCompiler : IWorkerCompiler
{
    private int asked;

    public volatile bool Answers = true;

    public int Asked => asked;

    public ConcurrentQueue<IReadOnlyCollection<Guid>> Swept { get; } = new();

    public Task<bool> AnswersAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref asked);
        return Task.FromResult(Answers);
    }

    public Task SweepAsync(IReadOnlyCollection<Guid> ended, CancellationToken ct)
    {
        Swept.Enqueue([.. ended]);
        return Task.CompletedTask;
    }
}

/// <summary>Everything a worker logged, each line with its level, its exception and the values it was written with.</summary>
internal sealed class WorkerLog : ILoggerProvider
{
    private readonly ConcurrentQueue<string> lines = new();

    public IReadOnlyList<string> Lines => [.. lines];

    public ILogger<T> For<T>() => new LoggerFactory([this]).CreateLogger<T>();

    public ILogger CreateLogger(string categoryName) => new Writer(categoryName, lines);

    public void Dispose()
    {
    }

    private sealed class Writer(string category, ConcurrentQueue<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> named ? string.Join(' ', named.Select(v => $"{v.Key}={v.Value}")) : "";
            lines.Enqueue($"{logLevel} {category} {formatter(state, exception)} {exception} {values}");
        }
    }
}

/// <summary>A worker's loop with everything around it, waiting in milliseconds where the program waits in seconds.</summary>
internal sealed class WorkerStage : IDisposable
{
    public static readonly WorkerClientSettings QuickClient = new()
    {
        FirstPause = TimeSpan.FromMilliseconds(1),
        LongestPause = TimeSpan.FromMilliseconds(5),
        MessageTimeout = TimeSpan.FromSeconds(30),
    };

    private readonly bool ownsWork;

    public WorkerStage(
        HttpMessageHandler server, IStepRunner runner, string? work = null, Func<WorkerLoopSettings, WorkerLoopSettings>? change = null,
        TimeProvider? clock = null, int timeLimit = 1080)
    {
        ownsWork = work is null;
        Work = work ?? NewWork();
        Settings = new WorkerLoopSettings
        {
            HeartbeatPause = Beats.PauseAsync,
            CompilerPause = TimeSpan.FromMilliseconds(5),
            CompilerWait = TimeSpan.FromMilliseconds(50),
            IdlePause = TimeSpan.FromMilliseconds(1),
            OneShotTries = 2,
            StopGrace = TimeSpan.FromSeconds(20),
            StopReport = TimeSpan.FromSeconds(5),
        };
        Settings = change?.Invoke(Settings) ?? Settings;
        Client = new WorkerClient(new Uri("https://caves.example.org"), WorkerServerHandler.Token, server, QuickClient, Log.For<WorkerClient>());
        Folder = WorkerTaskFolder.Open(Work, TimeSpan.FromHours(1), clock ?? TimeProvider.System, Log.For<WorkerTaskFolder>());
        // As the recordings announce themselves.
        var announcer = new WorkerAnnouncer([runner], ["therion"], "silexgis-worker 0.1.0", _ => timeLimit, freeDisk: () => 41234567890);
        Loop = new WorkerLoop(Client, announcer, Compiler, Folder, Settings, Log.For<WorkerLoop>());
    }

    public WorkerBeats Beats { get; } = new();

    public WorkerLog Log { get; } = new();

    public FakeWorkerCompiler Compiler { get; } = new();

    public string Work { get; }

    public WorkerLoopSettings Settings { get; }

    public WorkerClient Client { get; }

    public WorkerTaskFolder Folder { get; }

    public WorkerLoop Loop { get; }

    /// <summary>The folders of tasks there are now, of every process.</summary>
    public IReadOnlyList<string> TaskFolders => [.. Directory.GetDirectories(Work, "p-*").SelectMany(Directory.GetDirectories)];

    public static string NewWork() => Directory.CreateDirectory(Path.Combine(TestScratch.Root, "worker-" + Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>Runs the loop until <paramref name="enough"/> has ended or the loop has, then has it stop; answers what it ended with.</summary>
    public async Task<int> RunUntilAsync(Task enough)
    {
        using var stop = new CancellationTokenSource();
        // On a thread of its own: a stand-in answers without ever waiting, and a loop that meets nothing
        // to wait for would not come back to its caller.
        var running = Task.Run(() => Loop.RunAsync(stop.Token), CancellationToken.None);
        await Task.WhenAny(running, enough).WaitAsync(TimeSpan.FromSeconds(60));
        await stop.CancelAsync();
        return await running.WaitAsync(TimeSpan.FromSeconds(60));
    }

    public void Dispose()
    {
        Client.Dispose();
        Folder.Dispose();
        if (ownsWork && Directory.Exists(Work))
        {
            Directory.Delete(Work, recursive: true);
        }
    }
}
