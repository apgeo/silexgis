// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>
/// One release put on one of its link's named stages by a person. Written once: a stage points at
/// the release of its newest move, and the moves together are the stage's history.
/// </summary>
/// <remarks>
/// A move writes nothing into a cave. What the cave shows is a publication, kept in its own table,
/// and no row here is ever for it.
/// </remarks>
public class PipelineStageMove : ITimestamped, IAuditable, IAuditChild
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PipelineProjectId { get; set; }

    /// <summary>The link's own cave, written with the row, under which the cave's history shows the move.</summary>
    public Guid CaveFeatureId { get; set; }

    /// <summary>The stage's name in the release's definition.</summary>
    public required string Name { get; set; }

    public Guid PipelineReleaseId { get; set; }

    /// <summary>Who moved it; null once that account is gone.</summary>
    public Guid? MovedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string AuditId => Id.ToString();

    public string RootEntityType => nameof(Feature);

    public string RootEntityId => CaveFeatureId.ToString();
}
