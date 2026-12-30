// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines.Joins;

/// <summary>How much a finding of a check stands in the way.</summary>
public enum JoinFindingLevel
{
    /// <summary>Worth knowing; nothing is held up.</summary>
    Note,

    /// <summary>The simple screen cannot go on; the expert screen can, by choosing the place by hand.</summary>
    SimpleStops,

    /// <summary>No files are made until it is put right.</summary>
    Stops,
}

/// <summary>
/// Every code a join is refused, failed or remarked on with, and how much each finding stands in
/// the way. The client words each of them in the reader's language; a test holds the two lists
/// together.
/// </summary>
public static class JoinCodes
{
    // What ends the preparing or the checking.
    public const string NoTherionSource = "join.no_therion_source";
    public const string SeveralSources = "join.several_sources";
    public const string SourceMissing = "join.source_missing";
    public const string NoLongerAllowed = "join.no_longer_allowed";
    public const string TooLarge = "join.too_large";
    public const string TooDeep = "join.too_deep";
    public const string TooManyReads = "join.too_many_reads";
    public const string TooManyStations = "join.too_many_stations";
    public const string LineTooLong = "join.line_too_long";
    public const string NoStations = "join.no_stations";

    /// <summary>A file's path or a station's full name is longer than is kept; it fails a reading, and stops a check it comes of.</summary>
    public const string NameTooLong = "join.name_too_long";
    public const string EntryMissing = "join.entry_missing";

    /// <summary>A file is in an encoding the compiler does not read.</summary>
    public const string EncodingUnknown = "join.encoding_unknown";

    /// <summary>The application has not the memory for reading so much now.</summary>
    public const string NotEnoughMemory = "join.not_enough_memory";
    public const string DefinitionUnreadable = "join.definition_unreadable";
    public const string TimedOut = "join.timed_out";

    /// <summary>Another survey is still being read, one that was given up for its time included.</summary>
    public const string Busy = "join.reader_busy";

    /// <summary>The application ended while it read this join's files; they are read again when somebody asks for it.</summary>
    public const string Interrupted = "join.interrupted";

    /// <summary>The application ended twice in a row while it read this join's files, which are not read again.</summary>
    public const string InterruptedTwice = "join.interrupted_twice";

    public const string Unexpected = "join.unexpected";

    // Findings of a check that stop it.
    public const string PlaceOutside = "join.place_outside";
    public const string PlaceGone = "join.place_gone";
    public const string FileBroken = "join.file_broken";
    public const string FileExists = "join.file_exists";
    public const string FileNameRefused = "join.file_name_refused";
    public const string AlreadyJoined = "join.already_joined";
    public const string SketchExists = "join.sketch_exists";
    public const string ReadTwice = "join.read_twice";
    public const string Circle = "join.circle";
    public const string StationUnknown = "join.station_unknown";
    public const string TieNotResolved = "join.tie_not_resolved";
    public const string NotConnected = "join.not_connected";
    public const string SurveyNameTaken = "join.survey_name_taken";
    public const string CsMixed = "join.cs_mixed";
    public const string MapUnknown = "join.map_unknown";
    public const string MapMixed = "join.map_mixed";
    public const string MapProjection = "join.map_projection";
    public const string MapCircle = "join.map_circle";
    public const string Encoding = "join.encoding";
    public const string OutsideReference = "join.outside_reference";
    public const string PictureName = "join.picture_name";
    public const string ChangesTooLarge = "join.changes_too_large";
    public const string RequestIncomplete = "join.request_incomplete";

    // Findings that only the simple screen cannot go on with.
    public const string SeveralRoots = "join.several_roots";
    public const string NoRoot = "join.no_root";

    // Findings to know of.
    public const string InputExists = "join.input_exists";
    public const string TieExists = "join.tie_exists";
    public const string SketchMissing = "join.sketch_missing";
    public const string MapExists = "join.map_exists";
    public const string PlacedOnly = "join.placed_only";
    public const string TwoControls = "join.two_controls";
    public const string PositionInFiles = "join.position_in_files";

    /// <summary>What a join as a whole can fail with, in place of being ready or checked.</summary>
    public static IReadOnlyList<string> Failures { get; } =
    [
        NoTherionSource, SeveralSources, SourceMissing, NoLongerAllowed, TooLarge, TooDeep, TooManyReads, TooManyStations,
        LineTooLong, NoStations, NameTooLong, EntryMissing, EncodingUnknown, NotEnoughMemory, DefinitionUnreadable, Circle, OutsideReference, TimedOut, Busy,
        Interrupted, InterruptedTwice, Unexpected,
    ];

    /// <summary>Every finding a check can make, with how much it stands in the way.</summary>
    public static IReadOnlyDictionary<string, JoinFindingLevel> Findings { get; } = new Dictionary<string, JoinFindingLevel>(StringComparer.Ordinal)
    {
        [PlaceOutside] = JoinFindingLevel.Stops,
        [PlaceGone] = JoinFindingLevel.Stops,
        [FileBroken] = JoinFindingLevel.Stops,
        [FileExists] = JoinFindingLevel.Stops,
        [FileNameRefused] = JoinFindingLevel.Stops,
        [AlreadyJoined] = JoinFindingLevel.Stops,
        [SketchExists] = JoinFindingLevel.Stops,
        [ReadTwice] = JoinFindingLevel.Stops,
        [Circle] = JoinFindingLevel.Stops,
        [StationUnknown] = JoinFindingLevel.Stops,
        [TieNotResolved] = JoinFindingLevel.Stops,
        [NotConnected] = JoinFindingLevel.Stops,
        [SurveyNameTaken] = JoinFindingLevel.Stops,
        [CsMixed] = JoinFindingLevel.Stops,
        [MapUnknown] = JoinFindingLevel.Stops,
        [MapMixed] = JoinFindingLevel.Stops,
        [MapProjection] = JoinFindingLevel.Stops,
        [MapCircle] = JoinFindingLevel.Stops,
        [Encoding] = JoinFindingLevel.Stops,
        [OutsideReference] = JoinFindingLevel.Stops,
        [PictureName] = JoinFindingLevel.Stops,
        [ChangesTooLarge] = JoinFindingLevel.Stops,
        [NameTooLong] = JoinFindingLevel.Stops,
        [RequestIncomplete] = JoinFindingLevel.Stops,
        [SeveralRoots] = JoinFindingLevel.SimpleStops,
        [NoRoot] = JoinFindingLevel.SimpleStops,
        [InputExists] = JoinFindingLevel.Note,
        [TieExists] = JoinFindingLevel.Note,
        [SketchMissing] = JoinFindingLevel.Note,
        [MapExists] = JoinFindingLevel.Note,
        [PlacedOnly] = JoinFindingLevel.Note,
        [TwoControls] = JoinFindingLevel.Note,
        [PositionInFiles] = JoinFindingLevel.Note,
    };
}
