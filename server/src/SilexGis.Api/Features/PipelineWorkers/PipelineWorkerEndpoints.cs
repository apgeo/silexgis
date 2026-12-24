// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Reflection;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Workers;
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
}
