// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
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

    /// <summary>What identifies a line plot as it was compared: its file, and everything that says where its stations are.</summary>
    public static string LineHash(SurveyModel line)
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
            && ScanRecipes.FromOptionsJson(upload.Options)?.Steps.Any(s => s.StepId == PointCloudOutlineStep.StepId) == true;
    }

    /// <summary>The job of one comparison, added to the caller's save.</summary>
    public static void Queue(SilexGisDbContext db, Guid comparisonId)
    {
        ArgumentNullException.ThrowIfNull(db);
        db.ProcessingJobs.Add(new ProcessingJob
        {
            // No requester is named: the generic notice of a finished job would have nothing to say
            // about a comparison, and whoever asked is looking at the scan.
            Kind = ProcessingJobKinds.ScanComparison,
            Payload = JsonSerializer.Serialize(new ScanComparisonPayload(comparisonId), JsonSerializerOptions.Web),
        });
    }

    /// <summary>
    /// Queues every comparison that waited for a run of this upload's scan, however the run ended: the
    /// job finds the outline there or says that there is none. Added to the caller's save. Asked for a
    /// second time it queues them a second time, which costs a few seconds and changes nothing.
    /// </summary>
    public static async Task QueueWaitingAsync(SilexGisDbContext db, Guid uploadId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var waiting = await db.ScanComparisons.AsNoTracking()
            .Where(c => c.Status == ScanComparisonStatus.Pending
                && db.SurveyModels.Any(m => m.Id == c.ScanModelId && m.SurveyUploadId == uploadId))
            .Select(c => c.Id)
            .ToListAsync(ct);
        foreach (var id in waiting)
        {
            Queue(db, id);
        }
    }

    private static string Hash(object?[] of) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(
            '|', of.Select(v => v is IFormattable number ? number.ToString(null, CultureInfo.InvariantCulture) : v?.ToString())))));
}
