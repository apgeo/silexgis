// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Releases;
using SilexGis.Infrastructure.Scans;

namespace SilexGis.Infrastructure.Jobs;

/// <summary>
/// Works out how far apart a scan and a survey are — a line plot of the scan's cave, or what a build
/// of a linked repository made — and writes it on the comparison's row.
/// </summary>
/// <remarks>
/// <para>
/// Runs for nobody in particular and reads what only some may: the survey's stations and the outline
/// of the scan. All of it ends on the row, which the routes hand out by the survey models' own rule,
/// and none of it in a log line, where only ids, counts and codes are written.
/// </para>
/// <para>
/// One comparison is in memory at a time, however many workers the lane has: with the largest
/// outline, a file of 48 MB, it was measured to take 150 MB, and 280 with the largest survey as well.
/// </para>
/// </remarks>
public class ScanComparisonHandler(
    SilexGisDbContext db, IFileStore fileStore, ReleaseSurveyReader releases, TimeProvider clock, ILogger<ScanComparisonHandler> logger)
    : IProcessingJobHandler
{
    /// <summary>It broke off, for a reason the server's log has.</summary>
    public const string FailedCode = "scan_comparison.failed";

    /// <summary>The most stations kept with a comparison, the furthest from rock first.</summary>
    public const int MaxStationsKept = 20_000;

    /// <summary>More legs than any survey of <see cref="ScanComparison.MaxStations"/> stations has.</summary>
    private const int MaxLegs = 200_000;

    /// <summary>
    /// Past this it is broken off. The largest outline and the largest survey take well under a minute;
    /// what takes longer was made to.
    /// </summary>
    protected virtual TimeSpan TimeAllowed => TimeSpan.FromMinutes(5);

    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    public virtual string Kind => ProcessingJobKinds.ScanComparison;

    // A second run does nothing twice: all it writes is one row, in one statement.
    public bool RetriesPassingFailures => true;

    public Task AbandonedAsync(ProcessingJob job, CancellationToken ct) =>
        AbandonedJob.PayloadOf<ScanComparisonPayload>(job) is { } payload ? FailAsync(payload.ComparisonId, ct) : Task.CompletedTask;

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var payload = JsonSerializer.Deserialize<ScanComparisonPayload>(job.Payload, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Empty scan-comparison payload.");
        var row = await db.ScanComparisons.AsNoTracking().FirstOrDefaultAsync(c => c.Id == payload.ComparisonId, ct);
        var scan = row is null ? null : await db.SurveyModels.AsNoTracking().FirstOrDefaultAsync(m => m.Id == row.ScanModelId, ct);
        if (row is null || scan is null)
        {
            // Gone with its scan or its survey.
            return;
        }

        if (scan.SurveyUploadId is { } uploadId
            && await db.SurveyUploads.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uploadId, ct) is { } upload
            && ScanComparisons.IsBeingPrepared(upload))
        {
            // The scan is being prepared for this very comparison: the end of that run queues it again.
            return;
        }

        await Row(row.Id).ExecuteUpdateAsync(
            s => s.SetProperty(c => c.Status, ScanComparisonStatus.Running).SetProperty(c => c.RunningOf, (string?)null), ct);
        try
        {
            await CompareAsync(row, scan, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            if (JobRetry.WillBeRetried(job, e, ct))
            {
                await Row(row.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, ScanComparisonStatus.Pending), ct);
            }
            else
            {
                await FailAsync(row.Id, ct);
            }

            throw;
        }
    }

    private async Task CompareAsync(ScanComparisonRow row, SurveyModel scan, CancellationToken ct)
    {
        var fit = await ScanSurveyLines.FitOfAsync(db, scan, ct);
        ScanSurveyFrame? frame;
        ScanSurveyObstacle? obstacle;
        string surveyHash;
        Func<ScanSurveyFrame, CancellationToken, Task<(ScanSurveyLine? Line, string? Refusal)>> read;
        if (row is { PipelineReleaseId: { } releaseId, TargetId: { } targetId })
        {
            (frame, obstacle) = ScanSurveyLines.FrameOfRelease(scan, fit);
            surveyHash = ScanComparisons.ReleaseHash(releaseId, targetId);
            read = async (into, stop) => await releases.ReadAsync(releaseId, targetId, stop) is var made && made.Extraction is { } survey
                ? (await ScanSurveyLines.ReadAsync(survey, into, ScanComparison.MaxStations, MaxLegs, stop), null)
                : (null, made.Refusal);
        }
        else if (await ScanSurveyLines.LinePlotAsync(db, row.CaveFeatureId, row.LineModelId, ct) is { } line && line.Id == row.LineModelId)
        {
            (frame, obstacle) = ScanSurveyLines.FrameOf(scan, line, fit);
            surveyHash = ScanComparisons.LineHash(line);
            read = async (into, stop) => (await ScanSurveyLines.ReadAsync(db, line.Id, into, ScanComparison.MaxStations, MaxLegs, stop), null);
        }
        else
        {
            await RefuseAsync(row.Id, ScanComparisonRefusals.NoSurvey, null, ct);
            return;
        }

        if (frame is null)
        {
            await RefuseAsync(row.Id, RefusalOf(obstacle), null, ct);
            return;
        }

        var outline = await ScanComparisons.OutlineAsync(db, scan, ct);
        var path = outline is null
            ? null
            : await db.StoredFiles.AsNoTracking().Where(f => f.Id == outline.FileId).Select(f => f.StoragePath).FirstOrDefaultAsync(ct);
        if (outline is null || path is null || !File.Exists(fileStore.GetAbsolutePath(path)))
        {
            // Before the survey is read: an unprepared scan is the usual state of one a repository has
            // just named, and reading a whole model for each release would find nothing to do with it.
            await RefuseAsync(row.Id, ScanComparisonRefusals.OutlineMissing, frame, ct);
            await DropAsync(outline, ct);
            return;
        }

        var comparing = ScanComparisons.InputsHash(frame, surveyHash, outline.Id);
        await Row(row.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.RunningOf, comparing), ct);
        await OneAtATime.WaitAsync(ct);
        ScanComparisonOutcome found;
        try
        {
            using var allowed = CancellationTokenSource.CreateLinkedTokenSource(ct);
            allowed.CancelAfter(TimeAllowed);
            found = await FoundAsync(scan, read, frame, path, allowed.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Not a TimeoutException, which would have the queue try the same again.
            throw new InvalidOperationException("A comparison of a scan with a survey took longer than it is allowed.");
        }
        finally
        {
            OneAtATime.Release();
        }

        if (found.Figures is null)
        {
            await RefuseAsync(row.Id, found.Refusal!, frame, ct);
            if (found.Refusal == ScanComparisonRefusals.OutlineInvalid)
            {
                await DropAsync(outline, ct);
            }

            return;
        }

        var figures = JsonSerializer.Serialize(found.Figures with { PlacedOn = frame.Fitted.Count }, JsonSerializerOptions.Web);
        var stations = JsonSerializer.Serialize(found.Stations.Take(MaxStationsKept), JsonSerializerOptions.Web);
        var (placement, compared) = (ScanComparisons.PlacementHash(frame), surveyHash);
        var now = clock.GetUtcNow();
        await Row(row.Id).ExecuteUpdateAsync(
            s => s.SetProperty(c => c.Status, ScanComparisonStatus.Done)
                .SetProperty(c => c.ErrorCode, (string?)null)
                .SetProperty(c => c.Figures, figures)
                .SetProperty(c => c.Stations, stations)
                .SetProperty(c => c.OutlineArtifactId, outline.Id)
                .SetProperty(c => c.PlacementHash, placement)
                .SetProperty(c => c.LineHash, compared)
                .SetProperty(c => c.FinishedAt, now),
            ct);
        logger.LogInformation(
            "Comparison {ComparisonId}: {Covered} of {Stations} stations have rock near them, {LegsThrough} of {Legs} legs go through it",
            row.Id, found.Figures.Covered, found.Figures.Stations, found.Figures.LegsThrough, found.Figures.Legs);
    }

    private async Task<ScanComparisonOutcome> FoundAsync(
        SurveyModel scan,
        Func<ScanSurveyFrame, CancellationToken, Task<(ScanSurveyLine? Line, string? Refusal)>> survey,
        ScanSurveyFrame frame,
        string outlinePath,
        CancellationToken ct)
    {
        var (read, none) = await survey(frame, ct);
        if (read is null)
        {
            return new ScanComparisonOutcome(null, [], none);
        }

        if (read.Truncated)
        {
            return new ScanComparisonOutcome(null, [], ScanComparisonRefusals.TooLarge);
        }

        // Checked once when it was stored and again now: what is read is what is in the store today.
        ScanOutline? outline;
        await using (var stream = await fileStore.OpenReadAsync(outlinePath, ct))
        {
            string? problem;
            (outline, problem) = await ScanOutline.ReadAsync(stream, stream.Length, ct);
            if (outline is null)
            {
                logger.LogWarning("The outline of scan {ScanModelId} was not read: {Problem}", scan.Id, problem);
                return new ScanComparisonOutcome(null, [], ScanComparisonRefusals.OutlineInvalid);
            }
        }

        // Only what is underground, and in the cloud's own frame, which the outline keeps to.
        var place = new int[read.Stations.Count];
        var stations = new List<ScanComparisonStation>(read.Stations.Count);
        for (var i = 0; i < read.Stations.Count; i++)
        {
            place[i] = stations.Count;
            if (read.Stations[i] is { Underground: true } s)
            {
                stations.Add(new ScanComparisonStation(
                    s.Name,
                    s.X + frame.TilesZero.X,
                    s.Y + frame.TilesZero.Y,
                    s.Z + frame.TilesZero.Z,
                    frame.ResidualOf(s.Name, s.X, s.Y, s.Z)));
            }
        }

        var legs = read.Legs.Where(l => !l.Surface).Select(l => new ScanComparisonLeg(place[l.From], place[l.To])).ToList();
        return ScanComparison.Of(outline, stations, legs, ct);
    }

    /// <summary>Forgets the outline this comparison could not use, so that asking again has another made.</summary>
    private async Task DropAsync(ScanArtifact? outline, CancellationToken ct)
    {
        if (outline is not null)
        {
            await ScanComparisons.DropOutlineAsync(db, fileStore, outline, ct);
            logger.LogWarning("The outline {ArtifactId} of a scan could not be used and was removed", outline.Id);
        }
    }

    /// <summary>The code of what stands between a scan and a survey.</summary>
    public static string RefusalOf(ScanSurveyObstacle? obstacle) => obstacle switch
    {
        ScanSurveyObstacle.NotPlaced => ScanComparisonRefusals.NotPlaced,
        ScanSurveyObstacle.HeightsRelative => ScanComparisonRefusals.HeightsRelative,
        _ => ScanComparisonRefusals.NotTiled,
    };

    private IQueryable<ScanComparisonRow> Row(Guid id) => db.ScanComparisons.Where(c => c.Id == id);

    /// <summary>The two cannot be compared as they are now, so whatever was found before is of neither.</summary>
    /// <param name="id">The comparison.</param>
    /// <param name="code">Why.</param>
    /// <param name="frame">Where the scan stood, so that the refusal is known to be old when it stands elsewhere; null when nowhere.</param>
    /// <param name="ct">The caller's giving up.</param>
    private async Task RefuseAsync(Guid id, string code, ScanSurveyFrame? frame, CancellationToken ct)
    {
        var placement = frame is null ? null : ScanComparisons.PlacementHash(frame);
        var now = clock.GetUtcNow();
        await Row(id).ExecuteUpdateAsync(
            s => s.SetProperty(c => c.Status, ScanComparisonStatus.Refused)
                .SetProperty(c => c.ErrorCode, code)
                .SetProperty(c => c.Figures, (string?)null)
                .SetProperty(c => c.Stations, (string?)null)
                .SetProperty(c => c.OutlineArtifactId, (Guid?)null)
                .SetProperty(c => c.PlacementHash, placement)
                .SetProperty(c => c.LineHash, (string?)null)
                .SetProperty(c => c.FinishedAt, now),
            ct);
        logger.LogInformation("Comparison {ComparisonId} was refused: {Code}", id, code);
    }

    private Task FailAsync(Guid id, CancellationToken ct) =>
        Row(id)
            .Where(c => c.Status == ScanComparisonStatus.Pending || c.Status == ScanComparisonStatus.Running)
            .ExecuteUpdateAsync(
                s => s.SetProperty(c => c.Status, ScanComparisonStatus.Failed).SetProperty(c => c.ErrorCode, FailedCode), ct);
}

/// <summary>
/// The comparison of a new release's survey that nobody asked for: the same work under a kind that
/// waits behind everybody's jobs.
/// </summary>
public sealed class ReleaseScanComparisonHandler(
    SilexGisDbContext db, IFileStore fileStore, ReleaseSurveyReader releases, TimeProvider clock, ILogger<ScanComparisonHandler> logger)
    : ScanComparisonHandler(db, fileStore, releases, clock, logger)
{
    public override string Kind => ProcessingJobKinds.ReleaseScanComparison;
}
