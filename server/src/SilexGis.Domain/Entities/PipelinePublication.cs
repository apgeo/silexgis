// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>Whether a publication moved a link forward or back. Stored as smallint; append, never renumber.</summary>
public enum PipelinePublicationKind : short
{
    Publish = 0,

    /// <summary>A release older than what a target had, written forward as new revisions.</summary>
    Rollback = 1,
}

/// <summary>Who asked for a publication. Stored as smallint; append, never renumber.</summary>
public enum PipelinePublicationMode : short
{
    /// <summary>A person, by pressing Publish.</summary>
    Manual = 0,

    /// <summary>The link's automatic publishing, in the name of the account it runs as.</summary>
    Automatic = 1,
}

/// <summary>Where a publication stands. Stored as smallint; append, never renumber.</summary>
public enum PipelinePublicationStatus : short
{
    /// <summary>Asked for, and its job not ended. At most one per link, held by the database.</summary>
    Applying = 0,

    Applied = 1,

    Failed = 2,
}

/// <summary>
/// One move of a link's Live pointer: a release published, or an older one rolled back to — who,
/// when, by hand or automatically, which targets, and what each output became.
/// </summary>
/// <remarks>
/// <para>
/// Numbered per link and stage when it is asked for, never reused: a publication that failed or
/// changed nothing keeps its number, so the numbers have gaps.
/// </para>
/// <para>
/// A publication is held, for good, to the caves written on its own row: its result names entities
/// of those caves, and somebody who cannot place one of them is not shown it.
/// </para>
/// </remarks>
public class PipelinePublication : ITimestamped
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PipelineProjectId { get; set; }

    /// <summary>The stage it moves; <see cref="PipelineStageNames.Live"/>.</summary>
    public string Stage { get; set; } = PipelineStageNames.Live;

    /// <summary>Per link and stage, taken when it is asked for under the link's row lock.</summary>
    public int Number { get; set; }

    public Guid PipelineReleaseId { get; set; }

    /// <summary>The stage's release before this one; null for the first, or once that release is gone.</summary>
    public Guid? PreviousReleaseId { get; set; }

    /// <summary>
    /// The targets it covers: those the request named, or every target of the release. Live for a
    /// target is the release of the newest applied publication whose targets hold it.
    /// </summary>
    public string[] Targets { get; set; } = [];

    /// <summary>
    /// The caves the link covered when it was asked for, together with the release's. The
    /// publication and its result are held to them for good; an id that no longer names a cave is
    /// ignored.
    /// </summary>
    public Guid[] CoveredCaves { get; set; } = [];

    public PipelinePublicationKind Kind { get; set; }

    public PipelinePublicationMode Mode { get; set; }

    /// <summary>Who published; null once the account is gone — the audit trail and the survey version keep who it was.</summary>
    public Guid? PublishedBy { get; set; }

    public PipelinePublicationStatus Status { get; set; } = PipelinePublicationStatus.Applying;

    /// <summary>A stable code for why it failed; null otherwise.</summary>
    public string? ErrorCode { get; set; }

    /// <summary>The powers the request named, acknowledged by the publisher.</summary>
    public string[] Acknowledged { get; set; } = [];

    /// <summary>
    /// The files copied into the file store for this publication and not yet owned by any row, as
    /// <c>[{ "sha256", "path" }]</c> (jsonb). Written before the next copy starts, so that a clean-up
    /// after a crash works from the row and not from a process that no longer exists; emptied by
    /// the apply and by the clean-up.
    /// </summary>
    public string Staged { get; set; } = "[]";

    /// <summary>The whole result as its page shows it (jsonb); <c>{}</c> while applying.</summary>
    public string Result { get; set; } = "{}";

    /// <summary>The queue's job that applies it; a job row may be pruned, so this is not a key.</summary>
    public long? JobId { get; set; }

    /// <summary>
    /// The tag this publication leaves on its release's commit in the repository on the installation's
    /// own git server (<see cref="Pipelines.Publishing.PublicationTags"/>); null where it leaves none.
    /// </summary>
    public string? TagName { get; set; }

    /// <summary>When the tag was written; null until it is.</summary>
    public DateTimeOffset? TaggedAt { get; set; }

    /// <summary>Why the tag is not written yet, or never will be; null while nothing has gone wrong. The publication stands whatever this says.</summary>
    public string? TagErrorCode { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>The names of a link's stages.</summary>
public static class PipelineStageNames
{
    /// <summary>What is published: the only stage this version of SilexGIS writes.</summary>
    public const string Live = "live";
}

/// <summary>
/// Where one of a link's stages points: its newest applied publication and that publication's
/// release — the line of the link's history, kept in the history of the link's own cave.
/// </summary>
/// <remarks>
/// Not by itself what every target shows: a publication may cover some targets and withhold an
/// output, so Live for a target is read from the publications and for an output from its slot.
/// </remarks>
public class PipelineStage : ITimestamped, IAuditable, IAuditChild
{
    public Guid PipelineProjectId { get; set; }

    public string Name { get; set; } = PipelineStageNames.Live;

    /// <summary>The link's own cave, written with the row, under which the cave's history shows each move.</summary>
    public Guid CaveFeatureId { get; set; }

    public Guid PipelineReleaseId { get; set; }

    /// <summary>The publication that put the stage where it is.</summary>
    public Guid PipelinePublicationId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string AuditId => $"{PipelineProjectId}/{Name}";

    // A stage's moves surface in its cave's timeline, as a survey model's do.
    public string RootEntityType => nameof(Feature);

    public string RootEntityId => CaveFeatureId.ToString();
}
