// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Pipelines.Workers;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// The worker's half of the protocol over real HTTP: what a machine sends, one call at a time. It
/// keeps every byte it was answered, so that a test can look through them for what must never be there.
/// </summary>
internal sealed class WorkerRoutes(PipelineRightsWorld world, string? token) : IDisposable
{
    private readonly HttpClient http = Streaming(world);

    /// <summary>
    /// A client that sends a body as it is written. The tests' ordinary one follows redirects, and
    /// for that it reads a request's whole body before it sends the first byte.
    /// </summary>
    public static HttpClient Streaming(PipelineRightsWorld world) => world.Factory.CreateClient(
        new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    /// <summary>A task as its holder knows it.</summary>
    public sealed record Held(Guid Id, string Lease, JsonElement Offer);

    /// <summary>Every answer so far, its headers and its bytes.</summary>
    public StringBuilder Answered { get; } = new();

    /// <summary>What it says of itself when it asks for a task: an ordinary machine's announcement, for a test to change.</summary>
    public JsonObject Announcement { get; } = WorkerWorld.Announcement();

    public async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, string? lease = null, HttpContent? content = null, Action<HttpRequestMessage>? with = null)
    {
        using var request = new HttpRequestMessage(method, "/api/v1/pipeline-workers" + path) { Content = content };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (lease is not null)
        {
            request.Headers.Add(WorkerProtocol.LeaseHeader, lease);
        }

        with?.Invoke(request);
        var response = await http.SendAsync(request);
        await response.Content.LoadIntoBufferAsync();
        lock (Answered)
        {
            Answered.Append(response.Headers).Append(response.Content.Headers)
                .AppendLine(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        }

        return response;
    }

    public Task<HttpResponseMessage> PostAsync(string path, string? lease, object body) =>
        SendAsync(HttpMethod.Post, path, lease, Json(body as string ?? (body as JsonNode)?.ToJsonString() ?? WorkerProtocol.ToJson(body)));

    /// <summary>Asks for a task with <see cref="Announcement"/>.</summary>
    public Task<HttpResponseMessage> AskAsync(int waitSeconds = 0)
    {
        var message = (JsonObject)Announcement.DeepClone();
        message["waitSeconds"] = waitSeconds;
        return PostAsync("/claim", null, message);
    }

    /// <summary>Asks for a task and answers it; null when there was none.</summary>
    public async Task<Held?> ClaimAsync(int waitSeconds = 0)
    {
        using var response = await AskAsync(waitSeconds);
        response.StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.NoContent);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }

        using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var task = answer.RootElement.GetProperty("task").Clone();
        return new Held(task.GetProperty("id").GetGuid(), task.GetProperty("lease").GetString()!, task);
    }

    public Task<HttpResponseMessage> InputAsync(Held task, string sha256, Action<HttpRequestMessage>? with = null) =>
        SendAsync(HttpMethod.Get, $"/tasks/{task.Id}/inputs/{sha256}", task.Lease, with: with);

    public Task<HttpResponseMessage> BeatAsync(Held task, long offset = 0, params (string Stream, string Text)[] log) =>
        PostAsync($"/tasks/{task.Id}/heartbeat", task.Lease, new WorkerHeartbeat(
            WorkerProtocol.Version, WorkerProtocol.PhaseRunning,
            Log: log.Length == 0 ? null : new WorkerLogPiece(offset, [.. log.Select(l => new WorkerLogPart(l.Stream, l.Text))])));

    public Task<HttpResponseMessage> PutAsync(Held task, string path, string content, string? sha256 = null) =>
        PutAsync(task, path, new ByteArrayContent(Encoding.UTF8.GetBytes(content)), sha256 ?? HashOf(content));

    public Task<HttpResponseMessage> PutAsync(Held task, string path, HttpContent content, string sha256) => SendAsync(
        HttpMethod.Put, $"/tasks/{task.Id}/outputs?path={Uri.EscapeDataString(path)}", task.Lease, content,
        r => r.Headers.Add(WorkerProtocol.ContentHashHeader, sha256));

    public Task<HttpResponseMessage> CompleteAsync(Held task, JsonNode? result = null, int exitCode = StepExitCodes.Ok) =>
        PostAsync($"/tasks/{task.Id}/complete", task.Lease, new JsonObject
        {
            ["protocol"] = WorkerProtocol.Version,
            ["exitCode"] = exitCode,
            ["timedOut"] = false,
            ["wallSeconds"] = 1.5,
            ["result"] = result ?? new JsonObject { ["invented"] = "result" },
        });

    public Task<HttpResponseMessage> FailAsync(Held task, string reason = WorkerProtocol.FailTransient, string? message = null) =>
        PostAsync($"/tasks/{task.Id}/fail", task.Lease, new WorkerFail(WorkerProtocol.Version, reason, Message: message));

    public static string HashOf(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    public static StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");

    public void Dispose() => http.Dispose();
}

/// <summary>
/// A body whose first bytes are sent at once and the rest when the test says so: an upload that
/// takes as long as the test needs.
/// </summary>
internal sealed class SlowBody(string first, string rest) : HttpContent
{
    private readonly TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Content => first + rest;

    /// <summary>Lets the rest go.</summary>
    public void Finish() => finish.TrySetResult();

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
    {
        await stream.WriteAsync(Encoding.UTF8.GetBytes(first));
        await stream.FlushAsync();
        await finish.Task;
        await stream.WriteAsync(Encoding.UTF8.GetBytes(rest));
    }

    protected override bool TryComputeLength(out long length)
    {
        length = Encoding.UTF8.GetByteCount(Content);
        return true;
    }
}

/// <summary>A body that does not say how long it is.</summary>
internal sealed class BodyOfNoLength(string content) : HttpContent
{
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        stream.WriteAsync(Encoding.UTF8.GetBytes(content)).AsTask();

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }
}

/// <summary>Steps put on offer as an attempt of a build would leave them: the folder, the request, the stored inputs, the row.</summary>
internal static class WorkerOffers
{
    /// <summary>The request and the two input files of the recorded conversations.</summary>
    private static readonly WorkerConversation Recorded = WorkerConversation.Read("complete");

    /// <summary>The bytes of the recorded inputs, by their hash.</summary>
    public static readonly IReadOnlyDictionary<string, string> Inputs = Recorded.Exchanges
        .Where(e => e.Request.Method == "GET").ToDictionary(e => e.Request.Path[(e.Request.Path.LastIndexOf('/') + 1)..], e => e.Answer!.Content!);

    /// <summary>
    /// Offers the first compile of a build that ran here to whichever worker may have it. The step
    /// itself has long ended; the task is one an attempt of it would have offered.
    /// </summary>
    public static async Task<PipelineWorkerTask> OfferAsync(
        this PipelineRightsWorld world, Guid runId, long maxOutputBytes = 1 << 20, int maxOutputFiles = 10)
    {
        var facts = WorkerWorld.Compile(runId);
        var request = JsonNode.Parse(Recorded.Exchanges.Single(e => e.Request.Path == "/claim").Answer!.Body!.Value
            .GetProperty("task").GetProperty("request").GetRawText())!;
        var inputs = request["inputs"].Deserialize<List<StepRequestInput>>(JsonSerializerOptions.Web)!;
        var attemptId = Guid.CreateVersion7();
        request["attemptId"] = attemptId;
        request["runId"] = runId;
        var folders = world.FoldersOf(attemptId);
        foreach (var folder in new[] { folders.Control, folders.Input, folders.Output, StepFolders.PartsOf(folders) })
        {
            Directory.CreateDirectory(folder);
        }

        await File.WriteAllTextAsync(Path.Combine(folders.Control, StepContract.RequestFile), request.ToJsonString());
        var store = world.Factory.Services.GetRequiredService<PipelineArtefactStore>();
        foreach (var (sha256, content) in Inputs)
        {
            (await store.PutAsync(new MemoryStream(Encoding.UTF8.GetBytes(content)), 1 << 20, CancellationToken.None)).Sha256.ShouldBe(sha256);
        }

        return await world.DbAsync(async db =>
        {
            var step = await db.PipelineStepRuns.AsNoTracking()
                .Where(s => s.PipelineRunId == runId && s.StepType == PipelineSteps.TherionCompile)
                .OrderBy(s => s.Position)
                .FirstAsync();
            var task = new PipelineWorkerTask
            {
                AttemptId = attemptId,
                StepRunId = step.Id,
                RunId = runId,
                ProjectId = await db.PipelineRuns.Where(r => r.Id == runId).Select(r => r.PipelineProjectId).SingleAsync(),
                Capability = facts.Capability,
                StepType = facts.StepType,
                ResourceClass = StepResourceClasses.Medium,
                Sandbox = WorkerDownloads.WriteSandbox(facts.Sandbox),
                DisclosesLocation = facts.DisclosesLocation,
                TimeoutSeconds = facts.TimeoutSeconds,
                InputBytes = inputs.Sum(i => i.SizeBytes),
                MaxOutputBytes = maxOutputBytes,
                MaxOutputFiles = maxOutputFiles,
                Inputs = WorkerTasks.WriteInputs(inputs),
                State = PipelineWorkerTaskState.Offered,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            db.PipelineWorkerTasks.Add(task);
            await db.SaveChangesAsync();
            return task;
        });
    }

    public static StepFolderPaths FoldersOf(this PipelineRightsWorld world, Guid attemptId) =>
        StepFolders.For(Path.Combine(world.FilesRoot, "pipeline-work"), attemptId);

    public static Task<PipelineWorkerTask> TaskAsync(this PipelineRightsWorld world, Guid taskId) =>
        world.DbAsync(db => db.PipelineWorkerTasks.AsNoTracking().SingleAsync(t => t.Id == taskId));

    /// <summary>Lets a held task's lease run out, as the passing of its time would.</summary>
    public static Task LoseLeaseAsync(this PipelineRightsWorld world, Guid taskId) => world.DbAsync(db => db.PipelineWorkerTasks
        .Where(t => t.Id == taskId).ExecuteUpdateAsync(s => s.SetProperty(t => t.LeaseExpiresAt, t => t.LeaseExpiresAt - TimeSpan.FromHours(1))));

    /// <summary>Every file under an attempt's outputs and beside them, relative, in order.</summary>
    public static IReadOnlyList<string> FilesOf(this PipelineRightsWorld world, Guid attemptId)
    {
        var folders = world.FoldersOf(attemptId);
        return [.. new[] { folders.Output, StepFolders.PartsOf(folders) }.Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, "*", SearchOption.AllDirectories))
            .Select(f => Path.GetRelativePath(folders.Root, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];
    }
}
