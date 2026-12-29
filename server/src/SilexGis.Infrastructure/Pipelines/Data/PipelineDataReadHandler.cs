// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Data;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Releases;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Data;

/// <summary>
/// Reads a published SQL export of a linked repository into the link's evidence of what its survey
/// says: its people and its sessions, and the continuations drawn on its maps when the release has
/// their list too. Run on the general lane, never in front of a publication.
/// </summary>
/// <remarks>
/// <para>
/// Every way it ends leaves the target's state ready or failed with a code, never reading. A file the
/// reader refuses, a row the database refuses and a defect here fail the reading once and are not
/// tried again: the same file fails the same way, and a job tried for ever is how one committer's
/// file would hold a worker. Only a failure to reach the build store or the database is retried,
/// with the state back at queued, as the queue retries such failures; the last one fails the reading.
/// </para>
/// <para>
/// The export covers the whole project. For a project of one target every session of it is that
/// target's, and none is left out. Of several targets, the sessions are filtered by the surveys of
/// the target's model, once that model's reading has ended. Before, everything is kept and nothing is taken as gone: the model's reading is another job,
/// started by the same publication, and the end of it reads the export again.
/// </para>
/// </remarks>
public sealed class PipelineDataReadHandler(
    SilexGisDbContext db, PipelineArtefactStore store, TimeProvider clock, ILogger<PipelineDataReadHandler> logger) : IProcessingJobHandler
{
    public string Kind => ProcessingJobKinds.PipelineDataRead;

    // Run twice, a reading writes the same evidence: it is an upsert by keys the file decides.
    public bool RetriesPassingFailures => true;

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var payload = PipelineDataReads.Payload(job) ?? throw new InvalidOperationException("Empty survey-data reading payload.");
        var publication = await db.PipelinePublications.AsNoTracking().FirstOrDefaultAsync(p => p.Id == payload.PublicationId, ct);
        if (publication is null)
        {
            return;
        }

        var projectId = publication.PipelineProjectId;
        var state = await db.PipelineDataStates.FirstOrDefaultAsync(s => s.PipelineProjectId == projectId && s.TargetId == payload.TargetId, ct);
        if (state is null || state.AllowedAt is null)
        {
            return;
        }

        // A newer publication of the target queued its own reading; this one ends as if it never ran.
        var live = (await PipelineReleases.LiveAsync(db, projectId, ct)).FirstOrDefault(t => t.TargetId == payload.TargetId);
        if (live?.PublicationId != publication.Id)
        {
            return;
        }

        if (!(await PipelineDataReads.DataOutputsAsync(db, publication.PipelineReleaseId, ct)).TryGetValue(payload.TargetId, out var output))
        {
            return;
        }

        var only = await IsOnlyTargetAsync(projectId, publication.PipelineReleaseId, payload.TargetId, ct);
        var model = only ? null : await PipelineTargetModels.OfAsync(db, projectId, payload.TargetId, ct);
        var filterId = model is { Read: true } ? model.ModelId : (Guid?)null;
        var filterAt = model is { Read: true } ? model.ReadAt : (DateTimeOffset?)null;

        var list = await PipelineDataReads.ContinuationListAsync(db, publication.PipelineReleaseId, payload.TargetId, ct);

        // Already read: the same files, filtered by the same model as read the same time. A person
        // asking to read again is never answered with this.
        if (!payload.Again && state.ReadAt is not null
            && string.Equals(state.Sha256, output.File.Sha256, StringComparison.Ordinal)
            && state.FilterModelId == filterId && state.FilterModelReadAt == filterAt
            && DrawnLeadEvidence.IsRead(state, list))
        {
            state.Status = PipelineDataStatus.Ready;
            state.ErrorCode = null;
            await db.SaveChangesAsync(ct);
            return;
        }

        state.Status = PipelineDataStatus.Reading;
        state.ErrorCode = null;
        await db.SaveChangesAsync(ct);

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(PipelineDataLimits.Budget);
        try
        {
            var code = await ReadAsync(state, publication.Id, output, list, only, filterId, filterAt, budget.Token);
            ct.ThrowIfCancellationRequested();
            if (code is not null)
            {
                await EndAsync(projectId, payload.TargetId, PipelineDataStatus.Failed, code);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await EndAsync(projectId, payload.TargetId, PipelineDataStatus.Failed, DataOutCodes.Data.ExportTooSlow);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && JobRetry.IsPassing(e))
        {
            // The store or the database could not be reached: worth trying again, up to the queue's ceiling.
            var again = JobRetry.WillBeRetried(job, e, ct);
            await EndAsync(
                projectId,
                payload.TargetId,
                again ? PipelineDataStatus.Queued : PipelineDataStatus.Failed,
                again ? null : DataOutCodes.Data.ReadFailed);
            throw;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // Ours, or a row the database would not take: the same file would fail the same way.
            // Logged by its type alone; the message may quote the file.
            logger.LogError(
                "The reading of the survey data of link {ProjectId}, target {TargetId} failed: {ExceptionType}",
                projectId,
                payload.TargetId,
                e.GetType().FullName);
            await EndAsync(projectId, payload.TargetId, PipelineDataStatus.Failed, DataOutCodes.Data.ReadFailed);
        }
    }

    /// <summary>
    /// A reading the queue gave up without its handler ending it — its runner was lost on the last
    /// attempt — is failed, unless another reading of the same target waits to run.
    /// </summary>
    public async Task AbandonedAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (AbandonedJob.PayloadOf<PipelineDataReadPayload>(job) is not { } payload)
        {
            return;
        }

        var projectId = await db.PipelinePublications.AsNoTracking()
            .Where(p => p.Id == payload.PublicationId)
            .Select(p => (Guid?)p.PipelineProjectId)
            .FirstOrDefaultAsync(ct);
        if (projectId is null)
        {
            return;
        }

        var others = await db.ProcessingJobs.AsNoTracking()
            .Where(j => j.Kind == Kind && j.Id != job.Id
                && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running))
            .ToListAsync(ct);
        if (others.Any(j => PipelineDataReads.Payload(j)?.TargetId == payload.TargetId))
        {
            return;
        }

        await db.PipelineDataStates
            .Where(s => s.PipelineProjectId == projectId && s.TargetId == payload.TargetId
                && (s.Status == PipelineDataStatus.Reading || s.Status == PipelineDataStatus.Queued))
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, PipelineDataStatus.Failed)
                .SetProperty(x => x.ErrorCode, DataOutCodes.Data.ReadFailed), ct);
    }

    /// <summary>Reads the file and writes the evidence in one transaction; answers the reader's refusal, or null.</summary>
    private async Task<string?> ReadAsync(
        PipelineDataState state,
        Guid publicationId,
        PipelineDataOutput output,
        PipelineReleaseOutput? list,
        bool only,
        Guid? filterId,
        DateTimeOffset? filterAt,
        CancellationToken budget)
    {
        if (!store.Holds(output.File.Sha256, output.File.SizeBytes))
        {
            return DataOutCodes.Data.FilesGone;
        }

        SqlExportResult result;
        await using (var file = store.OpenRead(output.File.Sha256))
        {
            result = TherionSqlExport.Parse(file, PipelineDataLimits.Export, budget);
        }

        budget.ThrowIfCancellationRequested();
        if (result.Code is { } refused)
        {
            return refused;
        }

        IReadOnlySet<string>? surveys = null;
        if (filterId is { } modelId)
        {
            surveys = ModelSurveys.In(result.Export!, await SurveyNamesAsync(modelId, budget));
        }

        // A list that cannot be read is said beside the reading and never fails it.
        var asksLeads = output.Bind.Leads == PipelineDataBind.Review;
        var drawn = asksLeads && list is not null ? DrawnLeadEvidence.Read(store, list, budget) : null;

        await using var tx = await db.Database.BeginTransactionAsync(budget);
        await PipelineStationBindingsSql.LockStateAsync(db, state.PipelineProjectId, state.TargetId, budget);

        // As it is now: the end of the model's reading may have named the stations' model meanwhile.
        await db.Entry(state).ReloadAsync(budget);
        var counts = await SurveyEvidence.ReplaceAsync(db, state, new SurveyEvidenceReading(result.Export!, output.Bind, surveys, only), budget);
        await DrawnLeadEvidence.ReplaceAsync(db, state, result.Export!, drawn is null ? null : list, drawn, budget);
        state.Status = PipelineDataStatus.Ready;
        state.ErrorCode = null;
        state.PipelinePublicationId = publicationId;
        state.Sha256 = output.File.Sha256;
        state.FilterModelId = filterId;
        state.FilterModelReadAt = filterAt;
        state.ReadAt = clock.GetUtcNow();
        state.Counts = SurveyEvidence.CountsJson(counts, drawn?.Unreadable ?? 0);
        await db.SaveChangesAsync(budget);
        await tx.CommitAsync(budget);
        return null;
    }

    /// <summary>
    /// Whether the link has no target but this one: neither its definition now nor the release read
    /// names another.
    /// </summary>
    private async Task<bool> IsOnlyTargetAsync(Guid projectId, Guid releaseId, string targetId, CancellationToken ct)
    {
        var released = await db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == releaseId)
            .Select(o => o.TargetId)
            .Distinct()
            .ToListAsync(ct);
        return released.Concat(await PipelineCaves.DefinitionTargetsAsync(db, projectId, ct))
            .All(t => string.Equals(t, targetId, StringComparison.Ordinal));
    }

    /// <summary>
    /// The surveys the model's legs were measured in, an empty name for the project as a whole. The
    /// legs say it, not the stations: a survey that names its stations in its parent's place has
    /// none of its own, and a survey only joined to the model's has one there. A model with no leg
    /// answers with its stations'.
    /// </summary>
    private async Task<List<string>> SurveyNamesAsync(Guid modelId, CancellationToken ct)
    {
        var legs = await db.SurveyShots.AsNoTracking()
            .Where(s => s.SurveyModelId == modelId)
            .Select(s => s.SurveyName ?? "")
            .Distinct()
            .ToListAsync(ct);
        return legs.Count > 0
            ? legs
            : await db.SurveyStations.AsNoTracking()
                .Where(s => s.SurveyModelId == modelId)
                .Select(s => s.SurveyName ?? "")
                .Distinct()
                .ToListAsync(ct);
    }

    /// <summary>
    /// Writes how the reading ended on a change tracker cleared of the reading: a save that failed
    /// leaves its entities pending, and saving through it would send them again and fail again. The
    /// evidence that was there is not touched.
    /// </summary>
    private async Task EndAsync(Guid projectId, string targetId, PipelineDataStatus status, string? code)
    {
        db.ChangeTracker.Clear();
        await db.PipelineDataStates
            .Where(s => s.PipelineProjectId == projectId && s.TargetId == targetId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, status)
                .SetProperty(x => x.ErrorCode, code), CancellationToken.None);
    }
}

/// <summary>
/// The limits a reading holds an export to and the time it may take, its writing included. Not
/// options: they bound what one committer's file may cost a worker, which is not an installation's
/// choice.
/// </summary>
internal static class PipelineDataLimits
{
    public static SqlExportLimits Export => SqlExportLimits.Default;

    public static TimeSpan Budget => SqlExportLimits.Budget;
}
