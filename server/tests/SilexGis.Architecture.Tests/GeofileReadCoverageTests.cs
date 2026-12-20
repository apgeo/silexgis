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
/// only a string. So the list is held shut two ways: no file outside the lists below reads the two
/// sets of the model, and no file outside them names the two tables in a string. A guard that matched
/// only the sets would not see the statements at all.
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

    /// <summary>The files that read the sets themselves, each with why that is safe.</summary>
    private static readonly IReadOnlyDictionary<string, string> ReadsTheSets = new Dictionary<string, string>
    {
        [Reads] = "the rule itself",
        ["server/src/SilexGis.Infrastructure/Geodata/GeofileSources.cs"] =
            "adds a new layer, or reads again the one row its caller already holds; answers nothing",
        ["server/src/SilexGis.Infrastructure/Pipelines/Publishing/VectorLayerSlotWriter.cs"] =
            "a publication's writer: reads only the layer its own slot names, to write it, and answers nobody",
        ["server/src/SilexGis.Infrastructure/Jobs/GeofileImportHandler.cs"] =
            "the import job: reads the layer it imports and replaces its rows",
        ["server/src/SilexGis.Infrastructure/Import/ImportCandidateService.cs"] =
            "reads the rows of a layer its caller chose through the rule (the staged import's routes, the held review, the confirmation job)",
        ["server/src/SilexGis.Infrastructure/Import/ImportCommitService.cs"] =
            "reads the rows of a layer its caller chose through the rule (the staged import's routes, the held review, the confirmation job)",
        ["server/src/SilexGis.Infrastructure/Import/ImportSql.cs"] =
            "counts the rows of a layer its caller chose through the rule",
        ["server/src/SilexGis.Infrastructure/Filters/GeofileFilterWorld.cs"] =
            "its rows feed only the base class's visibility, which the world replaces with the rule",
        ["server/src/SilexGis.Api/Features/Notifications/NotificationTargets.cs"] =
            "loads a notice's layers for the read walk; the readable set is then cut by the rule's withheld ids",
        ["server/src/SilexGis.Api/Features/Permissions/AccessEntryMapping.cs"] =
            "whether a rule's anchor exists and its access columns, to decide whether the rule may be saved; no row or name is answered",
        ["server/src/SilexGis.Api/Features/Users/UserDeleteBlockers.cs"] =
            "counts an account's own layers before the account is removed; a count, to an administrator",
        ["server/src/SilexGis.Infrastructure/Jobs/AccountDataExportHandler.cs"] =
            "a person's own layers, in their own export",
        ["server/src/SilexGis.Infrastructure/Documents/DocumentWriteService.cs"] =
            "whether a stored file is still a layer's before it is removed; yes or no, to the clean-up",
        ["server/src/SilexGis.Infrastructure/Documents/DocumentDeletionService.cs"] =
            "whether a stored file is still a layer's before it is removed; yes or no, to the clean-up",
        ["server/src/SilexGis.Infrastructure/Features/FeatureIntegrityVerifier.cs"] =
            "the nightly check that what attachments name exists; ids, to the administrators' report",
        ["server/src/SilexGis.Infrastructure/Persistence/SilexGisDbContext.cs"] = "declares the sets",
        ["server/src/SilexGis.Infrastructure/TestData/TestDataGeodataWriter.cs"] = "writes generated test data",
        ["server/src/SilexGis.Infrastructure/TestData/TestDataGeodataRemoval.cs"] = "removes generated test data",
        ["server/src/SilexGis.Domain/TestData/TestDataProfileRules.cs"] = "a test-data profile's number of layers, not the set",
    };

    /// <summary>The files that name the tables in a string, each with why that is safe.</summary>
    private static readonly IReadOnlyDictionary<string, string> NamesTheTables = new Dictionary<string, string>
    {
        ["server/src/SilexGis.Infrastructure/Geodata/GeodataSql.cs"] =
            "the import's own statements: the bulk insert, its statistics, and the row lock taken before a re-read or a replace",
        ["server/src/SilexGis.Infrastructure/Import/ImportSql.cs"] =
            "scans the rows of a layer its caller chose through the rule",
        ["server/src/SilexGis.Infrastructure/Filters/PositionMembershipSql.cs"] =
            "answers the ids whose footprint meets a condition; the geofile world only ever intersects them with the rule's rows",
        ["server/src/SilexGis.Api/Common/ConcurrencySql.cs"] =
            "the version column of a row the route has already read through the rule",
        ["server/src/SilexGis.Api/Features/Export/ExportEndpoints.cs"] =
            "the export's file name and the audit's kind, not a statement",
        ["server/src/SilexGis.Api/Features/Users/UserDeleteBlockers.cs"] = "the blocker's label, not a statement",
        ["server/src/SilexGis.Infrastructure/Persistence/Configurations/GeodataConfigurations.cs"] = "maps the tables",
        ["server/src/SilexGis.Domain/TestData/TestDataTables.cs"] = "the test-data generator's table list",
        ["server/src/SilexGis.Domain/TestData/TestDataProfileRules.cs"] = "a test-data profile's label",
        ["server/src/SilexGis.Infrastructure/TestData/TestDataCoverageSql.cs"] = "counts generated test data",
        ["server/src/SilexGis.Infrastructure/TestData/TestDataBackdateSql.cs"] = "dates generated test data",
        ["server/src/SilexGis.Infrastructure/TestData/TestDataGeodataRemoval.cs"] = "removes generated test data",
        ["server/src/SilexGis.Infrastructure/TestData/TestDataSession.cs"] = "the generator's own table list",
    };

    // A read of either set, by whatever name the context goes under; the enums and the namespace that
    // spell the same word are not sets.
    private static readonly Regex SetRead = new(
        @"(?<!\b(?:AccessDomain|VersionedTable|FootprintTable|Features)\s*)\.\s*(?:Geofiles|GeofileFeatures)\b|\bSet<(?:Geofile|GeofileFeature)>",
        RegexOptions.CultureInvariant);

    // The table names as a statement spells them — in lower case, as every statement here does; a route's
    // path segment and an OpenAPI tag are not one.
    private static readonly Regex TableName = new(
        @"(?<![\w/])(?:geofiles|geofile_features)(?![\w/])", RegexOptions.CultureInvariant);

    [Fact]
    public void No_file_outside_the_list_reads_the_layers_sets()
    {
        var found = TripSoftDeleteGuardTests.Sources()
            .Where(s => SetRead.IsMatch(CSharpText.Split(s.Source).Code))
            .Select(s => s.File)
            .ToHashSet(StringComparer.Ordinal);

        // The scan sees real reads: the rule itself, and a statement known to be there.
        found.ShouldContain(Reads);
        found.ShouldContain("server/src/SilexGis.Infrastructure/Jobs/GeofileImportHandler.cs");

        found.Where(f => !ReadsTheSets.ContainsKey(f)).ToList().ShouldBeEmpty(
            "a layer tied to a cave is withheld from whoever may not place the cave; read the layers through "
            + "GeofileReads, or list the file here with the reason it answers no caller what the rule withholds");
        ReadsTheSets.Keys.Where(f => !found.Contains(f)).ToList()
            .ShouldBeEmpty("a listed file no longer reads the sets; take it off the list");
    }

    [Fact]
    public void No_file_outside_the_list_names_the_layers_tables_in_a_string()
    {
        var found = TripSoftDeleteGuardTests.Sources()
            .Where(s => CSharpText.Split(s.Source).Literals.Any(TableName.IsMatch))
            .Select(s => s.File)
            .ToHashSet(StringComparer.Ordinal);

        // The scan reads the strings of real statements.
        found.ShouldContain("server/src/SilexGis.Infrastructure/Geodata/GeodataSql.cs");

        found.Where(f => !NamesTheTables.ContainsKey(f)).ToList().ShouldBeEmpty(
            "a statement written by hand does not pass through GeofileReads: read the layers through it, or "
            + "list the file here with the reason the statement answers no caller what the rule withholds");
        NamesTheTables.Keys.Where(f => !found.Contains(f)).ToList()
            .ShouldBeEmpty("a listed file no longer names the tables; take it off the list");
    }

    [Fact]
    public void Every_listed_file_says_why()
    {
        ReadsTheSets.Concat(NamesTheTables).Where(e => string.IsNullOrWhiteSpace(e.Value)).Select(e => e.Key).ToList()
            .ShouldBeEmpty();
    }
}
