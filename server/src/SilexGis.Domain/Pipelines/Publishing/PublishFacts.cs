// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Pipelines.Publishing;

/// <summary>
/// Everything a publication's plan is decided from, gathered by the infrastructure as things are at
/// the moment of asking. The planner reads nothing else.
/// </summary>
/// <param name="Targets">The targets the publication covers, each with its cave as it is now.</param>
/// <param name="Powers">
/// What the publisher may create where no target says otherwise: a target's own
/// <see cref="TargetFacts.Powers"/>, decided by its cave, comes first.
/// </param>
/// <param name="Slots">The live slots of those targets, each with its thing as it is now.</param>
/// <param name="Settings">What this server allows, and how the publication was started.</param>
/// <param name="ArchiveCaveWritable">
/// For a release of sources alone, which has no target: whether the publisher may write the link's
/// own cave, where its publication files the sources. False when not asked, so a plan that was not
/// told refuses rather than writes.
/// </param>
/// <param name="ProtectedCoveredCaves">
/// Of the caves the release or the publication covers, those whose location is protected — by the
/// cave's own mark or its ancestry. A target's configuration may draw every one of them into its own
/// file, so no vector layer is made while any cave but its own is here, and none of its own cave
/// when that is here. Null for none.
/// </param>
/// <param name="LayerFileProblems">
/// Of the release's files meant for a layer, by hash: the code of what keeps one off the map — a part
/// of a shapefile missing, or its coordinate system. Null for none.
/// </param>
public sealed record PublishFacts(
    IReadOnlyList<TargetFacts> Targets,
    PublisherPowers Powers,
    IReadOnlyList<SlotFacts> Slots,
    PublishSettings Settings,
    bool ArchiveCaveWritable = false,
    IReadOnlyCollection<Guid>? ProtectedCoveredCaves = null,
    IReadOnlyDictionary<string, string>? LayerFileProblems = null);

/// <summary>One target of a publication and the cave it feeds.</summary>
/// <param name="TargetId">The target.</param>
/// <param name="CaveId">The cave it feeds; null when its bound cave is gone or in the bin.</param>
/// <param name="Protected">Whether that cave's location is protected.</param>
/// <param name="PublisherWritesCave">Whether the publisher may write that cave.</param>
/// <param name="Georeferenced">Whether the release's figures say the target's survey has a coordinate system.</param>
/// <param name="LiveReleaseNumber">The number of the release Live for the target; null when none is.</param>
/// <param name="SurveyedLengthM">The cave record's surveyed length now.</param>
/// <param name="LengthWrittenBy">Who wrote it.</param>
/// <param name="DepthM">The cave record's depth now.</param>
/// <param name="DepthWrittenBy">Who wrote it.</param>
/// <param name="CurrentMarks">Who holds the cave's current mark of each kind of model.</param>
/// <param name="Powers">
/// What the publisher may create in this target's cave — through the cave's club or across the
/// installation; null to take <see cref="PublishFacts.Powers"/>. Two targets of one publication can
/// feed caves of two clubs, and a right to create through one club is no right in the other.
/// </param>
public sealed record TargetFacts(
    string TargetId,
    Guid? CaveId,
    bool Protected,
    bool PublisherWritesCave,
    bool Georeferenced,
    int? LiveReleaseNumber,
    double? SurveyedLengthM,
    HeldBy LengthWrittenBy,
    double? DepthM,
    HeldBy DepthWrittenBy,
    IReadOnlyDictionary<SurveyModelKind, HeldBy> CurrentMarks,
    PublisherPowers? Powers = null);

/// <summary>What the publisher may create, in each domain a publication creates in.</summary>
public sealed record PublisherPowers(bool MayCreateDocument, bool MayCreateMapSheet, bool MayCreateVectorLayer);

/// <summary>What this server allows, and how the publication was started.</summary>
/// <param name="PlacementByBboxBuilt">Whether a sheet may be placed by the cave's bounding box on this server.</param>
/// <param name="Automatic">Whether the publication is made by automatic publishing.</param>
/// <param name="PublishedAutomaticallySinceSwitch">
/// Whether the link has published automatically since the mode was last switched on: until it has,
/// a standing acknowledgement may still give the creating powers.
/// </param>
public sealed record PublishSettings(bool PlacementByBboxBuilt, bool Automatic, bool PublishedAutomaticallySinceSwitch)
{
    /// <summary>
    /// No vector layer is made of a cave whose location is protected: a layer's features are its
    /// coordinates. A constant, not a setting, until the question of such layers is answered.
    /// </summary>
    public const bool VectorLayersOfProtectedCaves = false;
}

/// <summary>
/// One slot and its thing as they are now, as the thing's writer reads them. "Unchanged" is decided on
/// <paramref name="CurrentSha256"/> — the file the thing holds now — and never on what the pipeline
/// last wrote, which somebody may have changed since.
/// </summary>
/// <param name="SlotId">The slot.</param>
/// <param name="TargetId">Its target.</param>
/// <param name="OutputId">Its output.</param>
/// <param name="Role">What kind of thing it writes.</param>
/// <param name="EntityId">The thing; null when it is gone or in the bin.</param>
/// <param name="CurrentSha256">The hash of the file the thing holds now; null when it is gone.</param>
/// <param name="LastSha256">The hash of the file the pipeline last wrote there.</param>
/// <param name="Busy">Whether the thing is being processed (a sheet drawn, a layer imported).</param>
/// <param name="HasCoordinateSystem">For a model: whether the file it holds has a coordinate system.</param>
/// <param name="CaveId">The cave the slot and its thing belong to; null where not read.</param>
/// <param name="LayerFormat">For a vector layer: the format of the file it is read from.</param>
public sealed record SlotFacts(
    Guid SlotId,
    string TargetId,
    string OutputId,
    PipelineSlotRole Role,
    Guid? EntityId,
    string? CurrentSha256,
    string? LastSha256,
    bool Busy,
    bool? HasCoordinateSystem = null,
    Guid? CaveId = null,
    GeofileFormat? LayerFormat = null)
{
    /// <summary>Whether the slot's thing is still there to be written.</summary>
    public bool EntityThere => EntityId is not null;
}

/// <summary>
/// What a writer did to a slot's thing besides writing its file, as the publication's result shows it.
/// </summary>
/// <param name="Narrowed">A document's audience was narrowed to what the cave allows.</param>
/// <param name="Detached">A document was taken off the things of the cave it may not be attached to.</param>
/// <param name="AttachedElsewhere">How many other things the document stays attached to.</param>
/// <param name="TieRestored">A sheet's or a layer's tie to its cave was set again.</param>
/// <param name="AdoptedFromVersion">The survey version a model was taken over from.</param>
public sealed record SlotNotes(
    bool Narrowed = false,
    bool Detached = false,
    int AttachedElsewhere = 0,
    bool TieRestored = false,
    Guid? AdoptedFromVersion = null);
