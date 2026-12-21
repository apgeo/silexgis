// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// Makes the survey version a publication files under a cave it wrote to, inside the publication's
/// transaction, ended as succeeded in it.
/// </summary>
public interface IPublishedVersionWriter
{
    /// <summary>
    /// The version of <paramref name="cave"/>'s survey for the link — the link's own survey, or a
    /// bound target's — made for <paramref name="publication"/>, with the survey made first when it
    /// does not exist yet.
    /// </summary>
    /// <param name="link">The link that publishes.</param>
    /// <param name="release">The release published.</param>
    /// <param name="publication">The publication being applied.</param>
    /// <param name="targetId">The bound target the cave is fed by; null for the link's own cave.</param>
    /// <param name="cave">The cave written to.</param>
    /// <param name="publisher">Whose publication it is.</param>
    /// <param name="sources">The snapshot, configurations and logs the publication staged, which the version is filed with.</param>
    /// <param name="ct">Stops the write.</param>
    Task<PublishedVersion> MakeAsync(
        PipelineProject link,
        PipelineRelease release,
        PipelinePublication publication,
        string? targetId,
        Feature cave,
        AccessContext publisher,
        PublishSources sources,
        CancellationToken ct);

    /// <summary>
    /// Takes back, inside the same transaction, a version <see cref="MakeAsync"/> made for a cave the
    /// publication in the end wrote nothing to — every write refused, or every output already there —
    /// so that no survey version stands for a publication that changed nothing of the cave.
    /// </summary>
    /// <param name="made">What <see cref="MakeAsync"/> answered for the cave.</param>
    /// <param name="ct">Stops the write.</param>
    Task WithdrawAsync(PublishedVersion made, CancellationToken ct);
}

/// <summary>The survey a publication's version belongs to, and the version.</summary>
public sealed record PublishedVersion(CaveSurvey Survey, SurveyUpload Version);
