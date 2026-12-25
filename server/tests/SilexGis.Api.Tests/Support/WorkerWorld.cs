// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Domain.Auth;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Pipelines.Workers;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// What the build workers' tests share: the settings that switch workers on, a worker issued through
/// its route, what an ordinary machine announces, and rows of builds a worker ran. Nothing here is a
/// real machine.
/// </summary>
internal static class WorkerWorld
{
    public const string Admin = "/api/v1/admin/pipeline-workers";

    public const string Hello = "/api/v1/pipeline-workers/hello";

    public static readonly IReadOnlyDictionary<string, string?> On =
        new Dictionary<string, string?> { ["Pipeline:Workers:Enabled"] = "true" };

    /// <summary>A worker as the route that issued it answered: its id, its token, and what it was shown as.</summary>
    public sealed record Issued(Guid Id, string Token, JsonElement Shown);

    /// <summary>Issues a worker as the account named <paramref name="by"/>, vouched for unless told otherwise.</summary>
    public static async Task<Issued> IssueAsync(
        this PipelineRightsWorld world, string by = "admin", Guid? operatorId = null, bool exactLocations = false,
        bool attested = true, string? name = null, bool onDemand = false)
    {
        var response = await world[by].Client.PostAsJsonAsync(Admin, new
        {
            name = name ?? $"invented box {Guid.NewGuid():N}"[..24],
            capabilities = new[] { "therion" },
            operatorUserId = operatorId,
            exactLocations,
            sandboxAttested = attested,
            onDemand,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>();
        var worker = answer.GetProperty("worker");
        return new Issued(worker.GetProperty("id").GetGuid(), answer.GetProperty("token").GetString()!, worker);
    }

    /// <summary>
    /// Leaves a database a class shares among its tests as if no test had been there: no worker, no
    /// task of one, and no step waiting to be run. What waits first is what a claim is given.
    /// </summary>
    public static Task ForgetWorkersAsync(this PipelineRightsWorld world) => world.DbAsync(async db =>
    {
        await db.PipelineWorkerTasks.ExecuteDeleteAsync();
        await db.PipelineWorkers.ExecuteDeleteAsync();
        await db.ProcessingJobs.Where(j => j.Kind == ProcessingJobKinds.PipelineStep).ExecuteDeleteAsync();
    });

    /// <summary>What the shipped worker program announces on an ordinary machine.</summary>
    public static JsonObject Announcement() => (JsonObject)JsonNode.Parse(WorkerProtocol.ToJson(new WorkerAnnouncement(
        WorkerProtocol.Version,
        "silexgis-worker 0.1.0",
        ["therion"],
        [new WorkerStepSupport(PipelineSteps.TherionCompile, "6.3.4", "9f2c61d0a7b34e58", 3600)],
        new WorkerRunnerReport(
            CancelStep: true, LiveLogs: true, NetworkIsolation: true, ResourceLimits: true, Confined: true, PerJobIsolation: true,
            ResourceMetrics: true, RunnerCapabilities.CopyInputs, 1L << 32, 1L << 32),
        FreeDiskBytes: 41_234_567_890)))!;

    public static async Task<HttpResponseMessage> HelloAsync(this PipelineRightsWorld world, string? token, JsonNode? message = null) =>
        await world.HelloAsync(token, new StringContent((message ?? Announcement()).ToJsonString(), System.Text.Encoding.UTF8, "application/json"));

    public static async Task<HttpResponseMessage> HelloAsync(this PipelineRightsWorld world, string? token, HttpContent body)
    {
        using var client = world.Anonymous;
        using var request = new HttpRequestMessage(HttpMethod.Post, Hello) { Content = body };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(request);
    }

    public static Task<PipelineWorker> WorkerAsync(this PipelineRightsWorld world, Guid id) =>
        world.DbAsync(db => db.PipelineWorkers.AsNoTracking().SingleAsync(w => w.Id == id));

    /// <summary>A compile of the installation's own kind, as a task of <paramref name="runId"/> is judged.</summary>
    public static WorkerTaskFacts Compile(Guid runId)
    {
        var type = PipelineSteps.Find(PipelineSteps.TherionCompile)!;
        return new WorkerTaskFacts(
            runId, StepPlacements.CapabilityOf(type.Placement)!, PipelineSteps.TherionCompile, type.Sandbox,
            type.DisclosesExactLocation, 1080, 2048, 1 << 20);
    }

    /// <summary>
    /// A task for the first compile of a build that ran here, held by a worker, as a claim would leave it.
    /// </summary>
    public static async Task<PipelineWorkerTask> HoldAsync(
        this PipelineRightsWorld world, Guid runId, Guid? workerId, PipelineWorkerTaskState state = PipelineWorkerTaskState.Claimed)
    {
        var facts = Compile(runId);
        return await world.DbAsync(async db =>
        {
            var step = await db.PipelineStepRuns.AsNoTracking()
                .Where(s => s.PipelineRunId == runId && s.StepType == PipelineSteps.TherionCompile)
                .OrderBy(s => s.Position)
                .FirstAsync();
            var task = new PipelineWorkerTask
            {
                AttemptId = Guid.CreateVersion7(),
                StepRunId = step.Id,
                RunId = runId,
                ProjectId = await db.PipelineRuns.Where(r => r.Id == runId).Select(r => r.PipelineProjectId).SingleAsync(),
                Capability = facts.Capability,
                StepType = facts.StepType,
                ResourceClass = StepResourceClasses.Medium,
                Sandbox = WorkerDownloads.WriteSandbox(facts.Sandbox),
                DisclosesLocation = facts.DisclosesLocation,
                TimeoutSeconds = facts.TimeoutSeconds,
                InputBytes = facts.InputBytes,
                MaxOutputBytes = facts.MaxOutputBytes,
                MaxOutputFiles = 10,
                Inputs = "[]",
                State = state,
                WorkerId = workerId,
                LeaseHash = WorkerTokens.MintLease().Hash,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            db.PipelineWorkerTasks.Add(task);
            await db.SaveChangesAsync();
            return task;
        });
    }
}
