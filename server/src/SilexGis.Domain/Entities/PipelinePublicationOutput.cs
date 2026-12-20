// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>What a publication did with one output. Stored as smallint; append, never renumber.</summary>
public enum PipelinePublishOutcome : short
{
    /// <summary>A new thing of the cave was made for it.</summary>
    Created = 0,

    /// <summary>The thing its slot names was written again.</summary>
    Updated = 1,

    /// <summary>The thing its slot names already held the output's file.</summary>
    Unchanged = 2,

    /// <summary>Not written, with a stable code saying why.</summary>
    Withheld = 3,

    /// <summary>Published as a download only: nothing of the cave is written for it.</summary>
    Download = 4,
}

/// <summary>
/// What one output became in one publication, as a row — so that "latest", Live per target and the
/// publications that changed a slot are queries rather than a search through each result.
/// </summary>
/// <remarks>Written in the apply's transaction by the same function that writes the publication's result.</remarks>
public class PipelinePublicationOutput
{
    public Guid PipelinePublicationId { get; set; }

    public required string TargetId { get; set; }

    public required string OutputId { get; set; }

    /// <summary>The slot's role, or <see cref="PipelineSlotRole.Download"/> for an output published as a download only.</summary>
    public PipelineSlotRole Role { get; set; }

    public PipelinePublishOutcome Outcome { get; set; }

    /// <summary>The stable code of a withheld outcome; null otherwise.</summary>
    public string? Code { get; set; }

    /// <summary>The release's file for the output; null when the release lacks it.</summary>
    public string? Sha256 { get; set; }

    /// <summary>The slot written or left; null for a download, or once the slot is gone.</summary>
    public Guid? PipelineSlotId { get; set; }
}
