// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using Shouldly;

namespace SilexGis.Architecture.Tests;

/// <summary>
/// A vector layer tied to a cave is the cave's outline: whoever may not place the cave must not be
/// shown it, by any path. That rule has one home, <c>GeofileReads</c>; these tests hold every other
/// reader of the layers' tables to it.
/// </summary>
/// <remarks>
/// <para>
/// A layer is read in many places — its routes, the map, the exports, the filters, the staged import,
/// the reach to what is attached to it — and several of them write SQL by hand, where the table is
/// only a string. So the list is held shut four ways (<see cref="TiedRowReadGuard"/>): the files that
/// read the two sets, the files that name the two entity types, the files that name the two tables in
/// a string, and the files that name a door into the rows. Every entry pins how many reads the file
/// holds, so a second read in a listed file is seen as a read in a new one is.
/// </para>
/// <para>
/// Each listed file carries the reason it may read the tables without the rule. A new reader is a red
/// test, and the answer is to read through <c>GeofileReads</c>, or to list the file here with the
/// reason it answers no caller anything the rule would withhold — never an entry without one.
/// </para>
/// </remarks>
public class GeofileReadCoverageTests
{
    private const string Reads = "server/src/SilexGis.Infrastructure/Geodata/GeofileReads.cs";
    private const string Ties = "server/src/SilexGis.Infrastructure/Geodata/CaveTies.cs";
    private const string Seeding = "writes or removes generated test data";

    /// <summary>The files that read the sets themselves, each with how often and why that is safe.</summary>
    private static readonly IReadOnlyDictionary<string, Listed> ReadsTheSets = new Dictionary<string, Listed>
    {
        [Reads] = new(11, "the rule itself"),
        [Ties] = new(1, "the purge's clean-up: removes the layers a repository wrote for caves being purged; answers nobody"),
        ["server/src/SilexGis.Infrastructure/Geodata/GeofileSources.cs"] =
            new(1, "adds a new layer, or reads again the one row its caller already holds; answers nothing"),
        ["server/src/SilexGis.Infrastructure/Pipelines/Publishing/VectorLayerSlotWriter.cs"] =
            new(3, "a publication's writer: reads only the layers its repository's slots name, to write them, and answers nobody"),
        ["server/src/SilexGis.Infrastructure/Pipelines/Publishing/SlotCaves.cs"] =
            new(1, "marks the layers a repository's slots name with the caves they are judged by; answers nobody"),
        ["server/src/SilexGis.Infrastructure/Jobs/GeofileImportHandler.cs"] =
            new(5, "the import job: reads the layer it imports, replaces its rows or its file, and says on it why it could not"),
        ["server/src/SilexGis.Infrastructure/Import/ImportCandidateService.cs"] =
            new(1, "reads the rows of a layer its caller chose through the rule (the staged import's routes, the held review, the confirmation job)"),
        ["server/src/SilexGis.Infrastructure/Import/ImportCommitService.cs"] =
            new(1, "reads the rows of a layer its caller chose through the rule (the staged import's routes, the held review, the confirmation job)"),
        ["server/src/SilexGis.Infrastructure/Import/ImportSql.cs"] =
            new(1, "counts the rows of a layer its caller chose through the rule"),
        ["server/src/SilexGis.Infrastructure/Filters/GeofileFilterWorld.cs"] =
            new(1, "its rows feed only the base class's visibility, which the world replaces with the rule"),
        ["server/src/SilexGis.Api/Features/Permissions/AccessEntryMapping.cs"] =
            new(2, "whether a rule's anchor exists and its access columns, to decide whether the rule may be saved; no row or name is answered"),
        ["server/src/SilexGis.Api/Features/Users/UserDeleteBlockers.cs"] =
            new(1, "counts an account's own layers before the account is removed; a count, to an administrator"),
        ["server/src/SilexGis.Infrastructure/Jobs/AccountDataExportHandler.cs"] =
            new(1, "a person's own layers, in their own export; each named only when the rule shows it to them"),
        ["server/src/SilexGis.Infrastructure/Documents/DocumentWriteService.cs"] =
            new(1, "whether a stored file is still a layer's before it is removed; yes or no, to the clean-up"),
        ["server/src/SilexGis.Infrastructure/Documents/DocumentDeletionService.cs"] =
            new(1, "whether a stored file is still a layer's before it is removed; yes or no, to the clean-up"),
        ["server/src/SilexGis.Infrastructure/Features/FeatureIntegrityVerifier.cs"] =
            new(1, "the nightly check that what attachments name exists; ids, to the administrators' report"),
        ["server/src/SilexGis.Infrastructure/Permissions/CaveDeniedDocuments.cs"] =
            new(3, "which documents a layer's cave withholds from a person the cave is denied to; it only takes away, and answers no layer"),
        ["server/src/SilexGis.Infrastructure/Persistence/SilexGisDbContext.cs"] = new(2, "declares the sets"),
        ["server/src/SilexGis.Infrastructure/TestData/TestDataGeodataWriter.cs"] = new(6, Seeding),
        ["server/src/SilexGis.Infrastructure/TestData/TestDataGeodataRemoval.cs"] = new(3, Seeding),
        ["server/src/SilexGis.Domain/TestData/TestDataProfileRules.cs"] = new(1, "a test-data profile's number of layers, not the set"),
    };

    /// <summary>The files that name the entity types — by <c>Find&lt;T&gt;</c>, <c>typeof(T)</c> — each with why that is safe.</summary>
    private static readonly IReadOnlyDictionary<string, Listed> NamesTheTypes = new Dictionary<string, Listed>
    {
        ["server/src/SilexGis.Infrastructure/Permissions/AccessAnchors.cs"] =
            new(1, "which access domain rules anchored on a layer belong to; reads no row"),
        ["server/src/SilexGis.Api/Features/Permissions/AccessEntryMapping.cs"] =
            new(1, "the key of the anchor reader above; the reader answers no row or name"),
        ["server/src/SilexGis.Api/Features/Users/UserDeleteBlockers.cs"] =
            new(1, "the blocker's kind, for the count above"),
    };

    /// <summary>The files that name the tables in a string, each with why that is safe.</summary>
    private static readonly IReadOnlyDictionary<string, Listed> NamesTheTables = new Dictionary<string, Listed>
    {
        ["server/src/SilexGis.Infrastructure/Geodata/GeodataSql.cs"] =
            new(3, "the import's own statements: the bulk insert, its statistics, and the row lock taken before a re-read or a replace"),
        ["server/src/SilexGis.Infrastructure/Import/ImportSql.cs"] =
            new(1, "scans the rows of a layer its caller chose through the rule"),
        ["server/src/SilexGis.Infrastructure/Filters/PositionMembershipSql.cs"] =
            new(1, "answers the ids whose footprint meets a condition; the geofile world only ever intersects them with the rule's rows"),
        ["server/src/SilexGis.Api/Common/ConcurrencySql.cs"] =
            new(1, "the version column of a row the route has already read through the rule"),
        ["server/src/SilexGis.Api/Features/Export/ExportEndpoints.cs"] =
            new(2, "the export's file name and the audit's kind, not a statement"),
        ["server/src/SilexGis.Api/Features/Users/UserDeleteBlockers.cs"] = new(1, "the blocker's label, not a statement"),
        ["server/src/SilexGis.Infrastructure/Persistence/Configurations/GeodataConfigurations.cs"] = new(2, "maps the tables"),
        ["server/src/SilexGis.Domain/TestData/TestDataTables.cs"] = new(2, "the test-data generator's table list"),
        ["server/src/SilexGis.Domain/TestData/TestDataContent.cs"] = new(2, "how many there are, asked before test data is generated beside them"),
        ["server/src/SilexGis.Domain/TestData/TestDataProfileRules.cs"] = new(1, "a test-data profile's label"),
        ["server/src/SilexGis.Infrastructure/TestData/TestDataCoverageSql.cs"] = new(2, "counts generated test data"),
        ["server/src/SilexGis.Infrastructure/TestData/TestDataBackdateSql.cs"] = new(2, "dates generated test data"),
        ["server/src/SilexGis.Infrastructure/TestData/TestDataGeodataRemoval.cs"] = new(1, Seeding),
        ["server/src/SilexGis.Infrastructure/TestData/TestDataSession.cs"] = new(1, "the generator's own table list"),
    };

    /// <summary>
    /// The doors into a layer's rows by kind and id, and the files that may name each: a public member of
    /// a file that reads the tables is a reader the set scan does not see, so whoever reaches through one
    /// is listed as a reader is.
    /// </summary>
    private static readonly IReadOnlyList<(Regex Door, IReadOnlyDictionary<string, string> Files)> Doors =
    [
        (new Regex(@"\bFootprintTable\s*\.\s*Geofiles\b", RegexOptions.CultureInvariant), new Dictionary<string, string>
        {
            ["server/src/SilexGis.Infrastructure/Filters/PositionMembershipSql.cs"] = "the footprint statement itself",
            ["server/src/SilexGis.Infrastructure/Filters/GeofileFilterWorld.cs"] = "intersects the ids with the rule's rows",
        }),
        (new Regex(@"\bNotificationTargetKind\s*\.\s*Geofile\b", RegexOptions.CultureInvariant), new Dictionary<string, string>
        {
            ["server/src/SilexGis.Infrastructure/Notifications/NotificationReadability.cs"] = "loads a notice's layers through the rule, for the reader",
            ["server/src/SilexGis.Api/Features/Notifications/NotificationTargets.cs"] = "the page a notice about a layer leads to; reads no row",
            ["server/src/SilexGis.Infrastructure/Jobs/ProcessingJobWorker.cs"] = "names a layer as a job notice's subject; the notice is read through NotificationReadability",
            ["server/src/SilexGis.Api/Features/Permissions/ObjectAccessEndpoints.cs"] = "names a layer as a rule notice's subject, after resolving it through the rule",
        }),
        (new Regex(@"\bAttachedEntityType\s*\.\s*Geofile\b", RegexOptions.CultureInvariant), new Dictionary<string, string>
        {
            ["server/src/SilexGis.Domain/Entities/Attachment.cs"] = "the vocabulary: the kind's name and the entity it stands for",
            ["server/src/SilexGis.Domain/ResLinks/ResLinkRules.cs"] = "which kinds a link may name; reads no row",
            ["server/src/SilexGis.Api/Common/AttachmentTargets.cs"] = "which kinds may be attached to; reads no row",
            ["server/src/SilexGis.Api/Common/Graph/GraphContract.cs"] = "the graph's vocabulary; reads no row",
            ["server/src/SilexGis.Api/Common/Targets/ResLinkTargetResolvers.cs"] = "resolves a link's layer through the rule",
            ["server/src/SilexGis.Api/Features/ResLinks/ResLinkProjection.cs"] = "counts a layer member only when the resolver above showed it",
            ["server/src/SilexGis.Infrastructure/Geodata/LayerRemoval.cs"] = "removes what points at a layer its caller chose through the rule",
            ["server/src/SilexGis.Api/Features/Map/MapEndpoints.cs"] = "photographs on layers the rule showed",
            ["server/src/SilexGis.Api/Features/Permissions/ObjectAccessEndpoints.cs"] = "the rules of a layer resolved through the rule",
            ["server/src/SilexGis.Infrastructure/Documents/FileAccessRules.cs"] = "reach through a layer, decided through the rule",
            ["server/src/SilexGis.Infrastructure/Geodata/CaveTies.cs"] = "removes what points at a layer the purge removes",
            ["server/src/SilexGis.Infrastructure/Permissions/CaveDeniedDocuments.cs"] = "withholds what hangs on a denied cave's layer; answers no layer",
            ["server/src/SilexGis.Infrastructure/Permissions/PhotoPositionDisclosure.cs"] = "which kinds guard a photograph's position; reads no row",
            ["server/src/SilexGis.Infrastructure/Features/FeatureIntegrityVerifier.cs"] = "the nightly check that what attachments name exists",
        }),
        (new Regex(@"\bImport(?:Candidate|Commit)Service\b|\bImportSql\b", RegexOptions.CultureInvariant), new Dictionary<string, string>
        {
            ["server/src/SilexGis.Infrastructure/Import/ImportCandidateService.cs"] = "the service itself",
            ["server/src/SilexGis.Infrastructure/Import/ImportCommitService.cs"] = "the service itself",
            ["server/src/SilexGis.Infrastructure/Import/ImportSql.cs"] = "the statements themselves",
            ["server/src/SilexGis.Infrastructure/Import/VectorHeldCandidates.cs"] = "the held review's candidates, of a layer the handler chose through the rule",
            ["server/src/SilexGis.Infrastructure/DependencyInjection.cs"] = "registers the services",
            ["server/src/SilexGis.Infrastructure/TerrainSearches/TerrainCandidateDecisions.cs"] = "undoes the batch its own search wrote, which came from no layer; reads no layer row",
            ["server/src/SilexGis.Api/Features/TerrainSearches/TerrainSearchEndpoints.cs"] = "names the refusal code of that undo; calls nothing",
            ["server/src/SilexGis.Infrastructure/Jobs/ImportCommitHandler.cs"] = "the confirmation job: the layer is chosen through the rule with the requester's context",
            ["server/src/SilexGis.Infrastructure/TestData/TestDataGeodataWriter.cs"] = Seeding,
            ["server/src/SilexGis.Api/Features/Import/StagedImportEndpoints.cs"] = "the staged import's routes: the layer is chosen through the rule",
            ["server/src/SilexGis.Api/Features/Import/ImportBatchEndpoints.cs"] = "a batch's undo; its layer's name read through the rule",
            ["server/src/SilexGis.Api/Features/Import/VectorHeldImportHandler.cs"] = "the held upload: the layer is chosen through the rule with the uploader's context",
        }),
        (new Regex(@"\bAnchorReaders\b", RegexOptions.CultureInvariant), new Dictionary<string, string>
        {
            ["server/src/SilexGis.Api/Features/Permissions/AccessEntryMapping.cs"] = "the readers themselves, asked only to save a rule",
        }),
    ];

    // A read of either set, by whatever name the context goes under, plainly or as a set asked for by
    // its type; the enums and the namespace that spell the same word are not sets.
    private static readonly Regex SetRead = new(
        @"(?<!\b(?:AccessDomain|VersionedTable|FootprintTable|Features)\s*)\.\s*(?:Geofiles|GeofileFeatures)\b"
        + @"|\bSet\s*<\s*(?:[\w.]*\.)?(?:Geofile|GeofileFeature)\s*>",
        RegexOptions.CultureInvariant);

    // The entity type named where it reads a row (a find) or stands for the table (a type token).
    private static readonly Regex TypeRead = new(
        @"\bFind(?:Async)?\s*<\s*(?:[\w.]*\.)?(?:Geofile|GeofileFeature)\s*>"
        + @"|\btypeof\s*\(\s*(?:[\w.]*\.)?(?:Geofile|GeofileFeature)\s*\)",
        RegexOptions.CultureInvariant);

    // The table names as a statement spells them; a route's path segment and an OpenAPI tag are not one.
    private static readonly Regex TableName = new(
        @"(?<![\w/])(?:geofiles|geofile_features)(?![\w/])", RegexOptions.CultureInvariant);

    [Fact]
    public void No_file_outside_the_list_reads_the_layers_sets()
    {
        var found = TiedRowReadGuard.CodeMatches(SetRead);

        // The scan sees real reads: the rule itself, and a statement known to be there.
        found.ShouldContainKey(Reads);
        found.ShouldContainKey("server/src/SilexGis.Infrastructure/Jobs/GeofileImportHandler.cs");

        TiedRowReadGuard.ShouldMatchTheList(found, ReadsTheSets,
            "a layer tied to a cave is withheld from whoever may not place the cave; read the layers through "
            + "GeofileReads, or list the file here with the reason it answers no caller what the rule withholds");
    }

    [Fact]
    public void No_file_outside_the_list_names_the_layers_types()
    {
        var found = TiedRowReadGuard.CodeMatches(TypeRead);
        found.ShouldContainKey("server/src/SilexGis.Infrastructure/Permissions/AccessAnchors.cs");
        TiedRowReadGuard.ShouldMatchTheList(found, NamesTheTypes,
            "a find or a type token reads the layers past GeofileReads: read them through it, or list the file "
            + "here with the reason it answers no caller what the rule withholds");
    }

    [Fact]
    public void No_file_outside_the_list_names_the_layers_tables_in_a_string()
    {
        var found = TiedRowReadGuard.LiteralMatches(TableName);

        // The scan reads the strings of real statements.
        found.ShouldContainKey("server/src/SilexGis.Infrastructure/Geodata/GeodataSql.cs");

        TiedRowReadGuard.ShouldMatchTheList(found, NamesTheTables,
            "a statement written by hand does not pass through GeofileReads: read the layers through it, or "
            + "list the file here with the reason the statement answers no caller what the rule withholds");
    }

    [Fact]
    public void No_file_outside_the_list_names_a_door_into_the_layers_rows()
    {
        foreach (var (door, files) in Doors)
        {
            TiedRowReadGuard.ShouldMatchTheDoors(door, files,
                "a door into a layer's rows by kind and id; reach the layer through GeofileReads, or list the file "
                + "here with the reason it answers no caller what the rule withholds");
        }
    }

    /// <summary>
    /// A view, function or trigger made by a migration would read the tables where none of the scans above
    /// looks. None does; one that did would have to be read through the rule's eyes before it is listed.
    /// </summary>
    [Fact]
    public void No_migration_makes_a_view_function_or_trigger_over_the_layers()
    {
        var routines = TiedRowReadGuard.StoredRoutines();
        routines.ShouldNotBeEmpty("the scan reads the migrations' statements");
        var anyCase = new Regex(TableName.ToString(), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        routines.Where(r => anyCase.IsMatch(r.Statement)).Select(r => r.File).Distinct().ToList().ShouldBeEmpty();
    }

    /// <summary>The one helper that reads a layer's rows takes a layer the rule answered, never a bare id.</summary>
    [Fact]
    public void The_rows_of_a_layer_are_read_from_a_layer_the_rule_answered()
    {
        var parameters = typeof(Infrastructure.Geodata.GeofileReads)
            .GetMethod(nameof(Infrastructure.Geodata.GeofileReads.FeaturesOf))!
            .GetParameters().Select(p => p.ParameterType).ToList();
        parameters.ShouldNotContain(typeof(Guid));
        parameters.ShouldContain(typeof(Domain.Entities.Geofile));
    }
}
