// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Workers;

/// <summary>
/// The door every file goes to a worker through: whether it may still be sent the build is asked
/// again, and what it is about to be served is put on record, in one call.
/// </summary>
/// <remarks>
/// The two are one because either alone is a hole. A right withdrawn since the claim stops the next
/// file; and there is no way to serve one that leaves no record. A request made again is a file
/// served again and writes its own entries: what is on record is every time the bytes may have gone,
/// never "the first time".
/// </remarks>
public sealed class WorkerDownloads(SilexGisDbContext db, WorkerTrust trust)
{
    /// <summary>
    /// Whether <paramref name="worker"/> may be served <paramref name="input"/> of
    /// <paramref name="task"/> now; when it may, the record is already saved, inside the caller's
    /// transaction if there is one. Called before the first byte: the record says a file was served,
    /// not that it arrived.
    /// </summary>
    /// <remarks>
    /// One entry for each cave the build's files can hold the survey of, under the cave's id, so
    /// that every machine a cave's survey ever went to is one question. A binding whose cave was
    /// deleted for good has lost even its id, and has no entry to be found under; the build's other
    /// caves have theirs. Builds and tasks are deleted in time and these entries are not.
    /// </remarks>
    public async Task<WorkerRefusal> ServeAsync(
        PipelineWorker worker, PipelineWorkerTask task, WorkerTaskInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(worker);
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(input);
        var verdict = await trust.MayReceiveAsync(worker, FactsOf(task), ct);
        if (verdict.Refusal != WorkerRefusal.None)
        {
            return verdict.Refusal;
        }

        IReadOnlyList<Guid> caves = [.. verdict.Build!.Caves.Select(c => c.Id)];
        foreach (var cave in verdict.Build.Caves.Where(c => c.Id != PipelineCaves.GoneCave))
        {
            var served = new WorkerDownloadAudit(
                task.ProjectId, task.RunId, task.StepRunId, task.AttemptId, task.Id, verdict.Build.Commit ?? string.Empty,
                worker.Id, worker.Name, worker.TokenPrefix, worker.OperatorUserId,
                input.Port, input.Sha256, input.Bytes, cave.Protected, caves);
            db.AuditEntries.Add(new AuditEntry
            {
                // Nobody's act: a machine asked. Who answers for it is in the entry.
                UserId = null,
                Action = AuditActions.Exported,
                EntityType = WorkerDownloadAudit.EntityType,
                EntityId = cave.Id.ToString(),
                Changes = served.ToChanges(),
            });
        }

        await db.SaveChangesAsync(ct);
        return WorkerRefusal.None;
    }

    /// <summary>What a task's row says that decides who may be sent it.</summary>
    public static WorkerTaskFacts FactsOf(PipelineWorkerTask task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return new WorkerTaskFacts(
            task.RunId, task.Capability, task.StepType, ReadSandbox(task.Sandbox), task.DisclosesLocation,
            task.TimeoutSeconds, task.InputBytes, task.MaxOutputBytes);
    }

    /// <summary>What a step is allowed, as a task's row keeps it.</summary>
    public static string? WriteSandbox(StepSandbox? sandbox) =>
        sandbox is null ? null : JsonSerializer.Serialize(sandbox, JsonSerializerOptions.Web);

    private static StepSandbox? ReadSandbox(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<StepSandbox>(json, JsonSerializerOptions.Web);
}
