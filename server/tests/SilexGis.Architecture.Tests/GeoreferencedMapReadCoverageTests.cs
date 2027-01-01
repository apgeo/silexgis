// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using Shouldly;

namespace SilexGis.Architecture.Tests;

/// <summary>
/// A map sheet or a raster tied to a cave is drawn over the cave's ground: whoever may not place the
/// cave must not be shown it, by any path — not its footprint, its placement, its picture, what is
/// attached to it, its history or its rules. That rule has one home, <c>GeoreferencedMapReads</c>; these
/// tests hold every other reader of the maps' table to it, as <see cref="GeofileReadCoverageTests"/>
/// does for vector layers.
/// </summary>
/// <remarks>
/// The four lists and what each holds shut are described on <see cref="TiedRowReadGuard"/>. A new reader
/// is a red test, and the answer is to read through <c>GeoreferencedMapReads</c>, or to list the file
/// here with the reason it answers no caller anything the rule would withhold — never an entry without
/// one.
/// </remarks>
public class GeoreferencedMapReadCoverageTests
{
    private const string Reads = "server/src/SilexGis.Infrastructure/Geodata/GeoreferencedMapReads.cs";
    private const string Seeding = "writes or removes generated test data";

    /// <summary>The files that read the set themselves, each with how often and why that is safe.</summary>
    private static readonly IReadOnlyDictionary<string, Listed> ReadsTheSet = new Dictionary<string, Listed>
    {
        [Reads] = new(10, "the rule itself"),
        ["server/src/SilexGis.Infrastructure/Geodata/CaveTies.cs"] =
            new(1, "the purge's clean-up: removes the sheets a repository wrote for caves being purged; answers nobody"),
        ["server/src/SilexGis.Infrastructure/Geodata/GeoreferencedMapSources.cs"] =
            new(1, "adds a new map; the replace takes the row its caller already holds"),
        ["server/src/SilexGis.Infrastructure/Pipelines/Publishing/MapSheetSlotWriter.cs"] =
            new(3, "a publication's writer: reads only the sheet its own slot names, to write it, and answers nobody"),
        ["server/src/SilexGis.Infrastructure/Pipelines/Publishing/SlotCaves.cs"] =
            new(1, "marks the sheets a repository's slots name with the caves they are judged by; answers nobody"),
        ["server/src/SilexGis.Infrastructure/Jobs/RasterCogHandler.cs"] =
            new(2, "the raster job: reads the map it converts, and answers nobody"),
        ["server/src/SilexGis.Infrastructure/Jobs/MapSheetHandlers.cs"] =
            new(4, "the drawing and placing jobs: read the sheet they draw, and answer nobody"),
        ["server/src/SilexGis.Infrastructure/Filters/GeoreferencedMapFilterWorld.cs"] =
            new(1, "its rows feed only the base class's visibility, which the world replaces with the rule"),
        ["server/src/SilexGis.Api/Features/Permissions/AccessEntryMapping.cs"] =
            new(2, "whether a rule's anchor exists and its access columns, to decide whether the rule may be saved; no row or name is answered"),
        ["server/src/SilexGis.Api/Features/Users/UserDeleteBlockers.cs"] =
            new(1, "counts an account's own maps before the account is removed; a count, to an administrator"),
        ["server/src/SilexGis.Infrastructure/Documents/DocumentWriteService.cs"] =
            new(1, "whether a stored file is still a map's before it is removed; yes or no, to the clean-up"),
        ["server/src/SilexGis.Infrastructure/Documents/DocumentDeletionService.cs"] =
            new(1, "whether a stored file is still a map's before it is removed; yes or no, to the clean-up"),
        ["server/src/SilexGis.Infrastructure/Features/FeatureIntegrityVerifier.cs"] =
            new(1, "the nightly check that what attachments name exists; ids, to the administrators' report"),
        ["server/src/SilexGis.Infrastructure/Permissions/CaveDeniedDocuments.cs"] =
            new(3, "which documents a map's caves withhold from a person one of them is denied to; it only takes away, and answers no map"),
        ["server/src/SilexGis.Infrastructure/Persistence/SilexGisDbContext.cs"] = new(1, "declares the set"),
        ["server/src/SilexGis.Infrastructure/TestData/TestDataRemoval.cs"] =
            new(1, "which caves generated test data may not remove because a map is tied to them; answers nobody"),
        ["server/src/SilexGis.Infrastructure/TestData/TestDataGeodataWriter.cs"] = new(2, Seeding),
        ["server/src/SilexGis.Infrastructure/TestData/TestDataGeodataRemoval.cs"] = new(2, Seeding),
        ["server/src/SilexGis.Domain/TestData/TestDataProfileRules.cs"] = new(1, "a test-data profile's number of maps, not the set"),
    };

    /// <summary>The files that name the entity type — by <c>Find&lt;T&gt;</c>, <c>typeof(T)</c> — each with why that is safe.</summary>
    private static readonly IReadOnlyDictionary<string, Listed> NamesTheType = new Dictionary<string, Listed>
    {
        ["server/src/SilexGis.Infrastructure/Permissions/AccessAnchors.cs"] =
            new(1, "which access domain rules anchored on a map belong to; reads no row"),
        ["server/src/SilexGis.Api/Features/Permissions/AccessEntryMapping.cs"] =
            new(1, "the key of the anchor reader above; the reader answers no row or name"),
        ["server/src/SilexGis.Api/Features/Users/UserDeleteBlockers.cs"] =
            new(1, "the blocker's kind, for the count above"),
    };

    /// <summary>The files that name the table in a string, each with why that is safe.</summary>
    private static readonly IReadOnlyDictionary<string, Listed> NamesTheTable = new Dictionary<string, Listed>
    {
        ["server/src/SilexGis.Infrastructure/Geodata/GeoreferencedMapSql.cs"] =
            new(1, "the row lock a replace or a publication takes on a sheet it already holds"),
        ["server/src/SilexGis.Infrastructure/Filters/PositionMembershipSql.cs"] =
            new(1, "answers the ids whose footprint meets a condition; the map world only ever intersects them with the rule's rows"),
        ["server/src/SilexGis.Api/Common/ConcurrencySql.cs"] =
            new(1, "the version column of a row the route has already read through the rule"),
        ["server/src/SilexGis.Api/Features/Users/UserDeleteBlockers.cs"] = new(1, "the blocker's label, not a statement"),
        ["server/src/SilexGis.Infrastructure/Persistence/Configurations/GeoreferencedMapConfiguration.cs"] = new(1, "maps the table"),
        ["server/src/SilexGis.Domain/TestData/TestDataTables.cs"] = new(1, "the test-data generator's table list"),
        ["server/src/SilexGis.Domain/TestData/TestDataContent.cs"] = new(1, "how many there are, asked before test data is generated beside them"),
        ["server/src/SilexGis.Infrastructure/TestData/TestDataCoverageSql.cs"] = new(2, "counts generated test data"),
        ["server/src/SilexGis.Infrastructure/TestData/TestDataBackdateSql.cs"] = new(2, "dates generated test data"),
        ["server/src/SilexGis.Infrastructure/TestData/TestDataGeodataRemoval.cs"] = new(1, Seeding),
        ["server/src/SilexGis.Infrastructure/TestData/TestDataSession.cs"] = new(1, "the generator's own table list"),
    };

    /// <summary>The doors into a map's rows by kind and id, and the files that may name each.</summary>
    private static readonly IReadOnlyList<(Regex Door, IReadOnlyDictionary<string, string> Files)> Doors =
    [
        (new Regex(@"\bFootprintTable\s*\.\s*GeoreferencedMaps\b", RegexOptions.CultureInvariant), new Dictionary<string, string>
        {
            ["server/src/SilexGis.Infrastructure/Filters/PositionMembershipSql.cs"] = "the footprint statement itself",
            ["server/src/SilexGis.Infrastructure/Filters/GeoreferencedMapFilterWorld.cs"] = "intersects the ids with the rule's rows",
        }),
        (new Regex(@"\bNotificationTargetKind\s*\.\s*GeoreferencedMap\b", RegexOptions.CultureInvariant), new Dictionary<string, string>
        {
            ["server/src/SilexGis.Infrastructure/Notifications/NotificationReadability.cs"] = "loads a notice's maps through the rule, for the reader",
            ["server/src/SilexGis.Api/Features/Notifications/NotificationTargets.cs"] = "the page a notice about a map leads to; reads no row",
            ["server/src/SilexGis.Infrastructure/Jobs/ProcessingJobWorker.cs"] = "names a map as a job notice's subject; the notice is read through NotificationReadability",
            ["server/src/SilexGis.Api/Features/Permissions/ObjectAccessEndpoints.cs"] = "names a map as a rule notice's subject, after resolving it through the rule",
        }),
        (new Regex(@"\bAttachedEntityType\s*\.\s*GeoreferencedMap\b", RegexOptions.CultureInvariant), new Dictionary<string, string>
        {
            ["server/src/SilexGis.Domain/Entities/Attachment.cs"] = "the vocabulary: the kind's name and the entity it stands for",
            ["server/src/SilexGis.Api/Common/AttachmentTargets.cs"] = "which kinds may be attached to; reads no row",
            ["server/src/SilexGis.Infrastructure/Geodata/LayerRemoval.cs"] = "removes what points at a map its caller chose through the rule",
            ["server/src/SilexGis.Api/Features/Permissions/ObjectAccessEndpoints.cs"] = "the rules of a map resolved through the rule",
            ["server/src/SilexGis.Infrastructure/Documents/FileAccessRules.cs"] = "reach through a map, decided through the rule",
            ["server/src/SilexGis.Infrastructure/Geodata/CaveTies.cs"] = "removes what points at a sheet the purge removes",
            ["server/src/SilexGis.Infrastructure/Permissions/CaveDeniedDocuments.cs"] = "withholds what hangs on a denied cave's map; answers no map",
            ["server/src/SilexGis.Infrastructure/Permissions/PhotoPositionDisclosure.cs"] = "which kinds guard a photograph's position; reads no row",
            ["server/src/SilexGis.Infrastructure/Features/FeatureIntegrityVerifier.cs"] = "the nightly check that what attachments name exists",
        }),
        (new Regex(@"\bAnchorReaders\b", RegexOptions.CultureInvariant), new Dictionary<string, string>
        {
            ["server/src/SilexGis.Api/Features/Permissions/AccessEntryMapping.cs"] = "the readers themselves, asked only to save a rule",
        }),
    ];

    // A read of the set, by whatever name the context goes under, plainly or as a set asked for by its
    // type; the enums and the namespace that spell the same word are not the set.
    private static readonly Regex SetRead = new(
        @"(?<!\b(?:AccessDomain|VersionedTable|FootprintTable|Features)\s*)\.\s*GeoreferencedMaps\b"
        + @"|\bSet\s*<\s*(?:[\w.]*\.)?GeoreferencedMap\s*>",
        RegexOptions.CultureInvariant);

    // The entity type named where it reads a row (a find) or stands for the table (a type token).
    private static readonly Regex TypeRead = new(
        @"\bFind(?:Async)?\s*<\s*(?:[\w.]*\.)?GeoreferencedMap\s*>|\btypeof\s*\(\s*(?:[\w.]*\.)?GeoreferencedMap\s*\)",
        RegexOptions.CultureInvariant);

    private static readonly Regex TableName = new(@"(?<![\w/])georeferenced_maps(?![\w/])", RegexOptions.CultureInvariant);

    [Fact]
    public void No_file_outside_the_list_reads_the_maps_set()
    {
        var found = TiedRowReadGuard.CodeMatches(SetRead);

        // The scan sees real reads: the rule itself, and a job known to read the set.
        found.ShouldContainKey(Reads);
        found.ShouldContainKey("server/src/SilexGis.Infrastructure/Jobs/MapSheetHandlers.cs");

        TiedRowReadGuard.ShouldMatchTheList(found, ReadsTheSet,
            "a map tied to a cave is withheld from whoever may not place the cave; read the maps through "
            + "GeoreferencedMapReads, or list the file here with the reason it answers no caller what the rule withholds");
    }

    [Fact]
    public void No_file_outside_the_list_names_the_maps_type()
    {
        var found = TiedRowReadGuard.CodeMatches(TypeRead);
        found.ShouldContainKey("server/src/SilexGis.Infrastructure/Permissions/AccessAnchors.cs");
        TiedRowReadGuard.ShouldMatchTheList(found, NamesTheType,
            "a find or a type token reads the maps past GeoreferencedMapReads: read them through it, or list the "
            + "file here with the reason it answers no caller what the rule withholds");
    }

    [Fact]
    public void No_file_outside_the_list_names_the_maps_table_in_a_string()
    {
        var found = TiedRowReadGuard.LiteralMatches(TableName);
        found.ShouldContainKey("server/src/SilexGis.Infrastructure/Geodata/GeoreferencedMapSql.cs");
        TiedRowReadGuard.ShouldMatchTheList(found, NamesTheTable,
            "a statement written by hand does not pass through GeoreferencedMapReads: read the maps through it, "
            + "or list the file here with the reason the statement answers no caller what the rule withholds");
    }

    [Fact]
    public void No_file_outside_the_list_names_a_door_into_the_maps_rows()
    {
        foreach (var (door, files) in Doors)
        {
            TiedRowReadGuard.ShouldMatchTheDoors(door, files,
                "a door into a map's rows by kind and id; reach the map through GeoreferencedMapReads, or list the "
                + "file here with the reason it answers no caller what the rule withholds");
        }
    }

    [Fact]
    public void No_migration_makes_a_view_function_or_trigger_over_the_maps()
    {
        var routines = TiedRowReadGuard.StoredRoutines();
        routines.ShouldNotBeEmpty("the scan reads the migrations' statements");
        var anyCase = new Regex(TableName.ToString(), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        routines.Where(r => anyCase.IsMatch(r.Statement)).Select(r => r.File).Distinct().ToList().ShouldBeEmpty();
    }
}
