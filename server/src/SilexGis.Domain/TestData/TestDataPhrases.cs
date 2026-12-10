// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.TestData;

/// <summary>
/// The short labels and sentence templates the planners and writers give the rows they add: trip
/// titles, event names, the names of the vocabulary rows a run adds, captions, notes. Every member
/// is required, so a language pack that leaves one out does not compile.
/// </summary>
/// <remarks>
/// Templates are composite format strings filled through <see cref="TestDataLanguagePack.Format"/>,
/// in the pack's culture; each one's placeholders are named in its summary. Lists that a run draws
/// from with the random source keep the same length in every pack, so a draw means the same thing
/// in both languages.
/// </remarks>
public sealed record TestDataPhrases
{
    // ---- Caves --------------------------------------------------------------------------------

    /// <summary>A discovery date given in words, when nobody wrote down the year.</summary>
    public required IReadOnlyList<string> DiscoveryEras { get; init; }

    /// <summary>{0}: a village. The discoverer when local people found it.</summary>
    public required string DiscoveredByLocals { get; init; }

    /// <summary>{0}: village, {1}: county.</summary>
    public required string ClosestAddress { get; init; }

    /// <summary>{0}: a five-digit number.</summary>
    public required string LandRegistryNumber { get; init; }

    /// <summary>The path segment of a show cave's invented web address.</summary>
    public required string ShowCaveWebPath { get; init; }

    // ---- People -------------------------------------------------------------------------------

    /// <summary>The massif a club's description names when its home region is not in the run.</summary>
    public required string NearbyMountains { get; init; }

    public required string HomeCountry { get; init; }

    /// <summary>The town an account without a club lives in, with its centre.</summary>
    public required string DefaultTown { get; init; }

    public required double DefaultTownLon { get; init; }

    public required double DefaultTownLat { get; init; }

    public required string HomeTimeZone { get; init; }

    public required string HomeAddressLabel { get; init; }

    /// <summary>{0}: street, {1}: house number, {2}: town.</summary>
    public required string StreetAddress { get; init; }

    public required string ClubHutLabel { get; init; }

    /// <summary>The club hut's village when the account has no club.</summary>
    public required string ClubHutDefaultTown { get; init; }

    /// <summary>{0}: town.</summary>
    public required string ClubHutAddress { get; init; }

    /// <summary>Three device-key names: a phone in use, a stale tablet, a revoked key.</summary>
    public required IReadOnlyList<string> AccessKeyNames { get; init; }

    public required string CalendarFeedLabel { get; init; }

    // ---- Trips, camps, events -----------------------------------------------------------------

    /// <summary>The words a trip title starts with, by trip type code; the cave's name follows.</summary>
    public required IReadOnlyDictionary<string, string> TripTitlePrefixes { get; init; }

    /// <summary>{0}: first cave, {1}: second cave.</summary>
    public required string TwoCaves { get; init; }

    public required IReadOnlyList<string> Weather { get; init; }

    /// <summary>What a trip achieved; {0} in one of them is the depth reached.</summary>
    public required IReadOnlyList<string> TripResults { get; init; }

    /// <summary>{0}: metres, {1}: stations, {2}: the survey's station prefix.</summary>
    public required string SurveyTripResult { get; init; }

    /// <summary>Four answers to a trip invitation.</summary>
    public required IReadOnlyList<string> InvitationReplies { get; init; }

    /// <summary>Two team names, for trips of six people or more.</summary>
    public required IReadOnlyList<string> TripTeams { get; init; }

    /// <summary>{0}: cave(s), {1}: meeting point.</summary>
    public required string PlannedTripDescription { get; init; }

    /// <summary>Three meeting points.</summary>
    public required IReadOnlyList<string> MeetingPoints { get; init; }

    /// <summary>{0}: cave(s), {1}: number of people.</summary>
    public required string DoneTripDescription { get; init; }

    /// <summary>{0}: area, {1}: year.</summary>
    public required string CampName { get; init; }

    /// <summary>{0}: club, {1}: area.</summary>
    public required string CampDescription { get; init; }

    public required string CampOpenNote { get; init; }

    /// <summary>{0}: town.</summary>
    public required string ClubPremises { get; init; }

    public required string Online { get; init; }

    /// <summary>{0}: organisation.</summary>
    public required string AnnualSymposium { get; init; }

    public required string AnnualReportDeadline { get; init; }

    /// <summary>{0}: club.</summary>
    public required string WeeklyMeeting { get; init; }

    public required string WeeklyRecurrence { get; init; }

    public required string WeeklyMeetingDescription { get; init; }

    public required string RopeTraining { get; init; }

    public required string NearbyCrags { get; init; }

    public required string GearCheck { get; init; }

    public required string StoreWorkDay { get; init; }

    // ---- Vocabulary a run adds, and run-level rows ---------------------------------------------

    public required string SurveyChecklistTitle { get; init; }

    public required string SurveyChecklistDescription { get; init; }

    /// <summary>Six checklist lines.</summary>
    public required IReadOnlyList<string> SurveyChecklistItems { get; init; }

    public required string FieldSurveyedLength { get; init; }

    public required string FieldStations { get; init; }

    public required string FieldMethod { get; init; }

    /// <summary>Three survey methods: the instrument, compass and clinometer, total station.</summary>
    public required IReadOnlyList<string> SurveyMethods { get; init; }

    public required string AddedParticipantRole { get; init; }

    public required string AddedRosterRole { get; init; }

    public required string CampSurveyTripType { get; init; }

    public required string CampSurveyTripTypeDescription { get; init; }

    public required string PositionReport { get; init; }

    public required string ExploredTogether { get; init; }

    public required string ExploredTogetherDescription { get; init; }

    public required string ExploredTogetherNote { get; init; }

    public required string TripsInCaveNote { get; init; }

    /// <summary>The busy tag: one a club would put on a long list of things, caves, trips and documents alike.</summary>
    public required string BusyTagName { get; init; }

    public required string CaveDocumentsNote { get; init; }

    public required string CaversOfCaveNote { get; init; }

    public required string CavesNearNote { get; init; }

    /// <summary>{0}: massif.</summary>
    public required string SavedViewName { get; init; }

    public required string SavedViewDescription { get; init; }

    /// <summary>Two saved filter names: long caves, and shallow caves newest first.</summary>
    public required IReadOnlyList<string> SavedFilterNames { get; init; }

    public required string SavedFilterDescription { get; init; }

    /// <summary>A trip report template in the report template format; its field labels are this language's.</summary>
    public required string ReportTemplateBody { get; init; }

    public required string ReportTemplateName { get; init; }

    public required string PotentialModelName { get; init; }

    public required string PotentialModelDescription { get; init; }

    public required string ClubMessage { get; init; }

    /// <summary>The generator named as the sender of a message or the uploader of a batch.</summary>
    public required string GeneratorName { get; init; }

    /// <summary>The generator credited on a map layer or a map.</summary>
    public required string GeneratorCredit { get; init; }

    public required string IceCaveType { get; init; }

    public required string ShaftEntranceType { get; init; }

    public required string TravertineRock { get; init; }

    public required string DyeTraceLinkKind { get; init; }

    public required string CapturedSpringType { get; init; }

    public required string CapturedSpringTypeDescription { get; init; }

    public required string FieldDischarge { get; init; }

    public required string FieldCapturedIn { get; init; }

    public required string FieldUse { get; init; }

    /// <summary>Three uses of a captured spring.</summary>
    public required IReadOnlyList<string> SpringUses { get; init; }

    /// <summary>{0}: village.</summary>
    public required string CapturedSpringName { get; init; }

    /// <summary>{0}: one feature, {1}: the other.</summary>
    public required string FeatureLinkNote { get; init; }

    // ---- Underground --------------------------------------------------------------------------

    /// <summary>{0}: cave.</summary>
    public required string SurveyTitle { get; init; }

    /// <summary>{0}: number of trips, {1}: first year, {2}: last year.</summary>
    public required string SurveyDescription { get; init; }

    public required string InventedSurvey { get; init; }

    /// <summary>{0}: cave.</summary>
    public required string SurveySourceName { get; init; }

    public required string DeepestPoint { get; init; }

    public required string BigChamber { get; init; }

    public required string BigChamberNote { get; init; }

    public required string LowerLevel { get; init; }

    public required string UpperLevel { get; init; }

    public required string LevelsNote { get; init; }

    // ---- Documents and media ------------------------------------------------------------------

    public required string SurveyNotesDocumentType { get; init; }

    public required string SurveyNotesDocumentTypeDescription { get; init; }

    public required string FieldCave { get; init; }

    public required string FieldSurveyGrade { get; init; }

    /// <summary>{0}: club.</summary>
    public required string ClubArchiveDescription { get; init; }

    public required string TripReportShelf { get; init; }

    public required string TripReportShelfDescription { get; init; }

    /// <summary>The photographer credited when no person is.</summary>
    public required string ClubArchiveCredit { get; init; }

    /// <summary>{0}: cave.</summary>
    public required string DripRecordingTitle { get; init; }

    /// <summary>The start of the recording's file name.</summary>
    public required string DripRecordingFile { get; init; }

    public required string SoundRecordingCaption { get; init; }

    public required string CampPhotosDescription { get; init; }

    /// <summary>{0}: camp.</summary>
    public required string CampTargets { get; init; }

    public required string CampTargetsDescription { get; init; }

    /// <summary>Three column headings: item, quantity, condition.</summary>
    public required IReadOnlyList<string> InventoryHeadings { get; init; }

    /// <summary>Ten items of club tackle.</summary>
    public required IReadOnlyList<string> InventoryItems { get; init; }

    /// <summary>Four conditions.</summary>
    public required IReadOnlyList<string> InventoryConditions { get; init; }

    /// <summary>{0}: club.</summary>
    public required string InventoryTitle { get; init; }

    public required string InventorySheet { get; init; }

    public required string ArchivePhotoBatch { get; init; }

    // ---- Geodata and devices ------------------------------------------------------------------

    /// <summary>{0}: a number.</summary>
    public required string NewShaftWaypoint { get; init; }

    public required string NewShaftNote { get; init; }

    /// <summary>{0}: cave.</summary>
    public required string ApproachTrack { get; init; }

    /// <summary>{0}: the day, a date.</summary>
    public required string GeofileDescription { get; init; }

    /// <summary>{0}: massif.</summary>
    public required string GeologicalMap { get; init; }

    public required string GeologicalMapDescription { get; init; }

    /// <summary>{0}: cave.</summary>
    public required string CaveSheet { get; init; }

    public required string CaveSheetDescription { get; init; }

    /// <summary>{0}: a number.</summary>
    public required string OldMapSheet { get; init; }

    public required string OldMapSheetDescription { get; init; }

    /// <summary>{0}: cave.</summary>
    public required string CavePlan { get; init; }

    public required string PhoneEntrance { get; init; }

    /// <summary>{0}: a number.</summary>
    public required string PhoneMarker { get; init; }

    public required string FixedRope { get; init; }

    /// <summary>{0}: cave.</summary>
    public required string PhoneTrip { get; init; }

    public required string PhoneLog { get; init; }

    public required string HillshadeLayer { get; init; }

    public required string SlopeLayer { get; init; }

    /// <summary>{0}: the seed.</summary>
    public required string ClubMapLayer { get; init; }

    public required string GeneratedLayerGroup { get; init; }

    public required string RecordingDescription { get; init; }

    public required string RecordingEntranceNote { get; init; }

    /// <summary>{0}: club.</summary>
    public required string ClubPhones { get; init; }

    /// <summary>{0}: cave.</summary>
    public required string ScanTitle { get; init; }

    /// <summary>Two rule-set names: one's own, and a club copy.</summary>
    public required IReadOnlyList<string> TermRuleSetNames { get; init; }

    public required string TermRuleSetDescription { get; init; }

    public required string TermRuleDocumentDescription { get; init; }

    public required string ScanProfileName { get; init; }

    public required string ScanProfileDescription { get; init; }
}
