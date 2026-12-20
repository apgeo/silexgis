// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Releases;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>The payload of a <c>pipeline-publish</c> job.</summary>
public sealed record PipelinePublishPayload(Guid PublicationId);

/// <summary>
/// A link's publications as the routes, the job and automatic publishing share them: Live per
/// target, whether one is applying, and asking for a new one.
/// </summary>
public static class PipelinePublications
{
    /// <summary>The name of the index that keeps one publication of a link applying at a time.</summary>
    public const string OneApplyingIndex = "ux_pipeline_publications_one_applying";

    /// <summary>
    /// Per target, the release of the newest applied publication whose targets hold it — Live is
    /// judged per target, because a publication may cover some of a release's targets only.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, TargetLive>> LiveAsync(SilexGisDbContext db, Guid projectId, CancellationToken ct) =>
        (await PipelineReleases.LiveAsync(db, projectId, ct)).ToDictionary(t => t.TargetId, StringComparer.Ordinal);

    /// <summary>Whether a publication of the link is applying.</summary>
    public static Task<bool> ApplyingAsync(SilexGisDbContext db, Guid projectId, CancellationToken ct) =>
        db.PipelinePublications.AnyAsync(p => p.PipelineProjectId == projectId && p.Status == PipelinePublicationStatus.Applying, ct);

    /// <summary>Whether a save failed because another publication of the link was asked for first.</summary>
    public static bool IsAlreadyApplying(Exception e) =>
        e is DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: OneApplyingIndex } };

    /// <summary>
    /// Adds a publication of <paramref name="release"/> and the job that applies it, numbered after
    /// the link's last under the link's row lock — inside the caller's transaction, which it needs.
    /// The caller saves; the job's id is written to the row by <see cref="LinkJob"/> after that save.
    /// </summary>
    public static async Task<(PipelinePublication Publication, ProcessingJob Job)> AddAsync(
        SilexGisDbContext db,
        PipelineProject project,
        PipelineRelease release,
        IReadOnlyList<string> targets,
        IReadOnlyList<Guid> coveredCaves,
        PipelinePublicationKind kind,
        PipelinePublicationMode mode,
        Guid publishedBy,
        IReadOnlyCollection<string> acknowledged,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(release);
        await PipelineStoreSql.LockProjectAsync(db, project.Id, ct);
        var number = (await db.PipelinePublications
            .Where(p => p.PipelineProjectId == project.Id && p.Stage == PipelineStageNames.Live)
            .MaxAsync(p => (int?)p.Number, ct) ?? 0) + 1;
        var publication = new PipelinePublication
        {
            PipelineProjectId = project.Id,
            Number = number,
            PipelineReleaseId = release.Id,
            Targets = [.. targets],
            CoveredCaves = [.. coveredCaves.Concat(release.CoveredCaves).Distinct()],
            Kind = kind,
            Mode = mode,
            PublishedBy = publishedBy,
            Acknowledged = [.. acknowledged.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
        };
        db.PipelinePublications.Add(publication);
        var job = new ProcessingJob
        {
            Kind = ProcessingJobKinds.PipelinePublish,
            Payload = JsonSerializer.Serialize(new PipelinePublishPayload(publication.Id), JsonSerializerOptions.Web),
            RequestedBy = publishedBy,
        };
        db.ProcessingJobs.Add(job);
        return (publication, job);
    }

    /// <summary>Names the job on its publication, once the save has given the job its id.</summary>
    public static void LinkJob(PipelinePublication publication, ProcessingJob job)
    {
        ArgumentNullException.ThrowIfNull(publication);
        ArgumentNullException.ThrowIfNull(job);
        publication.JobId = job.Id;
    }
}
