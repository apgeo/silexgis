// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Reflection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Pipelines.Workers;

namespace SilexGis.Api.Features.PipelineWorkers;

/// <summary>
/// The routes a build worker calls: a machine somebody runs the worker program on, which asks for
/// steps of linked repositories' builds. The worker calls; this application never reaches it.
/// </summary>
/// <remarks>
/// Open to no account, opened by a worker's token, which opens these routes and nothing else and
/// acts as nobody. No answer says anything about a cave, an account or a repository. What each route
/// asks first is <see cref="WorkerGate"/>'s.
/// </remarks>
public static class PipelineWorkerEndpoints
{
    private static readonly string Server = "SilexGIS " + (typeof(PipelineWorkerEndpoints).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown");

    public static RouteGroupBuilder MapPipelineWorkerEndpoints(this RouteGroupBuilder api)
    {
        var workers = api.MapGroup("/pipeline-workers").WithTags("PipelineWorkers").AllowAnonymous();
        workers.MapPost("/hello", HelloAsync)
            .WithName("pipelineWorkerHello")
            .BehindWorkerGate()
            .WithWorkerMessage<WorkerAnnouncement>()
            .WithSummary("A build worker checks in (build worker protocol 1): what it can do, answered with what it may be offered. Worker token only; 404 while workers are switched off.");
        workers.MapPost("/claim", ClaimAsync)
            .WithName("pipelineWorkerClaim")
            .BehindWorkerGate()
            .WithWorkerMessage<WorkerClaim>()
            .WithSummary("A build worker asks for a step (build worker protocol 1); the request may wait a little for one. 204 when there is none it may have. Worker token only.");
        workers.MapGet("/waiting", WaitingAsync)
            .WithName("pipelineWorkerWaiting")
            .BehindWorkerGate()
            .WithSummary("How many steps wait that the worker could claim now (build worker protocol 1), for what starts a machine when there is work. Worker token only.");
        var tasks = workers.MapGroup("/tasks/{taskId:guid}");
        tasks.MapGet("/inputs/{sha256}", InputAsync)
            .WithName("pipelineWorkerInput")
            .BehindWorkerGate()
            .Produces(StatusCodes.Status200OK, contentType: "application/octet-stream")
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("One input of a step the worker holds (build worker protocol 1), always whole; every request is recorded. Worker token only.");
        tasks.MapPost("/heartbeat", HeartbeatAsync)
            .WithName("pipelineWorkerHeartbeat")
            .BehindWorkerGate(WorkerProtocol.MaxHeartbeatBytes)
            .WithWorkerMessage<WorkerHeartbeat>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("The worker's sign of life for a step it holds, with the step's log and progress (build worker protocol 1); the answer may say stop. Worker token only.");
        tasks.MapPut("/outputs", PutOutputAsync)
            .WithName("pipelineWorkerPutOutput")
            .BehindWorkerGate()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status411LengthRequired)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("One output file of a step the worker holds, as the request's body, with its SHA-256 in X-Content-SHA256 (build worker protocol 1). Worker token only.");
        tasks.MapPost("/complete", CompleteAsync)
            .WithName("pipelineWorkerComplete")
            .BehindWorkerGate(WorkerProtocol.MaxCompleteBytes)
            .WithWorkerMessage<WorkerComplete>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .WithSummary("The step ended and what it wrote has been uploaded (build worker protocol 1). Worker token only.");
        tasks.MapPost("/fail", FailAsync)
            .WithName("pipelineWorkerFail")
            .BehindWorkerGate()
            .WithWorkerMessage<WorkerFail>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("The worker could not run the step (build worker protocol 1). Worker token only.");
        return api;
    }

    /// <summary>
    /// A check-in: what the worker says of itself is kept, and it is told whether it can be offered
    /// anything at all — never whether something waits, nor that something was kept from it.
    /// </summary>
    private static async Task<Ok<WorkerHelloAnswer>> HelloAsync(
        WorkerMessage<WorkerAnnouncement> message,
        HttpContext http,
        WorkerRegistry registry,
        WorkerTrust trust,
        IOptions<PipelineWorkerOptions> options,
        CancellationToken ct)
    {
        var worker = WorkerGate.WorkerOf(http);
        await registry.CheckedInAsync(worker, message.Value, ct);
        var hasOperator = await trust.HasOperatorAsync(worker, ct);
        return TypedResults.Ok(new WorkerHelloAnswer(
            WorkerProtocol.Version,
            WorkerProtocol.MinVersion,
            WorkerProtocol.Version,
            Server,
            SelfOf(worker),
            WorkerOffer.Offers(WorkerTrust.FactsOf(worker, hasOperator), message.Value),
            options.Value.LeaseSeconds,
            options.Value.HeartbeatSeconds,
            options.Value.ClaimHoldSeconds));
    }

    private static WorkerSelf SelfOf(PipelineWorker worker) =>
        new(worker.Name, worker.Capabilities, worker.MaxConcurrent, worker.OnDemand);

    private static async Task<Results<Ok<WorkerClaimAnswer>, NoContent, ProblemHttpResult>> ClaimAsync(
        WorkerMessage<WorkerClaim> message, HttpContext http, WorkerTasks tasks, CancellationToken ct)
    {
        var answer = await tasks.ClaimAsync(WorkerGate.WorkerOf(http), message.Value.Announcement(), message.Value.WaitSeconds, ct);
        if (answer.Value?.TraceParent is { } trace)
        {
            http.Response.Headers[WorkerProtocol.TraceHeader] = trace;
        }

        return answer.Refused is { } code ? WorkerProblems.Of(code, answer.Detail)
            : answer.Value is { } task ? TypedResults.Ok(new WorkerClaimAnswer(WorkerProtocol.Version, task))
            : TypedResults.NoContent();
    }

    private static async Task<Ok<WorkerWaitingAnswer>> WaitingAsync(HttpContext http, WorkerTasks tasks, CancellationToken ct) =>
        TypedResults.Ok(new WorkerWaitingAnswer(WorkerProtocol.Version, await tasks.WaitingAsync(WorkerGate.WorkerOf(http), ct)));

    /// <summary>The file as stored, whole whatever the request asks: a part served would be a part off the record.</summary>
    private static async Task<Results<FileStreamHttpResult, ProblemHttpResult>> InputAsync(
        Guid taskId, string sha256, HttpContext http, WorkerTasks tasks, CancellationToken ct)
    {
        var answer = await tasks.OpenInputAsync(WorkerGate.WorkerOf(http), taskId, LeaseOf(http), sha256, ct);
        if (answer.Value is not { } content)
        {
            return WorkerProblems.Of(answer.Refused!, answer.Detail);
        }

        http.Response.Headers.CacheControl = "no-store";
        return TypedResults.Stream(content, "application/octet-stream", enableRangeProcessing: false);
    }

    private static async Task<Results<Ok<WorkerHeartbeatAnswer>, ProblemHttpResult>> HeartbeatAsync(
        Guid taskId, WorkerMessage<WorkerHeartbeat> message, HttpContext http, WorkerTasks tasks, CancellationToken ct) =>
        Answer(await tasks.HeartbeatAsync(WorkerGate.WorkerOf(http), taskId, LeaseOf(http), message.Value, ct));

    /// <summary>
    /// One output file. The request may be as large as it says, which is larger than the
    /// application's ordinary limit; how much a step may write is asked before a byte is read.
    /// </summary>
    private static async Task<Results<Ok<WorkerOutputAnswer>, ProblemHttpResult>> PutOutputAsync(
        Guid taskId, string? path, HttpContext http, WorkerTasks tasks, CancellationToken ct)
    {
        if (http.Request.ContentLength is not { } length)
        {
            return TypedResults.Problem(
                detail: "An upload says how long it is, as Content-Length.",
                statusCode: StatusCodes.Status411LengthRequired,
                extensions: new Dictionary<string, object?> { ["code"] = WorkerProtocol.InvalidMessage });
        }

        var sha256 = http.Request.Headers[WorkerProtocol.ContentHashHeader].ToString();
        if (!PipelineArtefactStore.IsBlobName(sha256))
        {
            return ApiProblems.BadRequest(
                WorkerProtocol.InvalidMessage, $"An upload carries its SHA-256, in lower-case hex, as {WorkerProtocol.ContentHashHeader}.");
        }

        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = length;
        }

        return Answer(await tasks.PutOutputAsync(
            WorkerGate.WorkerOf(http), taskId, LeaseOf(http), path, sha256, length, http.Request.Body, ct));
    }

    private static async Task<Results<Ok<WorkerAcknowledgement>, ProblemHttpResult>> CompleteAsync(
        Guid taskId, WorkerMessage<WorkerComplete> message, HttpContext http, WorkerTasks tasks, CancellationToken ct) =>
        Answer(await tasks.CompleteAsync(WorkerGate.WorkerOf(http), taskId, LeaseOf(http), message.Value, ct));

    private static async Task<Results<Ok<WorkerAcknowledgement>, ProblemHttpResult>> FailAsync(
        Guid taskId, WorkerMessage<WorkerFail> message, HttpContext http, WorkerTasks tasks, CancellationToken ct) =>
        Answer(await tasks.FailAsync(WorkerGate.WorkerOf(http), taskId, LeaseOf(http), message.Value, ct));

    private static Results<Ok<T>, ProblemHttpResult> Answer<T>(WorkerAnswer<T> answer)
        where T : class =>
        answer.Value is { } value ? TypedResults.Ok(value) : WorkerProblems.Of(answer.Refused!, answer.Detail);

    private static string? LeaseOf(HttpContext http) =>
        http.Request.Headers[WorkerProtocol.LeaseHeader].ToString() is { Length: > 0 } lease ? lease : null;
}

/// <summary>The status each code of the protocol is answered with: one home, so that a code never has two.</summary>
internal static class WorkerProblems
{
    public static ProblemHttpResult Of(string code, string? detail = null) => TypedResults.Problem(
        detail: detail ?? (code == WorkerProtocol.Unauthorized
            ? "This route needs the token of a build worker, as 'Authorization: Bearer <token>'."
            : null),
        statusCode: code switch
        {
            WorkerProtocol.Unauthorized => StatusCodes.Status401Unauthorized,
            WorkerProtocol.TaskNotFound or WorkerProtocol.InputNotListed => StatusCodes.Status404NotFound,
            WorkerProtocol.NotHeld or WorkerProtocol.TooManyOutputs or WorkerProtocol.TooManyUploads => StatusCodes.Status409Conflict,
            WorkerProtocol.OutputTooLarge => StatusCodes.Status413PayloadTooLarge,
            WorkerProtocol.ChecksumMismatch => StatusCodes.Status422UnprocessableEntity,
            WorkerProtocol.OutputRefused => StatusCodes.Status400BadRequest,
            _ => throw new ArgumentOutOfRangeException(nameof(code), code, "Not a refusal of a task's routes."),
        },
        extensions: new Dictionary<string, object?> { ["code"] = code });
}
