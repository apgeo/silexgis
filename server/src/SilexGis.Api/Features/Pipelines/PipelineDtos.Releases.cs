// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Api.Features.Pipelines;

/// <summary>What a link shows of its releases: what is Live, its newest release, its targets.</summary>
public sealed partial record PipelineProjectDto
{
    /// <summary>The link's newest applied publication; null before anything was published.</summary>
    public PipelineLiveDto? Live { get; init; }

    /// <summary>The link's newest release; null before any build recorded one.</summary>
    public PipelineNewestReleaseDto? NewestRelease { get; init; }

    /// <summary>
    /// The publication of the link that is applying, if one is: its release, and whether its job has
    /// not started yet — the card says "queued" until it has.
    /// </summary>
    public PipelineApplyingDto? Applying { get; init; }

    /// <summary>Its targets, each with what is Live for it.</summary>
    public IReadOnlyList<PipelineTargetDto> Targets { get; init; } = [];

    /// <summary>
    /// How many documents its publications wrote belong to a cave that is protected now and are
    /// still wider than private or attached to the cave.
    /// </summary>
    public int SlotsNeedProtecting { get; init; }
}

/// <summary>The release a build recorded.</summary>
public sealed partial record PipelineRunDto
{
    /// <summary>The number of the release the build ended with; null for a build that recorded none.</summary>
    public int? ReleaseNumber { get; init; }

    /// <summary>The build changed nothing: its release step was reused and it ended with a release an earlier build recorded.</summary>
    public bool ReleaseUnchanged { get; init; }
}
