// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines.Publishing;

/// <summary>
/// The stable codes of releases and publishing: refusals a route answers, the reasons an output is
/// withheld, and why automatic publishing is paused. Each has its sentence in both languages on the
/// client; renaming one breaks that pairing.
/// </summary>
public static class PublishCodes
{
    public const string PublishRightRequired = "pipeline_project.publish_right_required";
    public const string CaveWriteRequired = "pipeline_project.cave_write_required";

    public const string PublisherUnfit = "pipeline_publish.publisher_unfit";
    public const string PublisherGone = "pipeline_publish.publisher_gone";
    public const string AcknowledgementRequired = "pipeline_publish.acknowledgement_required";
    public const string AcknowledgeUnknown = "pipeline_publish.acknowledge_unknown";
    public const string NewPower = "pipeline_publish.new_power";
    public const string ChangedByHand = "pipeline_publish.changed_by_hand";
    public const string SlotOfAnotherCave = "pipeline_publish.slot_of_another_cave";
    public const string ModelUnreadable = "pipeline_publish.model_unreadable";
    public const string DefinitionChanged = "pipeline_publish.definition_changed";
    public const string ChangedMeanwhile = "pipeline_publish.changed_meanwhile";
    public const string InProgress = "pipeline_publish.in_progress";
    public const string OlderThanLive = "pipeline_publish.older_than_live";
    public const string ModeNotOffered = "pipeline_publish.mode_not_offered";
    public const string TargetUnknown = "pipeline_publish.target_unknown";
    public const string CurrentTwice = "pipeline_publish.current_twice";
    public const string CaveRecordTwice = "pipeline_publish.cave_record_twice";
    public const string FileStoreFull = "pipeline_publish.file_store_full";
    public const string Abandoned = "pipeline_publish.abandoned";
    public const string TargetUnbound = "pipeline_publish.target_unbound";
    public const string OutputMissing = "pipeline_publish.output_missing";
    public const string CreateForbidden = "pipeline_publish.create_forbidden";
    public const string EntityBusy = "pipeline_publish.entity_busy";
    public const string CaveProtected = "pipeline_publish.cave_protected";

    /// <summary>
    /// No vector layer is written from a repository that covers a cave whose location is protected,
    /// whichever cave the layer is for: the target's file may draw every cave the repository holds.
    /// </summary>
    public const string CoveredCaveProtected = "pipeline_publish.covered_cave_protected";

    public const string NotGeoreferenced = "pipeline_publish.not_georeferenced";

    /// <summary>The shapefile is too large, holds too many files, or is not an archive of shapefiles that can be read.</summary>
    public const string ShapefileNotAccepted = "pipeline_publish.shapefile_not_accepted";

    /// <summary>A shapefile without its shapes, its index or its attributes.</summary>
    public const string ShapefileIncomplete = "pipeline_publish.shapefile_incomplete";

    /// <summary>A shapefile that does not name its coordinate system: its layer would lie in the wrong place.</summary>
    public const string ShapefileNoCoordinateSystem = "pipeline_publish.shapefile_no_crs";

    /// <summary>The slot's layer was made from another kind of file, which its style and its views were made for.</summary>
    public const string LayerFormatChanged = "pipeline_publish.layer_format_changed";

    public const string FigureMissing = "pipeline_publish.figure_missing";
    public const string FigureOutOfRange = "pipeline_publish.figure_out_of_range";

    public const string ReleaseNotFound = "pipeline_release.not_found";
    public const string ReleaseFilesGone = "pipeline_release.files_gone";
    public const string PublicationNotFound = "pipeline_publication.not_found";
    public const string TargetNotFound = "pipeline_target.not_found";

    /// <summary>Binding the target there would leave the link's owner unable to place a cave it covers: the link would be lost to them.</summary>
    public const string OwnerWouldLoseLink = "pipeline_target.owner_would_lose_link";

    /// <summary>Binding the target there would leave the account automatic publishing runs as unable to place a cave the link covers.</summary>
    public const string AutoPublisherWouldLoseLink = "pipeline_target.auto_publisher_would_lose_link";

    public const string LatestNotPublished = "pipeline_latest.not_published";
    public const string LatestOutputUnknown = "pipeline_latest.output_unknown";
    public const string LatestTargetRequired = "pipeline_latest.target_required";
}
