// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>
/// A target of a linked repository bound to a cave other than the link's own. Which cave a target
/// feeds is kept here, never in the repository: the binding of a project's parts to caves is the
/// installation's own.
/// </summary>
/// <remarks>
/// <para>
/// A target with no row feeds the link's own cave. A row whose target the definition no longer has
/// is kept and ignored, so that a target that comes back finds its binding.
/// </para>
/// <para>
/// The link covers its own cave and every bound one: whoever opens the link, its builds or its
/// files must be able to place every one of them exactly.
/// </para>
/// </remarks>
public class PipelineProjectTarget : ITimestamped
{
    public Guid PipelineProjectId { get; set; }

    public required string TargetId { get; set; }

    /// <summary>
    /// The cave the target feeds; null once that cave was purged — the target is then built and
    /// never published until it is bound again. A cave in the bin keeps its row.
    /// </summary>
    public Guid? CaveFeatureId { get; set; }

    /// <summary>The survey of that cave its publications are versions of; made with the first.</summary>
    public Guid? CaveSurveyId { get; set; }

    /// <summary>Who bound it; null once the account is gone.</summary>
    public Guid? BoundBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
