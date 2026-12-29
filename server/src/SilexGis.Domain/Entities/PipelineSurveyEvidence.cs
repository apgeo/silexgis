// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>Where the reading of one target's survey data stands.</summary>
public enum PipelineDataStatus : short
{
    /// <summary>Never read.</summary>
    Never = 0,

    /// <summary>Being read now.</summary>
    Reading = 1,

    /// <summary>Read; the evidence is what the published survey says.</summary>
    Ready = 2,

    /// <summary>The last reading failed; the evidence before it is kept.</summary>
    Failed = 3,

    /// <summary>The repository's own file asks for the reading and nobody has allowed it yet.</summary>
    Asked = 4,

    /// <summary>Waiting for its job.</summary>
    Queued = 5,
}

/// <summary>What a person decided about one item of evidence.</summary>
public enum PipelineEvidenceState : short
{
    /// <summary>Nobody has decided yet.</summary>
    Open = 0,

    /// <summary>Bound to a thing of the installation.</summary>
    Bound = 1,

    /// <summary>Not a thing of the installation; proposed no more.</summary>
    Ignored = 2,
}

/// <summary>How a name of the survey matched the roster at the last reading.</summary>
public enum PipelineSurveyMatch : short
{
    Unmatched = 0,

    /// <summary>Exactly one person.</summary>
    Matched = 1,

    /// <summary>Several people.</summary>
    Ambiguous = 2,
}

/// <summary>Which rung of the name ladder a match was made on.</summary>
public enum PipelineSurveyMatchRung : short
{
    FullName = 0,

    FullNameAnyOrder = 1,

    GivenAndInitial = 2,

    InitialAndSurname = 3,

    GivenName = 4,
}

/// <summary>What a person did in a survey session.</summary>
public enum PipelineSessionRole : short
{
    Topo = 0,

    Explo = 1,
}

/// <summary>What a flagged station of the model is evidence of.</summary>
public enum PipelineStationKind : short
{
    Entrance = 0,

    Lead = 1,
}

/// <summary>What of the survey says that there is an entrance or a lead.</summary>
public enum PipelineStationSource : short
{
    /// <summary>A station of the model that carries the flag.</summary>
    Station = 0,

    /// <summary>A continuation drawn on a map, with a text; its station is the nearest one, so its place is approximate.</summary>
    Drawing = 1,
}

/// <summary>
/// One target of a linked repository and the reading of its survey data: whether it was allowed,
/// how the export's last reading went, and which model its station evidence was taken from.
/// </summary>
/// <remarks>
/// Nothing is read for a target, from its export or from its model, until somebody allowed it. The
/// export's hash, the model its sessions were filtered by and that model's read stamp are together
/// what "already read" means.
/// </remarks>
public class PipelineDataState
{
    public Guid PipelineProjectId { get; set; }

    public required string TargetId { get; set; }

    public PipelineDataStatus Status { get; set; } = PipelineDataStatus.Never;

    public Guid? AllowedBy { get; set; }

    /// <summary>When the reading was allowed; null while it is not, and nothing is read.</summary>
    public DateTimeOffset? AllowedAt { get; set; }

    /// <summary>A stable code of the last failure.</summary>
    public string? ErrorCode { get; set; }

    /// <summary>The publication whose export was read.</summary>
    public Guid? PipelinePublicationId { get; set; }

    /// <summary>The export read, by its SHA-256.</summary>
    public string? Sha256 { get; set; }

    /// <summary>The model whose surveys the sessions were filtered by; null when there was none, or its reading had not ended.</summary>
    public Guid? FilterModelId { get; set; }

    /// <summary>That model's read stamp then.</summary>
    public DateTimeOffset? FilterModelReadAt { get; set; }

    public DateTimeOffset? ReadAt { get; set; }

    /// <summary>What the last reading counted, as JSON.</summary>
    public string Counts { get; set; } = "{}";

    /// <summary>The model the station evidence was taken from, kept until a person asks to take it from another.</summary>
    public Guid? StationsModelId { get; set; }

    /// <summary>That model's read stamp when the evidence was taken.</summary>
    public DateTimeOffset? StationsReadAt { get; set; }

    /// <summary>The list of continuations the drawn leads were read from, by its SHA-256; null when none was read.</summary>
    public string? DrawnSha256 { get; set; }

    /// <summary>The model whose stations that list was read against: <see cref="StationsModelId"/> then.</summary>
    public Guid? DrawnModelId { get; set; }

    /// <summary>That model's read stamp then.</summary>
    public DateTimeOffset? DrawnModelReadAt { get; set; }

    /// <summary>Why that list could not be read, as a stable code; the leads of the one before it are kept.</summary>
    public string? DrawnError { get; set; }
}

/// <summary>
/// A name the survey of a linked repository gives, and the roster person a person bound it to —
/// the link's own table of aliases: the same abbreviation in two clubs' repositories can be two
/// people.
/// </summary>
/// <remarks>
/// It is what a repository's files say, not an account's data, and goes with the link. When the
/// roster person is deleted the binding goes and the name stays as the survey's text.
/// </remarks>
public class PipelineSurveyPerson : ITimestamped
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PipelineProjectId { get; set; }

    /// <summary>The name folded as names are folded for matching; unique within the link.</summary>
    public required string NameKey { get; set; }

    public string? Given { get; set; }

    public string? Surname { get; set; }

    /// <summary>The roster person it is bound to.</summary>
    public Guid? CaverId { get; set; }

    /// <summary>The one roster person the last reading matched, when exactly one.</summary>
    public Guid? ProposedCaverId { get; set; }

    /// <summary>Of the last reading; a fact about the roster, answered only to a caller who may read people.</summary>
    public PipelineSurveyMatch Match { get; set; } = PipelineSurveyMatch.Unmatched;

    /// <summary>The rung that matched; null unless <see cref="Match"/> is matched.</summary>
    public PipelineSurveyMatchRung? MatchRung { get; set; }

    public PipelineEvidenceState State { get; set; } = PipelineEvidenceState.Open;

    public Guid? DecidedBy { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary>In the newest reading of any target of the link.</summary>
    public bool Present { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// A survey session as one target's export gives it — a centreline of a survey, its dates, lengths
/// and team — and the trip a person bound it to.
/// </summary>
/// <remarks>
/// The binding is <see cref="TripLogId"/> and nothing else: what is written to the trip is the
/// cave's naming as surveyed on it, which belongs to the trip.
/// </remarks>
public class PipelineSurveySession : ITimestamped
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PipelineProjectId { get; set; }

    public required string TargetId { get; set; }

    /// <summary>The session's key, stable across exports; unique within the link and the target.</summary>
    public required string SessionKey { get; set; }

    /// <summary>The survey's path, spelled as the model spells one.</summary>
    public required string SurveyFullName { get; set; }

    public string? SurveyTitle { get; set; }

    /// <summary>The centreline's own title.</summary>
    public string? Title { get; set; }

    public DateOnly? TopoDate { get; set; }

    public DateOnly? ExploDate { get; set; }

    public decimal? LengthM { get; set; }

    public decimal? SurfaceLengthM { get; set; }

    public decimal? DuplicateLengthM { get; set; }

    /// <summary>The trip a person bound the session to.</summary>
    public Guid? TripLogId { get; set; }

    public PipelineEvidenceState State { get; set; } = PipelineEvidenceState.Open;

    public Guid? DecidedBy { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary>In the newest reading.</summary>
    public bool Present { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A name of the survey in one session's team, as surveyor or as explorer.</summary>
public class PipelineSurveySessionPerson
{
    public Guid PipelineSurveySessionId { get; set; }

    public Guid PipelineSurveyPersonId { get; set; }

    public PipelineSessionRole Role { get; set; }
}

/// <summary>
/// A station of a target's published model that carries the entrance or the continuation flag, by
/// its name, or a continuation drawn on a map, by its text and the station near it; and the entrance
/// or continuation point a person bound it to.
/// </summary>
/// <remarks>
/// A name, never a position: a position reaches an entrance or a point only from the model's
/// stations, inside the database. A row whose feature was deleted keeps its state with no feature,
/// and is not proposed again until a person reopens it.
/// </remarks>
public class PipelineStationBinding : ITimestamped
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PipelineProjectId { get; set; }

    public required string TargetId { get; set; }

    public PipelineStationKind Kind { get; set; }

    public PipelineStationSource Source { get; set; }

    /// <summary>
    /// The station's name as the model has it; for a drawn continuation the station near it, empty
    /// when the model has not exactly one such station.
    /// </summary>
    public required string StationName { get; set; }

    /// <summary>What the surveyor wrote beside the station or the drawn continuation, as plain text.</summary>
    public string? LeadText { get; set; }

    /// <summary>How far a drawn continuation was explored without being surveyed, in metres.</summary>
    public decimal? ExploredM { get; set; }

    /// <summary>The survey of a drawn continuation, as the list it was read from labels it.</summary>
    public string? SurveyLabel { get; set; }

    /// <summary>The entrance or continuation point bound.</summary>
    public Guid? FeatureId { get; set; }

    public PipelineEvidenceState State { get; set; } = PipelineEvidenceState.Open;

    public Guid? DecidedBy { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary>The station carries the flag in the model as last read, or the continuation is in the list as last read.</summary>
    public bool Present { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
