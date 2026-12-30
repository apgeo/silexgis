// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// The update that adds a repository's data going out: events and their deliveries to outside
/// addresses, public shares, and what a reading of a published survey leaves. Over a database holding
/// links, builds, releases, publications, the stage, slots and bindings, it only adds: every row of every
/// table is still there with every value it had, the one new column is empty and the new tables are
/// empty. And with it in place, a link's delete, a cave's purge and a club's delete take everything of
/// it that hangs on them, and nothing else.
/// </summary>
public sealed class PipelineDataOutMigrationTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string BeforeDataOut = "20261221115131_GeodataCaveTieWithoutKey";

    private static readonly string[] NewTables =
    [
        "pipeline_events", "pipeline_webhook_endpoints", "pipeline_webhook_deliveries", "pipeline_shares",
        "pipeline_share_items", "pipeline_data_states", "pipeline_survey_people", "pipeline_survey_sessions",
        "pipeline_survey_session_people", "pipeline_station_bindings",
    ];

    private readonly string adminConnectionString = postgres.ConnectionString;
    private readonly List<string> databases = [];
    private readonly string storeRoot = Path.Combine(TestScratch.Root, $"silexgis-test-dataoutmig-{Guid.NewGuid():N}");

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(adminConnectionString);
        await admin.OpenAsync();
        foreach (var name in databases)
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }

        if (Directory.Exists(storeRoot))
        {
            Directory.Delete(storeRoot, recursive: true);
        }
    }

    [Fact]
    public async Task Data_out_adds_to_a_database_with_links_builds_releases_publications_and_slots_and_changes_none_of_its_rows()
    {
        var connectionString = await DatabaseAtAsync(BeforeDataOut);
        var owner = Guid.CreateVersion7();
        var cave = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var built = Guid.CreateVersion7();
        var failed = Guid.CreateVersion7();
        var modelFile = Guid.CreateVersion7();
        var model = Guid.CreateVersion7();
        var releaseId = Guid.CreateVersion7();

        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            {MigrationFixtureSql.User(owner, "migration-dataout-owner")}
            {CaveSql(owner, cave, "pestera 8", "invented_dataout_class", 997)}
            {CaveSql(owner, other, "pestera 9", "invented_dataout_other", 998)}
            INSERT INTO pipeline_projects (id, kind, cave_feature_id, name, repository_url, branch, definition, watching,
                created_by, owner_user_id, visibility, created_at, updated_at)
            VALUES ('{project}', 0, '{cave}', 'invented', 'https://git.invalid/dataout.git', 'main', '{"{}"}', true, '{owner}',
                '{owner}', 0, now(), now());
            INSERT INTO pipeline_runs (id, pipeline_project_id, trigger, ref, status, commit_sha, created_at, updated_at, finished_at)
            VALUES ('{built}', '{project}', 1, 'refs/heads/main', 2, '{new string('a', 40)}', now(), now(), now()),
                   ('{failed}', '{project}', 0, 'refs/heads/main', 3, '{new string('c', 40)}', now(), now(), now());
            {MigrationFixtureSql.DocumentWithFile(owner, Guid.CreateVersion7(), Guid.CreateVersion7(), modelFile, "Invented model", (short)FileKind.Survey, "model.lox")}
            {MigrationFixtureSql.SurveyModel(model, cave, modelFile, "Invented model")}
            INSERT INTO pipeline_releases (id, pipeline_project_id, number, run_id, covered_caves, source_ref, commit_sha,
                definition_hash, definition_source, tools, figures, missing, origin, archive_only, created_at, updated_at)
            VALUES ('{releaseId}', '{project}', 1, '{built}', ARRAY['{cave}', '{other}']::uuid[], 'main', '{new string('a', 40)}',
                '{new string('d', 64)}', 0, '{"{}"}', '{"{}"}', '[]', 0, false, now(), now());
            INSERT INTO pipeline_release_outputs (id, pipeline_release_id, target_id, output_id, path, sha256, size_bytes, part, publish)
            VALUES ('{Guid.CreateVersion7()}', '{releaseId}', 'main', 'model', 'model.bin', '{new string('1', 64)}', 3, 0, '{"{\"to\":\"model\"}"}'),
                   ('{Guid.CreateVersion7()}', '{releaseId}', 'main', 'log', 'log.bin', '{new string('2', 64)}', 3, 0, '{"{\"to\":\"none\"}"}');
            """);

        // The tables no update since has touched are written through the model; the link, its builds
        // and its release, the survey model, the document with its file, and the publication, whose
        // tables gain columns, by hand, as they were before it.
        await using (var db = Context(connectionString))
        {
            var release = new PipelineRelease
            {
                Id = releaseId,
                PipelineProjectId = project,
                Number = 1,
                CoveredCaves = [cave, other],
                SourceRef = "main",
                CommitSha = new string('a', 40),
                DefinitionHash = new string('d', 64),
            };
            var publication = await PublicationAsItWasAsync(connectionString, db, release, owner);
            await PublishingTestData.StageAsync(db, publication, cave);
            await PublishingTestData.SlotAsync(db, project, cave, "main", "model", PipelineSlotRole.Model, model, release, publication);
            await PublishingTestData.BindAsync(db, project, "upper", other, owner);
            await PublishingTestData.WatchAsync(db, owner, cave);
        }

        var before = await FingerprintAsync(connectionString, columns: null);
        before.Keys.ShouldNotContain("pipeline_events");
        before["pipeline_releases"].Rows.ShouldBe(1L);
        before["pipeline_publications"].Rows.ShouldBe(1L);
        before["pipeline_slots"].Rows.ShouldBe(1L);
        before["pipeline_project_targets"].Rows.ShouldBe(1L);

        await using (var db = Context(connectionString))
        {
            await db.GetService<IMigrator>().MigrateAsync();
        }

        // Every table that was there holds the same rows with the same values, column for column.
        var after = await FingerprintAsync(connectionString, before.ToDictionary(t => t.Key, t => t.Value.Columns));
        foreach (var (table, was) in before.Where(t => !MigrationFixtureSql.RemovedTables.Contains(t.Key)))
        {
            after[table].ShouldBe(was, $"the rows of {table} changed");
        }

        foreach (var table in NewTables)
        {
            (await MigrationFixtureSql.CountAsync(connectionString, $"SELECT count(*) FROM {table}")).ShouldBe(0L, table);
        }

        await using (var db = Context(connectionString))
        {
            var link = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == project);
            link.EventEndpoints.ShouldBeNull("an existing link tells nobody until a build writes what its definition names");
            link.CommandsAllowed.ShouldBeFalse("nobody has allowed an existing link's commands");
            var kept = await db.PipelineReleases.AsNoTracking().SingleAsync(r => r.Id == releaseId);
            (kept.Checks, kept.Stages).ShouldBe(("[]", "[]"), "a release made before it was held to nothing");
            (await db.PipelineRuns.AsNoTracking().CountAsync(r => r.PipelineProjectId == project)).ShouldBe(2);

            // A publication from before its commit was tagged has no tag, and none is owed.
            link.TagPublications.ShouldBeTrue();
            var publication = await db.PipelinePublications.AsNoTracking().SingleAsync(p => p.PipelineProjectId == project);
            (publication.TagName, publication.TaggedAt, publication.TagErrorCode).ShouldBe((null, null, null));
        }

        // The column the update adds is the only one, and it is nullable.
        (await MigrationFixtureSql.TextAsync(connectionString, """
            SELECT is_nullable FROM information_schema.columns
            WHERE table_schema = 'public' AND table_name = 'pipeline_projects' AND column_name = 'event_endpoints'
            """)).ShouldBe("YES");
    }

    [Fact]
    public async Task A_links_delete_a_caves_purge_and_a_clubs_delete_take_what_hangs_on_them_and_nothing_else()
    {
        var connectionString = await DatabaseAtAsync(target: null);
        var owner = Guid.CreateVersion7();
        var club = Guid.CreateVersion7();
        var caveA = Guid.CreateVersion7();
        var caveB = Guid.CreateVersion7();
        var linkA = Guid.CreateVersion7();
        var linkB = Guid.CreateVersion7();
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            {MigrationFixtureSql.User(owner, "migration-dataout-delete")}
            INSERT INTO caving_groups (id, name, slug, type, created_at, updated_at)
            VALUES ('{club}', 'Club 1', 'club-1-{club:N}', 0, now(), now());
            {CaveSql(owner, caveA, "pestera 10", "invented_dataout_a", 999)}
            {CaveSql(owner, caveB, "pestera 11", "invented_dataout_b", 1000)}
            INSERT INTO pipeline_projects (id, kind, cave_feature_id, name, repository_url, branch, definition, watching,
                created_by, owner_user_id, visibility, created_at, updated_at, event_endpoints)
            VALUES ('{linkA}', 0, '{caveA}', 'invented a', 'https://git.invalid/a.git', 'main', '{"{}"}', true, '{owner}', '{owner}', 0,
                    now(), now(), '["club-hook"]'),
                   ('{linkB}', 0, '{caveB}', 'invented b', 'https://git.invalid/b.git', 'main', '{"{}"}', true, '{owner}', '{owner}', 0,
                    now(), now(), '["club-hook"]');
            """);

        var store = new PipelineArtefactStore(storeRoot);
        Guid endpointId, modelA, stationOfA;
        await using (var db = Context(connectionString))
        {
            var endpoint = await DataOutTestData.EndpointAsync(db, "club-hook", club, owner);
            await DataOutTestData.PingAsync(db, endpoint);
            endpointId = endpoint.Id;

            // Link A: its "upper" target bound to cave B, its share confirmed for both caves and open,
            // and one of its stations bound to cave B's own row.
            await PublishingTestData.BindAsync(db, linkA, "upper", caveB, owner);
            modelA = await DataOutLinkAsync(db, store, linkA, caveA, owner, endpoint, openedBy: owner, covered: [caveA, caveB]);
            stationOfA = (await DataOutTestData.StationAsync(db, linkA, "main", "ent.1", featureId: caveB, decidedBy: owner)).Id;

            // Link B, of cave B: the same, its share not opened, its station open.
            await DataOutLinkAsync(db, store, linkB, caveB, owner, endpoint, openedBy: null, covered: [caveB]);
            await DataOutTestData.StationAsync(db, linkB, "main", "lead.1", PipelineStationKind.Lead);
        }

        (await CountOfLinkAsync(connectionString, linkA)).ShouldBe(10L);
        (await CountOfLinkAsync(connectionString, linkB)).ShouldBe(10L);
        (await DeliveriesOfAsync(connectionString, endpointId)).ShouldBe(2L);

        // The cave purged for good, as the purge does it: one statement on the features.
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"DELETE FROM features WHERE id = '{caveB}';");
        (await CountOfLinkAsync(connectionString, linkB)).ShouldBe(0L, "the purged cave's link goes with everything of its data going out");
        (await MigrationFixtureSql.CountAsync(connectionString, $"SELECT count(*) FROM pipeline_projects WHERE id = '{linkB}'")).ShouldBe(0L);
        (await CountOfLinkAsync(connectionString, linkA)).ShouldBe(10L, "another link that covered the purged cave keeps its rows");
        (await MigrationFixtureSql.TextAsync(connectionString,
                $"SELECT coalesce(feature_id::text, 'unbound') FROM pipeline_station_bindings WHERE id = '{stationOfA}'"))
            .ShouldBe("unbound", "a station bound to the purged cave's row keeps its row and loses the feature");
        (await MigrationFixtureSql.TextAsync(connectionString,
                $"SELECT array_to_string(covered_caves, ',') FROM pipeline_shares WHERE pipeline_project_id = '{linkA}'"))
            .ShouldBe($"{caveA},{caveB}", "a share keeps the caves it was confirmed for, so a purged one can still hold it back");
        (await DeliveriesOfAsync(connectionString, endpointId)).ShouldBe(1L, "the purged link's delivery goes with its event");
        (await MigrationFixtureSql.CountAsync(connectionString, $"SELECT count(*) FROM pipeline_webhook_endpoints WHERE id = '{endpointId}'"))
            .ShouldBe(1L, "an outside address outlives a link that used it");

        await MigrationFixtureSql.ExecuteAsync(connectionString, $"DELETE FROM pipeline_projects WHERE id = '{linkA}';");
        (await CountOfLinkAsync(connectionString, linkA)).ShouldBe(0L, "a link's delete takes everything of its data going out");
        (await MigrationFixtureSql.CountAsync(connectionString, $"SELECT count(*) FROM survey_models WHERE id = '{modelA}'"))
            .ShouldBe(1L, "the model a link published stays with the cave");
        (await MigrationFixtureSql.CountAsync(connectionString, $"SELECT count(*) FROM survey_stations WHERE survey_model_id = '{modelA}'"))
            .ShouldBe(4L, "and so do its stations");
        (await DeliveriesOfAsync(connectionString, endpointId)).ShouldBe(0L);
        (await MigrationFixtureSql.CountAsync(connectionString, $"SELECT count(*) FROM pipeline_events WHERE endpoint_id = '{endpointId}'"))
            .ShouldBe(1L, "a test message names the address, not a link");

        await MigrationFixtureSql.ExecuteAsync(connectionString, $"DELETE FROM caving_groups WHERE id = '{club}';");
        (await MigrationFixtureSql.CountAsync(connectionString, "SELECT count(*) FROM pipeline_webhook_endpoints")).ShouldBe(0L, "a club's address goes with the club");
        (await MigrationFixtureSql.CountAsync(connectionString, "SELECT count(*) FROM pipeline_events")).ShouldBe(0L, "and its test message with it");
        foreach (var table in NewTables)
        {
            (await MigrationFixtureSql.CountAsync(connectionString, $"SELECT count(*) FROM {table}")).ShouldBe(0L, table);
        }

        (await MigrationFixtureSql.CountAsync(connectionString, $"SELECT count(*) FROM users WHERE id = '{owner}'")).ShouldBe(1L);
    }

    /// <summary>An applied publication of <paramref name="release"/>'s model, its row written by the columns the table had then.</summary>
    private static async Task<PipelinePublication> PublicationAsItWasAsync(
        string connectionString, SilexGisDbContext db, PipelineRelease release, Guid owner)
    {
        var publication = new PipelinePublication { PipelineProjectId = release.PipelineProjectId, Number = 1, PipelineReleaseId = release.Id };
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            INSERT INTO pipeline_publications (id, pipeline_project_id, stage, number, pipeline_release_id, targets, covered_caves,
                kind, mode, published_by, status, acknowledged, staged, result, started_at, finished_at, created_at, updated_at)
            SELECT '{publication.Id}', r.pipeline_project_id, 'live', 1, r.id, ARRAY['main'], r.covered_caves,
                {(short)PipelinePublicationKind.Publish}, {(short)PipelinePublicationMode.Manual}, '{owner}',
                {(short)PipelinePublicationStatus.Applied}, ARRAY[]::text[], '[]', '{"{}"}', now(), now(), now(), now()
            FROM pipeline_releases r WHERE r.id = '{release.Id}';
            """);
        db.PipelinePublicationOutputs.Add(new PipelinePublicationOutput
        {
            PipelinePublicationId = publication.Id,
            TargetId = "main",
            OutputId = "model",
            Role = PipelineSlotRole.Model,
            Outcome = PipelinePublishOutcome.Created,
            Sha256 = new string('a', 64),
        });
        await db.SaveChangesAsync();
        return publication;
    }

    /// <summary>
    /// A link as a publication and its data going out leave it: a release with a model and a log, an
    /// applied publication with the stage, a slot holding a model with flagged stations, an event of the
    /// publication delivered to <paramref name="endpoint"/>, a share of both files, and the evidence a
    /// reading of the publication left.
    /// </summary>
    private static async Task<Guid> DataOutLinkAsync(
        SilexGisDbContext db,
        PipelineArtefactStore store,
        Guid link,
        Guid cave,
        Guid owner,
        PipelineWebhookEndpoint endpoint,
        Guid? openedBy,
        Guid[] covered)
    {
        var release = await PublishingTestData.ReleaseAsync(
            db,
            store,
            link,
            [new MadeUpOutput("main", "model", "model", [1, .. link.ToByteArray()]), new MadeUpOutput("main", "log", "none", [2, .. link.ToByteArray()])],
            coveredCaves: covered);
        var publication = await PublishingTestData.PublicationAsync(db, release, owner);
        await PublishingTestData.StageAsync(db, publication, cave);
        var (model, _) = await DataOutTestData.FlaggedModelSlotAsync(
            db, link, cave, owner, "main", "model", (24.5, 45.5), release, publication);

        var published = await DataOutTestData.EventAsync(db, link, routed: true);
        await DataOutTestData.DeliveryAsync(db, published, endpoint);
        await DataOutTestData.ShareAsync(db, publication, owner, [("main", "model"), ("main", "log")], openedBy, covered);
        await DataOutTestData.EvidenceAsync(db, publication, "main", owner);
        return model.Id;
    }

    /// <summary>Every row of a link's data going out, the rows hanging on its events, shares and sessions included.</summary>
    private static Task<long> CountOfLinkAsync(string connectionString, Guid link) => MigrationFixtureSql.CountAsync(connectionString, $"""
        SELECT (SELECT count(*) FROM pipeline_events WHERE pipeline_project_id = '{link}')
             + (SELECT count(*) FROM pipeline_webhook_deliveries d JOIN pipeline_events e ON e.id = d.pipeline_event_id
                WHERE e.pipeline_project_id = '{link}')
             + (SELECT count(*) FROM pipeline_shares WHERE pipeline_project_id = '{link}')
             + (SELECT count(*) FROM pipeline_share_items i JOIN pipeline_shares s ON s.id = i.pipeline_share_id
                WHERE s.pipeline_project_id = '{link}')
             + (SELECT count(*) FROM pipeline_data_states WHERE pipeline_project_id = '{link}')
             + (SELECT count(*) FROM pipeline_survey_people WHERE pipeline_project_id = '{link}')
             + (SELECT count(*) FROM pipeline_survey_sessions WHERE pipeline_project_id = '{link}')
             + (SELECT count(*) FROM pipeline_survey_session_people p JOIN pipeline_survey_sessions s ON s.id = p.pipeline_survey_session_id
                WHERE s.pipeline_project_id = '{link}')
             + (SELECT count(*) FROM pipeline_station_bindings WHERE pipeline_project_id = '{link}')
        """);

    private static Task<long> DeliveriesOfAsync(string connectionString, Guid endpoint) => MigrationFixtureSql.CountAsync(
        connectionString, $"SELECT count(*) FROM pipeline_webhook_deliveries WHERE pipeline_webhook_endpoint_id = '{endpoint}'");

    private static string CaveSql(Guid owner, Guid cave, string name, string typeCode, int order) => $"""
        INSERT INTO features (id, kind, category, name, owner_user_id, visibility, location_protected,
            is_protected_effective, ancestor_ids, created_at, updated_at)
        VALUES ('{cave}', {(short)FeatureKind.Cave}, 0, '{name}', '{owner}', 0, false, false, '{"{}"}', now(), now());
        INSERT INTO cave_types (code, name, sort_order, created_at, updated_at)
        VALUES ('{typeCode}', 'Invented class', {order}, now(), now());
        INSERT INTO caves (id, cave_type_id, exploration_status, is_show_cave, entrance_count)
        SELECT '{cave}', t.id, 0, false, 0 FROM cave_types t WHERE t.code = '{typeCode}';
        """;

    /// <summary>A table's columns, its row count and a digest of its rows over those columns.</summary>
    private sealed record TablePrint(string Columns, long Rows, string Digest);

    /// <summary>
    /// Every base table but the migrations' own list, each with a digest of all its rows. With
    /// <paramref name="columns"/>, each table is read over the columns given — the ones it had before.
    /// </summary>
    private static async Task<Dictionary<string, TablePrint>> FingerprintAsync(
        string connectionString, IReadOnlyDictionary<string, string>? columns)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        var tables = new Dictionary<string, string>(StringComparer.Ordinal);
        await using (var list = new NpgsqlCommand("""
            SELECT c.table_name, string_agg(quote_ident(c.column_name), ',' ORDER BY c.ordinal_position)
            FROM information_schema.columns c
            JOIN information_schema.tables t ON t.table_schema = c.table_schema AND t.table_name = c.table_name
            WHERE c.table_schema = 'public' AND t.table_type = 'BASE TABLE' AND c.table_name <> '__EFMigrationsHistory'
            GROUP BY c.table_name
            """, connection))
        await using (var reader = await list.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                tables[reader.GetString(0)] = reader.GetString(1);
            }
        }

        var prints = new Dictionary<string, TablePrint>(StringComparer.Ordinal);
        foreach (var (table, own) in tables)
        {
            var over = columns is null ? own : columns.GetValueOrDefault(table);
            if (over is null)
            {
                continue;
            }

            await using var digest = new NpgsqlCommand(
                $"SELECT count(*), coalesce(md5(string_agg(r::text, '|' ORDER BY r::text)), '') FROM (SELECT {over} FROM \"{table}\") r",
                connection);
            await using var reader = await digest.ExecuteReaderAsync();
            await reader.ReadAsync();
            prints[table] = new TablePrint(over, reader.GetInt64(0), reader.GetString(1));
        }

        return prints;
    }

    private async Task<string> DatabaseAtAsync(string? target)
    {
        var name = $"silexgis_dataoutmig_{Guid.NewGuid():N}";
        databases.Add(name);
        await using (var admin = new NpgsqlConnection(adminConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", admin);
            await create.ExecuteNonQueryAsync();
        }

        var connectionString = new NpgsqlConnectionStringBuilder(adminConnectionString) { Database = name }.ConnectionString;
        await using var db = Context(connectionString);
        await db.GetService<IMigrator>().MigrateAsync(target);
        return connectionString;
    }

    private static SilexGisDbContext Context(string connectionString) =>
        new(new DbContextOptionsBuilder<SilexGisDbContext>()
            .UseNpgsql(connectionString, o => o.UseNetTopologySuite())
            .UseSnakeCaseNamingConvention()
            .UseOpenIddict()
            .Options);
}
