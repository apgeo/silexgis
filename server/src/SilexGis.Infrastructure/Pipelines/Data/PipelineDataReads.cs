// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Releases;

namespace SilexGis.Infrastructure.Pipelines.Data;

/// <summary>What one reading of a target's survey data is given: the publication whose export it reads, and the target.</summary>
/// <param name="PublicationId">The publication.</param>
/// <param name="TargetId">The target.</param>
/// <param name="Again">
/// Asked by a person: read even when the file, the model and its reading are what the last reading
/// already read.
/// </param>
public sealed record PipelineDataReadPayload(Guid PublicationId, string TargetId, bool Again = false);

/// <summary>The output of a release that is read as its target's survey data: its manifest row, and the kinds read of it.</summary>
/// <param name="File">The release's row of the file.</param>
/// <param name="Bind">Which kinds of what the survey says are read for people to bind.</param>
public sealed record PipelineDataOutput(PipelineReleaseOutput File, PipelineDataBind Bind);

/// <summary>
/// Queues the reading of the survey data a publication made Live: one job for each target it
/// covers whose release has an output published as data and whose reading somebody allowed. A
/// target whose definition asks for the reading and nobody allowed it is marked as asking, and
/// nothing is read for it.
/// </summary>
/// <remarks>
/// Called inside the publication's transaction, so a reading is queued only if the publication
/// commits. It tests that the publication applied itself: a publication that failed queues nothing,
/// whoever calls this.
/// </remarks>
public static class PipelineDataReads
{
    /// <summary>Adds the readings <paramref name="publication"/> asks for to the context; the caller saves.</summary>
    public static async Task QueueAsync(SilexGisDbContext db, PipelinePublication publication, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(publication);
        if (publication.Status != PipelinePublicationStatus.Applied)
        {
            return;
        }

        var outputs = await DataOutputsAsync(db, publication.PipelineReleaseId, ct);
        foreach (var target in publication.Targets.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!outputs.ContainsKey(target))
            {
                continue;
            }

            var state = await StateAsync(db, publication.PipelineProjectId, target, ct);
            if (state.AllowedAt is null)
            {
                // Asked, and nothing read: the repository's file asks for something nobody here agreed
                // to. The evidence of an earlier reading, if any, stays as it was.
                state.Status = PipelineDataStatus.Asked;
                continue;
            }

            Queue(db, state, publication.Id, again: false);
        }
    }

    /// <summary>
    /// Queues one reading of <paramref name="state"/>'s target from <paramref name="publicationId"/>,
    /// unless the context already holds one of that publication and target, and marks the state
    /// queued. The caller saves. Nothing is checked here: the caller has decided the reading is allowed.
    /// </summary>
    public static void Queue(SilexGisDbContext db, PipelineDataState state, Guid publicationId, bool again)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(state);
        var payload = new PipelineDataReadPayload(publicationId, state.TargetId, again);
        var waiting = db.ProcessingJobs.Local.Any(j => j.Kind == ProcessingJobKinds.PipelineDataRead
            && j.Status == ProcessingJobStatus.Queued
            && Payload(j) == payload);
        if (!waiting)
        {
            db.ProcessingJobs.Add(new ProcessingJob
            {
                Kind = ProcessingJobKinds.PipelineDataRead,
                Payload = JsonSerializer.Serialize(payload, JsonSerializerOptions.Web),
            });
        }

        state.Status = PipelineDataStatus.Queued;
    }

    /// <summary>
    /// Queues the reading of each target of the link — of <paramref name="targets"/> only, when given —
    /// whose Live release has an output read as data and whose reading is allowed, from the
    /// publication that made it Live, and marks the states. The caller saves. Answers the targets queued.
    /// </summary>
    public static async Task<IReadOnlyList<string>> QueueLiveAsync(
        SilexGisDbContext db, Guid projectId, IReadOnlyCollection<string>? targets, bool again, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var queued = new List<string>();
        foreach (var live in await PipelineReleases.LiveAsync(db, projectId, ct))
        {
            if (targets is not null && !targets.Contains(live.TargetId, StringComparer.Ordinal))
            {
                continue;
            }

            var outputs = await DataOutputsAsync(db, live.ReleaseId, ct);
            if (!outputs.ContainsKey(live.TargetId))
            {
                continue;
            }

            var state = await StateAsync(db, projectId, live.TargetId, ct);
            if (state.AllowedAt is null)
            {
                continue;
            }

            Queue(db, state, live.PublicationId, again);
            queued.Add(live.TargetId);
        }

        return queued;
    }

    /// <summary>
    /// The outputs of a release read as data, by target: the first part of the one output of each
    /// target published <c>to: data</c>.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, PipelineDataOutput>> DataOutputsAsync(
        SilexGisDbContext db, Guid releaseId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = await db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == releaseId && o.Part == 0)
            .OrderBy(o => o.TargetId).ThenBy(o => o.OutputId)
            .ToListAsync(ct);
        var data = new Dictionary<string, PipelineDataOutput>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var publish = ReleaseManifests.PublishOf(row.Publish);
            if (PublishDefaults.IsData(publish))
            {
                data.TryAdd(row.TargetId, new PipelineDataOutput(row, (publish.Bind ?? PipelineDataBind.All).Resolved()));
            }
        }

        return data;
    }

    /// <summary>The export catalogue's name for the list of continuations.</summary>
    public const string ContinuationListExport = "continuation-list-html";

    /// <summary>
    /// The list of continuations a release has of the target, wherever it is published: it is read
    /// beside the target's survey data, under the same permission. Null when the target makes none.
    /// </summary>
    public static Task<PipelineReleaseOutput?> ContinuationListAsync(SilexGisDbContext db, Guid releaseId, string targetId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == releaseId && o.TargetId == targetId && o.Part == 0 && o.Export == ContinuationListExport)
            .OrderBy(o => o.OutputId)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>The target's state, tracked: the one the context holds, the stored one, or a new one added.</summary>
    public static async Task<PipelineDataState> StateAsync(SilexGisDbContext db, Guid projectId, string targetId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var state = db.PipelineDataStates.Local.FirstOrDefault(s => s.PipelineProjectId == projectId && s.TargetId == targetId)
            ?? await db.PipelineDataStates.FirstOrDefaultAsync(s => s.PipelineProjectId == projectId && s.TargetId == targetId, ct);
        if (state is null)
        {
            state = new PipelineDataState { PipelineProjectId = projectId, TargetId = targetId };
            db.PipelineDataStates.Add(state);
        }

        return state;
    }

    /// <summary>The payload of a reading's job; null for one that cannot be read as one.</summary>
    public static PipelineDataReadPayload? Payload(ProcessingJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        try
        {
            return JsonSerializer.Deserialize<PipelineDataReadPayload>(job.Payload, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
