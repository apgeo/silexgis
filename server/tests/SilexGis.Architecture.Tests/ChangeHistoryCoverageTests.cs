// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Shouldly;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Architecture.Tests;

/// <summary>
/// The change history is written by the save, for every row of a type that says it belongs there.
/// Two things walk round that without anybody noticing: a type that never said so, and a write that
/// never passes through the save. One test stands at each, and each keeps the exceptions as a list
/// with reasons, so that a new one is a decision somebody made rather than a line somebody added.
/// </summary>
public class ChangeHistoryCoverageTests
{
    // ---- 1. every mapped type is in the history, or says why not

    private const string Derived = "worked out from other rows, which are in the history themselves";
    private const string Machinery = "the application's own machinery, not anything a person wrote";
    private const string Secret = "holds a secret or its hash; its changes are recorded on its owner instead";

    /// <summary>The mapped types deliberately kept out of the change history, and why.</summary>
    private static readonly IReadOnlyDictionary<string, string> OutOfHistory = new Dictionary<string, string>
    {
        ["ActivityContext"] = "is itself a log, of what people did",
        ["ActivityError"] = "is itself a log, of what people did",
        ["ActivityEvent"] = "is itself a log, of what people did",
        ["ActivityOperation"] = "is itself a log, of what people did",
        ["ActivitySession"] = "is itself a log, of what people did",
        ["AccountDataExport"] = Machinery + ": the queue of an account's export of its own data",
        ["AppSetting"] = "recorded by the settings service itself, member by member, with a credential only as set or cleared",
        ["AuditEntry"] = "the change history itself",
        ["AuditGeometryValue"] = "the change history itself: the shapes an entry replaced",
        ["CaveWatch"] = "a person's own wish to be told when a cave's map changes, as a notification preference is",
        ["CavingGroupAnnouncement"] = "is itself the record of a message sent, frozen at sending and never edited",
        ["DocumentPage"] = Derived + ": the pages read out of a stored file",
        ["DuplicateUploadRecord"] = Machinery + ": a note that two uploads carried the same bytes",
        ["FeatureSetMember"] = "recorded by hand on its set, one row per edit with the members before and after",
        ["FeatureAncestor"] = Derived + ": the closure of the hierarchy edges",
        ["FileAccessEvent"] = "is itself a log, of files read",
        ["FlybyRender"] = Machinery + ": a render job and what its node last said",
        ["FlybyRenderFile"] = Machinery + ": a render job's output",
        ["GeofileFeature"] = Derived + ": the rows imported from a geofile, re-importable from it",
        ["GeofileImportSession"] = "an import in progress; what it commits is recorded",
        ["GitAccount"] = "a person's account on the installation's git server, which mirrors that server's own; "
            + "its making and closing are acts recorded by name, not column diffs",
        ["GitToken"] = "a token on the installation's git server, which holds the secret; the row mirrors it by name and "
            + "date, and its making and revoking are recorded by name",
        ["GitHostedRepository"] = Machinery + ": a repository on the installation's git server, mirrored from that server",
        ["GitHostedRepositoryCave"] = "a cave a hosted repository is held to; the set only grows, and the one act that "
            + "takes a cave out is recorded by name in the activity log",
        ["GitServerState"] = Machinery + ": how the last reconciliation with the installation's git server went",
        ["IdentityRoleClaim`1"] = Machinery + ": the account store's role claims, which the application does not use",
        ["IdentityUserClaim`1"] = Machinery + ": the account store's claims, which the application does not use",
        ["IdentityUserLogin`1"] = "linking and unlinking an outside sign-in is recorded by hand on the account, by name",
        ["IdentityUserRole`1"] = Machinery + ": the account store's global role, given only when an account is seeded; "
            + "who may do what is decided by groups, which are in the history",
        ["IdentityUserToken`1"] = Secret,
        ["ImportBatchItem"] = "a line of an import's own record, written once with it",
        ["Notification"] = Machinery + ": a message the application sent",
        ["MapLayer"] = "a catalogue entry rewritten from its file at every start; the one choice a person makes "
            + "about it (use in documents) is recorded by hand",
        ["NotificationDelivery"] = Machinery + ": the delivery of a message the application sent",
        ["OpenIddictEntityFrameworkCoreApplication"] = Machinery + ": a registered sign-in client",
        ["OpenIddictEntityFrameworkCoreAuthorization"] = Secret,
        ["OpenIddictEntityFrameworkCoreScope"] = Machinery + ": a sign-in scope",
        ["OpenIddictEntityFrameworkCoreToken"] = Secret,
        ["PhotoImportSession"] = "an import in progress; what it commits is recorded",
        ["PipelineProject"] = "a linked repository holds a stored access token, which a diff must not copy; "
            + "the survey versions it builds are in the history",
        ["PipelineRun"] = Machinery + ": a build of a linked repository; the survey version it becomes is in the history",
        ["PipelineStepRun"] = Machinery + ": a step of a build of a linked repository",
        ["PipelineStepAttempt"] = Machinery + ": one try at a step of a build of a linked repository",
        ["PipelineStepLog"] = Machinery + ": what a step of a build of a linked repository wrote while it ran",
        ["PipelineWorkerTask"] = Machinery + ": the engine's bookkeeping of an attempt offered to a build worker",
        ["PipelineArtefact"] = Machinery + ": a file a step of a build made, kept by its hash in the store",
        ["PipelineProjectStoreState"] = Machinery + ": whether a linked repository's people were told its builds fill their space",
        ["PipelineRelease"] = Machinery + ": what a build of a linked repository made, kept as its result; "
            + "what publishing it changes in a cave is in the history",
        ["PipelineReleaseOutput"] = Machinery + ": a file of a release of a linked repository",
        ["PipelinePublication"] = Machinery + ": the record of one publication of a release; the things it wrote "
            + "and where the cave's published release moved are in the history",
        ["PipelinePublicationOutput"] = Machinery + ": what a publication did with one file of a release",
        ["PipelineSlot"] = Machinery + ": which thing of a cave a linked repository's publications write; "
            + "the thing itself is in the history",
        ["PipelineSavedDocument"] = Machinery + ": which document an output of a linked repository was last saved to; "
            + "the document itself is in the history",
        ["PipelineProjectTarget"] = "a binding of a linked repository's target to a cave, kept beside the link, "
            + "whose own row is kept out of the history for its stored token",
        ["PipelineProjectScan"] = "the name of a scan a linked repository's surveys are held against: what a person names or "
            + "removes is recorded by hand under the link, and what the repository's file names is read again with every build",
        ["PipelineJoin"] = Machinery + ": one person's work of some days on joining a survey to a linked repository; "
            + "taking its files is recorded by hand, by name, and nothing else of it lasts",
        ["PipelineJoinStation"] = Derived + ": the names of the stations a join's two surveys have, read again with every commit",
        ["PipelineEvent"] = Machinery + ": the outbox of a linked repository's events, read once by the delivery worker",
        ["PipelineWebhookDelivery"] = Machinery + ": one try at telling an outside address about an event",
        ["PipelineWebhookEndpoint"] = Secret + "; making, changing and deleting an outside address is recorded by hand, by name",
        ["PipelineShare"] = "making, changing, opening and withdrawing a public share is recorded by hand, by name, "
            + "never as a column diff of a row that carries the share's token",
        ["PipelineShareItem"] = "a file of a public share; it is written with its share, whose acts are recorded by hand",
        ["PipelineDataState"] = Machinery + ": whether a linked repository's published survey data has been read",
        ["PipelineSurveyPerson"] = "what a linked repository's files say about a person, read again with every publication; "
            + "binding it to a roster entry is recorded by hand, and the roster is in the history itself",
        ["PipelineSurveySession"] = "what a linked repository's files say about a survey session, read again with every "
            + "publication; binding it to a trip is recorded by hand, and what that writes on the trip is in the history",
        ["PipelineSurveySessionPerson"] = Derived + ": who a linked repository's files say took part in a session",
        ["PipelineStationBinding"] = "a station of a linked repository's survey bound to an entrance or a point; "
            + "the binding is recorded by hand, and the feature it names or creates is in the history",
        ["ProcessingJob"] = Machinery + ": the job queue",
        ["ScanArtifact"] = Derived + ": what processing a scan produced",
        ["ScanStepRun"] = Machinery + ": a step of a scan's processing",
        ["ScanComparisonRow"] = Derived + ": how far apart a scan and a survey are",
        ["ScanProfileChoice"] = "a person's own preference: the profile offered to them next time",
        ["ScanStepDefaults"] = Machinery + ": what a processing worker last announced about a step",
        ["SilexGisRole"] = Machinery + ": the account store's roles, seeded by the application",
        ["SilexGisUser"] = "acts on an account are recorded by hand, by name (created, password changed, locked …), never as "
            + "a column diff of a row that carries password hashes and security stamps",
        ["SpeleolocImportSession"] = "an import in progress; what it commits is recorded",
        ["StorageAlertState"] = Machinery + ": whether a storage warning was sent",
        ["StorageReportSnapshot"] = Machinery + ": a measurement of the store",
        ["SurveyCompilationLoop"] = Derived + ": read out of a survey",
        ["AnalysisResult"] = Derived + ": the kept answer of a slow analysis",
        ["KarstAnalysis"] = Derived + ": an analysis of a survey's passage network",
        ["SurveyLrud"] = Derived + ": read out of a survey file",
        ["SurveyShot"] = Derived + ": read out of a survey file",
        ["SurveyStation"] = Derived + ": read out of a survey file",
        ["SurveyTopology"] = Derived + ": read out of a survey file",
        ["SurveyTopologyReference"] = Derived + ": the check of a survey's measured figures",
        ["SurveyUploadFile"] = "a file of an upload, written once with it; the upload is in the history",
        ["SurveyUploadPreference"] = "a person's own preference about their uploads",
        ["SurveyUploadPublicLink"] = "recorded by hand when made and when taken back: the row holds a token, which a diff must not copy",
        ["SyncLinkRemoval"] = Machinery + ": a note to phones that a link went",
        ["SyncSet"] = "a person's own choice of what their device carries",
        ["SyncSetMember"] = "a person's own choice of what their device carries",
        ["SyncSurveyModelRemoval"] = Machinery + ": a note to phones that a model went",
        ["TerrainCandidate"] = "a place a search of the ground proposes, waiting to be looked at; the feature made from one, "
            + "and its taking back, are in the history",
        ["TerrainBuildRaster"] = Derived + ": a terrain build's output",
        ["TerrainBuildSource"] = Machinery + ": what a terrain build read",
        ["TerrainDerivativeRaster"] = Derived + ": a terrain layer's output",
        ["TestDataRow"] = "the test-data generator's own register of what it made",
        ["TestDataRun"] = "the test-data generator's own register of what it made",
        ["TextSearchLanguage"] = Machinery + ": a fixed mapping onto the database's text search",
        ["TripImportSession"] = "an import in progress; what it commits is recorded",
        ["TripPartyNumber"] = "given by the application, once, to a person on a roster; the roster change is recorded",
        ["UploadBatchItem"] = "an upload in progress; what it commits is recorded",
        ["UploadSession"] = "an upload in progress; what it commits is recorded",
        ["UserAddress"] = "a home street and its point would be copied into a history that the profile's own visibility "
            + "rule does not reach; the cost, that address edits leave no trail, was accepted",
        ["UserNotificationPreference"] = "a person's own preference about the messages they get",
    };

    [Fact]
    public void Every_mapped_type_is_in_the_change_history_or_listed_with_its_reason()
    {
        using var context = new DesignTimeDbContextFactory().CreateDbContext([]);
        var types = context.Model.GetEntityTypes()
            .Where(e => !e.IsOwned() && e.ClrType != typeof(Dictionary<string, object>))
            .Select(e => e.ClrType)
            .Distinct()
            .ToList();

        // The fixture half: the walk sees types on both sides of the line.
        types.ShouldContain(typeof(Feature));
        types.ShouldContain(typeof(AuditEntry));

        var outside = types.Where(t => !InHistory(t)).Select(t => t.Name).Order(StringComparer.Ordinal).ToList();
        var unexplained = outside.Where(name => !OutOfHistory.ContainsKey(name)).ToList();
        unexplained.ShouldBeEmpty(
            "these mapped types are not in the change history: make them IAuditable (or IAuditChild), or "
            + "list them here with the reason a change to them needs no record: " + string.Join(", ", unexplained));

        var stale = OutOfHistory.Keys.Where(name => !outside.Contains(name)).ToList();
        stale.ShouldBeEmpty("listed as out of the history, but in it or no longer mapped: " + string.Join(", ", stale));
    }

    // ---- 2. every write that bypasses the save is a listed decision

    private const string Processing =
        "processing state a background job writes about its own work; the act that started it is recorded";
    private const string VersionStamp =
        "moves a row's version so that a writer holding the old one is refused; nothing a person changed";
    private const string Bookkeeping = "bookkeeping kept out of the history on purpose, said beside the statement";
    private const string TestData =
        "the test-data generator writing or taking back rows it made itself, which no person wrote";

    /// <summary>
    /// Per file: how many statements go round the save onto a table in the history, how many of
    /// those stage their own history rows beside them (<c>BulkWriteHistory</c>, or rows written by
    /// hand), and why the rest need none.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, (int Recorded, int Unrecorded, string? Reason)> BypassingTheSave =
        new Dictionary<string, (int, int, string?)>
        {
            ["server/src/SilexGis.Api/Auth/AccessKeyAuthentication.cs"] = (0, 1, Bookkeeping + ": when a key was last used"),
            ["server/src/SilexGis.Api/Features/Cabinets/CabinetEndpoints.cs"] = (1, 0, null),
            ["server/src/SilexGis.Api/Features/Cavers/CaverEndpoints.cs"] = (1, 0, null),
            ["server/src/SilexGis.Api/Features/Caves/SurveyModelEndpoints.cs"] = (1, 0, null),
            ["server/src/SilexGis.Api/Features/CavingGroups/CavingGroupEndpoints.cs"] = (1, 0, null),
            ["server/src/SilexGis.Api/Features/Import/TermRuleEndpoints.cs"] = (1, 0, null),
            ["server/src/SilexGis.Api/Features/MapViews/MapViewEndpoints.cs"] = (2, 0, null),
            ["server/src/SilexGis.Api/Features/Permissions/ExpeditionSharingEndpoints.cs"] = (0, 1, "stamps when a camp's sharing was last applied to a rule it wrote; the sharing change itself is recorded"),
            ["server/src/SilexGis.Api/Features/ResLinks/ResLinkSharedPieces.cs"] = (0, 1, VersionStamp + ", taken as a row lock before a link's members are written"),
            ["server/src/SilexGis.Api/Features/Review/UploadReviewEndpoints.cs"] = (1, 0, null),
            ["server/src/SilexGis.Api/Features/Sync/SyncPeopleSection.cs"] = (0, 1, Bookkeeping + ": when a phone last named a person it already knew"),
            ["server/src/SilexGis.Api/Features/TripLogs/TripInvitationEndpoints.cs"] = (0, 1, VersionStamp),
            ["server/src/SilexGis.Api/Features/TripLogs/TripLogWriteEndpoints.cs"] = (0, 1, VersionStamp),
            ["server/src/SilexGis.Api/Features/TripTracking/TrackingRosterTimesEndpoints.cs"] = (0, 1, VersionStamp),
            ["server/src/SilexGis.Api/Features/TripTracking/TripTrackingEndpoints.cs"] = (0, 1, VersionStamp),
            ["server/src/SilexGis.Infrastructure/Documents/DocumentWriteService.cs"] = (3, 0, null),
            ["server/src/SilexGis.Infrastructure/Documents/GeneratedWriteUpCleanup.cs"] = (1, 0, null),
            ["server/src/SilexGis.Infrastructure/Documents/PolymorphicRowCleanup.cs"] = (4, 0, null),
            ["server/src/SilexGis.Infrastructure/Features/CenterlineLengthRepair.cs"] = (0, 1, "a maintenance command recomputing a length " + Derived),
            ["server/src/SilexGis.Infrastructure/Features/DiscoveryYearBackfill.cs"] = (0, 1, "a start-up pass recomputing the year read off a discovery text, which is in the history itself"),
            ["server/src/SilexGis.Infrastructure/Features/FeatureDerivedStateRepair.cs"] = (0, 1, "a maintenance command recomputing state " + Derived),
            ["server/src/SilexGis.Infrastructure/Features/FeatureWriteService.cs"] = (4, 1, "a row lock taken by writing a value onto itself; the removal that follows is recorded"),
            ["server/src/SilexGis.Infrastructure/Import/HeldFileImport.cs"] = (0, 1, "a running count on an import's own record; every line it counts is recorded"),
            ["server/src/SilexGis.Infrastructure/Import/ImportCommitService.cs"] = (4, 0, null),
            ["server/src/SilexGis.Infrastructure/Import/SpeleolocTripImportCommitService.cs"] = (1, 1, "an import's own record pointed at the trip it made, whose making is recorded"),
            ["server/src/SilexGis.Infrastructure/Import/UploadReviewService.cs"] = (0, 1, "a running count on an import's own record; every line it counts is recorded"),
            ["server/src/SilexGis.Infrastructure/Jobs/CavePotentialRunHandler.cs"] = (0, 1, Processing),
            ["server/src/SilexGis.Infrastructure/Jobs/TerrainFlowRunHandler.cs"] = (0, 1, Processing),
            ["server/src/SilexGis.Infrastructure/Jobs/DocumentConversionHandler.cs"] = (0, 1, Processing),
            ["server/src/SilexGis.Infrastructure/Jobs/DocumentPurgeHandler.cs"] = (3, 0, null),
            ["server/src/SilexGis.Infrastructure/Jobs/GeofileImportHandler.cs"] = (0, 1, Processing),
            ["server/src/SilexGis.Infrastructure/Jobs/MapSheetHandlers.cs"] = (0, 2, Processing),
            ["server/src/SilexGis.Infrastructure/Jobs/RasterCogHandler.cs"] = (0, 1, Processing),
            ["server/src/SilexGis.Infrastructure/Jobs/SurveyCompilationHandler.cs"] = (0, 1, Processing),
            ["server/src/SilexGis.Infrastructure/Jobs/SurveyGraphHandler.cs"] = (0, 1, Processing),
            ["server/src/SilexGis.Infrastructure/Jobs/SurveyMeshHandler.cs"] = (0, 1, Processing),
            ["server/src/SilexGis.Infrastructure/Jobs/TerrainSearchHandler.cs"] = (0, 1, Processing),
            ["server/src/SilexGis.Infrastructure/Jobs/SurveyUploadPipelineHandler.cs"] = (0, 2, Processing),
            ["server/src/SilexGis.Infrastructure/Jobs/TerrainDerivativeHandler.cs"] = (0, 1, Processing),
            ["server/src/SilexGis.Infrastructure/Jobs/TextExtractionHandler.cs"] = (0, 1, Processing),
            ["server/src/SilexGis.Infrastructure/Jobs/TripCalloutSweepHandler.cs"] = (1, 2, "stamps that a plan reminder went out; the message sent is its record"),
            ["server/src/SilexGis.Infrastructure/Jobs/TripPurgeHandler.cs"] = (0, 1, "a row lock taken by writing a value onto itself; the removal that follows is recorded"),
            ["server/src/SilexGis.Infrastructure/Pipelines/Workers/WorkerRegistry.cs"] = (0, 1, Bookkeeping + ": why a build worker's last claim left steps for others"),
            ["server/src/SilexGis.Infrastructure/Pipelines/Workers/WorkerTasksSql.cs"] = (0, 2, Bookkeeping + ": what a build worker's own calls say of it, and when it last called"),
            ["server/src/SilexGis.Infrastructure/Scans/PointCloudProcessing.cs"] = (0, 2, Processing),
            ["server/src/SilexGis.Infrastructure/Scans/ScanSurfaceSaving.cs"] = (0, 1, Processing),
            ["server/src/SilexGis.Infrastructure/Surveys/SurveyModelCurrency.cs"] = (2, 0, null),
            ["server/src/SilexGis.Infrastructure/Surveys/SurveyModelReading.cs"] = (0, 2, Processing),
            ["server/src/SilexGis.Infrastructure/Surveys/SurveyUploadArtefactStore.cs"] = (0, 1, Processing),
            ["server/src/SilexGis.Infrastructure/Surveys/SurveyUploadWrites.cs"] = (0, 10, Processing),
            ["server/src/SilexGis.Infrastructure/Terrain/TerrainBuildWrites.cs"] = (0, 6, Processing),
            ["server/src/SilexGis.Infrastructure/TestData/TestDataActivityRemoval.cs"] = (0, 2, TestData),
            ["server/src/SilexGis.Infrastructure/TestData/TestDataDocumentsWriter.cs"] = (0, 1, TestData),
            ["server/src/SilexGis.Infrastructure/TestData/TestDataGeodataRemoval.cs"] = (0, 11, TestData),
            ["server/src/SilexGis.Infrastructure/TestData/TestDataPeopleRemoval.cs"] = (0, 19, TestData),
            ["server/src/SilexGis.Infrastructure/TestData/TestDataRemoval.cs"] = (0, 1, TestData),
            ["server/src/SilexGis.Infrastructure/TestData/TestDataUndergroundRemoval.cs"] = (0, 5, TestData),
            ["server/src/SilexGis.Infrastructure/Trips/TripLogWriteService.cs"] = (6, 0, null),
            ["server/src/SilexGis.Infrastructure/Trips/TripRecordingConverter.cs"] = (1, 0, null),
        };

    [Fact]
    public void Every_write_that_bypasses_the_save_on_a_history_table_is_recorded_or_listed()
    {
        using var context = new DesignTimeDbContextFactory().CreateDbContext([]);
        // A set is named by its property (db.TripLogs) or by its type (db.Set<TripLog>()).
        var sets = typeof(SilexGisDbContext).GetProperties()
            .Where(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>))
            .Select(p => (p.Name, Type: p.PropertyType.GetGenericArguments()[0]))
            .ToList();
        var setTypes = sets.Select(s => (s.Name, s.Type))
            .Concat(context.Model.GetEntityTypes().Select(e => (e.ClrType.Name, Type: e.ClrType)))
            .DistinctBy(s => s.Name)
            .ToDictionary(s => s.Name, s => s.Type, StringComparer.Ordinal);
        var historyTables = context.Model.GetEntityTypes()
            .Where(e => InHistory(e.ClrType) && e.GetTableName() is not null)
            .Select(e => e.GetTableName()!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var bulk = new Regex(@"\.Execute(?:Update|Delete)(?:Async)?\s*\(");
        var setName = new Regex(@"\.(?:Set<(\w+)>\s*\(\s*\)|(\w+))");
        var rawWrite = new Regex(
            $@"\b(?:update\s+(?:only\s+)?|delete\s+from\s+(?:only\s+)?)""?(?:{string.Join('|', historyTables.Select(Regex.Escape))})""?\b",
            RegexOptions.IgnoreCase);

        var sources = TripSoftDeleteGuardTests.Sources().ToDictionary(s => s.File, s => s.Source, StringComparer.Ordinal);
        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (file, source) in sources)
        {
            var (code, literals) = CSharpText.Split(source);
            var count = 0;
            foreach (var statement in code.Split(';').Where(s => bulk.IsMatch(s)))
            {
                // The table a chained statement writes is the first set it names.
                var target = setName.Matches(statement)
                    .Select(m => setTypes.GetValueOrDefault(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value))
                    .FirstOrDefault(type => type is not null);
                if (target is not null && InHistory(target))
                {
                    count++;
                }
            }

            count += literals.Sum(literal => rawWrite.Matches(literal).Count);
            if (count > 0)
            {
                found[file] = count;
            }
        }

        // The fixture half: statements known to exist on both sides are found.
        found.ShouldContainKey("server/src/SilexGis.Infrastructure/Features/FeatureWriteService.cs");
        found.ShouldContainKey("server/src/SilexGis.Api/Auth/AccessKeyAuthentication.cs");

        var problems = new List<string>();
        foreach (var (file, count) in found.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (!BypassingTheSave.TryGetValue(file, out var listed))
            {
                problems.Add($"{file}: {count} not listed");
                continue;
            }

            if (listed.Recorded + listed.Unrecorded != count)
            {
                problems.Add($"{file}: {count} found, {listed.Recorded}+{listed.Unrecorded} listed");
            }

            if (listed.Unrecorded > 0 && string.IsNullOrWhiteSpace(listed.Reason))
            {
                problems.Add($"{file}: unrecorded statements with no reason");
            }

            if (listed.Recorded > 0
                && !sources[file].Contains("BulkWriteHistory.", StringComparison.Ordinal)
                && !sources[file].Contains("AuditEntry", StringComparison.Ordinal))
            {
                problems.Add($"{file}: listed as recorded, but stages no history row");
            }
        }

        problems.ShouldBeEmpty(
            "a statement that goes round the save onto a table in the change history writes nothing there. "
            + "Stage the rows it should leave (BulkWriteHistory), or list it here with the reason none is "
            + "owed — and when a count moves, look at the statement that moved it: " + string.Join("; ", problems));

        var stale = BypassingTheSave.Keys.Where(file => !found.ContainsKey(file)).ToList();
        stale.ShouldBeEmpty("listed, but no such statement is left: " + string.Join("; ", stale));
    }

    private static bool InHistory(Type type) =>
        typeof(IAuditable).IsAssignableFrom(type) || typeof(IAuditChild).IsAssignableFrom(type);
}
