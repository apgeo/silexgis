// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>
/// The document one output of a linked repository was last saved to by a person, out of a build's
/// files: what lets the next saving of the same output offer a new revision of that document instead
/// of a second one.
/// </summary>
/// <remarks>
/// Not a slot: no publication writes it, and nothing follows from it. The document is an ordinary one
/// of the person who saved it; the row goes with the link, with the cave and with the document.
/// </remarks>
public class PipelineSavedDocument : ITimestamped
{
    public Guid PipelineProjectId { get; set; }

    /// <summary>The target the output belongs to; empty for an output of no target.</summary>
    public required string TargetId { get; set; }

    public required string OutputId { get; set; }

    /// <summary>The cave the document was made for: a target that feeds another cave since starts a document of its own.</summary>
    public Guid CaveFeatureId { get; set; }

    public Guid DocumentId { get; set; }

    /// <summary>The hash of the file last saved.</summary>
    public required string LastSha256 { get; set; }

    /// <summary>Who last saved it; null once the account is gone.</summary>
    public Guid? SavedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
