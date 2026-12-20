// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>What kind of thing of a cave a slot writes. Stored as smallint; append, never renumber.</summary>
public enum PipelineSlotRole : short
{
    Model = 0,

    Document = 1,

    MapSheet = 2,

    VectorLayer = 3,

    /// <summary>
    /// No slot: an output published as a download only. Named so that a publication's output rows
    /// share one vocabulary with the slots; a slot never has it.
    /// </summary>
    Download = 4,
}

/// <summary>
/// One thing of a cave that a linked repository writes, for that thing's whole life: a survey
/// model, a document, a map sheet or a vector layer, keyed by the link, the target, the output and
/// the role. Publishing a release writes the same thing again.
/// </summary>
/// <remarks>
/// <para>
/// The slot table is the provenance of a thing a build made — no column on the thing says so — and
/// what a clean-up asks before it removes anything: a thing a live slot names is never removed by a
/// survey version's clean-up.
/// </para>
/// <para>
/// A slot whose target is bound to another cave is retired: the thing stays where it is and is no
/// longer written. Unlinking the repository removes the slots and leaves every thing in place.
/// </para>
/// </remarks>
public class PipelineSlot : ITimestamped
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PipelineProjectId { get; set; }

    public required string TargetId { get; set; }

    public required string OutputId { get; set; }

    public PipelineSlotRole Role { get; set; }

    /// <summary>The cave the thing belongs to.</summary>
    public Guid CaveFeatureId { get; set; }

    public Guid? SurveyModelId { get; set; }

    public Guid? DocumentId { get; set; }

    public Guid? GeoreferencedMapId { get; set; }

    public Guid? GeofileId { get; set; }

    /// <summary>
    /// The release whose file the slot holds — what "latest" answers from. Moved by an unchanged
    /// outcome as well: the thing then holds that release's content byte for byte.
    /// </summary>
    public Guid? LastReleaseId { get; set; }

    /// <summary>
    /// The file the pipeline last wrote. A record, not the test of "unchanged": a person may have
    /// replaced the thing's file since, and that is read from the thing itself.
    /// </summary>
    public string? LastSha256 { get; set; }

    public Guid? LastPublicationId { get; set; }

    /// <summary>When the slot's target was bound to another cave; null while it is written.</summary>
    public DateTimeOffset? RetiredAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
