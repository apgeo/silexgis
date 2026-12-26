// SPDX-License-Identifier: AGPL-3.0-or-later
using NetTopologySuite.Geometries;
using SilexGis.Domain.Scans;

namespace SilexGis.Domain.Entities;

/// <summary>Survey file format of a 3D cave model. Stored as smallint.</summary>
public enum SurveyModelFormat : short
{
    /// <summary>Therion Loch export (.lox).</summary>
    Lox = 0,

    /// <summary>Survex image file (.3d).</summary>
    Survex3d = 1,

    /// <summary>Triangle mesh of the passage walls, as exported by every survey toolchain in use.</summary>
    Stl = 2,

    /// <summary>A LiDAR point cloud, LAZ-compressed (.laz).</summary>
    Laz = 3,

    /// <summary>A LiDAR point cloud, uncompressed (.las).</summary>
    Las = 4,
}

/// <summary>
/// How far an uploaded model has got through the work that arriving started.
///
/// <para>
/// Every format has some: a wall mesh is turned into the one file the 3D scene draws, and a line
/// plot is read into the station and shot rows that carry its own flags. What differs is what is
/// waiting on it. Nothing waits on a line plot — the viewer draws the file exactly as it was
/// uploaded throughout — so these states describe what the survey is known about, not whether it
/// can be looked at.
/// </para>
/// </summary>
public enum SurveyModelStatus : short
{
    /// <summary>The work that arriving started is done.</summary>
    Ready = 0,

    /// <summary>Queued, not started.</summary>
    Pending = 1,

    /// <summary>Being read or converted now.</summary>
    Processing = 2,

    /// <summary>It could not be done; <see cref="SurveyModel.ProcessingError"/> says why.</summary>
    Failed = 3,
}

/// <summary>
/// A 3D cave survey model (Therion .lox / Survex .3d) rendered client-side by the
/// embedded viewer. Belongs to exactly one cave and inherits its access control — no own
/// RLS columns. The file carries absolute georeferenced coordinates, so for
/// location-protected caves the whole record (and its file URL) is withheld from callers
/// without the exact-location permission.
/// </summary>
public class SurveyModel : ITimestamped, IAuditable, IAuditChild
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>The owning cave's feature id (FK to the cave subtype row).</summary>
    public Guid CaveFeatureId { get; set; }

    public required string Name { get; set; }

    public Guid FileId { get; set; }

    public SurveyModelFormat Format { get; set; }

    public string? Description { get; set; }

    public DateOnly? SurveyedAt { get; set; }

    /// <summary>
    /// Whether this is the model its cave is represented by, among the cave's models of the same
    /// kind (<see cref="Surveys.SurveyModelKinds"/>): the line plot the map and the statistics read,
    /// or the wall mesh the 3D scene draws. At most one per cave and kind, which the database
    /// enforces.
    ///
    /// <para>
    /// The first model of a kind takes the mark and keeps it until somebody chooses another, the
    /// way a cave's default centerline behaves: a file arriving is not a decision that it replaces
    /// the one before. For a line plot the mark and the default centerline are kept in step. The
    /// readers that need one model per cave fall back to the newest finished one when no row of the
    /// kind carries the mark, so a cave is never left unrepresented by the flag's absence.
    /// </para>
    /// </summary>
    public bool IsCurrent { get; set; }

    public SurveyModelStatus Status { get; set; } = SurveyModelStatus.Ready;

    /// <summary>Why conversion failed, in words worth showing whoever uploaded the file.</summary>
    public string? ProcessingError { get; set; }

    /// <summary>
    /// The drawable model produced from <see cref="FileId"/>, once there is one: a wall mesh
    /// converted, or the walls built out of a line plot's own wall surfaces and measured passage
    /// dimensions. A line plot that carries neither has none, and that is not a failure.
    ///
    /// <para>
    /// A second file rather than a replacement: uploads are immutable, and the original is what a
    /// re-conversion starts from when the anchor turns out to have been declared wrongly.
    /// </para>
    /// </summary>
    public Guid? ConvertedFileId { get; set; }

    /// <summary>
    /// Where the converted model's own zero point sits, as a WGS 84 point.
    ///
    /// <para>
    /// This is the cave's position by another name, so it is location data and travels only on the
    /// paths that already withhold this whole record from callers without exact-location access.
    /// The converted file itself holds nothing but offsets from here, which is what lets it be
    /// delivered at all.
    /// </para>
    /// </summary>
    public Point? Anchor { get; set; }

    /// <summary>
    /// The altitude the model's zero plane sits at, in metres. Null for a line plot in local
    /// coordinates whose uploader gave no height: see <see cref="AltitudesRelative"/>.
    /// </summary>
    public double? AnchorHeightM { get; set; }

    /// <summary>
    /// Whether the model's heights are only relative to its own zero point rather than altitudes.
    ///
    /// <para>
    /// A line plot in local metres is written about a station fixed at height zero, and only the
    /// surveyor knows what altitude that station is at. One uploaded with a position but without
    /// that height is still read and drawn, measured from a zero plane at 0 m, and the flag says so:
    /// the shape of the survey — its depth range, its levels, its dips — is right, but a comparison
    /// with anything measured from sea level (the terrain over it, a spring's altitude, another
    /// cave) would report the missing height as a real difference. Those analyses refuse with a
    /// stated reason instead. Set by each reading of the file, so a later declaration of the
    /// height clears it.
    /// </para>
    /// </summary>
    public bool AltitudesRelative { get; set; }

    /// <summary>
    /// The coordinate system the uploaded file's own coordinates were declared to be in, or null
    /// for plain metres about a fixed point. Kept so a re-conversion can repeat what was done.
    /// </summary>
    public int? SourceEpsg { get; set; }

    /// <summary>
    /// The turn, in degrees, already applied to the converted model to bring the source grid's
    /// north onto true north. Recorded for the audit trail — it must not be applied again by
    /// anything drawing the converted model, which is why it is not published with that. Somebody
    /// drawing the uploaded file itself does need it, and is told it with the file's origin and scale
    /// (see <see cref="FileOriginX"/>).
    /// </summary>
    public double? AppliedRotationDeg { get; set; }

    /// <summary>
    /// For a line plot: the point of the file, in the file's own coordinates, that
    /// <see cref="Anchor"/> is the position of — east of it here, north in
    /// <see cref="FileOriginY"/>. The middle of the footprint for a file on a projected grid, zero
    /// for one in local metres. Null before a reading that keeps it.
    ///
    /// <para>
    /// With the grid's scale it is what somebody drawing the uploaded file itself needs beside the
    /// anchor and the turn. On a projected grid it says where the cave is as plainly as the anchor
    /// does, so it travels only where the anchor does.
    /// </para>
    /// </summary>
    public double? FileOriginX { get; set; }

    /// <summary>The northing of the point <see cref="FileOriginX"/> describes.</summary>
    public double? FileOriginY { get; set; }

    /// <summary>
    /// How many metres on the ground one metre of the file's own plan spans at the anchor: a little
    /// off one on a projected grid, exactly one for a file in local metres. Null before a reading
    /// that keeps it.
    /// </summary>
    public double? FileGridScale { get; set; }

    /// <summary>
    /// The file <see cref="FileOriginX"/>, <see cref="FileOriginY"/> and <see cref="FileGridScale"/>
    /// were read from. A model given a new file keeps the reading of the old one until the new one
    /// is read, and these numbers said of the new file would put it somewhere else — so they count
    /// only while this is <see cref="FileId"/>.
    /// </summary>
    public Guid? PlacedFileId { get; set; }

    /// <summary>
    /// For a point cloud: the compass bearing its tiles' own +Y axis points along, degrees
    /// clockwise from true north, in [0, 360). Published, unlike <see cref="AppliedRotationDeg"/>,
    /// because nothing was applied: a scan's tiles are made once in the cloud's own frame and the
    /// scene turns them by this when it draws them, which is what lets a placement be corrected
    /// without tiling again. Set together with <see cref="Anchor"/> and <see cref="AnchorHeightM"/>;
    /// null for a scan nobody has placed and for every other kind of model.
    /// </summary>
    public double? PlacementHeadingDeg { get; set; }

    /// <summary>
    /// For a point cloud: how its placement came about — by hand, or from the coordinate system
    /// its file named. A later tiling keeps a placement made by hand and recomputes one taken
    /// from the file, whose zero point it may have moved. Null while unplaced.
    /// </summary>
    public ScanPlacementSource? PlacementSource { get; set; }

    /// <summary>
    /// For a point cloud: the small tilt that raises its tiles' +X end, degrees, composed after the
    /// roll and before the heading. Null or zero for a level scan; set only by a control-point fit
    /// that was asked to fit a tilt. Published under the same rule as the heading.
    /// </summary>
    public double? PlacementPitchDeg { get; set; }

    /// <summary>For a point cloud: the small tilt that raises its tiles' +Y end, degrees. See <see cref="PlacementPitchDeg"/>.</summary>
    public double? PlacementRollDeg { get; set; }

    /// <summary>
    /// For a point cloud placed by control points: the root mean square of the pairs' residuals,
    /// metres — the one figure that says how well the placement agrees with the survey. Null for
    /// every other placement.
    /// </summary>
    public double? PlacementRmsM { get; set; }

    /// <summary>
    /// For a point cloud placed by control points: the pairs it was fitted to and each one's
    /// residual, as JSON (<see cref="ScanControlRecord"/>). Kept so the pairs can be shown,
    /// corrected and fitted again; null for every other placement, and cleared whenever the
    /// placement is replaced by one the pairs did not make.
    /// </summary>
    public string? PlacementControlPoints { get; set; }

    /// <summary>Triangles in the converted model, after the ones carrying no surface were dropped.</summary>
    public int? TriangleCount { get; set; }

    /// <summary>
    /// Set when the uploaded file's coordinates were already too large for the 32-bit floats it
    /// stores them in — so the survey's precision was lost by the exporter, before upload, and
    /// nothing here can recover it. Worth telling the uploader, who can re-export about a local
    /// origin and get it back.
    /// </summary>
    public bool SourcePrecisionLost { get; set; }

    /// <summary>
    /// How far from its cave the file landed as declared, when that was far enough to doubt the
    /// declaration. Null when it landed near its cave, could not be placed, or the cave has no
    /// position to compare with.
    /// </summary>
    public double? PlacementOffByKm { get; set; }

    /// <summary>
    /// The projected system that would place the file at its cave, found by trying the grids a
    /// survey there is commonly written in, when the declared one does not. Null otherwise.
    /// </summary>
    public int? SuggestedSourceEpsg { get; set; }

    /// <summary>
    /// The file's numbers are metres about a point although a projected system was declared for
    /// them, so it should be declared as local instead.
    /// </summary>
    public bool SuggestsLocalMetres { get; set; }

    /// <summary>How far from its cave the file would land as suggested, when that is known.</summary>
    public double? SuggestedOffByKm { get; set; }

    /// <summary>
    /// For a line plot: draw the passages whose size nothing in the file gives — no drawn wall near
    /// them, no measured cross-section — as tubes of <see cref="EstimatedPassageDiameterM"/>. Off
    /// unless somebody asks for it, because those tubes are sizes nobody measured.
    /// </summary>
    public bool EstimatePassages { get; set; }

    /// <summary>The diameter of an estimated passage, in metres.</summary>
    public double EstimatedPassageDiameterM { get; set; } = DefaultEstimatedPassageDiameterM;

    /// <summary>The colour estimated passages are built in, as <c>#rrggbb</c>.</summary>
    public string EstimatedPassageColor { get; set; } = DefaultEstimatedPassageColor;

    public const double DefaultEstimatedPassageDiameterM = 1.0;

    public const string DefaultEstimatedPassageColor = "#e8833a";

    /// <summary>
    /// For a line plot once read: how many metres of passage have no size in the file — neither
    /// a drawn wall nearby nor a measured cross-section. Null before a reading, and for a reading
    /// whose walls could not be built at all.
    /// </summary>
    public double? UnsizedPassageM { get; set; }

    /// <summary>How many legs make up <see cref="UnsizedPassageM"/>.</summary>
    public int? UnsizedLegCount { get; set; }

    /// <summary>
    /// How many legs the last reading drew as estimated tubes: zero when it was not asked to, or
    /// could not within the mesh's size limit. Null before a reading.
    /// </summary>
    public int? EstimatedLegCount { get; set; }

    /// <summary>
    /// How many legs the extraction could not attach to the station network, or null before a
    /// line-plot model has been read.
    ///
    /// <para>
    /// Shot endpoints are matched to stations by exact coordinate equality, because one of the two
    /// formats names no endpoints at all, and a leg whose endpoint matches nothing is left out of
    /// the network. Recorded rather than ignored: an incomplete network still produces topology
    /// numbers that look entirely reasonable, and this count is the only thing that says they were
    /// computed over less than the file contained.
    /// </para>
    /// </summary>
    public int? DroppedShotCount { get; set; }

    /// <summary>
    /// How many stations shared a position with an earlier one and so became a single node, or null
    /// before a line-plot model has been read. Same reason as
    /// <see cref="DroppedShotCount"/>: merging is silent, and it is what causes legs to be dropped.
    /// </summary>
    public int? MergedStationCount { get; set; }

    /// <summary>
    /// How many of the file's station records were its "there is no station here" placeholder — the
    /// far end of a shot at the passage wall — and so became no row; null before a line-plot model
    /// has been read, and zero for a file that fired no wall shots.
    ///
    /// <para>
    /// Recorded for the same reason as the two counts above, and more loudly: on a whole-system
    /// export these outnumber the real stations by ten to one, so a station count read without this
    /// beside it looks like a reading that mislaid most of the cave. They are not stations — nobody
    /// named them, nobody can type them, and the viewer that draws the model gives them no
    /// addressable name at all — but they are legs that were surveyed, and every one of them is
    /// still stored as a leg.
    /// </para>
    /// </summary>
    public int? AnonymousStationCount { get; set; }

    /// <summary>
    /// The name of the file's root survey, where the format has a survey tree and the root is
    /// named; null otherwise, and null before a line-plot model has been read.
    ///
    /// <para>
    /// Read from the file rather than worked out from the station rows, because from the rows alone
    /// it cannot be: a file whose root survey is called <c>a</c> and a file with an unnamed root and
    /// one sub-survey called <c>a</c> produce exactly the same set of station names, and the viewer
    /// addresses the two differently. This is the one fact that tells them apart, and everything
    /// that converts between the two spellings is given it —
    /// <see cref="Surveys.SurveyStationNames"/> holds that conversion and the reason it exists.
    /// </para>
    /// </summary>
    public string? RootSurveyName { get; set; }

    /// <summary>
    /// Which version of the line-plot reader produced the station and leg rows this model holds;
    /// null for a model no reading has filled — a wall mesh, a point cloud, a line plot still
    /// waiting for its first reading, or one kept beside another and never read.
    ///
    /// <para>
    /// The rows are an index derived from the stored file, and what they say depends on the
    /// reader as much as on the file: a reader that keeps a leg's survey date fills a column that
    /// an older one left empty, and the empty column of an older reading looks exactly like a file
    /// that gives no dates. Recording the version is what tells the two apart. A model whose
    /// version is below the one the reader has now was read by an older reader and is worth
    /// reading again; one whose version is current gains nothing from it.
    /// </para>
    ///
    /// <para>
    /// 0 marks the rows read before the version was recorded: the update that added this column
    /// gave it to every model that held a reading then, because which reader that was is unknown.
    /// The current version is the reader's own to say (<c>SurveyModelReading.ReaderVersion</c>).
    /// </para>
    /// </summary>
    public int? ReaderVersion { get; set; }

    /// <summary>
    /// The survey this model was compiled from, when a survey upload produced it; null for a model
    /// uploaded by hand, which belongs to the cave alone.
    /// </summary>
    public Guid? CaveSurveyId { get; set; }

    /// <summary>
    /// The upload whose run produced this model, when one did. Such a model does not take the
    /// cave's current mark on its own — which model a cave shows is a person's choice, not a side
    /// effect of a phone sending a survey — with one exception an installation may switch off: the
    /// first model of a cave the upload itself created, while the cave has no other model and no
    /// centreline, since nobody has chosen anything for that cave yet.
    /// </summary>
    public Guid? SurveyUploadId { get; set; }

    /// <summary>
    /// What is known about a point cloud, as a JSON document; null for every other kind of model
    /// and for a cloud whose header has not been read yet. A document rather than columns because
    /// the facts grow by stage — the header check writes the first set, tiling adds its own —
    /// and because no query reads them: they are shown on the scan's card and nowhere else.
    /// The shape is <see cref="Scans.PointCloudFacts"/>.
    /// </summary>
    public string? PointCloud { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string AuditId => Id.ToString();

    // Survey models surface in their cave's timeline (features audit as "Feature").
    public string RootEntityType => nameof(Feature);

    public string RootEntityId => CaveFeatureId.ToString();
}
