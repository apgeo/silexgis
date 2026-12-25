// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;

namespace SilexGis.Domain.Pipelines.Workers;

/// <summary>
/// The record of one file a build worker was served: which cave's survey went to which machine, for
/// whom, and under which token. One entry per cave the build feeds.
/// </summary>
/// <remarks>
/// Written before the first byte goes, so it says "served", not "received". Builds and tasks are
/// deleted by retention and this is not, so it names the machine and the token itself rather than
/// only by the ids of rows that go. Its shape has this one home, for the writer and for its readers.
/// </remarks>
/// <param name="ProjectId">The repository's link.</param>
/// <param name="RunId">The build.</param>
/// <param name="StepRunId">The step.</param>
/// <param name="AttemptId">The attempt.</param>
/// <param name="TaskId">The task.</param>
/// <param name="Commit">The commit whose files were served.</param>
/// <param name="WorkerId">The machine.</param>
/// <param name="WorkerName">Its name then.</param>
/// <param name="TokenPrefix">The start of the token that asked.</param>
/// <param name="OperatorUserId">The account that answered for the machine then.</param>
/// <param name="Port">The input port of the file.</param>
/// <param name="Sha256">The file's hash.</param>
/// <param name="Size">Its size.</param>
/// <param name="Protected">Whether the cave was under location protection then.</param>
/// <param name="Caves">
/// Every cave the build held the survey of then, this entry's among them. Who may not place one of
/// them is told of no build of the repository, and so of no entry of it either; the build's own row,
/// which says the same, is deleted in time.
/// </param>
public sealed record WorkerDownloadAudit(
    Guid ProjectId,
    Guid RunId,
    Guid StepRunId,
    Guid AttemptId,
    Guid TaskId,
    string Commit,
    Guid WorkerId,
    string WorkerName,
    string TokenPrefix,
    Guid? OperatorUserId,
    string Port,
    string Sha256,
    long Size,
    bool Protected,
    IReadOnlyList<Guid> Caves)
{
    /// <summary>The entry's entity type; its entity id is the cave's.</summary>
    public const string EntityType = "PipelineWorkerDownload";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The entry's changes, as JSON.</summary>
    public string ToChanges() => JsonSerializer.Serialize(this, Json);

    /// <summary>The record from an entry's changes; null when they are not one.</summary>
    public static WorkerDownloadAudit? Parse(string? changes)
    {
        if (string.IsNullOrEmpty(changes))
        {
            return null;
        }

        try
        {
            var read = JsonSerializer.Deserialize<WorkerDownloadAudit>(changes, Json);
            return read is { WorkerName: not null, TokenPrefix: not null, Caves: not null } ? read : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
