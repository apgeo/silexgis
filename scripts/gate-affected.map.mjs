// SPDX-License-Identifier: AGPL-3.0-or-later

// Which integration test classes answer for a change, by the area the change lands in.
//
// This map exists so a slice can get an early integration verdict in minutes — the classes
// that own the touched area — instead of standing behind the whole suite for every edit.
// It deliberately fails CLOSED: a path this file does not claim selects the FULL suite, an
// area mapped to an empty list selects the FULL suite, and the full suite always remains the
// final proof for a batch. The targeted tier is an early warning, never a substitute.
//
// Maintenance is enforced, not hoped for: `gate-affected.test.mjs` fails when a feature or
// area directory appears that this file does not mention, and re-derives the two
// cross-cutting lists below from the test sources so they cannot drift silently.

// Named groups, so an area that exists in three layers (Api feature, Domain area,
// Infrastructure area) names its owners once.
export const groups = {
  trips: [
    'DrawnPointDisclosureTests', 'GraphRelationParityTests',
    'TripAndTagTests', 'TripAttendanceLimitTests', 'TripAudienceTests',
    'TripCalloutFieldsTests', 'TripCalloutStandDownTests', 'TripCalloutSweepTests',
    'TripCaveReachTests', 'TripChecklistTickTests', 'TripInvitationTests',
    'TripInvitationSubjectTests', 'TripMeetingPointTests', 'TripParticipantRoleVocabularyTests',
    'TripPlanNotificationTests', 'TripPromotionTests', 'TripReportDocumentTests',
    'TripReportJournalTests', 'TripReportStationListTests', 'TripReportTrackingTests',
    'TripListGroupingTests', 'TripListOneMomentTests', 'ReportTemplateTests', 'TripRoleLinkUnitOfWorkTests',
    // The areas a trip reached, against the walk done step by step, and the search over them.
    'TripAreaWalkTests', 'TripFacetSearchTests',
    // One filter, the same trips on the list and on the map; and days the wrong way round.
    'TripListAndMapAgreementTests', 'DateWindowTests',
    'TripSectionSchemaTests', 'TripSilentWriteTests', 'TripStatisticsTests',
    'TripTypeVocabularyTests', 'TripTrackingTests', 'TripTrackingPublicationTests',
    'TripPastTrackTests', 'TripTrackingPicturesTests', 'TripTrackingStationNamesTests',
    'TripTrackingStretchTests', 'TripTrackingCaveNoteTests',
    'TripLiveSiblingTests', 'TripHandoverTests', 'PublishedNamesNowhereTests',
    'SurveyModelTrackedTripsTests', 'SurveyModelTrackedTripCountsTests',
    'SurveyModelTrackedTripReplayTests', 'TrackingCsvImportTests',
    'TrackingCsvImportReplacementTests',
    'TrustedProxyTests', 'TripTrackingOptionsTests',
    'CredentialUrlScrubberTests', 'TelemetryTests', 'PublishedLinksAdminTests', 'PublishedLinkWithdrawalTests',
    'PublishedSurveyBoundsTests', 'PublicTripDiagnosticsTests',
    'PublicTripCachingTests', 'PublicTripValidatorTests', 'PublicTripPlannedReturnTests',
    'PublicTripDepthPlacesTests', 'PublicTripMomentPicturesTests',
    'OptionsDocumentationTests', 'PerMinuteLimitTests', 'ProxyHopsCheckTests', 'StartupSettingsTests',
    'PublishedReadRefusalDocumentationTests',
    'TripOrganizingGroupGuardTests', 'TripsOfTheCallerTests',
    'EnumBindingTests', 'TripPurgeTests', 'TripTrackImportTests', 'TripWriteShapeTests',
    'TripReportMapTests', 'TripRosterTimesFromTrackingTests',
    // A deleted trip is hidden from every read and kept whole until it is removed for good:
    // what leaves and returns with it, who may put it back, and what the rest of the
    // application does about the rows it still holds.
    'TripSoftDeleteTests', 'TripRestoreTests', 'TripSoftDeleteHousekeepingTests',
    // One day is stored one way: folded to no end on a trip, kept as its day on a camp's
    // roster — and the calendar, the feed and the write-ups read both.
    'OneDaySpanTests',
    // A write-up asked for as a PDF: the generated document passed through the optional
    // conversion service, and each way of not getting one.
    'WriteUpPdfTests',
  ],
  events: [
    'EventAccessDomainTests', 'EventAuthoringTests', 'EventInvitationTests',
    'EventLifecycleTests', 'EventPolymorphicTests', 'EventReminderSweepTests',
    'EventSeriesBulkTests', 'EventSeriesHouseDayTests', 'EventSeriesTests',
    'TripInvitationSubjectTests',
    // The window it refuses, and what is coming before what is over.
    'DateWindowTests',
  ],
  expeditions: [
    'DrawnPointDisclosureTests', 'GraphRelationParityTests',
    'ExpeditionDeleteCleanupTests',
    'ExpeditionDiscoveryTests', 'ExpeditionEntityTests', 'ExpeditionLeadsTests',
    'DateWindowTests', 'ExpeditionListFilterTests', 'ExpeditionMapTests', 'ExpeditionMembershipTests',
    'ExpeditionNoticeTests', 'ExpeditionPhotographTests', 'ExpeditionPolymorphicTests',
    'ExpeditionReportTests',
    'ExpeditionRosterEntityTests',
    'ExpeditionRosterRoleVocabularyTests', 'ExpeditionRosterTests',
    'ExpeditionSharingCascadeTests', 'ExpeditionTests', 'ExpeditionTimelineTests',
    'OneDaySpanTests',
    'WriteUpPdfTests',
  ],
  documents: [
    'ContentMetadataTests', 'DemoPdfTests', 'DocumentAccessApiTests',
    'DocumentAccessParityTests', 'DocumentCommentApiTests', 'DocumentContentSearchSqlTests',
    'DocumentContentSearchTests', 'DocumentConversionTests', 'DocumentDeletionTests',
    'DocumentDeletionWindowTests', 'DocumentFilterWorldTests',
    'DocumentLanguageTests', 'DocumentMetadataTests', 'DocumentModelTests',
    'DocumentSurfaceProtectionSweepTests', 'DocumentViewerBytesTests',
    'LegacyOfficeFixtureTests', 'PageTextTests', 'PdfAndOfficeTextExtractorTests', 'CrowdedPackageTests',
    'TextExtractionPipelineTests', 'TextExtractorTests', 'ServerDirectoryContainmentTests',
    // The documents of a cave withheld from a person it is denied to, replaced write-ups included.
    'CaveDenyDocumentReachTests', 'CaveDenyActionTests', 'CaveDenyRuleFormsTests',
    // A published plan, and the document behind a map sheet, that may draw a cave its reader may not place.
    'ProtectedCaveDrawingTests',
    // What becomes of a generated write-up when the record it was written for goes is decided
    // beside the documents, for trips and camps alike, and these two are what ask it.
    'ExpeditionDeleteCleanupTests', 'TripPurgeTests',
    // A picture a caller hands a write-up is read and redrawn beside the document writer; the
    // first is that reader on its own, the second the route that passes it a real upload.
    'SuppliedPictureTests', 'TripReportMapTests',
    // The write-up's own caller of the conversion service sits beside the document writer.
    'WriteUpPdfTests',
  ],
  photos: [
    'AlbumAndPublicGalleryTests', 'ExpeditionPhotographTests', 'PhotoBytesProtectionTests',
    'PhotoGalleryTests', 'PhotoImportTests',
    // The frame a photograph is placed on, read from its header, against a full decode.
    'PhotoFrameReadingTests',
    // A capped photo window counts only photos its caller may be told the position of.
    'HiddenRowCapTests',
  ],
  photoLibraries: [
    'PhotoLibraryAlbumEndpointTests', 'PhotoLibraryAlbumTests',
    'PhotoLibraryBrowseEndpointTests', 'PhotoLibraryBrowseTests', 'PhotoLibraryEndpointTests',
    'PhotoLibraryFeatureRequestTests', 'PhotoLibraryProbeTests',
    'PhotoLibrarySearchEndpointTests', 'PhotoLibrarySearchTests', 'PhotoLibrarySuspensionTests',
    'PhotoLibraryTests',
  ],
  checklists: [
    'ChecklistAccessTests', 'ChecklistAuthoringTests', 'ChecklistSeedTests',
    'TripChecklistTickTests',
  ],
  notifications: [
    'AccountEmailTests', 'AdminMessagingTests', 'CavingGroupAnnouncementPaidCapTests',
    'EmailVerificationTests', 'MessageTransportTimeoutTests', 'NotificationConfigTests', 'NotificationDeliveryTests',
    'NotificationInboxTests', 'NotificationQuietHoursTests', 'NotificationTargetKindCoverageTests', 'SmsNotificationChannelTests',
    'TripPlanNotificationTests',
    // Watching a cave: who may ask to be told, and that nobody else's watch is ever answered.
    'CaveWatchTests',
    // Who is told that an upload waits for review, and that it was decided; and who looks after
    // what phones send.
    'SyncReviewStreamTests', 'TripRecordingConversionTests',
  ],
  calendar: [
    'CalendarFeedTests', 'CalendarNarrowingTests', 'CalendarTests', 'CalendarWindowTests',
    // The trips on the map under it, one by one and grouped; its window and its "today".
    'CalendarMapTests', 'DateWindowTests',
  ],
  access: [
    'AccessAnchorCleanupTests', 'AccessOrphanSweepTests',
    // A deny on a cave: what it reaches, what else it refuses, and what asking costs.
    'CaveDenyReachTests', 'CaveDenyDocumentReachTests', 'CaveDenyActionTests', 'CaveDenyRouteTests',
    'CaveDenyRuleFormsTests', 'CaveDenyQueryCostTests',
    'AccessApiTests', 'AccessHistoryTests', 'AccessModelTests', 'AclAndCavingGroupTests',
    'DocumentAccessApiTests', 'DocumentAccessParityTests', 'ProfileVisibilityTests',
    'ProtectionDepthTests',
    // The permission-group surface as a whole, a roster write bounded by the rulesets a caving
    // group is a trustee of, and the duplicate writes answered with a code when they race.
    'PermissionGroupCrudTests', 'RosterTrusteeRightsBoundTests', 'UniqueViolationRaceTests',
    // Which permission groups a new account joins, bounded by what the person saving holds.
    'NewAccountSettingsTests',
    // The shipped groups are given once: one an operator deleted stays deleted.
    'PermissionGroupSeedOnceTests',
  ],
  caves: [
    // What a person the cave is denied to is refused on its routes and parts.
    'CaveDenyReachTests', 'CaveDenyRouteTests',
    'GraphDisclosureTests', 'GraphParityTests', 'GraphRelationParityTests',
    'AssociationDisclosureTests', 'CaveDepthPlaceTests', 'CaveDomainTests', 'CaveExternalIdTests', 'CaveWriteTests',
    'CaveListingSortStabilityTests', 'CaveListDistributionTests', 'CaveOverburdenTests', 'FeaturePassagesTests', 'MapPassageDepthTests', 'CaveSystemFiguresTests', 'CaveDepthProfileTests', 'EntranceAltitudeTests', 'CaveSubtypeMissingTests',
    'CenterlineTests', 'EntrancePlacementGuardTests',
    'HypsometryTests',
    'CaveEntrancesRecordedTests',
    'MapWindowMembershipTests', 'PerformanceTests',
    'PersistenceTests', 'ProtectionDepthTests', 'StructureComparisonTests', 'SurveyMeshTests',
    'SurveyModelTests',
    // A deleted cave, entrance or surface feature can be put back: what one deletion took,
    // who may undo it, and what the answer says about where a protected cave is.
    'FeaturePurgeTests', 'FeatureRestoreTests',
    // The registry's list narrowed by a filter document, and its exports narrowed the same way.
    'CaveRegistryFilterTests',
    // The registry cut to the map's window lists a cave by any entrance the reader is shown.
    'CaveWindowEntranceTests',
    // A protected cave's display on every outward path, held fixed across caves carrying a type.
    'CaveProtectionParityTests',
    // Caves carry the shipped cave feature type: every creation path, the locks, the filter.
    'CaveFeatureTypeTests',
    // Structural readings around a cave on a stereonet, and the passage tested against their strikes.
    'StructuralStereonetTests',
  ],
  cavers: [
    'CaverRosterTests', 'ProfileVisibilityTests', 'RosterFullAdministratorsGuardTests',
    'RosterTrusteeRightsBoundTests', 'UniqueViolationRaceTests',
  ],
  cavingGroups: [
    'GraphRelationParityTests',
    'AclAndCavingGroupTests', 'CavingGroupAnnouncementPaidCapTests', 'CavingGroupMembershipTests',
    'RosterFullAdministratorsGuardTests', 'RosterTrusteeRightsBoundTests', 'UniqueViolationRaceTests',
  ],
  geoFeatures: [
    'GraphDisclosureTests', 'GraphParityTests',
    'ClosestApproachTests', 'FeatureFilterCompilerTests', 'FeatureHierarchyTests',
    'FeatureIntegrityTests', 'FeatureLinkTests', 'FeatureTests', 'GeoJsonGeometryTests', 'StoredHeightsTests',
    'MapWindowMembershipTests', 'PolygonMorphometryTests', 'StructureComparisonTests',
    'FeatureListFilterTests',
    // Structural readings: strike entry stored as dip direction, and the map's orientation tick.
    'StructuralMeasurementTests',
    // Geophysical survey lines and anomalies: what they carry, their depth rule and their protection.
    'GeophysicalSurveyTests',
    // Structural readings under an area on a stereonet.
    'StructuralStereonetTests',
    // The restore routes and the rule they keep live in the feature slice itself.
    'FeaturePurgeTests', 'FeatureRestoreTests',
    'SelectionMaxConfigurationTests',
    // The operator's count and repair of stored ancestry, and the centreline length count and repair.
    'FeatureDerivedStateRepairTests',
  ],
  featureSets: ['FeatureIntegrityTests', 'FeatureSetTests', 'FeatureTests'],
  featureShares: ['FeatureShareTests', 'CaveDenyActionTests'],
  filters: [
    'GraphSearchTests',
    'DocumentFilterWorldTests', 'FeatureFilterCompilerTests', 'FilterEndpointTests',
    'FilterParityTests', 'FilterSpikeTests', 'FilterWorldConformanceTests',
    'FilterWorldListParityTests',
    // Spatial conditions, decided on the positions each caller is shown.
    'FilterSpatialConditionTests',
    // Cave and position conditions on the worlds placed through features, pictures and footprints.
    'FilterKindPositionTests',
    // Saved filters, and the surfaces that read a filter document through the narrowing seam.
    'SavedFilterTests', 'CaveRegistryFilterTests', 'MapFilterTests', 'FeatureListFilterTests',
    // A cave typed by any of its names or its code, in every picker.
    'CaveNameMatchTests',
  ],
  files: [
    'GraphRelationParityTests',
    'ErrorHandlerScopeTests',
    'AttachmentReachListingTests', 'FileAccessBatchParityTests', 'FileAttachmentTests',
    'UploadDestinationTests',
    // A crowded package is judged from its directory by the upload sniffer and the readers alike.
    'CrowdedPackageTests',
    // A photograph goes into a render bundle as a rendering the thumbnail service makes.
    'FlybyBlenderBundleApiTests',
  ],
  uploads: [
    'EnumBindingTests', 'UploadDestinationTests', 'UploadLimitsAndResumeTests',
    'UploadSurfaceTests', 'LocalFileStoreTests',
    // Bytes a phone stages through the same transfer routes, the sweep and the quota over them.
    'SyncStagedUploadTests',
  ],
  geofiles: ['StoredHeightsTests', 'GeofileTests', 'JobFailureRecordingTests', 'PagedListOrderTests', 'UploadedGeodataDriverTests', 'UploadedGeodataCeilingTests', 'ImportedCoordinatesTests',
    // The map's layer lists narrowed to what can be drawn, walked past a hundred.
    'ReadyLayerListTests',
    // A layer tied to a protected cave withheld on every path that reads a layer; a layer's file
    // replaced in place; a release's KML written into the cave's layer.
    'GeofileCaveLinkTests', 'GeofileReplaceTests', 'PipelineSlotLayerTests', 'ProtectedCaveLayerTests',
    'PublishedLayerCavesMigrationTests', 'ShapefileArchiveTests',
    // The one rule of every drawing of caves, asked of the plans and sheets that share it.
    'ProtectedCaveDrawingTests', 'PublishedDrawingCavesMigrationTests',
    // The sheets' twin of the layer rule shares its home, the exact-view question and the purge.
    'GeoreferencedMapCaveLinkTests'],
  georeferencedMaps: [
    'GeoreferencedMapTests', 'GeoreferencedMapSheetTests', 'GeoreferencedMapStationPointTests', 'MapSheetRenderingTests',
    'FilterWorldConformanceTests', 'FilterWorldListParityTests',
    // A sheet's file replaced in place, and a release's plan written into the cave's sheet.
    'GeoreferencedMapSourceTests', 'PipelineSlotSheetTests',
    // A sheet that may draw a protected neighbour, and the document behind it.
    'ProtectedCaveDrawingTests', 'PublishedDrawingCavesMigrationTests',
    // A sheet tied to a protected cave withheld on every path that reaches a sheet by its id.
    'GeoreferencedMapCaveLinkTests',
  ],
  history: [
    'AccessHistoryTests', 'ChangeAttributionTests', 'HistoryRestoreTests', 'HistoryTests', 'SyncUndoTests',
    // What a timeline may name to whom, over everything a timeline can be opened for.
    'HistoryCaveDisclosureTests',
  ],
  imports: [
    'BulkImportTests', 'PhotoImportTests',
    'ServerDirectoryContainmentTests',
    'SpeleolocTripImportTests', 'StagedImportTests', 'TripTrackImportTests',
    // The bounds a vector or trip review holds its decisions and selections to.
    'ImportReviewBoundsTests',
    // A phone recording is placed by the archive import's resolver.
    'TripRecordingConversionTests',
    // Every import commit names its batch on the history it writes.
    'ChangeAttributionTests',
    // An account under review has its file imports held for a reviewer.
    'FileImportReviewHoldTests',
    // The revert route takes a phone upload back truly, and every other batch as it always did.
    'SyncUndoTests',
    // The proximity pool every importer compares against is cut after it is filtered.
    'HiddenRowCapTests',
  ],
  jobs: [
    'BulkImportTests', 'DocumentConversionTests', 'EventReminderSweepTests',
    'JobRetryAndProgressTests', 'MaintenanceSweepTests', 'NotificationDeliveryTests', 'SurveyModelReadingTests',
    'TextExtractionPipelineTests', 'TripCalloutSweepTests',
    // A job run is a change set of its own, done for the account that queued it.
    'ChangeAttributionTests',
    // A job's lease, its renewal, the sweep that takes lost jobs back, and the attempt ceiling.
    'JobLeaseTests',
    // The lanes, and the scans' own: how often a lost run is taken up, and what is cleared up after it.
    'JobQueueLaneTests', 'ScanLaneTests', 'ScansAtOnceTests',
  ],
  map: [
    // Which of a cave's meshes it is drawn by is one rule, read here and by the render bundle.
    'FlybyBlenderBundleApiTests',
    'CalendarMapTests', 'TripListAndMapAgreementTests', 'DateWindowTests',
    'CaveMeshesInViewTests', 'CaveScansInViewTests', 'ExpeditionMapTests', 'GeoJsonGeometryTests', 'PerformanceTests',
    'PersistenceTests', 'TerrainOptionsTests',
    // Which protected rows a caller's window holds, decided on the position they are shown.
    'MapWindowMembershipTests', 'MapClusterConfigurationTests', 'HiddenRowCapTests',
    'SharedViewDataTests',
    // The map's layers narrowed by a filter document, the window still deciding membership.
    'MapFilterTests',
    // The catalogue's kinds as the seeder stores them and the layer list publishes them.
    'MapLayerKindTests',
    // The ceiling on a selection, published to the client and bounding the summary's request.
    'SelectionMaxConfigurationTests',
    // The fixed cave-density bands, published to the client and checked at start.
    'DensityBandsConfigurationTests',
    // The entrance markers an administrator chooses, published with the map's configuration.
    'MapSymbolSettingsTests',
    // Opt-in: member reads through one grant and through a thousand, at a chosen size.
    'GrantScaleMeasurementTests',
  ],
  // A shared view's page and the data its link draws for nobody in particular.
  mapViews: ['MapViewTests', 'SharedViewDataTests', 'SharedViewRateLimitTests'],
  // The installation's own basemap: its download, and the catalogue entry it publishes.
  basemap: ['BasemapDownloadTests', 'MapLayerKindTests', 'PmtilesCliExtractorTests', 'OutboundBodyLimitTests'],
  // The one statement deciding which protected rows a caller's window holds, on the position
  // each caller is shown: every route that reads a window through it, and the plan pins on it.
  windowMembership: [
    'GeofileTests', 'MapClusterConfigurationTests', 'MapWindowMembershipTests', 'PerformanceTests',
    'SharedViewDataTests',
  ],
  // The proximity pool's one statement: every importer that compares against it, the cap test
  // that pins who may be in it, and the plan pin on it.
  proximity: [
    'BulkImportTests', 'HiddenRowCapTests', 'PerformanceTests',
    'PhotoImportTests', 'ServerDirectoryContainmentTests', 'SpeleolocTripImportTests',
    'StagedImportTests', 'TripTrackImportTests',
  ],
  // How long a centreline is, measured once over its passage: the upload path and the survey
  // compiler both ask it.
  centerlines: [
    'CenterlineTests', 'SurveyGraphTests',
    // The overview answers stay under the sizes at which more levels of detail are due.
    'CenterlineOverviewBudgetTests',
  ],
  me: [
    'AccountEmailTests', 'AccountSettingsTests', 'CredentialRevocationTests',
    'PhoneCredentialTests', 'TwoFactorChannelTests', 'UiDefaultsTests',
    // Personal access keys are made, listed and revoked under the account's own routes.
    'AccessKeyTests', 'AccessKeySurfaceTests',
    // The account's standing choices for the surveys it uploads from a device.
    'SurveyUploadPreferenceTests',
    // The caves the account watches travel in its data export.
    'CaveWatchTests',
  ],
  users: [
    'AuthFlowTests', 'CredentialRevocationTests', 'EmailVerificationTests', 'ExternalAuthTests',
    'MfaAndRateLimitTests', 'PerMinuteLimitTests', 'ProfileVisibilityTests', 'ProxyHopsCheckTests',
    'SignInProtectionTests', 'StartupSettingsTests', 'TestLoginTests', 'TestLoginRealDataGuardTests', 'TrustedProxyTests', 'TwoFactorChannelTests',
    // A lock or a deletion queues the git server's reconciliation, which suspends or closes the git account.
    'AccountStandingGitTests',
    // Walks the endpoint table: every route reading a JSON body runs a registered validator.
    'RequestValidationCoverageTests',
    // Bodies past a column, an undefined audience, null members, unbounded lists, wildcard search.
    'RequestValidationGapTests',
    'UserAdministrationLastAdministratorTests', 'UserAdministrationTests', 'UserTwoFactorResetTests',
    'UserDeleteBlockedTests', 'LoggedMessageSecretsTests',
    // Administrators' writes racing the sign-in machinery's on the account row, and doubled removals.
    'AccountWriteRaceTests',
    // The account mark that holds an account's uploads and file imports for review.
    'SyncUploadHoldTests', 'FileImportReviewHoldTests', 'TripImportCommitTests', 'SpeleolocTripImportTests',
    'TripRecordingConversionTests',
    // The certificates tokens are signed and encrypted with, kept in the keys directory.
    'TokenCertificateTests',
    // Finished sign-in tokens and authorizations are pruned on a schedule.
    'TokenStorePruneTests',
    // Signing out cancels that sign-in's renewal key at the revocation endpoint.
    'SignOutRevocationTests',
    // A sign-in ended in any way is refused on its next request.
    'EndedSignInTests',
    // A personal access key is a second kind of bearer value, kept to the routes that declare it.
    'AccessKeyTests', 'AccessKeySurfaceTests',
  ],
  resLinks: [
    // A link naming a cave is not changed by a person the cave is denied to.
    'CaveDenyActionTests',
    'GraphDisclosureTests', 'GraphParityTests',
    'AnnotatedTextApiTests', 'ResLinkApiTests', 'ResLinkProtectionFloorTests',
    'ResLinkTargetPictureTests',
    // The photographs linked to stations are read into a render bundle by the rules a link listing has.
    'FlybyBlenderBundleApiTests',
    // A link listing decides the documents it shows for the whole set at once.
    'DocumentLinkQueryCostTests',
    // A place a phone pinned on its map is a link shown whole or not at all, and written only by
    // the phone's sync and the map screen.
    'PlacePointProtectionTests', 'PlacePointWriteTests',
    // A place a phone mapped to a survey station: shown whole or not at all, written by the sync.
    'PlaceStationProtectionTests', 'PlaceStationTests',
  ],
  search: ['DocumentContentSearchSqlTests', 'DocumentContentSearchTests', 'PersistenceTests', 'SearchEndpointTests'],
  statistics: [
    'DashboardTests', 'RegistryMeasureNameTests', 'RegistryStatisticsSqlTests', 'RegistrySurveyMeasureTests',
    'RegistryStatisticsTests', 'TripStatisticsTests',
    // The registry over time.
    'RegistryTimelineSqlTests', 'RegistryTimelineTests',
  ],
  dashboard: ['DashboardTests'],
  diagnostics: ['ClientErrorReportTests'],
  graph: [
    'GraphDisclosureTests', 'GraphNeighbourhoodTests', 'GraphParityTests', 'GraphRelationParityTests', 'GraphSearchTests',
    'ProtectedCenterlineLinkTests',
  ],
  tags: ['TagEndpointTests', 'TripAndTagTests', 'GraphRelationParityTests'],
  taxonomies: [
    'ExpeditionRosterRoleVocabularyTests', 'FeatureTypeWriteTests', 'TaxonomyWideningTests',
    // The installation-side shipped lists keep their order.
    'ShippedTaxonomyOrderTests',
    'TermRuleSetTests', 'TripParticipantRoleVocabularyTests', 'TripTypeVocabularyTests',
    // A report layout is kept as a vocabulary: read by everyone, written by whoever may edit
    // the installation's vocabularies.
    'ReportTemplateTests',
  ],
  cabinets: ['CabinetApiTests', 'CabinetTreeTests', 'FilterWorldConformanceTests', 'FilterWorldListParityTests', 'GraphRelationParityTests'],
  crs: ['CrsTests', 'SpatialOptionsTests', 'WorkingSridBehaviourTests'],
  exports: [
    'KarstLinkExportTests', 'SpreadsheetWriterTests', 'CaveRegistryFilterTests',
    'FeatureListFilterTests', 'CaveWindowEntranceTests',
  ],
  // With the smoke test because it asks the same kind of question one step earlier: not whether
  // the application answers, but whether each test was given the application its mode promises —
  // and, for the lost-update tests, the race they mean to be in.
  about: [
    'ApiSmokeTests', 'ResponseCompressionTests', 'TestClassDisposalTests', 'TestModeTests',
    'TestApplicationIsLetGoTests', 'AnotherWriterFirstTests',
  ],
  // How a database the old migration chain built is moved onto the baseline; a change to
  // persistence or the migrations selects the whole suite anyway, so this group only names it.
  migrationBaseline: [
    'MigrationBaselineTests', 'RasterPinsAsLinksMigrationTests', 'SurveyModelRemovalsMigrationTests',
    'UsableLookupIndexesMigrationTests', 'PostBaselineMigrationRowsTests',
  ],
  audit: [
    'AccessHistoryTests', 'HistoryTests', 'AuditClientAddressTests', 'ChangeAttributionTests',
    // Large shapes kept beside an edit, and put back from it.
    'HistoryRestoreTests',
    // Acts recorded by hand: on accounts, on settings, and beside writes that bypass the save.
    'AccountHistoryTests', 'SettingsHistoryTests', 'BulkWriteHistoryTests',
    // What the activity log stands on: the request's trace id and the sign-in a token names.
    'ActivityBrowserTests', 'ActivityCaptureTests', 'ActivityClassificationTests', 'ActivityGroundTests', 'ActivityLogSettingsTests',
    'ActivityLogViewerTests', 'ActivityPruneTests', 'ActivitySignInTests', 'ActivityWriterTests',
  ],
  admin: [
    'AdminMessagingTests', 'AdminTestSendRateLimitTests', 'DemoSeedIdempotencyTests',
    // The demo dataset and the test logins refuse a database holding data they did not create.
    'RealDataGuardTests', 'TestLoginBootstrapContentGuardTests', 'DemoAlongsideRealDataTests',
    // A settings section is saved whole, held to the version its form was filled from.
    'AdminSettingsVersionTests',
    // A password published in the sample settings file is reported where it is still in use.
    'SamplePasswordTests',
    // Which map backgrounds a document may copy is an administrator's setting, kept across
    // restarts beside the shipped catalogue's answer.
    'MapBackgroundDocumentChoiceTests',
  ],
  settings: ['AccountSettingsTests', 'OptionsDocumentationTests', 'TerrainOptionsTests', 'UiDefaultsTests',
    'DatabaseJitSwitchTests', 'TelemetryTests'],
  messaging: [
    'AdminMessagingTests', 'CavingGroupAnnouncementPaidCapTests', 'NotificationDeliveryTests',
    'SmsNotificationChannelTests',
  ],
  sms: [
    'AdminTestSendRateLimitTests', 'MfaAndRateLimitTests', 'PhoneCredentialTests', 'TwoFactorChannelTests',
    // The per-account send cooldowns measured on the application's clock rather than the system's.
    'SendThrottleClockTests',
  ],
  surveys: [
    'CaveOverburdenTests', 'FeaturePassagesTests', 'MapPassageDepthTests', 'CaveSystemFiguresTests', 'CaveDepthProfileTests', 'EntranceAltitudeTests', 'CavePassageShapeTests', 'CaveSurveyStatisticsTests',
    'HypsometryTests', 'KarstnetGoldenTests', 'StructureComparisonTests',
    // The registry reads the same legs and wall distances for every cave in one statement.
    'RegistrySurveyMeasureTests',
    // A survey read without the altitude of its zero point, and the analyses that refuse it.
    'RelativeAltitudeTests',
    'SurveyCompilationLogTests', 'SurveyCompilationTests', 'SurveyFormatReaderTests',
    'SurveyGraphExtractorTests', 'SurveyGraphTests', 'SurveyMeshTests', 'SurveyModelReadingTests',
    'SurveyModelTests', 'SurveyPlacementTests', 'SurveySegmentSubstrateTests', 'SurveySourceTests',
    // The check of a survey's network figures by the karstnet worker, queued with every reading.
    'KarstReferenceCheckTests',
    'SurveyTopologyTests', 'SurveyWallBuilderTests', 'SurveyWallsTests',
    // The walls a survey was given, read back out of their file for a render bundle.
    'FlybyBlenderBundleApiTests', 'FlybyBlenderBundleTests', 'GlbReaderTests',
    // The order a cave appears in, measured along its stored legs from the stations flagged as entrances.
    'FlybyBundlePointedTests',
    // The order a cave appears in by the day each stored leg was surveyed.
    'FlybyBundleRevealDateTests',
    // A cave's surveys and the uploads that are versions of them, and the run that reads them.
    'SurveyUploadSchemaTests', 'SurveyUploadRouteTests', 'SurveyUploadPipelineTests', 'SurveyUploadPointCloudTests', 'SurveyUploadPointCloudWorkerTests', 'SurveyUploadSurfaceTests',
    'SurveyUploadMandeyeTests', 'SurveyUploadMandeyeWorkerTests', 'SurveyUploadExternalStepTests',
    // A scan's tiles, delivered one archive entry at a time by the address its upload hands out.
    'SurveyModelTileTests', 'CaveScansInViewTests', 'SurveyModelPlacementTests', 'ScanAutoPlacementTests',
    // A cave's survey in the frame of one of its scans, and how far apart the two are.
    'SurveyModelSurveyLineTests', 'SurveyModelComparisonTests', 'PipelineReleaseScanTests',
    // A point cloud's processing steps, whose parameter schemas the installation's validator reads.
    'ScanStepSchemaTests',
    'TopoDroidArchiveReaderTests', 'SurveyUploadTherionTests', 'SurveyUploadPublicLinkTests',
    // The compiler service and the application's side of it.
    'TherionServiceTests', 'ServiceSurveyCompilerTests', 'TherionServiceSecretTests',
  ],
  // What a device asks of this installation, and what it may carry away. The protocol suites
  // and the registration and seed paths a device signs in through are one selection: they fail
  // together when the contract moves, and reading only some of them would call a broken
  // handshake a passing tier.
  sync: [
    'ContractManifestTests', 'SpeleoLocClientRegistrationTests', 'SpeleoLocDevSeedTests',
    'SyncAdministratorReadTests', 'SyncAuthTests', 'SyncDocumentStreamTests', 'SyncPageSizeTests',
    'SyncProtocolTests', 'SyncSetTests', 'SyncStreamPagingTests', 'SyncUploadSectionTests', 'SyncUploadTests',
    // Two uploads raced over one row: the arbitration under overlap, not in sequence.
    'SyncUploadRaceTests',
    // A download paged between a late-committing write and a later-stamped one.
    'SyncLateCommitTests',
    'SyncPeopleTests', 'SyncSettingsTests', 'SyncStagedUploadTests',
    // A phone user a phone names without describing, recorded nameless.
    'SyncNamelessPhoneUserTests',
    // A phone's photos and documents: staged bytes adopted, new revisions, removals.
    'SyncDocumentUploadTests',
    // Where a phone hangs its photos, and the undo of everything the photo sections write.
    'SyncDocumentLinkTests',
    'SyncTripRecordingTests', 'TripRecordingConversionTests',
    // Photos on a phone's recordings and scans: the link targets, the stream, the reach, the copy.
    'SyncRecordingPhotoTests',
    // A phone's raster maps and pins, and the rasters stream.
    'SyncRasterTests',
    // How a map's renditions are drawn from its stored picture, proved against the renderer.
    'SyncRasterPictureTurnTests',
    // A phone's pins, as links: moved, added and removed in the browser, redrawn on a turn.
    'PlacePointWriteTests',
    // The line plots of a set's caves for phones, and the places phones map to their stations.
    'SyncSurveyModelTests', 'PlaceStationTests',
    // The grounds a phone may copy: the list, and when the part is announced.
    'SyncTerrainTests',
    // An upload names its batch on every history row it writes.
    'ChangeAttributionTests',
    // An upload is taken back out of that history: created, edited and deleted rows alike.
    'SyncUndoTests',
    // An account under review: its uploads kept as proposals, nothing written.
    'SyncUploadHoldTests',
    // A reviewer deciding them: accepted with the uploader's rights, pulled in, cascaded.
    'UploadReviewDecisionTests',
    // A file import held for a reviewer, accepted through its source's own commit.
    'FileImportReviewHoldTests',
    // A trip sheet, an archive and a kept recording held and accepted the same way.
    'TripImportCommitTests', 'SpeleolocTripImportTests', 'TripRecordingConversionTests',
    // Every section held and accepted; lines on two held rows, across batches, reopened, raced.
    'UploadReviewSectionsTests',
    // A held photo or raster map drawn for a reviewer; part of a held edit of each kind accepted.
    'UploadReviewPreviewTests', 'UploadReviewFieldsTests',
    // The now side of a held feature-row edit and the names of what held lines name, as each viewer is shown them.
    'UploadReviewCurrentStateTests',
    // What the phone is told afterwards, the messages review sends, and how long held bytes stay.
    'SyncReviewStreamTests',
    // The server's row for a turned-down edit of every section, and its absence when withheld.
    'SyncReviewCurrentTests',
  ],
  // A printed code resolved by somebody with no account at all, so the anonymous surface is
  // named here with it: the landing page is the one route where getting the protection wrong
  // is visible to a stranger.
  qr: ['AnonymousSurfaceTests', 'CaveQrPublicationTests', 'PublicQrLandingTests'],
  metadata: ['ContentMetadataTests', 'DocumentMetadataTests', 'JsonSchemaPropertiesValidatorTests'],
  workAreas: ['WorkAreaTests'],
  // Surveys sent from a field device: the routes, the tables behind them, the account's standing
  // choices, the key a device carries and the settings that shape what it may send.
  surveyUploads: [
    'SurveyUploadRouteTests', 'SurveyUploadSchemaTests', 'SurveyUploadPreferenceTests',
    'AccessKeySurfaceTests', 'AccessKeyTests', 'OptionsDocumentationTests', 'SurveySourceTests',
    'SurveyUploadPipelineTests', 'TopoDroidArchiveReaderTests', 'SurveyUploadContractTests',
    'SurveyUploadPointCloudTests', 'SurveyUploadMandeyeTests', 'SurveyUploadMandeyeWorkerTests', 'SurveyUploadExternalStepTests', 'ScanStepSchemaTests',
    'ProcessingProfileUseTests', 'ScanExternalOutputCheckTests', 'ScanWorkerHandoffFilesTests', 'ScanWorkerHandoffRootsTests',
    // A scan's run across a restart of the application, asked to stop, and what its worker is sent.
    'ScanRunResumeTests', 'ScanRunStopTests', 'ScanRunWatchTests', 'ScanRequestParityTests',
    // Their own line in the queue, what a lost run leaves behind, and a removal that asks a scan to stop.
    'ScanLaneTests',
    // One or two of them processed at once, taking turns with a worker and with the room.
    'ScansAtOnceTests',
    // The real compiler in its sandbox, where the machine has it.
    'SurveyUploadTherionTests',
    // A version's page saying a repository's publication took its model over.
    'PipelineAdoptionTests',
    // The compiler service, and the application handing it a project.
    'TherionServiceTests', 'ServiceSurveyCompilerTests', 'TherionServiceSecretTests',
    // The public link to an upload's results, the page it opens without an account, and the
    // anonymous surface it joins.
    'SurveyUploadPublicLinkTests', 'AnonymousSurfaceTests',
  ],
  // Therion projects built from a linked git repository into survey versions: the routes, the
  // git reading, the snapshot and the configuration written around the repository's own, the
  // build's steps on the engine, and the survey version a build becomes.
  pipelines: [
    'PipelineProjectTests', 'PipelineRepositoryTests', 'SurveyUploadPipelineTests', 'SurveySourceTests',
    'OptionsDocumentationTests', 'QueueExecutorConformanceTests', 'PipelineEngineTests', 'PipelineEngineMigrationTests',
    'JobQueueLaneTests', 'JobFailureRecordingTests', 'PipelineTherionBuildTests', 'PipelineRunTests', 'PipelineFileBuildTests',
    'SandboxedTherionRunnerTests', 'InMemoryExecutorConformanceTests', 'PipelineArtefactStoreTests',
    'PipelineFileValidatorTests', 'PipelineSchemasTests', 'PipelineYamlReaderTests', 'StepFoldersTests',
    'TherionCompileStepRunnerTests', 'PipelineRightsMigrationTests', 'PipelineRightsTests', 'PipelineOwnerTests',
    'PipelineStepFileSchemaTests', 'PipelineTemplateTests', 'PipelineSettingsTests', 'PipelineTemplateRulesTests',
    'PipelineTemplateSchemaTests', 'PipelineFileValidatorCatalogueTests', 'PipelineFileWriterRoundTripTests',
    'PipelineValidateTests', 'PipelineLintTests',
    'PipelineArtefactRouteTests', 'PipelineArtefactRouteFileNameTests', 'PipelineAdminRouteTests',
    // The step that reads what a build reads, and its proof against real compiles of invented projects.
    'TherionInputsStepTests', 'TherionReaderProofTests',
    // The store of a build's files, its limits as settings, a step's progress and resource files,
    // and the sweep of the compile service's shared folder.
    'PipelineStoreTests', 'AdminSettingsRepositoryBuildLimitsTests', 'StepFoldersProgressTests',
    'PipelineSharedSweepTests',
    // Builds kept from the clean-ups, a repository's own space limit and the notice of it.
    'PipelineKeptBuildTests',
    // A build whose map was too large for its page tried at a smaller scale, and its scale taken.
    'PipelineTrialBuildTests',
    // Two commits of one tree fetched as the same files.
    'ArchiveByTreeTests',
    // Releases and publishing: the schema's update over a database with builds, and a build's end
    // handing its release on.
    'PipelinePublishMigrationTests', 'PipelineReleaseHandOnTests',
    // A configuration's own exports kept and their files taken, and a file of several targets built.
    'PipelineOwnExportsTests', 'PipelineSeveralTargetsTests',
    // The release a build records, the builds a held release keeps, and the routes of releases:
    // "latest" per target and output, the route itself, and two releases compared.
    'PipelineReleaseTests', 'PipelineRetentionReleaseTests', 'PipelineLatestPerTargetTests', 'PipelineLatestRouteTests',
    'PipelineReleaseCompareTests', 'PipelineReleaseFiguresTests',
    // The scans a repository names, and how far the survey of a release is from them.
    'PipelineScanTests', 'PipelineReleaseScanTests', 'PipelineScanMigrationTests',
    // The writers of a publication: the slot's model and document, a protected cave's document,
    // the survey version a publication makes, the cave record's figures, a model the reader could
    // not read, and the routes of slots and of what a slot's entity was published from.
    'PipelineSlotModelTests', 'PipelineAdoptionTests', 'ProtectedCaveSlotDocumentTests',
    'PipelineSlotDocumentTests', 'PipelinePublishedVersionTests', 'PipelineCaveRecordTests',
    'PipelineModelUnreadableTests', 'PipelineSlotProvenanceTests',
    // Who may publish a link's builds and keep publishing them automatically, over every cave the
    // link covers, and what a change of its source or settings does to the automatic publishing.
    'PipelinePublishRightsTests', 'PipelineAutoPublishDefinitionChangeTests',
    // A link whose targets are bound to several caves: binding and unbinding, the caves its builds,
    // releases and publications are held to, and a bound cave in the bin.
    'PipelineSeveralCavesTests',
    // Publishing a release: the request, the job's stages and its apply, what changed meanwhile,
    // the same release twice, and rolling back.
    'PipelinePublishTests', 'PipelinePublishReplanTests', 'PipelinePublishIdempotenceTests', 'PipelineRollbackTests',
    // What a pipeline file adds to a build: what its checks read, the stages its releases are moved to, the steps after the
    // compile, and commands — who may allow them, and the runner that takes them.
    'PipelineCheckReadersTests', 'PipelineStageTests', 'PipelineExtraStepTests', 'PipelineCommandTests', 'ShellRunnerTests',
    // Publishing automatically: the mode, each release's follow-up and its pauses, and the notices —
    // to those who may publish, to a watched cave's watchers, of a model that could not be read.
    'PipelineAutoPublishTests', 'PipelineReleaseFollowUpTests', 'PipelineReleaseNoticeTests', 'MapUpdatedNoticeTests',
    'PipelineModelUnreadableNoticeTests',
    // The whole way from a build to a cave, every real writer in its place.
    'PipelineEndToEndPublishTests',
    // A survey joined to a repository: what is asked, checked, tried, written as a change, and who may.
    'PipelineJoinTests', 'PipelineJoinRightsTests', 'PipelineJoinCheckerTests', 'PipelineJoinTrialTests',
    'PipelineJoinChangeSetTests', 'PipelineJoinWorkTests', 'PipelineJoinScanTests', 'PipelineJoinTherionTests',
    'PipelineJoinMigrationTests',
    // Leads drawn in the survey, and what the engine measures of itself.
    'PipelineDrawnLeadsTests', 'PipelineTelemetryTests',
    // A release's plan written into the cave's map sheet, and its KML into the cave's layer.
    'PipelineSlotSheetTests', 'PipelineSlotLayerTests', 'ProtectedCaveLayerTests',
    'PublishedLayerCavesMigrationTests',
    // A published plan or sheet that may draw a protected neighbour.
    'ProtectedCaveDrawingTests', 'PublishedDrawingCavesMigrationTests',
    // A build's and a publication's events: who is told, the addresses administrators keep, and
    // the link's choice of them in its settings and in its repository's file.
    'PipelineEventWriterTests', 'PipelineLinkWiringTests', 'PipelineWebhookAdminTests',
    // Their delivery: routed, judged again, signed, sent once, retried, paused; the address check on
    // the connection; and nothing sent about a protected cave.
    'PipelineWebhookDeliveryTests', 'PipelineWebhookAddressTests', 'PipelineWebhookProtectionTests',
    // Public shares of published files: the gate every public read passes, the anonymous page and
    // file routes, making, changing and withdrawing a share, and the full administrators' part.
    'PipelineShareGateTests', 'PipelinePublicShareRouteTests', 'PipelineShareTests', 'PipelineShareAdminTests',
    // What a full administrator looked at: a later publication or a change of words marks an open share.
    'PipelineShareLookTests',
    // A share of a protected cave's files, a share that keeps one version, and everything of a share in one zip.
    'PipelineShareProtectedCaveTests', 'PipelineShareFixedVersionTests', 'PipelineShareArchiveTests',
    // Two people acting on one share at once, and a share of a repository on the installation's own git server.
    'PipelineShareRaceTests', 'PipelineShareHostedRepositoryTests',
    // An older version stays out once a person changed the document it wrote, whatever is published next.
    'PipelineShareLaterPublicationTests',
    // A repository's survey data: the update that holds the outbox, the addresses, the shares and it, its export read once allowed, the
    // names and sessions it gives bound to the roster and to trips, and its model's entrance and
    // continuation stations bound to the cave's entrances and leads, with no position leaving.
    'PipelineDataOutMigrationTests', 'PipelineDataPublishTests', 'PipelineDataReadTests',
    'PipelinePeopleBindingTests', 'PipelineSessionBindingTests', 'PipelineDataRightsTests',
    'PipelineStationEvidenceTests', 'PipelineEntranceBindingTests', 'PipelineLeadBindingTests',
    'PipelineLeadProtectionTests', 'PipelineDataNoCoordinateTests',
    // The three together through the whole server: read, bound, told and shared, and none of it
    // leaving once the cave is protected.
    'PipelineDataOutEndToEndTests',
    'GitRemoteTrustTests', 'PipelineHostedSourceNotEnabledTests', 'PipelineGitServerMigrationTests',
    // Build workers: the tables, the settings, who may keep which worker and what each may be
    // sent, the messages against their schemas and the recorded conversations, those played against
    // the routes, and the one rule for the path of an output.
    'PipelineWorkersMigrationTests', 'PipelineWorkerOptionsTests', 'PipelineWorkerAdminTests', 'PipelineWorkerTrustTests',
    'PipelineWorkerApiTests', 'WorkerProtocolSchemaTests', 'StepFolderOutputPathTests',
    // Which runner a step goes to, and that nothing of a build moves while no worker may have one.
    'StepRouterTests', 'StepRouterWorkerTests', 'RemoteWorkerEngineTests', 'PipelineWorkerWaitTests', 'PipelineWorkersOffParityTests',
    // The worker's program against the application: every case of the step queue run by it, and the
    // program itself as a process calling over a socket.
    'RemoteWorkerConformanceTests', 'RemoteWorkerObjectResultConformanceTests', 'PipelineWorkerProcessTests',
  ],
  // The installation's own git server: its settings, the client against a running one, the
  // accounts and tokens made through it and kept in step with the rows, a person's standing
  // reaching their git account, and the routes answering while it is switched off.
  gitServer: [
    // The overlay's own image: what it closes, what an ordinary account can reach on it, its quota.
    'GitServerHardeningTests', 'GitServerOrdinaryAccountTests', 'GitServerQuotaTests',
    'GitServerContainerTests', 'GitServerOptionsTests', 'PipelineGitServerMigrationTests',
    'GitAccessNotEnabledTests', 'GitAccountEndpointsTests', 'GitTokenEndpointsTests',
    'GitTokenReconcileTests', 'AccountStandingGitTests', 'ForgejoGitServerAccountTests',
    'OptionsDocumentationTests', 'EnumBindingTests',
    // A hosted link's source while the server is off, and what git is allowed to reach.
    'PipelineHostedSourceNotEnabledTests', 'GitRemoteTrustTests',
    // Hosted repositories and who may read, write and push them.
    'HostedLinkTests', 'HostedRepositoryCavesTests', 'GitServerAccessSyncTests', 'GitServerInventoryTests',
    // A database older than the git server's data: the number both keep, and the hold.
    'HostedRepositoryGenerationTests',
    'GitServerBootstrapTests', 'GitServerStalenessTests', 'GitServerAdminEndpointsTests', 'PipelineLinkRightsParityTests',
    'HostedFetchClassificationTests', 'ForgejoGitServerRepositoryTests', 'GitServerContractTests', 'GitServerAccessEndToEndTests',
    // A hosted link's builds held to the repository's caves, the run's repairs, the live-token rule,
    // a refused service sign-in, a leftover account, and the surface the server's client shows.
    'HostedLinkFloorTests', 'HostedRepositoryRepairTests', 'GitTokenLiveRuleTests', 'GitServerSignInRefusedTests',
    'GitAccountLeftoverTests', 'GitServerSurfaceTests',
  ],
  // The survey compiler, for a device's upload and a build's compile alike: what confines a compile
  // (Landlock through setpriv or the launcher, bubblewrap), the launcher, the turns at it, the time
  // its outputs are stamped with, the size a run may reach, the repository's therion.ini, the
  // settling after it, and the compile service with path mode.
  compiler: [
    'CompileConfinementTests', 'CompileEpochTests', 'CompileLauncherTests', 'CompileTurnsTests', 'LayoutTexInputTests',
    'LocalSurveyCompilerProgressTests', 'LocalSurveyCompilerSettlingTests', 'RunSizeWatchTests', 'TherionIniTests', 'TherionCompileTwiceTests',
    'UntrustedFilesDeleteTests',
    'SandboxedTherionRunnerTests', 'SurveyUploadTherionTests', 'TherionCompileStepRunnerTests',
    'TherionServiceTests', 'TherionServicePathModeTests', 'TherionServiceSecretTests', 'ServiceSurveyCompilerTests',
    'ServiceSurveyCompilerPathModeTests', 'PipelineSharedSweepTests', 'OptionsDocumentationTests',
    // Which of them an installation or a build worker is given for its settings.
    'SurveyCompilerRegistrationTests',
  ],
  // The build worker's program, which the compile service's own becomes when it is asked to: its
  // command line, its half of the protocol, the loop that runs a task, the directory it works in,
  // what it announces held against what the application plans, and the program at work for one.
  buildWorker: [
    'WorkerCommandTests', 'WorkerClientTests', 'WorkerLoopTests', 'WorkerStepLogTests', 'WorkerTaskFolderTests',
    'WorkerAnnouncerTests', 'WorkerOptionsDocumentationTests', 'WorkerProtocolSchemaTests',
    'RemoteWorkerConformanceTests', 'RemoteWorkerObjectResultConformanceTests', 'PipelineWorkerProcessTests',
    'SurveyCompilerRegistrationTests',
  ],
  // Room in storage: the totals and caps, the checks that refuse an upload or a processing step
  // that does not fit, and the upload quotas those checks are measured beside.
  storage: [
    'StorageRoomTests', 'StorageAlertTests', 'StorageReportTests', 'SurveyUploadPointCloudTests',
    'SurveyUploadPointCloudWorkerTests', 'UploadLimitsAndResumeTests', 'SyncStagedUploadTests', 'OptionsDocumentationTests',
    // A scan's step that fits by itself and not beside another scan's.
    'ScansAtOnceTests',
  ],
  // The administrators' test-data generator: its switch, its runs and their removal, and the
  // guards that hold it to the schema and to the job and option registries it joins.
  testData: [
    'TestDataGeneratorTests', 'TestDataExistingContentTests', 'OptionsDocumentationTests', 'JobFailureRecordingTests', 'EnumBindingTests',
    'TestDataPeopleTests', 'TestDataUndergroundTests', 'TestDataActivityTests', 'TestDataDocumentsTests', 'TestDataGeodataTests', 'TestDataLanguageAndTerrainTests', 'TestDataHotspotsTests',
    // A removal asks the scans among its rows to stop first.
    'ScanLaneTests',
  ],
  // Processing profiles: the named parameter sets a scan step runs with, who sees and changes
  // them, and the parameter schema they are checked against.
  scanProfiles: [
    'ProcessingProfileTests', 'ProcessingProfileTransferTests', 'ProcessingProfileUseTests', 'HdmappingTomlTests',
    'ScanStepSchemaTests', 'AccessApiTests', 'EnumBindingTests',
  ],
  // The external cave register this installation reads from and imports out of.
  catalogue: ['SpeologieCatalogueTests', 'FileImportReviewHoldTests'],
  // The elevation surface: the chain that builds it, the phases it runs, and the settings and
  // registration that decide whether it runs at all.
  terrain: [
    'CaveOverburdenTests', 'FeaturePassagesTests', 'MapPassageDepthTests', 'CaveSystemFiguresTests', 'CaveDepthProfileTests', 'EntranceAltitudeTests', 'DemSamplerTests', 'GdalScratchDirectoryTests', 'GdalSidecarsOffTests',
    'JobQueueLaneTests',
    'TerrainAccuracyTests', 'TerrainActivationTests', 'TerrainBakePhaseTests', 'TerrainBuildApiTests',
    'TerrainBuildCancelRetryTests', 'TerrainInPlaceSourceTests',
    'TerrainBuildExtendTests', 'TerrainBuildHeightTests', 'TerrainContourTests', 'TerrainBuildPipelineTests', 'TerrainCellFetchTests',
    'TerrainDerivativeApiTests', 'TerrainDerivativeRegistryTests', 'TerrainDerivativeTests',
    'TerrainMapConfigTests', 'SyncTerrainTests', 'TerrainOptionsTests', 'TerrainPipelineRegistrationTests',
    'TerrainPreparePhaseTests', 'AreaTerrainStatisticsTests', 'TerrainProbeTests', 'TerrainProfileTests', 'TerrainPublishPhaseTests',
    'TerrainRasterIndexTests', 'TerrainRasterPreparationTests', 'TerrainRasterTokenServiceTests', 'TerrainSourceTests',
    'TerrainTileUploadTests', 'TerrainUploadSweepTests', 'TerrainValidatePhaseTests',
    // The landform picture, computed through WhiteboxTools.
    'TerrainLandformsTests', 'TerrainLandformApiTests',
  ],
  // Terrain analysis run by WhiteboxTools — started in a sandbox by the application itself or by
  // the analysis service in a container of its own — and the settings that choose which.
  analysis: [
    'LocalWhiteboxToolsTests', 'WhiteboxServiceTests', 'OptionsDocumentationTests',
    // The landform picture, which is computed through it.
    'TerrainLandformsTests', 'TerrainLandformApiTests',
  ],
  // A flyby of the 3D scene handed over as a render bundle for Blender: the route, the writer
  // of the bundle, and the check that its camera is the camera the browser flew.
  flybys: [
    'FlybyBlenderBundleApiTests', 'FlybyBlenderBundleTests', 'FlybyBundleParityTests',
    // What a bundle points out — markers, names, photographs — and how its caves appear part by part.
    'FlybyBundlePointedTests',
    // The lamp on a bundle's camera where its sun does not reach, and lines no light changes.
    'FlybyBundleLampTests',
    // A bundle's caves appearing by survey date, on one clock of years, with the year counted.
    'FlybyBundleRevealDateTests',
    // A bundle rendered on the server by a render node: the node's routes, tokens, leases and films,
    // the space, time and jobs a node is held to, and the lane only the nodes claim.
    'RenderNodeApiTests', 'RenderNodeLimitsTests', 'JobQueueLaneTests',
  ],
  // Cave-potential models: kept recipes of evidence layers, their scoring and their weights.
  cavePotential: ['CavePotentialModelTests', 'CavePotentialEvidenceTests', 'CavePotentialResultTests'],
  // Water-flow runs over one area and the catchments walked over them.
  terrainFlow: ['TerrainFlowAnalysisTests', 'TerrainFlowResultTests', 'TerrainCatchmentTests'],
  // Searches of the elevation for sinkholes and possible entrances, and the review of what they find.
  terrainSearches: ['TerrainSearchTests', 'GroundFillingTests'],
};

// Path prefix (repo-relative, forward slashes) -> a group's name, several groups' names in a list, or
// an inline class list. Name the groups where the area is theirs: the browser map reads the names, and
// to it a change under an inline list is a change to everything.
// Longest matching prefix wins. A path under server/ that matches nothing here and
// nothing in `full` selects the full suite.
export const areas = {
  // Api feature slices
  'server/src/SilexGis.Api/Features/About/': 'about',
  'server/src/SilexGis.Api/Features/AccessHistory/': 'history',
  'server/src/SilexGis.Api/Features/Admin/': 'admin',
  'server/src/SilexGis.Api/Features/Attachments/': 'files',
  'server/src/SilexGis.Api/Features/ActivityLog/': 'audit',
  'server/src/SilexGis.Api/Features/Audit/': 'audit',
  'server/src/SilexGis.Api/Features/AnnotatedTexts/': 'resLinks',
  'server/src/SilexGis.Api/Features/Cabinets/': 'cabinets',
  'server/src/SilexGis.Api/Features/Calendar/': 'calendar',
  'server/src/SilexGis.Api/Features/Catalogue/': 'catalogue',
  'server/src/SilexGis.Api/Features/Cavers/': 'cavers',
  'server/src/SilexGis.Api/Features/Caves/': 'caves',
  'server/src/SilexGis.Api/Features/CavingGroups/': 'cavingGroups',
  'server/src/SilexGis.Api/Features/Checklists/': 'checklists',
  'server/src/SilexGis.Api/Features/Crs/': 'crs',
  'server/src/SilexGis.Api/Features/Dashboard/': 'dashboard',
  'server/src/SilexGis.Api/Features/Documents/': 'documents',
  'server/src/SilexGis.Api/Features/Events/': 'events',
  'server/src/SilexGis.Api/Features/Expeditions/': 'expeditions',
  'server/src/SilexGis.Api/Features/Export/': 'exports',
  'server/src/SilexGis.Api/Features/FeatureSets/': 'featureSets',
  'server/src/SilexGis.Api/Features/FeatureShares/': 'featureShares',
  'server/src/SilexGis.Api/Features/Features/': 'geoFeatures',
  'server/src/SilexGis.Api/Features/Files/': 'files',
  'server/src/SilexGis.Api/Features/Flybys/': 'flybys',
  'server/src/SilexGis.Api/Features/RenderNodes/': 'flybys',
  'server/src/SilexGis.Api/Features/Filters/': 'filters',
  'server/src/SilexGis.Api/Features/Geofiles/': 'geofiles',
  'server/src/SilexGis.Api/Features/GeoreferencedMaps/': 'georeferencedMaps',
  'server/src/SilexGis.Api/Features/GitAccess/': 'gitServer',
  'server/src/SilexGis.Api/Features/Graph/': 'graph',
  'server/src/SilexGis.Api/Features/History/': 'history',
  'server/src/SilexGis.Api/Features/Import/': 'imports',
  'server/src/SilexGis.Api/Features/Jobs/': 'jobs',
  // The status of the karstnet worker's checks, and the worker's side of the surveys' reading.
  'server/src/SilexGis.Api/Features/Karstnet/': ['KarstAnalysisTests', 'KarstReferenceCheckTests'],
  'server/src/SilexGis.Api/Features/Map/': 'map',
  'server/src/SilexGis.Api/Features/MapLayers/': [],
  'server/src/SilexGis.Api/Features/MapViews/': 'mapViews',
  'server/src/SilexGis.Api/Features/Basemap/': 'basemap',
  'server/src/SilexGis.Api/Features/SavedFilters/': 'filters',
  'server/src/SilexGis.Api/Features/CavePotential/': 'cavePotential',
  'server/src/SilexGis.Api/Features/TerrainFlow/': 'terrainFlow',
  'server/src/SilexGis.Api/Features/TerrainSearches/': 'terrainSearches',
  'server/src/SilexGis.Api/Features/Me/': 'me',
  'server/src/SilexGis.Api/Features/Notifications/': 'notifications',
  'server/src/SilexGis.Api/Features/Watches/': 'notifications',
  'server/src/SilexGis.Api/Features/Permissions/': 'access',
  'server/src/SilexGis.Api/Features/Photos/': 'photos',
  'server/src/SilexGis.Api/Features/ResLinks/': 'resLinks',
  'server/src/SilexGis.Api/Features/QrLanding/': 'qr',
  'server/src/SilexGis.Api/Features/Review/': 'sync',
  'server/src/SilexGis.Api/Features/Sync/': 'sync',
  'server/src/SilexGis.Api/Features/SurveyUploads/': 'surveyUploads',
  'server/src/SilexGis.Api/Features/Pipelines/': 'pipelines',
  'server/src/SilexGis.Api/Features/PipelineJoins/': 'pipelines',
  'server/src/SilexGis.Api/Features/PipelineWorkers/': 'pipelines',
  'server/src/SilexGis.Api/Features/Storage/': 'storage',
  'server/src/SilexGis.Api/Features/ScanProfiles/': 'scanProfiles',
  'server/src/SilexGis.Api/Features/Search/': 'search',
  'server/src/SilexGis.Api/Features/PhotoLibraries/': 'photoLibraries',
  'server/src/SilexGis.Api/Features/Statistics/': 'statistics',
  'server/src/SilexGis.Api/Features/Tags/': 'tags',
  'server/src/SilexGis.Api/Features/Taxonomies/': 'taxonomies',
  'server/src/SilexGis.Api/Features/TestData/': 'testData',
  'server/src/SilexGis.Api/Features/Diagnostics/': 'diagnostics',
  'server/src/SilexGis.Api/Features/TripLogs/': 'trips',
  'server/src/SilexGis.Api/Features/TripTracking/': 'trips',
  'server/src/SilexGis.Api/Features/Uploads/': 'uploads',
  'server/src/SilexGis.Api/Features/Users/': 'users',
  'server/src/SilexGis.Api/Features/WorkAreas/': 'workAreas',
  'server/src/SilexGis.Api/Features/Terrain/': 'terrain',
  // Domain areas
  'server/src/SilexGis.Domain/Activity/': 'audit',
  'server/src/SilexGis.Domain/Auth/': 'users',
  'server/src/SilexGis.Domain/Calendar/': 'calendar',
  'server/src/SilexGis.Domain/Catalogue/': 'catalogue',
  'server/src/SilexGis.Domain/Documents/': 'documents',
  'server/src/SilexGis.Domain/GitAccess/': 'gitServer',
  'server/src/SilexGis.Domain/Pipelines/': ['pipelines', 'buildWorker'],
  // The one canonical JSON form: a build step's reuse key and a point-cloud recipe's parameter hash.
  'server/src/SilexGis.Domain/Json/': [...groups.pipelines, ...groups.surveys],
  // The entry-count pre-check every reader of an uploaded archive runs before opening it:
  // filed-document expansion, upload sniffing, geodata imports and survey device archives.
  'server/src/SilexGis.Domain/Documents/ZipEntryCount.cs': [
    ...groups.documents, ...groups.files, ...groups.geofiles, ...groups.imports, ...groups.jobs, ...groups.surveys,
  ],
  'server/src/SilexGis.Domain/Events/': 'events',
  'server/src/SilexGis.Domain/Expeditions/': 'expeditions',
  'server/src/SilexGis.Domain/Features/': 'geoFeatures',
  'server/src/SilexGis.Domain/Filters/': 'filters',
  'server/src/SilexGis.Domain/Potential/': 'cavePotential',
  'server/src/SilexGis.Domain/GroundSearch/': 'terrainSearches',
  'server/src/SilexGis.Domain/Import/': 'imports',
  'server/src/SilexGis.Domain/Map/': 'map',
  'server/src/SilexGis.Domain/Messaging/': 'messaging',
  'server/src/SilexGis.Domain/Notifications/': 'notifications',
  'server/src/SilexGis.Domain/Export/': 'exports',
  'server/src/SilexGis.Domain/PhotoLibraries/': 'photoLibraries',
  'server/src/SilexGis.Domain/Profiles/': 'cavers',
  'server/src/SilexGis.Domain/ResLinks/': 'resLinks',
  'server/src/SilexGis.Domain/Settings/': 'settings',
  'server/src/SilexGis.Domain/Surveys/': 'surveys',
  // Point clouds: the header reader, the step model and the facts — the survey upload's run reads them.
  'server/src/SilexGis.Domain/Scans/': 'surveys',
  'server/src/SilexGis.Domain/Storage/': 'storage',
  'server/src/SilexGis.Domain/TestData/': 'testData',
  'server/src/SilexGis.Domain/Terrain/': 'terrain',
  'server/src/SilexGis.Domain/Terrain/TerrainFlow': 'terrainFlow',
  'server/src/SilexGis.Domain/Terrain/CellOutline.cs': 'terrainFlow',
  'server/src/SilexGis.Domain/Statistics/': 'statistics',
  'server/src/SilexGis.Domain/Trips/': 'trips',
  // Infrastructure areas
  'server/src/SilexGis.Infrastructure/Catalogue/': 'catalogue',
  'server/src/SilexGis.Infrastructure/Documents/': 'documents',
  'server/src/SilexGis.Infrastructure/GitServer/': 'gitServer',
  'server/src/SilexGis.Infrastructure/Pipelines/': ['pipelines', 'buildWorker'],
  // The pipeline file's reader and validator and the template check: a library of their own, which
  // the infrastructure layer and the command-line checker both reference.
  'server/src/SilexGis.Pipelines.Files/': 'pipelines',
  // The command-line pipeline checker built from that library.
  'server/src/SilexGis.PipelineLint/': 'pipelines',
  // The package entry ceiling the upload sniffer shares with the document readers.
  'server/src/SilexGis.Infrastructure/Documents/Extraction/ExtractionStreams.cs': [...groups.documents, ...groups.files],
  'server/src/SilexGis.Infrastructure/Email/': 'notifications',
  'server/src/SilexGis.Infrastructure/Features/': 'geoFeatures',
  'server/src/SilexGis.Infrastructure/Features/CenterlineSql.cs': 'centerlines',
  'server/src/SilexGis.Infrastructure/Files/': 'files',
  // Reading what an untrusted compile left without following links or blocking on a FIFO: a
  // build's step folders and the survey compilers' logs.
  'server/src/SilexGis.Infrastructure/Files/UntrustedFiles.cs': [...groups.pipelines, ...groups.surveys, ...groups.compiler],
  'server/src/SilexGis.Infrastructure/Files/HandleTree.cs': [...groups.pipelines, ...groups.surveys, ...groups.compiler],
  'server/src/SilexGis.Infrastructure/Filters/': 'filters',
  'server/src/SilexGis.Infrastructure/Basemap/': 'basemap',
  'server/src/SilexGis.Infrastructure/Geodata/': 'geofiles',
  'server/src/SilexGis.Infrastructure/Geodata/GdalSidecarsOff.cs': 'terrain',
  'server/src/SilexGis.Infrastructure/Geodata/ProjCrsRegistry.cs': 'crs',
  'server/src/SilexGis.Infrastructure/Geodata/StatedCrsDefinitions.cs': 'crs',
  'server/src/SilexGis.Infrastructure/Geodata/WindowMembershipSql.cs': 'windowMembership',
  'server/src/SilexGis.Infrastructure/Geodata/FeatureAudienceSql.cs': 'windowMembership',
  'server/src/SilexGis.Infrastructure/Geodata/CavePotentialEvidenceSql.cs': ['cavePotential', 'terrainSearches'],
  'server/src/SilexGis.Infrastructure/Import/': 'imports',
  'server/src/SilexGis.Infrastructure/Import/ProximitySql.cs': 'proximity',
  'server/src/SilexGis.Infrastructure/Jobs/': 'jobs',
  // The account export carries the git account and its tokens' names.
  'server/src/SilexGis.Infrastructure/Jobs/AccountDataExportHandler.cs': [...groups.jobs, 'GitAccountEndpointsTests'],
  'server/src/SilexGis.Infrastructure/Jobs/CavePotentialRunHandler.cs': 'cavePotential',
  'server/src/SilexGis.Infrastructure/Jobs/TerrainFlowRunHandler.cs': 'terrainFlow',
  'server/src/SilexGis.Infrastructure/Jobs/TerrainSearchHandler.cs': 'terrainSearches',
  'server/src/SilexGis.Infrastructure/TerrainSearches/': 'terrainSearches',
  // The two jobs that belong to terrain: running a build, and sweeping the rasters no build names.
  'server/src/SilexGis.Infrastructure/Jobs/TerrainBuildHandler.cs': 'terrain',
  'server/src/SilexGis.Infrastructure/Jobs/TerrainUploadSweepHandler.cs': 'terrain',
  // The run that reads a survey upload from a device, and the sweep that closes stalled ones.
  'server/src/SilexGis.Infrastructure/Jobs/SurveyUploadPipelineHandler.cs': 'surveyUploads',
  'server/src/SilexGis.Infrastructure/Jobs/SurveyUploadSweepHandler.cs': 'surveyUploads',
  'server/src/SilexGis.Infrastructure/Messaging/': 'messaging',
  'server/src/SilexGis.Infrastructure/Metadata/': 'metadata',
  'server/src/SilexGis.Infrastructure/Notifications/': 'notifications',
  'server/src/SilexGis.Infrastructure/Flybys/': 'flybys',
  'server/src/SilexGis.Infrastructure/Rendering/': 'flybys',
  'server/src/SilexGis.Infrastructure/Grottocenter/': 'exports',
  'server/src/SilexGis.Infrastructure/PhotoLibraries/': 'photoLibraries',
  // The body time limit and lost-body rule every outbound client reads its answers through.
  'server/src/SilexGis.Infrastructure/Outbound/': [...groups.basemap, ...groups.photoLibraries, ...groups.catalogue, ...groups.terrain],
  // Where phones' map pins are written and read, as place-pin links.
  'server/src/SilexGis.Infrastructure/RasterMaps/': 'sync',
  // Where phones' places at survey stations are written and read, as place-at-station links.
  'server/src/SilexGis.Infrastructure/PlaceStations/': [...groups.sync, ...groups.resLinks],
  'server/src/SilexGis.Infrastructure/Settings/': 'settings',
  'server/src/SilexGis.Infrastructure/Sms/': 'sms',
  // The internal-address rule applied to a request to an address an administrator typed: the SMS
  // gateway's and the outside addresses told of a repository's builds.
  'server/src/SilexGis.Infrastructure/Net/': [...groups.messaging, ...groups.sms, ...groups.pipelines],
  'server/src/SilexGis.Infrastructure/Karstnet/': ['KarstAnalysisTests', 'KarstReferenceCheckTests', 'JobQueueLaneTests', 'SurveyGraphTests'],
  'server/src/SilexGis.Infrastructure/Surveys/': 'surveys',
  // A survey version made from a compiled project, and the notices of its end: shared by a device's
  // upload and a repository build's import step.
  'server/src/SilexGis.Infrastructure/Surveys/SurveyUploadImport.cs': [...groups.surveyUploads, ...groups.pipelines],
  'server/src/SilexGis.Infrastructure/Surveys/SurveyUploadNotices.cs': [...groups.surveyUploads, ...groups.pipelines],
  // The compiler in its sandbox, which a build's compile step runs as well as a device's upload.
  'server/src/SilexGis.Infrastructure/Surveys/SandboxedTherionRunner.cs': [...groups.surveys, ...groups.pipelines, ...groups.compiler],
  // The rest of the compiler — its confinement, launcher, turns, run size and service client — is
  // shared by the same two in the same way.
  'server/src/SilexGis.Infrastructure/Surveys/CompileConfinement.cs': [...groups.compiler, ...groups.pipelines, ...groups.surveyUploads],
  'server/src/SilexGis.Infrastructure/Surveys/CompileEpoch.cs': [...groups.compiler, ...groups.pipelines, ...groups.surveyUploads],
  'server/src/SilexGis.Infrastructure/Surveys/CompileLauncher.cs': [...groups.compiler, ...groups.pipelines, ...groups.surveyUploads],
  'server/src/SilexGis.Infrastructure/Surveys/CompileTurns.cs': [...groups.compiler, ...groups.pipelines, ...groups.surveyUploads],
  'server/src/SilexGis.Infrastructure/Surveys/LauncherEnding.cs': [...groups.compiler, ...groups.pipelines, ...groups.surveyUploads],
  'server/src/SilexGis.Infrastructure/Surveys/LocalSurveyCompiler.cs': [...groups.compiler, ...groups.pipelines, ...groups.surveyUploads],
  'server/src/SilexGis.Infrastructure/Surveys/ProcessSignals.cs': [...groups.compiler, ...groups.pipelines, ...groups.surveyUploads],
  'server/src/SilexGis.Infrastructure/Surveys/RunSizeWatch.cs': [...groups.compiler, ...groups.pipelines, ...groups.surveyUploads],
  'server/src/SilexGis.Infrastructure/Surveys/ServiceSurveyCompiler.cs': [...groups.compiler, ...groups.pipelines, ...groups.surveyUploads],
  'server/src/SilexGis.Infrastructure/Surveys/SurveyCompiler.cs': [...groups.compiler, ...groups.pipelines, ...groups.surveyUploads],
  'server/src/SilexGis.Infrastructure/Surveys/SurveyCompilerRegistration.cs': [...groups.compiler, ...groups.pipelines, ...groups.surveyUploads, ...groups.buildWorker],
  'server/src/SilexGis.Infrastructure/Surveys/SurveyCompilerOptions.cs': [...groups.compiler, ...groups.pipelines, ...groups.surveyUploads],
  'server/src/SilexGis.Infrastructure/Surveys/TherionIni.cs': [...groups.compiler, ...groups.pipelines, ...groups.surveyUploads],
  'server/src/SilexGis.Infrastructure/Scans/': 'surveyUploads',
  'server/src/SilexGis.Infrastructure/Storage/': 'storage',
  // The survey compiler service, which runs beside the application in a container of its own.
  'server/src/SilexGis.TherionService/': [...groups.surveyUploads, ...groups.compiler, ...groups.buildWorker],
  'server/src/SilexGis.TherionService/Worker/': 'buildWorker',
  // The compile launcher's C source, which the launcher's tests build and run.
  'server/native/': 'compiler',
  'server/src/SilexGis.Infrastructure/TestData/': 'testData',
  'server/src/SilexGis.Infrastructure/Terrain/': 'terrain',
  'server/src/SilexGis.Infrastructure/Terrain/TerrainFlow': 'terrainFlow',
  'server/src/SilexGis.Infrastructure/Terrain/TerrainAreaElevation.cs': 'terrainFlow',
  // WhiteboxTools, and the analysis service that runs it in a container of its own.
  'server/src/SilexGis.Infrastructure/Activity/': 'audit',
  'server/src/SilexGis.Infrastructure/Analysis/': 'analysis',
  'server/src/SilexGis.Infrastructure/Analysis/AnalysisResultSql.cs': ['ClosestApproachTests'],
  'server/src/SilexGis.Infrastructure/Analysis/WhiteboxRetry.cs': 'terrainFlow',
  'server/src/SilexGis.Infrastructure/Analysis/CavePotentialEvidenceBuilder.cs': ['cavePotential', 'terrainSearches'],
  'server/src/SilexGis.Infrastructure/Analysis/CavePotentialRasterWriter.cs': 'cavePotential',
  'server/src/SilexGis.Infrastructure/Analysis/CavePotentialResultAccess.cs': 'cavePotential',
  'server/src/SilexGis.WhiteboxService/': 'analysis',
  'server/src/SilexGis.Infrastructure/Statistics/': 'statistics',
  'server/src/SilexGis.Infrastructure/Trips/': 'trips',
};

// Paths whose blast radius is the whole API: shared kernel, host wiring, persistence,
// identity, migrations, the test fixture itself, and build plumbing. Any touch here
// selects the full suite, whatever else the diff contains.
export const full = [
  'server/src/SilexGis.Api/Auth/',
  'server/src/SilexGis.Api/Common/',
  'server/src/SilexGis.Api/Program.cs',
  'server/src/SilexGis.Api/appsettings',
  'server/src/SilexGis.Domain/Access/',
  'server/src/SilexGis.Domain/Entities/',
  'server/src/SilexGis.Domain/Geo/',
  'server/src/SilexGis.Domain/Permissions/',
  'server/src/SilexGis.Infrastructure/DependencyInjection.cs',
  'server/src/SilexGis.Infrastructure/Identity/',
  'server/src/SilexGis.Infrastructure/Migrations/',
  'server/src/SilexGis.Infrastructure/Permissions/',
  'server/src/SilexGis.Infrastructure/Persistence/',
  'server/tests/SilexGis.Api.Tests/Fixtures/',
  'server/tests/SilexGis.Api.Tests/Support/',
  'server/Directory.Build.props',
  'server/SilexGis.slnx',
];

// Guards that look at the whole of something rather than at one slice's part of it — the endpoint
// table, the settings and the documents that name them, a vocabulary, the test sources themselves.
// The change that breaks such a rule is never made in the area the guard is filed under, so a
// targeted run that went by area alone was green over changes that turned the whole run red. Every
// selection that runs anything therefore runs all of them.
//
// Only cheap ones belong here: they are paid by every targeted run. Beside their groups, not
// instead of them.
export const guards = [
  // The endpoint table: who reaches it with no account or with an access key, what it validates,
  // how it refuses a value outside a closed list, and what the activity log calls it.
  'AccessKeySurfaceTests', 'ActivityClassificationTests', 'AnonymousSurfaceTests',
  'EnumBindingTests', 'RequestValidationCoverageTests',
  // What has to be written down where somebody else reads it.
  'ContractManifestTests', 'OptionsDocumentationTests', 'PublishedReadRefusalDocumentationTests',
  'WorkerOptionsDocumentationTests',
  // A kind added to a vocabulary without the two halves that make it usable.
  'NotificationTargetKindCoverageTests',
  // How the test classes are written.
  'TestClassDisposalTests',
];

// The access walk and location protection are asserted suite-wide, not slice-wide: a change
// to the rules they implement must answer to every class that asserts a denial or an
// obfuscated position, whichever feature that class nominally belongs to. The two lists are
// DERIVED from the test sources by the patterns recorded below, and the test suite
// re-derives them on every run so they cannot rot as classes are added.
export const crossCutting = {
  triggers: [
    'server/src/SilexGis.Domain/Access/',
    'server/src/SilexGis.Domain/Geo/',
    'server/src/SilexGis.Domain/Permissions/',
    'server/src/SilexGis.Api/Features/Permissions/',
    'server/src/SilexGis.Infrastructure/Permissions/',
  ],
  derivation: {
    // A class is permission-cross-cutting when it asserts a 403 anywhere.
    permission: { source: 'Forbidden|Status403', flags: '' },
    // A class is location-cross-cutting when it asserts obfuscation or protected positions.
    location: { source: 'obfuscat|LocationProtect|protectedLocation|locationClass', flags: 'i' },
  },
  permissionClasses: [
    'AccessApiTests', 'AccessHistoryTests', 'AccessKeyTests', 'AccessModelTests',
    'AclAndCavingGroupTests', 'ActivityCaptureTests', 'ActivityLogSettingsTests',
    'ActivityLogViewerTests', 'AdminMessagingTests', 'AdminSettingsRepositoryBuildLimitsTests',
    'AdminSettingsVersionTests', 'AlbumAndPublicGalleryTests', 'AnnotatedTextApiTests',
    'AreaTerrainStatisticsTests', 'AuthFlowTests', 'BasemapDownloadTests', 'BulkImportTests',
    'CabinetApiTests', 'CaveDenyActionTests', 'CaveDenyDocumentReachTests',
    'CaveDenyRouteTests', 'CaveDomainTests', 'CaveExternalIdTests', 'CaveOverburdenTests',
    'CavePotentialModelTests', 'CavePotentialResultTests', 'CaveQrPublicationTests',
    'CaveWatchTests', 'CaverRosterTests', 'CavingGroupAnnouncementTests',
    'CavingGroupMembershipTests', 'CenterlineTests', 'ChecklistAuthoringTests',
    'DocumentAccessApiTests', 'DocumentCommentApiTests', 'DocumentDeletionTests',
    'DocumentLanguageTests', 'DocumentMetadataTests', 'EntranceAltitudeTests',
    'EntrancePlacementGuardTests', 'EntranceRightsTests', 'EventAuthoringTests',
    'EventInvitationTests', 'EventLifecycleTests', 'EventPolymorphicTests',
    'EventReminderSweepTests', 'EventSeriesBulkTests', 'ExpeditionMembershipTests',
    'ExpeditionReportTests', 'ExpeditionRosterRoleVocabularyTests', 'ExpeditionRosterTests',
    'ExpeditionSharingCascadeTests', 'ExpeditionTests', 'ExpeditionTimelineTests',
    'FeatureHierarchyTests', 'FeatureLinkTests', 'FeaturePassagesTests', 'FeatureRestoreTests',
    'FeatureSetTests', 'FeatureShareTests', 'FeatureTests', 'FeatureTypeWriteTests',
    'FileAttachmentTests', 'FileImportReviewHoldTests', 'FlybyBlenderBundleApiTests',
    'GeofileCaveLinkTests', 'GeofileReplaceTests', 'GeofileTests', 'GeophysicalSurveyTests',
    'GeoreferencedMapCaveLinkTests', 'GeoreferencedMapSourceTests', 'GeoreferencedMapTests',
    'GitAccessNotEnabledTests', 'GitServerAdminEndpointsTests', 'GitServerContainerTests',
    'GitServerHardeningTests', 'GitServerOrdinaryAccountTests', 'GitTokenReconcileTests',
    'GraphSearchTests', 'HistoryRestoreTests', 'HostedLinkTests', 'HostedRepositoryCavesTests',
    'HostedRepositoryGenerationTests', 'HypsometryTests', 'ImmichPhotoLibraryTests',
    'KarstAnalysisTests', 'KarstReferenceCheckTests', 'MaintenanceSweepTests',
    'MapBackgroundDocumentChoiceTests', 'MapLayerKindTests', 'MapPassageDepthTests',
    'MapSymbolSettingsTests', 'MapViewTests', 'NewAccountSettingsTests',
    'NotificationHealthTests', 'PermissionGroupCrudTests', 'PhotoGalleryTests',
    'PhotoImportTests', 'PhotoLibraryAlbumEndpointTests', 'PhotoLibraryBrowseEndpointTests',
    'PhotoLibraryEndpointTests', 'PhotoLibrarySearchEndpointTests', 'PhotoLibraryTests',
    'PipelineAdminRouteTests', 'PipelineArtefactRouteTests', 'PipelineAutoPublishTests',
    'PipelineChartTests', 'PipelineCommandTests', 'PipelineDataPublishTests',
    'PipelineDataRightsTests', 'PipelineEntranceMoveTests', 'PipelineJoinRightsTests',
    'PipelineKeptBuildTests', 'PipelineLatestRouteTests', 'PipelineLinkWiringTests',
    'PipelineOutputDocumentTests', 'PipelineOwnerTests', 'PipelinePeopleBindingTests',
    'PipelineProjectTests', 'PipelineRightsTests', 'PipelineRunTests', 'PipelineScanTests',
    'PipelineSessionBindingTests', 'PipelineSettingsTests', 'PipelineSeveralCavesTests',
    'PipelineShareAdminTests', 'PipelineShareFixedVersionTests',
    'PipelineShareProtectedCaveTests', 'PipelineShareTests', 'PipelineSlotLayerTests',
    'PipelineSlotSheetTests', 'PipelineStageTests', 'PipelineTemplateTests',
    'PipelineTherionBuildTests', 'PipelineValidateTests', 'PipelineWebhookAdminTests',
    'PipelineWebhookProtectionTests', 'PipelineWorkerAdminTests', 'PipelineWorkerTrustTests',
    'PlacePointProtectionTests', 'PlacePointWriteTests', 'PlaceStationTests',
    'ProcessingProfileTests', 'ProcessingProfileTransferTests', 'ProcessingProfileUseTests',
    'ProtectedCaveLayerTests', 'PublicTripMomentPicturesTests', 'PublicationTagTests',
    'PublishedLinkWithdrawalTests', 'PublishedLinksAdminTests', 'RenderNodeApiTests',
    'ReportTemplateTests', 'ResLinkApiTests', 'ResLinkProtectionFloorTests',
    'RosterFullAdministratorsGuardTests', 'RosterTrusteeRightsBoundTests',
    'SamplePasswordTests', 'SavedFilterTests', 'ScanRunStopTests', 'SpeleolocTripImportTests',
    'SpeologieCatalogueTests', 'StagedImportTests', 'StorageReportTests',
    'SurveyModelComparisonTests', 'SurveyModelPlacementTests', 'SurveyModelReadingTests',
    'SurveyModelTests', 'SurveySourceTests', 'SurveyUploadExternalStepTests',
    'SurveyUploadMandeyeTests', 'SurveyUploadMandeyeWorkerTests', 'SurveyUploadPipelineTests',
    'SurveyUploadPointCloudTests', 'SurveyUploadPreferenceTests', 'SurveyUploadPublicLinkTests',
    'SurveyUploadRouteTests', 'SurveyUploadSurfaceTests', 'SurveyUploadViewerTests',
    'SyncDocumentStreamTests', 'SyncPeopleTests', 'SyncSetTests', 'SyncSettingsTests',
    'SyncStagedUploadTests', 'SyncTripRecordingTests', 'SyncUploadHoldTests',
    'TagEndpointTests', 'TermRuleSetTests', 'TerrainAccuracyTests', 'TerrainActivationTests',
    'TerrainBuildApiTests', 'TerrainBuildCancelRetryTests', 'TerrainBuildPipelineTests',
    'TerrainCatchmentTests', 'TerrainDerivativeApiTests', 'TerrainFlowResultTests',
    'TerrainLandformApiTests', 'TerrainProbeTests', 'TerrainProfileTests', 'TerrainSearchTests',
    'TerrainSourceTests', 'TestDataGeneratorTests', 'TextExtractionPipelineTests',
    'TrackingCsvImportTests', 'TripAndTagTests', 'TripAttendanceLimitTests',
    'TripCalloutStandDownTests', 'TripChecklistTickTests', 'TripImportCommitTests',
    'TripImportSessionTests', 'TripInvitationTests', 'TripOrganizingGroupGuardTests',
    'TripParticipantRoleVocabularyTests', 'TripPromotionTests', 'TripRecordingConversionTests',
    'TripReportDocumentTests', 'TripReportMapTests', 'TripRestoreTests',
    'TripRosterTimesFromTrackingTests', 'TripStatisticsTests', 'TripTrackImportTests',
    'TripTrackingCaveNoteTests', 'TripTrackingPicturesTests', 'TripTrackingPublicationTests',
    'TripTrackingTests', 'TripTypeVocabularyTests', 'UiDefaultsTests', 'UploadDestinationTests',
    'UploadLimitsAndResumeTests', 'UploadReviewCurrentStateTests', 'UploadReviewDecisionTests',
    'UserAdministrationLastAdministratorTests', 'UserAdministrationTests',
    'UserDeleteBlockedTests', 'UserTwoFactorResetTests', 'WithheldLayerTests',
  ],
  locationClasses: [
    'AccessAnchorCleanupTests', 'AccessHistoryTests', 'AccountExportReadabilityTests',
    'AclAndCavingGroupTests', 'ActivityCaptureTests', 'AlbumAndPublicGalleryTests',
    'AreaKarstStatisticsTests', 'AreaLithologyStatisticsTests', 'AreaTerrainStatisticsTests',
    'AssociationDisclosureTests', 'AttachmentReachListingTests', 'AuthFlowTests',
    'CalendarMapTests', 'CalendarTests', 'CaveDenyActionTests', 'CaveDenyDocumentReachTests',
    'CaveDenyReachTests', 'CaveDenyRouteTests', 'CaveDepthPlaceTests', 'CaveDepthProfileTests',
    'CaveDomainTests', 'CaveEntrancesRecordedTests', 'CaveExternalIdTests',
    'CaveFeatureTypeTests', 'CaveListDistributionTests', 'CaveMeshesInViewTests',
    'CaveNameMatchTests', 'CaveOverburdenTests', 'CavePassageShapeTests',
    'CavePotentialEvidenceTests', 'CavePotentialResultTests', 'CaveProtectionParityTests',
    'CaveRegistryFilterTests', 'CaveScansInViewTests', 'CaveSurveyStatisticsTests',
    'CaveSystemFiguresTests', 'CaveWatchTests', 'CaveWindowEntranceTests', 'CaveWriteTests',
    'CenterlineColdCacheMeasurementTests', 'CenterlineOverviewBudgetTests', 'CenterlineTests',
    'ChangeAttributionTests', 'ClosestApproachTests', 'ConcurrencyTests', 'DashboardTests',
    'DemoSeedIdempotencyTests', 'DocumentAccessApiTests', 'DocumentCommentNotificationTests',
    'DocumentContentSearchTests', 'DocumentSurfaceProtectionSweepTests',
    'DocumentViewerBytesTests', 'DrawnPointDisclosureTests', 'EntranceAltitudeTests',
    'EntrancePlacementGuardTests', 'EnumBindingTests', 'ExpeditionDeleteCleanupTests',
    'ExpeditionLeadsTests', 'ExpeditionMapTests', 'ExpeditionReportTests',
    'ExpeditionSurfaceLogTests', 'FeatureDerivedStateRepairTests', 'FeatureFilterCompilerTests',
    'FeatureHierarchyTests', 'FeatureLinkTests', 'FeatureListFilterTests',
    'FeaturePassagesTests', 'FeaturePurgeTests', 'FeatureRestoreTests', 'FeatureShareTests',
    'FeatureTests', 'FileAccessBatchParityTests', 'FileAttachmentTests',
    'FileImportReviewHoldTests', 'FilterEndpointTests', 'FilterKindPositionTests',
    'FilterParityTests', 'FilterSpatialConditionTests', 'FilterWorldConformanceTests',
    'FilterWorldListParityTests', 'FlybyBlenderBundleApiTests', 'GeofileCaveLinkTests',
    'GeofileReplaceTests', 'GeofileTests', 'GeophysicalSurveyTests',
    'GeoreferencedMapCaveLinkTests', 'GeoreferencedMapSheetTests',
    'GeoreferencedMapSourceTests', 'GeoreferencedMapStationPointTests', 'GeoreferencedMapTests',
    'GitServerAccessSyncTests', 'GraphDisclosureTests', 'GraphParityTests',
    'GraphRelationParityTests', 'HiddenRowCapTests', 'HistoryCaveDisclosureTests',
    'HistoryRestoreTests', 'HistoryTests', 'HostedRepositoryCavesTests',
    'HostedRepositoryGenerationTests', 'HypsometryTests', 'KarstAnalysisTests',
    'KarstLinkExportTests', 'KarstReferenceCheckTests', 'MapClusterConfigurationTests',
    'MapDensityTests', 'MapFilterTests', 'MapKarstIndexTests', 'MapPassageDepthTests',
    'MapPointPatternTests', 'MapWindowMembershipTests', 'NotificationReadAtSendingTests',
    'PhotoBytesProtectionTests', 'PhotoImportTests', 'PhotoLibraryEndpointTests',
    'PhotoPositionReadTests', 'PipelineAdminRouteTests', 'PipelineAdoptionTests',
    'PipelineArtefactRouteTests', 'PipelineCaveRecordTests', 'PipelineDataOutEndToEndTests',
    'PipelineDataRightsTests', 'PipelineEndToEndPublishTests', 'PipelineEntranceMoveTests',
    'PipelineFileBuildTests', 'PipelineHostedSourceNotEnabledTests', 'PipelineJoinRightsTests',
    'PipelineKeptBuildTests', 'PipelineLatestPerTargetTests', 'PipelineLatestRouteTests',
    'PipelineLeadBindingTests', 'PipelineLeadProtectionTests', 'PipelineLinkWiringTests',
    'PipelineModelUnreadableTests', 'PipelineOutputDocumentTests', 'PipelineOwnerTests',
    'PipelineProjectTests', 'PipelinePublicShareRouteTests', 'PipelinePublishTests',
    'PipelinePublishedVersionTests', 'PipelineReleaseCompareTests', 'PipelineReleaseScanTests',
    'PipelineReleaseTests', 'PipelineRetentionReleaseTests', 'PipelineRightsTests',
    'PipelineRunTests', 'PipelineScanTests', 'PipelineSessionNewTripTests',
    'PipelineSeveralCavesTests', 'PipelineSeveralTargetsTests', 'PipelineShareAdminTests',
    'PipelineShareFixedVersionTests', 'PipelineShareGateTests',
    'PipelineShareHostedRepositoryTests', 'PipelineShareProtectedCaveTests',
    'PipelineShareTests', 'PipelineSlotDocumentTests', 'PipelineSlotLayerTests',
    'PipelineSlotModelTests', 'PipelineSlotProvenanceTests', 'PipelineSlotSheetTests',
    'PipelineStageTests', 'PipelineTemplateTests', 'PipelineTherionBuildTests',
    'PipelineTrialBuildTests', 'PipelineWebhookProtectionTests', 'PipelineWorkerApiTests',
    'PipelineWorkerTrustTests', 'PipelineWorkersOffParityTests', 'PlacePointProtectionTests',
    'PlacePointWriteTests', 'PlaceStationProtectionTests', 'PlaceStationTests',
    'PolygonMorphometryTests', 'ProcessingProfileUseTests', 'ProtectedCaveDrawingTests',
    'ProtectedCaveLayerTests', 'ProtectedCaveSlotDocumentTests', 'ProtectedCenterlineLinkTests',
    'ProtectionDepthTests', 'PublicTripCachingTests', 'PublicTripDepthPlacesTests',
    'PublicTripDiagnosticsTests', 'PublicTripMomentPicturesTests',
    'PublicTripPlannedReturnTests', 'PublishedLinkWithdrawalTests', 'PublishedLinksAdminTests',
    'PublishedNamesNowhereTests', 'PublishedSurveyBoundsTests', 'RegistryStatisticsTests',
    'RegistrySurveyMeasureTests', 'RegistryTimelineTests', 'RelativeAltitudeTests',
    'RemoteWorkerEngineTests', 'RequestValidationGapTests', 'ResLinkApiTests',
    'ResLinkProtectionFloorTests', 'ResLinkTargetPictureTests', 'SearchEndpointTests',
    'SharedViewDataTests', 'SpeleoLocDevSeedTests', 'SpeleolocTripImportTests',
    'SpeologieCatalogueTests', 'StagedImportTests', 'StepRouterWorkerTests',
    'StorageAlertTests', 'StorageReportTests', 'StorageRoomTests', 'StoredHeightsTests',
    'StructuralMeasurementTests', 'StructuralStereonetTests', 'StructureComparisonTests',
    'SurveyCompilationTests', 'SurveyGraphTests', 'SurveyModelComparisonTests',
    'SurveyModelPlacementTests', 'SurveyModelReadingTests', 'SurveyModelSurveyLineTests',
    'SurveyModelTests', 'SurveyModelTileTests', 'SurveyModelTrackedTripCountsTests',
    'SurveyModelTrackedTripReplayTests', 'SurveyModelTrackedTripsTests',
    'SurveySegmentSubstrateTests', 'SurveySourceTests', 'SurveyUploadDocumentReachTests',
    'SurveyUploadExternalStepTests', 'SurveyUploadMandeyeTests',
    'SurveyUploadMandeyeWorkerTests', 'SurveyUploadPipelineTests',
    'SurveyUploadPointCloudTests', 'SurveyUploadPointCloudWorkerTests',
    'SurveyUploadPublicLinkTests', 'SurveyUploadRouteTests', 'SurveyUploadSchemaTests',
    'SurveyUploadSurfaceTests', 'SurveyUploadViewerTests', 'SurveyWallsTests',
    'SyncDocumentLinkTests', 'SyncDocumentStreamTests', 'SyncNamelessPhoneUserTests',
    'SyncPageSizeTests', 'SyncProtocolTests', 'SyncRasterPictureTurnTests', 'SyncRasterTests',
    'SyncRecordingPhotoTests', 'SyncReviewCurrentTests', 'SyncReviewStreamTests',
    'SyncSurveyModelTests', 'SyncTripRecordingTests', 'SyncUndoTests', 'SyncUploadTests',
    'TagEndpointTests', 'TerrainCatchmentTests', 'TerrainFlowResultTests', 'TerrainProbeTests',
    'TerrainSearchTests', 'TestDataGeneratorTests', 'TrackingCsvImportReplacementTests',
    'TrackingCsvImportTests', 'TripAndTagTests', 'TripAreaWalkTests', 'TripCalloutSweepTests',
    'TripCaveReachTests', 'TripFacetSearchTests', 'TripHandoverTests', 'TripImportCommitTests',
    'TripImportPreviewResolutionTests', 'TripImportResolutionTests',
    'TripListAndMapAgreementTests', 'TripListFacetTests', 'TripLiveSiblingTests',
    'TripMapDerivedPositionTests', 'TripMeetingPointTests', 'TripPastTrackTests',
    'TripPlanNotificationTests', 'TripPurgeTests', 'TripRecordingConversionTests',
    'TripReportDocumentTests', 'TripReportTrackingTests', 'TripRoleLinkUnitOfWorkTests',
    'TripSoftDeleteTests', 'TripStatisticsTests', 'TripStatsTests', 'TripTrackingCaveNoteTests',
    'TripTrackingPicturesTests', 'TripTrackingPublicationTests',
    'TripTrackingStationNamesTests', 'TripTrackingStretchTests', 'TripTrackingTests',
    'UploadLimitsAndResumeTests', 'UploadReviewCurrentStateTests', 'UploadReviewDecisionTests',
    'UploadReviewSectionsTests', 'WithheldLayerTests', 'WorkAreaTests',
    'WorkingSridBehaviourTests',
  ],
};

// Paths outside the integration suite's blast radius: answered by another suite that the
// fast tier already runs (the client suites, the Domain and Architecture test projects, the
// deployment and gate script tests) or nothing executable. They select no integration classes.
//
// A note on bluntness that is deliberate: SilexGis.Api/Program.cs is a full-suite trigger
// even though roughly half of all commits touch it for a one-line endpoint registration.
// Content-aware exemptions were considered and rejected — a diff-hunk parser deciding what
// is "just wiring" is exactly the kind of silent narrowing this map exists to prevent.
export const outside = [
  'client/',
  'deploy/',
  'docs/',
  '.github/',
  'scripts/',
  'server/tests/SilexGis.Domain.Tests/',
  'server/tests/SilexGis.Architecture.Tests/',
];
