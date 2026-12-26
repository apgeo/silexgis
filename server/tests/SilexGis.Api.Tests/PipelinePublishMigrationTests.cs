// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Documents;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// The update that adds releases and publishing. Over a database holding links, builds (a trial among
/// them), survey versions with their models, vector layers and map sheets, it only adds: every row of
/// every table is still there with every value it had, the new columns take their defaults and the new
/// tables are empty. And with it in place, a link's delete and a cave's purge take everything of
/// publishing that hangs on them, though the new tables name one another.
/// </summary>
public sealed class PipelinePublishMigrationTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string BeforePublishing = "20261219180759_PipelineTrialBuilds";

    private static readonly string[] NewTables =
    [
        "pipeline_releases", "pipeline_release_outputs", "pipeline_stages", "pipeline_publications",
        "pipeline_publication_outputs", "pipeline_slots", "pipeline_project_targets", "cave_watches",
    ];

    private readonly string adminConnectionString = postgres.ConnectionString;
    private readonly List<string> databases = [];
    private readonly string storeRoot = Path.Combine(TestScratch.Root, $"silexgis-test-publishmig-{Guid.NewGuid():N}");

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
    public async Task Publishing_adds_to_a_database_with_links_builds_versions_layers_and_sheets_and_changes_none_of_its_rows()
    {
        var connectionString = await DatabaseAtAsync(BeforePublishing);
        var owner = Guid.CreateVersion7();
        var cave = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var built = Guid.CreateVersion7();
        var trial = Guid.CreateVersion7();
        var failed = Guid.CreateVersion7();
        var geofile = Guid.CreateVersion7();
        var modelFile = Guid.CreateVersion7();
        var sheetFile = Guid.CreateVersion7();
        var layerFile = Guid.CreateVersion7();

        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            {MigrationFixtureSql.User(owner, "migration-publish-owner")}
            {CaveSql(owner, cave, "pestera 5", "invented_publish_class", 994)}
            INSERT INTO pipeline_projects (id, kind, cave_feature_id, name, repository_url, branch, definition, watching,
                created_by, owner_user_id, visibility, created_at, updated_at)
            VALUES ('{project}', 0, '{cave}', 'invented', 'https://git.invalid/publish.git', 'main', '{"{}"}', true, '{owner}',
                '{owner}', 0, now(), now());
            INSERT INTO pipeline_runs (id, pipeline_project_id, trigger, ref, status, commit_sha, trial_scale, created_at, updated_at, finished_at)
            VALUES ('{built}', '{project}', 1, 'refs/heads/main', 2, '{new string('a', 40)}', NULL, now(), now(), now()),
                   ('{trial}', '{project}', 0, 'refs/heads/main', 2, '{new string('b', 40)}', 2000, now(), now(), now()),
                   ('{failed}', '{project}', 0, 'refs/heads/main', 3, '{new string('c', 40)}', NULL, now(), now(), now());
            {MigrationFixtureSql.DocumentWithFile(owner, Guid.CreateVersion7(), Guid.CreateVersion7(), modelFile, "Invented model", (short)FileKind.Survey, "model.lox")}
            {MigrationFixtureSql.DocumentWithFile(owner, Guid.CreateVersion7(), Guid.CreateVersion7(), sheetFile, "Invented sheet", (short)FileKind.Raster, "sheet.tif")}
            {MigrationFixtureSql.DocumentWithFile(owner, Guid.CreateVersion7(), Guid.CreateVersion7(), layerFile, "Invented layer", (short)FileKind.Vector, "layer.kml")}
            """);

        // Tables no update since has touched are written through the model; the three this one adds
        // columns to, the uploads, which a later one adds columns to, and the documents with their
        // files, above and below, by hand, as they were before it.
        Guid survey, version, model, sheet;
        await using (var db = Context(connectionString))
        {
            var caveSurvey = new CaveSurvey { CaveFeatureId = cave, Title = "Invented survey", Source = SurveyOrigin.Therion };
            db.CaveSurveys.Add(caveSurvey);
            var batch = new UploadBatch { StartedByUserId = owner, Source = UploadSource.Interactive, Label = "invented upload" };
            db.UploadBatches.Add(batch);
            await db.SaveChangesAsync();
            var upload = Guid.CreateVersion7();
            await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
                INSERT INTO survey_uploads (id, cave_feature_id, cave_survey_id, upload_batch_id, source, survey_title, version_at,
                    created_cave, status, progress, requested_by, expires_at, created_at, updated_at)
                VALUES ('{upload}', '{cave}', '{caveSurvey.Id}', '{batch.Id}', {(short)SurveyOrigin.Therion}, 'Invented survey', now(),
                    false, {(short)SurveyUploadStatus.Succeeded}, 0, '{owner}', now() + interval '24 hours', now(), now());
                """);
            var surveyModel = new SurveyModel
            {
                CaveFeatureId = cave,
                Name = "Invented model",
                FileId = modelFile,
                Format = SurveyModelFormat.Lox,
                IsCurrent = true,
                SurveyUploadId = upload,
            };
            db.SurveyModels.Add(surveyModel);
            var map = new GeoreferencedMap
            {
                Name = "Invented sheet",
                FileId = sheetFile,
                OwnerUserId = owner,
                CaveFeatureId = cave,
                Status = RasterStatus.Ready,
                PlacementSource = PlacementSource.Manual,
            };
            db.GeoreferencedMaps.Add(map);
            await db.SaveChangesAsync();
            (survey, version, model, sheet) = (caveSurvey.Id, upload, surveyModel.Id, map.Id);
        }

        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            INSERT INTO geofiles (id, name, file_id, format, import_status, feature_count, owner_user_id, visibility, created_at, updated_at)
            VALUES ('{geofile}', 'Invented layer', '{layerFile}', {(short)GeofileFormat.Kml}, {(short)GeofileImportStatus.Imported},
                3, '{owner}', 0, now(), now());
            UPDATE pipeline_runs SET survey_upload_id = '{version}' WHERE id = '{built}';
            UPDATE pipeline_projects SET cave_survey_id = '{survey}' WHERE id = '{project}';
            """);

        var before = await FingerprintAsync(connectionString, columns: null);
        before.Keys.ShouldNotContain("pipeline_releases");

        await using (var db = Context(connectionString))
        {
            await db.GetService<IMigrator>().MigrateAsync();
        }

        // Every table that was there holds the same rows with the same values, column for column.
        var after = await FingerprintAsync(connectionString, before.ToDictionary(t => t.Key, t => t.Value.Columns));
        foreach (var (table, was) in before)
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
            link.PublishMode.ShouldBe(PipelinePublishMode.Manual, "an existing link waits for Publish");
            link.AutoPublishBy.ShouldBeNull();
            link.AutoPublishSince.ShouldBeNull();
            link.AutoPublishPowers.ShouldBeEmpty();
            link.PublishPausedCode.ShouldBeNull();
            link.PublishPausedSince.ShouldBeNull();

            var runs = await db.PipelineRuns.AsNoTracking().Where(r => r.PipelineProjectId == project).ToListAsync();
            runs.Count.ShouldBe(3);
            runs.ShouldAllBe(r => r.ReleaseId == null && r.CoveredCaves == null);
            runs.Single(r => r.Id == trial).TrialScale.ShouldBe(2000);
            runs.Single(r => r.Id == built).SurveyUploadId.ShouldBe(version);

            (await db.Geofiles.AsNoTracking().SingleAsync(g => g.Id == geofile)).CaveFeatureId.ShouldBeNull();
            (await db.SurveyModels.AsNoTracking().SingleAsync(m => m.Id == model)).IsCurrent.ShouldBeTrue();
            (await db.GeoreferencedMaps.AsNoTracking().SingleAsync(m => m.Id == sheet)).CaveFeatureId.ShouldBe(cave);
        }

        // No constraint narrows the two values appended to existing enumerations.
        (await MigrationFixtureSql.CountAsync(connectionString, """
            SELECT count(*) FROM pg_constraint c JOIN pg_class t ON t.oid = c.conrelid
            WHERE c.contype = 'c'
              AND ((t.relname = 'georeferenced_maps' AND pg_get_constraintdef(c.oid) LIKE '%placement_source%')
                OR (t.relname = 'notifications' AND pg_get_constraintdef(c.oid) LIKE '%category%'))
            """)).ShouldBe(0L);
        await MigrationFixtureSql.ExecuteAsync(
            connectionString, $"UPDATE georeferenced_maps SET placement_source = {(short)PlacementSource.Supplied} WHERE id = '{sheet}';");
    }

    [Fact]
    public async Task A_links_delete_and_a_caves_purge_take_its_releases_publications_stage_slots_and_bindings_though_they_name_one_another()
    {
        var connectionString = await DatabaseAtAsync(target: null);
        var owner = Guid.CreateVersion7();
        var caveA = Guid.CreateVersion7();
        var caveB = Guid.CreateVersion7();
        var linkA = Guid.CreateVersion7();
        var linkB = Guid.CreateVersion7();
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            {MigrationFixtureSql.User(owner, "migration-publish-delete")}
            {CaveSql(owner, caveA, "pestera 6", "invented_publish_a", 995)}
            {CaveSql(owner, caveB, "pestera 7", "invented_publish_b", 996)}
            INSERT INTO pipeline_projects (id, kind, cave_feature_id, name, repository_url, branch, definition, watching,
                created_by, owner_user_id, visibility, created_at, updated_at)
            VALUES ('{linkA}', 0, '{caveA}', 'invented a', 'https://git.invalid/a.git', 'main', '{"{}"}', true, '{owner}', '{owner}', 0, now(), now()),
                   ('{linkB}', 0, '{caveB}', 'invented b', 'https://git.invalid/b.git', 'main', '{"{}"}', true, '{owner}', '{owner}', 0, now(), now());
            """);

        var store = new PipelineArtefactStore(storeRoot);
        Guid model, document, layer;
        await using (var db = Context(connectionString))
        {
            var modelFile = ConformanceSeeds.File(db, owner, FileKind.Survey, "lox");
            var documentFile = ConformanceSeeds.File(db, owner, FileKind.Document, "pdf");
            var layerFile = ConformanceSeeds.File(db, owner, FileKind.Vector, "kml");
            var surveyModel = new SurveyModel { CaveFeatureId = caveA, Name = "Invented model", FileId = modelFile.Id, Format = SurveyModelFormat.Lox };
            db.SurveyModels.Add(surveyModel);
            var geofile = new Geofile
            {
                Name = "Invented layer",
                FileId = layerFile.Id,
                Format = GeofileFormat.Kml,
                OwnerUserId = owner,
                ImportStatus = GeofileImportStatus.Imported,
                CaveFeatureId = caveB,
            };
            db.Geofiles.Add(geofile);
            await db.SaveChangesAsync();
            model = surveyModel.Id;
            layer = geofile.Id;
            document = await db.DocumentVersions.Where(v => v.Id == documentFile.DocumentVersionId).Select(v => v.DocumentId).SingleAsync();

            // Link A: two releases, two publications, the stage on the second, a model's and a
            // document's slot, its "upper" target bound to cave B, and a watch of its cave.
            await PublishedLinkAsync(db, store, linkA, caveA, owner, (PipelineSlotRole.Model, model), (PipelineSlotRole.Document, document));
            await PublishingTestData.BindAsync(db, linkA, "upper", caveB, owner);
            await PublishingTestData.WatchAsync(db, owner, caveA);

            // Link B, of cave B, the same with a vector layer tied to cave B; its "upper" bound to cave A.
            await PublishedLinkAsync(db, store, linkB, caveB, owner, (PipelineSlotRole.VectorLayer, layer));
            await PublishingTestData.BindAsync(db, linkB, "upper", caveA, owner);
            await PublishingTestData.WatchAsync(db, owner, caveB);
        }

        (await CountOfLinkAsync(connectionString, linkA)).ShouldBe(14L);
        (await CountOfLinkAsync(connectionString, linkB)).ShouldBe(11L);

        // The cave purged for good, as the purge does it: one statement on the features.
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"DELETE FROM features WHERE id = '{caveB}';");
        (await CountOfLinkAsync(connectionString, linkB)).ShouldBe(0L, "the purged cave's link goes with everything of it");
        (await MigrationFixtureSql.CountAsync(connectionString, $"SELECT count(*) FROM pipeline_projects WHERE id = '{linkB}'")).ShouldBe(0L);
        (await MigrationFixtureSql.CountAsync(connectionString, $"SELECT count(*) FROM cave_watches WHERE cave_feature_id = '{caveB}'")).ShouldBe(0L);
        (await MigrationFixtureSql.TextAsync(connectionString, $"SELECT coalesce(cave_feature_id::text, 'untied') FROM geofiles WHERE id = '{layer}'"))
            .ShouldBe(caveB.ToString(), "a purged cave's layer keeps its tie to the cave that is gone, so it is withheld for it");
        (await MigrationFixtureSql.TextAsync(connectionString,
                $"SELECT coalesce(cave_feature_id::text, 'unbound') FROM pipeline_project_targets WHERE pipeline_project_id = '{linkA}'"))
            .ShouldBe("unbound", "another link's target bound to the purged cave keeps its row and loses the cave");
        (await CountOfLinkAsync(connectionString, linkA)).ShouldBe(14L);

        await MigrationFixtureSql.ExecuteAsync(connectionString, $"DELETE FROM pipeline_projects WHERE id = '{linkA}';");
        (await CountOfLinkAsync(connectionString, linkA)).ShouldBe(0L, "a link's delete takes everything of its publishing");
        (await MigrationFixtureSql.CountAsync(connectionString, $"SELECT count(*) FROM survey_models WHERE id = '{model}'")).ShouldBe(1L, "the things a link wrote stay with the cave");
        (await MigrationFixtureSql.CountAsync(connectionString, $"SELECT count(*) FROM documents WHERE id = '{document}'")).ShouldBe(1L);
        (await MigrationFixtureSql.CountAsync(connectionString, $"SELECT count(*) FROM cave_watches WHERE cave_feature_id = '{caveA}'")).ShouldBe(1L);
        (await MigrationFixtureSql.CountAsync(connectionString, "SELECT count(*) FROM pipeline_release_outputs")).ShouldBe(0L);
        (await MigrationFixtureSql.CountAsync(connectionString, "SELECT count(*) FROM pipeline_publication_outputs")).ShouldBe(0L);
    }

    /// <summary>
    /// A link as two publications leave it: releases 1 and 2 (each a file per slot and a download),
    /// publications 1 and 2 with their output rows, the stage on the second, and one slot per thing.
    /// </summary>
    private static async Task PublishedLinkAsync(
        SilexGisDbContext db, PipelineArtefactStore store, Guid link, Guid cave, Guid owner, params (PipelineSlotRole Role, Guid Entity)[] things)
    {
        static string To(PipelineSlotRole role) => role switch
        {
            PipelineSlotRole.Model => "model",
            PipelineSlotRole.Document => "document",
            PipelineSlotRole.MapSheet => "map-sheet",
            _ => "vector-layer",
        };

        PipelineRelease? previous = null;
        PipelinePublication? last = null;
        PipelineRelease? release = null;
        for (var n = 1; n <= 2; n++)
        {
            var outputs = things
                .Select(t => new MadeUpOutput("main", t.Role.ToString().ToLowerInvariant(), To(t.Role), [(byte)n, (byte)t.Role, .. link.ToByteArray()]))
                .Append(new MadeUpOutput("main", "log", "none", [(byte)n, 9, .. link.ToByteArray()]))
                .ToList();
            release = await PublishingTestData.ReleaseAsync(db, store, link, outputs, coveredCaves: [cave]);
            last = await PublishingTestData.PublicationAsync(db, release, owner, previousReleaseId: previous?.Id);
            previous = release;
        }

        await PublishingTestData.StageAsync(db, last!, cave);
        foreach (var (role, entity) in things)
        {
            await PublishingTestData.SlotAsync(
                db, link, cave, "main", role.ToString().ToLowerInvariant(), role, entity, release, last);
        }
    }

    /// <summary>Every row of publishing that hangs on a link, its outputs' rows included.</summary>
    private static Task<long> CountOfLinkAsync(string connectionString, Guid link) => MigrationFixtureSql.CountAsync(connectionString, $"""
        SELECT (SELECT count(*) FROM pipeline_releases WHERE pipeline_project_id = '{link}')
             + (SELECT count(*) FROM pipeline_release_outputs o JOIN pipeline_releases r ON r.id = o.pipeline_release_id
                WHERE r.pipeline_project_id = '{link}')
             + (SELECT count(*) FROM pipeline_publications WHERE pipeline_project_id = '{link}')
             + (SELECT count(*) FROM pipeline_stages WHERE pipeline_project_id = '{link}')
             + (SELECT count(*) FROM pipeline_slots WHERE pipeline_project_id = '{link}')
             + (SELECT count(*) FROM pipeline_project_targets WHERE pipeline_project_id = '{link}')
        """);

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
        var name = $"silexgis_publishmig_{Guid.NewGuid():N}";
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
