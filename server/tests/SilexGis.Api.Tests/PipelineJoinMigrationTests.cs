// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The update that adds the joins of a survey to a linked repository's project. Over a database
/// holding a link, a finished build and one under way, it only adds: every row of every table is
/// still there with every value it had, the two new tables are empty, and every build made before it
/// reads as an ordinary build and not as a trial, so none of them stops being its repository's
/// latest. With it in place, a join goes with what it belongs to and its trial builds stay behind
/// for the sweep, still trials.
/// </summary>
public sealed class PipelineJoinMigrationTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string BeforeJoins = "20261226192307_SurveyModelFilePlacement";

    private static readonly string[] NewTables = ["pipeline_joins", "pipeline_join_stations"];

    private readonly string adminConnectionString = postgres.ConnectionString;
    private readonly List<string> databases = [];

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
    }

    [Fact]
    public async Task Joins_are_added_beside_links_and_builds_and_every_build_there_is_stays_an_ordinary_one()
    {
        var connectionString = await DatabaseAtAsync(BeforeJoins);
        await SeedAsync(connectionString, "migration-join-owner", "invented_join_a", 995);

        var before = await FingerprintAsync(connectionString, columns: null);
        before.Keys.ShouldNotContain("pipeline_joins");
        before["pipeline_runs"].Rows.ShouldBe(2);

        await using (var db = Context(connectionString))
        {
            await db.GetService<IMigrator>().MigrateAsync();
        }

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
            var ct = TestContext.Current.CancellationToken;
            (await db.PipelineRuns.CountAsync(PipelineRun.IsOrdinary, ct)).ShouldBe(2);
            (await db.PipelineRuns.AsNoTracking().ToListAsync(ct)).ShouldAllBe(r => !r.IsTrial && r.JoinId == null && r.JoinChangeSet == null);
        }

        // And back: the two tables go and nothing else with them. The tables a later step removed
        // return empty with their columns in another order, so of those only the return is asked.
        await using (var db = Context(connectionString))
        {
            await db.GetService<IMigrator>().MigrateAsync(BeforeJoins);
        }

        var back = await FingerprintAsync(connectionString, columns: null);
        back.Keys.ShouldBe(before.Keys, ignoreOrder: true);
        back.Where(t => !MigrationFixtureSql.RemovedTables.Contains(t.Key))
            .ShouldBe(before.Where(t => !MigrationFixtureSql.RemovedTables.Contains(t.Key)), ignoreOrder: true);
    }

    [Fact]
    public async Task A_join_goes_with_its_survey_and_its_trial_build_is_left_a_trial()
    {
        var connectionString = await DatabaseAtAsync(target: null);
        var ct = TestContext.Current.CancellationToken;
        await SeedAsync(connectionString, "migration-join-keys", "invented_join_b", 996);
        var upload = Guid.CreateVersion7();
        Guid trial, join;
        await using (var db = Context(connectionString))
        {
            var owner = await db.Users.Select(u => u.Id).SingleAsync(ct);
            var link = await db.PipelineProjects.IgnoreQueryFilters().SingleAsync(ct);
            var survey = new CaveSurvey { CaveFeatureId = link.CaveFeatureId, Title = "Invented survey", Source = SurveyOrigin.TopoDroid };
            var batch = new UploadBatch { StartedByUserId = owner, Source = UploadSource.Interactive, Label = "invented upload" };
            db.AddRange(survey, batch);
            db.Add(new SurveyUpload
            {
                Id = upload,
                SurveyTitle = "Invented survey",
                CaveFeatureId = link.CaveFeatureId,
                CaveSurveyId = survey.Id,
                UploadBatchId = batch.Id,
                RequestedBy = owner,
            });
            await db.SaveChangesAsync(ct);
            var made = new PipelineJoin { PipelineProjectId = link.Id, SurveyUploadId = upload, RequestedBy = owner, BaseRef = "main" };
            db.Add(made);
            await db.SaveChangesAsync(ct);
            db.Add(new PipelineJoinStation { JoinId = made.Id, Name = "1@invented", Path = "invented.1", File = "invented.th" });
            var run = new PipelineRun { PipelineProjectId = link.Id, Ref = "refs/heads/main", JoinTrial = true, JoinId = made.Id, Status = PipelineStatus.Succeeded, FinishedAt = DateTimeOffset.UtcNow };
            db.Add(run);
            await db.SaveChangesAsync(ct);
            (trial, join) = (run.Id, made.Id);
        }

        await MigrationFixtureSql.ExecuteAsync(connectionString, $"DELETE FROM survey_uploads WHERE id = '{upload}';");

        (await MigrationFixtureSql.CountAsync(connectionString, $"SELECT count(*) FROM pipeline_joins WHERE id = '{join}'")).ShouldBe(0L);
        (await MigrationFixtureSql.CountAsync(connectionString, "SELECT count(*) FROM pipeline_join_stations")).ShouldBe(0L);
        (await MigrationFixtureSql.CountAsync(connectionString,
            $"SELECT count(*) FROM pipeline_runs WHERE id = '{trial}' AND join_trial AND join_id IS NULL")).ShouldBe(1L);
    }

    /// <summary>A link of a cave with a finished build and one under way, a step in each; the ids of the one under way and of its step.</summary>
    private static async Task<(Guid Run, Guid Step)> SeedAsync(string connectionString, string account, string typeCode, int order)
    {
        var (owner, cave, link) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var (done, underWay, step) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            {MigrationFixtureSql.User(owner, account)}
            {CaveSql(owner, cave, "pestera 12", typeCode, order)}
            INSERT INTO pipeline_projects (id, kind, cave_feature_id, name, repository_url, branch, definition, watching,
                created_by, owner_user_id, visibility, created_at, updated_at)
            VALUES ('{link}', 0, '{cave}', 'invented', 'https://git.invalid/plain.git', 'main', '{"{}"}', true, '{owner}',
                '{owner}', 0, now(), now());
            INSERT INTO pipeline_runs (id, pipeline_project_id, trigger, ref, status, commit_sha, created_at, updated_at, finished_at)
            VALUES ('{done}', '{link}', 1, 'refs/heads/main', 2, '{new string('a', 40)}', now(), now(), now()),
                ('{underWay}', '{link}', 1, 'refs/heads/main', 1, '{new string('b', 40)}', now(), now(), NULL);
            INSERT INTO pipeline_step_runs (id, pipeline_run_id, step_id, step_type, position, status, attempt, depends_on,
                cancellable, reused, log_bytes, log_truncated, created_at, updated_at)
            VALUES ('{Guid.CreateVersion7()}', '{done}', 'compile', 'therion.compile@4', 0, 2, 1, '{"{}"}', true, false, 0, false, now(), now()),
                ('{step}', '{underWay}', 'compile', 'therion.compile@4', 0, 1, 1, '{"{}"}', true, false, 0, false, now(), now());
            """);
        return (underWay, step);
    }

    private static string CaveSql(Guid owner, Guid cave, string name, string typeCode, int order) => $"""
        INSERT INTO features (id, kind, category, name, owner_user_id, visibility, location_protected,
            is_protected_effective, ancestor_ids, created_at, updated_at)
        VALUES ('{cave}', {(short)FeatureKind.Cave}, 0, '{name}', '{owner}', 0, false, false, '{"{}"}', now(), now());
        INSERT INTO cave_types (code, name, sort_order, created_at, updated_at)
        VALUES ('{typeCode}', 'Invented class', {order}, now(), now());
        INSERT INTO caves (id, cave_type_id, exploration_status, is_show_cave, entrance_count)
        SELECT '{cave}', t.id, 0, false, 0 FROM cave_types t WHERE t.code = '{typeCode}';
        """;

    private sealed record TablePrint(string Columns, long Rows, string Digest);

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
        var name = $"silexgis_joinmig_{Guid.NewGuid():N}";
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
