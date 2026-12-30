// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Scans;

/// <summary>What a comparison's job is about.</summary>
public sealed record ScanComparisonPayload(Guid ComparisonId);

/// <summary>
/// What the comparisons of scans with surveys are made of, shared by the route that asks for one, the
/// job that makes it, and the run of a scan that prepares it.
/// </summary>
public static class ScanComparisons
{
    /// <summary>
    /// The outline of the cloud the scan is of now, or null when nobody has had one made, or only of a
    /// cloud the scan has since replaced.
    /// </summary>
    public static async Task<ScanArtifact?> OutlineAsync(SilexGisDbContext db, SurveyModel scan, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scan);
        if (scan.SurveyUploadId is not { } uploadId)
        {
            return null;
        }

        var clouds = await db.ScanArtifacts.AsNoTracking()
            .Where(a => a.SurveyUploadId == uploadId && a.Kind == ScanArtifactKind.PointCloudLaz && a.FileId == scan.FileId)
            .Select(a => a.Id)
            .ToListAsync(ct);
        return await db.ScanArtifacts.AsNoTracking()
            .Where(a => a.SurveyUploadId == uploadId
                && a.Kind == ScanArtifactKind.CloudOutline
                && a.InputArtifactIds.Any(i => clouds.Contains(i)))
            .OrderByDescending(a => a.CreatedAt)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// What identifies where a scan stands: its placement and the point its tiles are counted from.
    /// Figures made under another are of a scan that has moved since.
    /// </summary>
    public static string PlacementHash(ScanSurveyFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var (p, zero) = (frame.Placement, frame.TilesZero);
        return Hash([p.Longitude, p.Latitude, p.HeightM, p.HeadingDeg, p.PitchDeg, p.RollDeg, zero.X, zero.Y, zero.Z]);
    }

    /// <summary>What identifies a line plot as it was compared: what it is, and the reading its stations are from.</summary>
    public static string LineHash(SurveyModel line) => Hash([LineIdentity(line), line.ReaderVersion]);

    /// <summary>
    /// What identifies a line plot: its file, and everything that says where its stations are. Not the
    /// version of the reader, or an update of the application that reads every survey anew would
    /// part a scan from the survey it was placed on.
    /// </summary>
    public static string LineIdentity(SurveyModel line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return Hash(
        [
            line.FileId, line.SourceEpsg, line.Anchor?.X, line.Anchor?.Y, line.AnchorHeightM, line.AltitudesRelative,
            line.AppliedRotationDeg, line.FileOriginX, line.FileOriginY, line.FileGridScale, line.PlacedFileId,
        ]);
    }

    /// <summary>
    /// Whether the scan's run that is queued or under way was asked for an outline, so that a
    /// comparison waiting for one has only to wait.
    /// </summary>
    public static bool IsBeingPrepared(SurveyUpload upload)
    {
        ArgumentNullException.ThrowIfNull(upload);
        return upload.Status is SurveyUploadStatus.Queued or SurveyUploadStatus.Running
            && PointCloudRecipes.HasOutline(ScanRecipes.FromOptionsJson(upload.Options));
    }

    /// <summary>What a comparison is of, as one word: the scan where it stands, the survey, and the outline it is made from.</summary>
    public static string InputsHash(ScanSurveyFrame frame, SurveyModel line, Guid outlineId) =>
        InputsHash(frame, LineHash(line), outlineId);

    /// <summary>The same for a survey known by <paramref name="lineHash"/> alone.</summary>
    public static string InputsHash(ScanSurveyFrame frame, string lineHash, Guid outlineId) =>
        Hash([PlacementHash(frame), lineHash, outlineId]);

    /// <summary>What identifies the survey a release holds of one target: a release is written once and never changes.</summary>
    public static string ReleaseHash(Guid releaseId, string targetId) => Hash([releaseId, targetId]);

    /// <summary>The job's kinds: a comparison somebody asked for, and a new release's that nobody did.</summary>
    private static readonly string[] Kinds = [ProcessingJobKinds.ScanComparison, ProcessingJobKinds.ReleaseScanComparison];

    /// <summary>The jobs of comparisons that wait in the queue or are running, by comparison.</summary>
    public static async Task<ILookup<Guid, ProcessingJobStatus>> JobsAsync(SilexGisDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var jobs = await db.ProcessingJobs.AsNoTracking()
            .Where(j => Kinds.Contains(j.Kind)
                && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running))
            .ToListAsync(ct);
        return jobs
            .Select(j => (AbandonedJob.PayloadOf<ScanComparisonPayload>(j)?.ComparisonId, j.Status))
            .Where(j => j.ComparisonId is not null)
            .ToLookup(j => j.ComparisonId!.Value, j => j.Status);
    }

    /// <summary>
    /// The jobs that wait behind everybody's for the comparisons of new releases, by comparison.
    /// </summary>
    private static async Task<ILookup<Guid, long>> BehindAsync(SilexGisDbContext db, CancellationToken ct)
    {
        var jobs = await db.ProcessingJobs.AsNoTracking()
            .Where(j => j.Kind == ProcessingJobKinds.ReleaseScanComparison && j.Status == ProcessingJobStatus.Queued)
            .ToListAsync(ct);
        return jobs
            .Select(j => (AbandonedJob.PayloadOf<ScanComparisonPayload>(j)?.ComparisonId, j.Id))
            .Where(j => j.ComparisonId is not null)
            .ToLookup(j => j.ComparisonId!.Value, j => j.Id);
    }

    /// <summary>
    /// Has a comparison that waits behind everybody's jobs wait among them, now that somebody asked for
    /// it. One that is running by now is left alone.
    /// </summary>
    public static async Task BringForwardAsync(SilexGisDbContext db, Guid comparisonId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var jobs = (await BehindAsync(db, ct))[comparisonId].ToList();
        if (jobs.Count > 0)
        {
            await db.ProcessingJobs
                .Where(j => jobs.Contains(j.Id) && j.Status == ProcessingJobStatus.Queued)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.Kind, ProcessingJobKinds.ScanComparison), ct);
        }
    }

    /// <summary>
    /// Drops the comparisons of the link's releases before <paramref name="release"/> that nobody asked
    /// for and that still wait, for <paramref name="targets"/>: the newer one is measured
    /// instead, and whoever wants an older one's figures asks for them.
    /// </summary>
    public static async Task DropWaitingBeforeAsync(
        SilexGisDbContext db, PipelineRelease release, IReadOnlyCollection<string> targets, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(release);
        var behind = await BehindAsync(db, ct);
        var ids = behind.Select(j => j.Key).ToList();
        if (ids.Count == 0)
        {
            return;
        }

        // The rows first, as whoever asks for one takes them: one asked for meanwhile stays, and its job.
        var older = db.ScanComparisons.Where(c => ids.Contains(c.Id)
            && targets.Contains(c.TargetId!)
            && db.PipelineReleases.Any(r => r.Id == c.PipelineReleaseId
                && r.PipelineProjectId == release.PipelineProjectId && r.Number < release.Number));
        var dropping = await older.Select(c => c.Id).ToListAsync(ct);
        await db.ScanComparisons
            .Where(c => dropping.Contains(c.Id) && c.RequestedBy == null && c.Status == ScanComparisonStatus.Pending)
            .ExecuteDeleteAsync(ct);
        var kept = await db.ScanComparisons.Where(c => dropping.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct);
        var jobs = dropping.Except(kept).SelectMany(id => behind[id]).ToList();
        await db.ProcessingJobs.Where(j => jobs.Contains(j.Id) && j.Status == ProcessingJobStatus.Queued).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// Queues every comparison that waits for nothing any more: no job of it is left, and its scan is
    /// not being prepared. It gets there when the application stops between the end of a scan's run
    /// and the queueing that follows it. Added to the caller's save.
    /// </summary>
    public static async Task QueueForgottenAsync(SilexGisDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var waiting = await db.ScanComparisons.AsNoTracking()
            .Where(c => c.Status == ScanComparisonStatus.Pending || c.Status == ScanComparisonStatus.Running)
            .Select(c => new
            {
                c.Id,
                Asked = c.PipelineReleaseId == null || c.RequestedBy != null,
                Upload = db.SurveyUploads.FirstOrDefault(u =>
                    db.SurveyModels.Any(m => m.Id == c.ScanModelId && m.SurveyUploadId == u.Id)),
            })
            .ToListAsync(ct);
        if (waiting.Count == 0)
        {
            return;
        }

        // Read after the rows: a job that ends in between has written its row by then.
        var jobs = await JobsAsync(db, ct);
        foreach (var row in waiting.Where(r => !jobs.Contains(r.Id) && !(r.Upload is { } upload && IsBeingPrepared(upload))))
        {
            Queue(db, row.Id, row.Asked);
        }
    }

    /// <summary>
    /// Forgets an outline that cannot be used, so that the next comparison has the scan prepared anew:
    /// while its row is there, preparing would keep it.
    /// </summary>
    public static async Task DropOutlineAsync(SilexGisDbContext db, IFileStore fileStore, ScanArtifact outline, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(fileStore);
        ArgumentNullException.ThrowIfNull(outline);
        await db.ScanArtifacts.Where(a => a.Id == outline.Id).ExecuteDeleteAsync(ct);
        var file = await db.StoredFiles.FirstOrDefaultAsync(f => f.Id == outline.FileId, ct);
        if (file is null)
        {
            return;
        }

        db.StoredFiles.Remove(file);
        await db.SaveChangesAsync(ct);
        await fileStore.DeleteAsync(file.StoragePath, CancellationToken.None);
    }

    /// <summary>The job of one comparison, added to the caller's save.</summary>
    /// <param name="db">The database.</param>
    /// <param name="comparisonId">The comparison.</param>
    /// <param name="asked">Whether somebody asked for it; one nobody did waits behind everybody's jobs.</param>
    public static void Queue(SilexGisDbContext db, Guid comparisonId, bool asked)
    {
        ArgumentNullException.ThrowIfNull(db);
        db.ProcessingJobs.Add(new ProcessingJob
        {
            // No requester is named: the generic notice of a finished job would have nothing to say
            // about a comparison, and whoever asked is looking at the scan.
            Kind = asked ? ProcessingJobKinds.ScanComparison : ProcessingJobKinds.ReleaseScanComparison,
            Payload = JsonSerializer.Serialize(new ScanComparisonPayload(comparisonId), JsonSerializerOptions.Web),
        });
    }

    /// <summary>
    /// Queues every comparison that waited for a run of this upload's scan, however the run ended: the
    /// job finds the outline there or says that there is none. Added to the caller's save. One that is
    /// queued already is not queued again.
    /// </summary>
    public static async Task QueueWaitingAsync(SilexGisDbContext db, Guid uploadId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var waiting = await db.ScanComparisons.AsNoTracking()
            .Where(c => c.Status == ScanComparisonStatus.Pending
                && db.SurveyModels.Any(m => m.Id == c.ScanModelId && m.SurveyUploadId == uploadId))
            .Select(c => new { c.Id, Asked = c.PipelineReleaseId == null || c.RequestedBy != null })
            .ToListAsync(ct);
        if (waiting.Count == 0)
        {
            return;
        }

        var jobs = await JobsAsync(db, ct);
        foreach (var row in waiting.Where(r => !jobs[r.Id].Contains(ProcessingJobStatus.Queued)))
        {
            Queue(db, row.Id, row.Asked);
        }
    }

    private static string Hash(object?[] of) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(
            '|', of.Select(v => v is IFormattable number ? number.ToString(null, CultureInfo.InvariantCulture) : v?.ToString())))));
}
