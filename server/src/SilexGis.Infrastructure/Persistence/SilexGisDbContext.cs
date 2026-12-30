// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Identity;

namespace SilexGis.Infrastructure.Persistence;

public class SilexGisDbContext(DbContextOptions<SilexGisDbContext> options)
    : IdentityDbContext<SilexGisUser, SilexGisRole, Guid>(options)
{
    public DbSet<CavingGroup> CavingGroups => Set<CavingGroup>();

    public DbSet<CavingGroupMembership> CavingGroupMemberships => Set<CavingGroupMembership>();

    public DbSet<Caver> Cavers => Set<Caver>();

    public DbSet<CaveType> CaveTypes => Set<CaveType>();

    public DbSet<EntranceType> EntranceTypes => Set<EntranceType>();

    public DbSet<RockType> RockTypes => Set<RockType>();

    public DbSet<FeatureType> FeatureTypes => Set<FeatureType>();

    public DbSet<DocumentType> DocumentTypes => Set<DocumentType>();

    public DbSet<DocumentTypeSchema> DocumentTypeSchemas => Set<DocumentTypeSchema>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<AuditGeometryValue> AuditGeometryValues => Set<AuditGeometryValue>();

    public DbSet<FileAccessEvent> FileAccessEvents => Set<FileAccessEvent>();
    public DbSet<ActivityOperation> ActivityOperations => Set<ActivityOperation>();
    public DbSet<ActivityContext> ActivityContexts => Set<ActivityContext>();
    public DbSet<ActivitySession> ActivitySessions => Set<ActivitySession>();
    public DbSet<ActivityEvent> ActivityEvents => Set<ActivityEvent>();
    public DbSet<ActivityError> ActivityErrors => Set<ActivityError>();

    public DbSet<Feature> Features => Set<Feature>();

    public DbSet<Cave> Caves => Set<Cave>();

    public DbSet<CaveEntrance> CaveEntrances => Set<CaveEntrance>();

    public DbSet<FeatureExternalId> FeatureExternalIds => Set<FeatureExternalId>();

    public DbSet<CaveLevelBands> CaveLevelBands => Set<CaveLevelBands>();

    public DbSet<Centerline> Centerlines => Set<Centerline>();

    public DbSet<FeatureHierarchyEdge> FeatureHierarchyEdges => Set<FeatureHierarchyEdge>();

    public DbSet<FeatureAncestor> FeatureAncestors => Set<FeatureAncestor>();

    public DbSet<LinkKind> LinkKinds => Set<LinkKind>();

    public DbSet<FeatureLink> FeatureLinks => Set<FeatureLink>();

    public DbSet<FeatureShare> FeatureShares => Set<FeatureShare>();

    public DbSet<CaveQrPublication> CaveQrPublications => Set<CaveQrPublication>();

    public DbSet<CaveDepthPlace> CaveDepthPlaces => Set<CaveDepthPlace>();

    public DbSet<MapLayer> MapLayers => Set<MapLayer>();

    public DbSet<Document> Documents => Set<Document>();

    public DbSet<DocumentVersion> DocumentVersions => Set<DocumentVersion>();

    public DbSet<DocumentPage> DocumentPages => Set<DocumentPage>();

    public DbSet<DocumentComment> DocumentComments => Set<DocumentComment>();

    public DbSet<TextSearchLanguage> TextSearchLanguages => Set<TextSearchLanguage>();

    public DbSet<Cabinet> Cabinets => Set<Cabinet>();

    public DbSet<CabinetDocument> CabinetDocuments => Set<CabinetDocument>();

    public DbSet<StoredFile> StoredFiles => Set<StoredFile>();

    public DbSet<Geofile> Geofiles => Set<Geofile>();

    public DbSet<GeofileFeature> GeofileFeatures => Set<GeofileFeature>();

    public DbSet<ProcessingJob> ProcessingJobs => Set<ProcessingJob>();

    public DbSet<TermRuleSet> TermRuleSets => Set<TermRuleSet>();

    public DbSet<GeofileImportSession> GeofileImportSessions => Set<GeofileImportSession>();

    public DbSet<PhotoImportSession> PhotoImportSessions => Set<PhotoImportSession>();

    public DbSet<TripImportSession> TripImportSessions => Set<TripImportSession>();

    public DbSet<SpeleolocImportSession> SpeleolocImportSessions => Set<SpeleolocImportSession>();

    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();

    public DbSet<ImportBatchItem> ImportBatchItems => Set<ImportBatchItem>();

    public DbSet<UploadBatch> UploadBatches => Set<UploadBatch>();

    public DbSet<UploadBatchItem> UploadBatchItems => Set<UploadBatchItem>();

    public DbSet<UploadSession> UploadSessions => Set<UploadSession>();

    public DbSet<DuplicateUploadRecord> DuplicateUploadRecords => Set<DuplicateUploadRecord>();

    public DbSet<Album> Albums => Set<Album>();

    public DbSet<AlbumItem> AlbumItems => Set<AlbumItem>();

    public DbSet<AlbumShare> AlbumShares => Set<AlbumShare>();

    public DbSet<PhotoDetails> PhotoDetails => Set<PhotoDetails>();

    public DbSet<Attachment> Attachments => Set<Attachment>();

    public DbSet<GeoreferencedMap> GeoreferencedMaps => Set<GeoreferencedMap>();

    public DbSet<TripType> TripTypes => Set<TripType>();

    public DbSet<TripTypeSchema> TripTypeSchemas => Set<TripTypeSchema>();

    public DbSet<TripParticipantRole> TripParticipantRoles => Set<TripParticipantRole>();

    public DbSet<ReportTemplate> ReportTemplates => Set<ReportTemplate>();

    public DbSet<TripLog> TripLogs => Set<TripLog>();

    public DbSet<TripLogParticipant> TripLogParticipants => Set<TripLogParticipant>();

    public DbSet<TripInvitation> TripInvitations => Set<TripInvitation>();

    public DbSet<TripTeam> TripTeams => Set<TripTeam>();

    public DbSet<TripPositionEvent> TripPositionEvents => Set<TripPositionEvent>();

    public DbSet<TripTracking> TripTrackings => Set<TripTracking>();

    /// <summary>Publication links for a tracked trip; the token itself is stored nowhere.</summary>
    public DbSet<TripTrackingShare> TripTrackingShares => Set<TripTrackingShare>();

    /// <summary>What a published page calls each participant, where an admin chose a name.</summary>
    public DbSet<TripTrackingParticipant> TripTrackingParticipants => Set<TripTrackingParticipant>();

    /// <summary>The number each person holds in a trip's party, given once and never moved.</summary>
    public DbSet<TripPartyNumber> TripPartyNumbers => Set<TripPartyNumber>();

    public DbSet<Expedition> Expeditions => Set<Expedition>();

    public DbSet<ExpeditionTrip> ExpeditionTrips => Set<ExpeditionTrip>();

    public DbSet<ExpeditionRosterRole> ExpeditionRosterRoles => Set<ExpeditionRosterRole>();

    /// <summary>Who was at a camp and for which days — never who was on its trips.</summary>
    public DbSet<ExpeditionRosterEntry> ExpeditionRoster => Set<ExpeditionRosterEntry>();

    public DbSet<Tag> Tags => Set<Tag>();

    public DbSet<Tagging> Taggings => Set<Tagging>();

    public DbSet<ResLinkRelationType> ResLinkRelationTypes => Set<ResLinkRelationType>();

    public DbSet<ResLink> ResLinks => Set<ResLink>();

    public DbSet<ResLinkMember> ResLinkMembers => Set<ResLinkMember>();

    public DbSet<PermissionGroup> PermissionGroups => Set<PermissionGroup>();

    public DbSet<PermissionGroupMember> PermissionGroupMembers => Set<PermissionGroupMember>();

    public DbSet<AccessEntry> AccessEntries => Set<AccessEntry>();

    public DbSet<FeatureSet> FeatureSets => Set<FeatureSet>();

    public DbSet<FeatureSetMember> FeatureSetMembers => Set<FeatureSetMember>();

    public DbSet<MapView> MapViews => Set<MapView>();

    /// <summary>Filters somebody named and kept; each describes a question and grants nothing.</summary>
    public DbSet<SavedFilter> SavedFilters => Set<SavedFilter>();

    public DbSet<CavePotentialModel> CavePotentialModels => Set<CavePotentialModel>();

    public DbSet<CavePotentialResult> CavePotentialResults => Set<CavePotentialResult>();

    public DbSet<TerrainFlowResult> TerrainFlowResults => Set<TerrainFlowResult>();
    /// <summary>Searches of the ground for sinkholes and entrances, and what they found.</summary>
    public DbSet<TerrainSearch> TerrainSearches => Set<TerrainSearch>();

    public DbSet<TerrainCandidate> TerrainCandidates => Set<TerrainCandidate>();

    public DbSet<Checklist> Checklists => Set<Checklist>();

    /// <summary>Dated things a club runs that are not trips and not camps.</summary>
    public DbSet<Event> Events => Set<Event>();

    public DbSet<CalendarFeedToken> CalendarFeedTokens => Set<CalendarFeedToken>();

    public DbSet<ApiAccessKey> ApiAccessKeys => Set<ApiAccessKey>();

    public DbSet<RenderNode> RenderNodes => Set<RenderNode>();

    public DbSet<FlybyRender> FlybyRenders => Set<FlybyRender>();

    public DbSet<FlybyRenderFile> FlybyRenderFiles => Set<FlybyRenderFile>();

    public DbSet<ChecklistItem> ChecklistItems => Set<ChecklistItem>();

    /// <summary>What each trip has confirmed of the list it works through: who, and when.</summary>
    public DbSet<TripChecklistTick> TripChecklistTicks => Set<TripChecklistTick>();

    public DbSet<SurveyModel> SurveyModels => Set<SurveyModel>();

    public DbSet<CaveSurvey> CaveSurveys => Set<CaveSurvey>();

    public DbSet<SurveyUpload> SurveyUploads => Set<SurveyUpload>();

    public DbSet<SurveyUploadFile> SurveyUploadFiles => Set<SurveyUploadFile>();

    public DbSet<SurveyUploadPreference> SurveyUploadPreferences => Set<SurveyUploadPreference>();

    public DbSet<SurveyUploadPublicLink> SurveyUploadPublicLinks => Set<SurveyUploadPublicLink>();

    public DbSet<SurveySource> SurveySources => Set<SurveySource>();

    public DbSet<ScanArtifact> ScanArtifacts => Set<ScanArtifact>();
    public DbSet<ScanStepRun> ScanStepRuns => Set<ScanStepRun>();
    public DbSet<ScanComparisonRow> ScanComparisons => Set<ScanComparisonRow>();
    public DbSet<PipelineProject> PipelineProjects => Set<PipelineProject>();
    public DbSet<PipelineRun> PipelineRuns => Set<PipelineRun>();
    public DbSet<PipelineStepRun> PipelineStepRuns => Set<PipelineStepRun>();
    public DbSet<PipelineStepAttempt> PipelineStepAttempts => Set<PipelineStepAttempt>();
    public DbSet<PipelineStepLog> PipelineStepLogs => Set<PipelineStepLog>();
    public DbSet<PipelineArtefact> PipelineArtefacts => Set<PipelineArtefact>();
    public DbSet<PipelineTemplateVersion> PipelineTemplates => Set<PipelineTemplateVersion>();

    public DbSet<PipelineProjectStoreState> PipelineProjectStoreStates => Set<PipelineProjectStoreState>();
    public DbSet<PipelineRelease> PipelineReleases => Set<PipelineRelease>();
    public DbSet<PipelineReleaseOutput> PipelineReleaseOutputs => Set<PipelineReleaseOutput>();
    public DbSet<PipelineStage> PipelineStages => Set<PipelineStage>();

    public DbSet<PipelineStageMove> PipelineStageMoves => Set<PipelineStageMove>();
    public DbSet<PipelinePublication> PipelinePublications => Set<PipelinePublication>();
    public DbSet<GitAccount> GitAccounts => Set<GitAccount>();
    public DbSet<GitToken> GitTokens => Set<GitToken>();
    public DbSet<GitHostedRepository> GitHostedRepositories => Set<GitHostedRepository>();
    public DbSet<GitHostedRepositoryCave> GitHostedRepositoryCaves => Set<GitHostedRepositoryCave>();
    public DbSet<GitServerState> GitServerStates => Set<GitServerState>();
    public DbSet<PipelinePublicationOutput> PipelinePublicationOutputs => Set<PipelinePublicationOutput>();
    public DbSet<PipelineSlot> PipelineSlots => Set<PipelineSlot>();
    public DbSet<PipelineSavedDocument> PipelineSavedDocuments => Set<PipelineSavedDocument>();
    public DbSet<PipelineProjectTarget> PipelineProjectTargets => Set<PipelineProjectTarget>();
    public DbSet<PipelineProjectScan> PipelineProjectScans => Set<PipelineProjectScan>();
    public DbSet<PipelineEvent> PipelineEvents => Set<PipelineEvent>();
    public DbSet<PipelineWebhookEndpoint> PipelineWebhookEndpoints => Set<PipelineWebhookEndpoint>();
    public DbSet<PipelineWebhookDelivery> PipelineWebhookDeliveries => Set<PipelineWebhookDelivery>();
    public DbSet<PipelineShare> PipelineShares => Set<PipelineShare>();
    public DbSet<PipelineShareItem> PipelineShareItems => Set<PipelineShareItem>();
    public DbSet<PipelineDataState> PipelineDataStates => Set<PipelineDataState>();
    public DbSet<PipelineSurveyPerson> PipelineSurveyPeople => Set<PipelineSurveyPerson>();
    public DbSet<PipelineSurveySession> PipelineSurveySessions => Set<PipelineSurveySession>();
    public DbSet<PipelineSurveySessionPerson> PipelineSurveySessionPeople => Set<PipelineSurveySessionPerson>();
    public DbSet<PipelineStationBinding> PipelineStationBindings => Set<PipelineStationBinding>();
    public DbSet<PipelineJoin> PipelineJoins => Set<PipelineJoin>();
    public DbSet<PipelineJoinStation> PipelineJoinStations => Set<PipelineJoinStation>();
    public DbSet<PipelineWorker> PipelineWorkers => Set<PipelineWorker>();
    public DbSet<PipelineWorkerTask> PipelineWorkerTasks => Set<PipelineWorkerTask>();
    public DbSet<CaveWatch> CaveWatches => Set<CaveWatch>();

    public DbSet<ProcessingProfile> ProcessingProfiles => Set<ProcessingProfile>();

    public DbSet<ScanStepDefaults> ScanStepDefaults => Set<ScanStepDefaults>();

    public DbSet<ScanProfileChoice> ScanProfileChoices => Set<ScanProfileChoice>();

    /// <summary>What one archived compilation log said about the survey it was written for.</summary>
    public DbSet<SurveyCompilation> SurveyCompilations => Set<SurveyCompilation>();

    /// <summary>The loop-error table of one compilation, in the order the compiler printed it.</summary>
    public DbSet<SurveyCompilationLoop> SurveyCompilationLoops => Set<SurveyCompilationLoop>();

    public DbSet<SurveyStation> SurveyStations => Set<SurveyStation>();

    public DbSet<SurveyShot> SurveyShots => Set<SurveyShot>();

    public DbSet<SurveyLrud> SurveyLruds => Set<SurveyLrud>();

    public DbSet<SurveyTopology> SurveyTopologies => Set<SurveyTopology>();

    public DbSet<SurveyTopologyReference> SurveyTopologyReferences => Set<SurveyTopologyReference>();

    public DbSet<KarstAnalysis> KarstAnalyses => Set<KarstAnalysis>();

    public DbSet<AnalysisResult> AnalysisResults => Set<AnalysisResult>();

    public DbSet<UserAddress> UserAddresses => Set<UserAddress>();

    public DbSet<UserNotificationPreference> UserNotificationPreferences => Set<UserNotificationPreference>();

    public DbSet<AccountDataExport> AccountDataExports => Set<AccountDataExport>();

    public DbSet<Notification> Notifications => Set<Notification>();

    public DbSet<StorageAlertState> StorageAlertStates => Set<StorageAlertState>();
    public DbSet<StorageReportSnapshot> StorageReportSnapshots => Set<StorageReportSnapshot>();

    public DbSet<TestDataRun> TestDataRuns => Set<TestDataRun>();

    public DbSet<TestDataRow> TestDataRows => Set<TestDataRow>();

    public DbSet<NotificationDelivery> NotificationDeliveries => Set<NotificationDelivery>();

    public DbSet<CavingGroupAnnouncement> CavingGroupAnnouncements => Set<CavingGroupAnnouncement>();

    public DbSet<AppSetting> AppSettings => Set<AppSetting>();

    public DbSet<MessageTemplate> MessageTemplates => Set<MessageTemplate>();

    public DbSet<TerrainBuild> TerrainBuilds => Set<TerrainBuild>();

    public DbSet<TerrainBuildSource> TerrainBuildSources => Set<TerrainBuildSource>();

    public DbSet<TerrainBuildRaster> TerrainBuildRasters => Set<TerrainBuildRaster>();

    public DbSet<TerrainDerivativeLayer> TerrainDerivativeLayers => Set<TerrainDerivativeLayer>();

    public DbSet<TerrainDerivativeRaster> TerrainDerivativeRasters => Set<TerrainDerivativeRaster>();

    public DbSet<SyncSet> SyncSets => Set<SyncSet>();

    public DbSet<SyncSetMember> SyncSetMembers => Set<SyncSetMember>();

    public DbSet<SyncLinkRemoval> SyncLinkRemovals => Set<SyncLinkRemoval>();

    public DbSet<SyncSurveyModelRemoval> SyncSurveyModelRemovals => Set<SyncSurveyModelRemoval>();

    public DbSet<DevicePerson> DevicePersons => Set<DevicePerson>();

    /// <summary>Trips as phones recorded them, kept beside any report made from them.</summary>
    public DbSet<TripRecording> TripRecordings => Set<TripRecording>();

    public DbSet<TripRecordingPoint> TripRecordingPoints => Set<TripRecordingPoint>();
    public DbSet<RasterMap> RasterMaps => Set<RasterMap>();

    public DbSet<TripAttention> TripAttentions => Set<TripAttention>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // Each of these is installed because something here calls into it: geometry columns and
        // their index, the dictionary that folds diacritics inside the text-search parser, and
        // the path type the cabinet tree is stored as. An extension nobody calls does not belong
        // in the list — it is a promise to whoever reads the schema that the database is doing
        // something it is not.
        builder.HasPostgresExtension("postgis");
        builder.HasPostgresExtension("unaccent");
        builder.HasPostgresExtension("ltree");

        // Identity tables use plain names (users/roles/…), not AspNet* defaults.
        builder.Entity<SilexGisUser>().ToTable("users");
        builder.Entity<SilexGisRole>().ToTable("roles");
        builder.Entity<IdentityUserRole<Guid>>().ToTable("user_roles");
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("user_claims");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("user_logins");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("user_tokens");
        builder.Entity<IdentityRoleClaim<Guid>>().ToTable("role_claims");

        // User columns and every other mapping live in Configurations/, applied after the
        // renames above so their ToTable calls agree.
        builder.ApplyConfigurationsFromAssembly(typeof(SilexGisDbContext).Assembly);

        // Every stored shape, so an edit of heights alone is written wherever it is made.
        foreach (var property in builder.Model.GetEntityTypes().SelectMany(entity => entity.GetProperties())
            .Where(property => property.ClrType.IsAssignableTo(typeof(NetTopologySuite.Geometries.Geometry))))
        {
            property.SetValueComparer(StoredGeometryComparer.For(property.ClrType));
        }
    }
}
