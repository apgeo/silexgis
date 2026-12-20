// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Releases;

/// <summary>What one target of a link shows: the release of the newest applied publication that covered it.</summary>
/// <param name="TargetId">The target.</param>
/// <param name="ReleaseId">The release that is Live for it.</param>
/// <param name="ReleaseNumber">That release's number.</param>
/// <param name="PublicationId">The publication that made it Live.</param>
/// <param name="PublicationNumber">That publication's number.</param>
/// <param name="PublishedAt">When that publication ended.</param>
public sealed record TargetLive(
    string TargetId, Guid ReleaseId, int ReleaseNumber, Guid PublicationId, int PublicationNumber, DateTimeOffset? PublishedAt);

/// <summary>A file "latest" answers: the manifest's row, its release, and the publication that wrote it (none for a preview).</summary>
/// <param name="Release">The release whose file it is.</param>
/// <param name="File">The manifest's row of the file.</param>
/// <param name="PublicationNumber">The publication that published it; null for the newest release asked as a preview.</param>
public sealed record PublishedFile(PipelineRelease Release, PipelineReleaseOutput File, int? PublicationNumber);

/// <summary>
/// The reads of a link's releases and what is published of them: Live per target, and the file
/// "latest" answers per target and output.
/// </summary>
/// <remarks>
/// Live is judged per target, never from the link's one stage row: a publication may cover some of
/// a release's targets and withhold some of its outputs, so the newest publication's release is not
/// what every target shows. A target's Live is the release of the newest applied publication whose
/// targets hold it; an output's published file is what its slot last took, or — for an output that is
/// only a download — the file of the newest applied publication that covered its target and gave it.
/// </remarks>
public static class PipelineReleases
{
    /// <summary>Every target any applied publication of the link covered, with what is Live for it, in the targets' order.</summary>
    public static async Task<IReadOnlyList<TargetLive>> LiveAsync(SilexGisDbContext db, Guid projectId, CancellationToken ct)
    {
        // A link's publications are few and never deleted while it lives: read them whole, newest
        // first, and give each target the first that holds it.
        var applied = await (
                from p in db.PipelinePublications.AsNoTracking()
                where p.PipelineProjectId == projectId && p.Stage == PipelineStageNames.Live && p.Status == PipelinePublicationStatus.Applied
                join r in db.PipelineReleases.AsNoTracking() on p.PipelineReleaseId equals r.Id
                orderby p.Number descending
                select new { p.Id, p.Number, p.Targets, p.FinishedAt, ReleaseId = r.Id, ReleaseNumber = r.Number })
            .ToListAsync(ct);
        var live = new Dictionary<string, TargetLive>(StringComparer.Ordinal);
        foreach (var publication in applied)
        {
            foreach (var target in publication.Targets)
            {
                live.TryAdd(target, new TargetLive(
                    target, publication.ReleaseId, publication.ReleaseNumber, publication.Id, publication.Number, publication.FinishedAt));
            }
        }

        return [.. live.Values.OrderBy(t => t.TargetId, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The targets of the link's releases that have an output of <paramref name="outputId"/>, in
    /// order; empty when no release ever had it.
    /// </summary>
    public static async Task<IReadOnlyList<string>> TargetsWithOutputAsync(
        SilexGisDbContext db, Guid projectId, string outputId, CancellationToken ct) =>
        await (
                from o in db.PipelineReleaseOutputs.AsNoTracking()
                join r in db.PipelineReleases.AsNoTracking() on o.PipelineReleaseId equals r.Id
                where r.PipelineProjectId == projectId && o.OutputId == outputId
                select o.TargetId)
            .Distinct()
            .OrderBy(t => t)
            .ToListAsync(ct);

    /// <summary>
    /// What is published of one output of one target: the file of the release its live slot last
    /// took; for an output with no slot — a download only — the file of the newest applied
    /// publication that covered the target and gave that output as a download. Null when nothing
    /// of it was ever published, or its slot was never written.
    /// </summary>
    public static async Task<PublishedFile?> PublishedFileAsync(
        SilexGisDbContext db, Guid projectId, string targetId, string outputId, CancellationToken ct)
    {
        var slot = await db.PipelineSlots.AsNoTracking()
            .Where(s => s.PipelineProjectId == projectId && s.TargetId == targetId && s.OutputId == outputId && s.RetiredAt == null)
            .OrderByDescending(s => s.UpdatedAt)
            .FirstOrDefaultAsync(ct);
        if (slot is not null)
        {
            if (slot.LastReleaseId is not { } releaseId)
            {
                return null;
            }

            var number = slot.LastPublicationId is { } publicationId
                ? await db.PipelinePublications.AsNoTracking().Where(p => p.Id == publicationId).Select(p => (int?)p.Number).FirstOrDefaultAsync(ct)
                : null;
            return await FileOfAsync(db, releaseId, targetId, outputId, number, ct);
        }

        var download = await (
                from p in db.PipelinePublications.AsNoTracking()
                join o in db.PipelinePublicationOutputs.AsNoTracking() on p.Id equals o.PipelinePublicationId
                where p.PipelineProjectId == projectId && p.Stage == PipelineStageNames.Live && p.Status == PipelinePublicationStatus.Applied
                    && p.Targets.Contains(targetId)
                    && o.TargetId == targetId && o.OutputId == outputId
                    && o.Outcome == PipelinePublishOutcome.Download && o.Sha256 != null
                orderby p.Number descending
                select new { p.PipelineReleaseId, p.Number })
            .FirstOrDefaultAsync(ct);
        return download is null ? null : await FileOfAsync(db, download.PipelineReleaseId, targetId, outputId, download.Number, ct);
    }

    /// <summary>The newest release of the link that has a file of that target's output, as a preview of what publishing it would give.</summary>
    public static async Task<PublishedFile?> NewestFileAsync(
        SilexGisDbContext db, Guid projectId, string targetId, string outputId, CancellationToken ct)
    {
        var releaseId = await (
                from o in db.PipelineReleaseOutputs.AsNoTracking()
                join r in db.PipelineReleases.AsNoTracking() on o.PipelineReleaseId equals r.Id
                where r.PipelineProjectId == projectId && o.TargetId == targetId && o.OutputId == outputId
                orderby r.Number descending
                select (Guid?)r.Id)
            .FirstOrDefaultAsync(ct);
        return releaseId is { } id ? await FileOfAsync(db, id, targetId, outputId, null, ct) : null;
    }

    /// <summary>The first file of a release's output, with its release.</summary>
    private static async Task<PublishedFile?> FileOfAsync(
        SilexGisDbContext db, Guid releaseId, string targetId, string outputId, int? publicationNumber, CancellationToken ct)
    {
        var release = await db.PipelineReleases.AsNoTracking().FirstOrDefaultAsync(r => r.Id == releaseId, ct);
        var file = await db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == releaseId && o.TargetId == targetId && o.OutputId == outputId)
            .OrderBy(o => o.Part)
            .FirstOrDefaultAsync(ct);
        return release is null || file is null ? null : new PublishedFile(release, file, publicationNumber);
    }
}
