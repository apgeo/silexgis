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
/// The update that adds build workers and the steps offered to them. Over a database holding a link,
/// a finished build and one under way, it only adds: every row of every table is still there with
/// every value it had, and the two new tables are empty. With it in place, the keys do what the
/// workers' routes and the engine count on.
/// </summary>
public sealed class PipelineWorkersMigrationTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string BeforeWorkers = "20261224015210_GitHostedRepositoryGeneration";

    private static readonly string[] NewTables = ["pipeline_workers", "pipeline_worker_tasks"];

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
    public async Task Workers_are_added_beside_links_and_builds_and_none_of_their_rows_changes()
    {
        var connectionString = await DatabaseAtAsync(BeforeWorkers);
        await SeedAsync(connectionString, "migration-worker-owner", "invented_worker_a", 997);

        var before = await FingerprintAsync(connectionString, columns: null);
        before.Keys.ShouldNotContain("pipeline_workers");
        before["pipeline_step_runs"].Rows.ShouldBe(2);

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

        // And back: the two tables go and nothing else with them. The ones a later step removed
        // return empty with their columns in another order, so of those only the return is asked.
        await using (var db = Context(connectionString))
        {
            await db.GetService<IMigrator>().MigrateAsync(BeforeWorkers);
        }

        var back = await FingerprintAsync(connectionString, columns: null);
        back.Keys.ShouldBe(before.Keys, ignoreOrder: true);
        back.Where(t => !MigrationFixtureSql.RemovedTables.Contains(t.Key))
            .ShouldBe(before.Where(t => !MigrationFixtureSql.RemovedTables.Contains(t.Key)), ignoreOrder: true);
    }

    [Fact]
    public async Task The_keys_hold_one_token_one_name_and_one_task_to_an_attempt_and_a_task_no_longer_than_its_step()
    {
        var connectionString = await DatabaseAtAsync(target: null);
        var (run, step) = await SeedAsync(connectionString, "migration-worker-keys", "invented_worker_b", 998);
        var (worker, operatorId) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            {MigrationFixtureSql.User(operatorId, "migration-worker-operator")}
            {Worker(worker, "invented machine", hash: 1, operatorId)}
            """);

        // A row that says nothing of itself is one worker, let in, with no key turned.
        (await MigrationFixtureSql.CountAsync(connectionString, """
            SELECT count(*) FROM pipeline_workers
            WHERE enabled AND max_concurrent = 1 AND NOT exact_locations AND NOT sandbox_attested AND NOT on_demand
            """)).ShouldBe(1L);

        // The model writes what it is told, the values that equal a type's own default among them.
        await using (var db = Context(connectionString))
        {
            var off = new PipelineWorker { Name = "switched off", TokenPrefix = "sgw_invented", TokenHash = Hash(9), Enabled = false };
            db.Add(off);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            db.ChangeTracker.Clear();
            (await db.PipelineWorkers.SingleAsync(w => w.Id == off.Id, TestContext.Current.CancellationToken)).Enabled.ShouldBeFalse();
        }

        // Two machines do not share a name while both are let in; a withdrawn one frees it, and never its token.
        await Refused("ux_pipeline_workers_name_active", Worker(Guid.CreateVersion7(), "invented machine", hash: 2, operatorId));
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"UPDATE pipeline_workers SET revoked_at = now() WHERE id = '{worker}';");
        await Refused("ux_pipeline_workers_token_hash", Worker(Guid.CreateVersion7(), "invented machine", hash: 1, operatorId));
        await MigrationFixtureSql.ExecuteAsync(connectionString, Worker(Guid.CreateVersion7(), "invented machine", hash: 2, operatorId));

        await Refused("ck_pipeline_workers_max_concurrent", $"UPDATE pipeline_workers SET max_concurrent = 0 WHERE id = '{worker}';");
        await Refused("ck_pipeline_workers_max_concurrent", $"UPDATE pipeline_workers SET max_concurrent = 9 WHERE id = '{worker}';");

        // An attempt is offered once.
        var attempt = Guid.CreateVersion7();
        await MigrationFixtureSql.ExecuteAsync(connectionString, Offer(attempt, step, run, worker));
        await Refused("ux_pipeline_worker_tasks_attempt", Offer(attempt, step, run, worker));
        (await MigrationFixtureSql.TextAsync(connectionString, "SELECT outputs::text FROM pipeline_worker_tasks")).ShouldBe("{}");

        // A worker that was sent something is withdrawn, not deleted; its operator's account may go.
        await Refused(null, $"DELETE FROM pipeline_workers WHERE id = '{worker}';");
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"DELETE FROM users WHERE id = '{operatorId}';");
        (await MigrationFixtureSql.CountAsync(connectionString, "SELECT count(*) FROM pipeline_workers WHERE operator_user_id IS NULL")).ShouldBe(3L);

        // The build going takes its steps, and the steps their tasks.
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"DELETE FROM pipeline_runs WHERE id = '{run}';");
        (await MigrationFixtureSql.CountAsync(connectionString, "SELECT count(*) FROM pipeline_worker_tasks")).ShouldBe(0L);
        (await MigrationFixtureSql.CountAsync(connectionString, "SELECT count(*) FROM pipeline_workers")).ShouldBe(3L);

        async Task Refused(string? constraint, string sql)
        {
            var refused = await Should.ThrowAsync<PostgresException>(() => MigrationFixtureSql.ExecuteAsync(connectionString, sql));
            if (constraint is not null)
            {
                refused.ConstraintName.ShouldBe(constraint);
            }
            else
            {
                refused.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
            }
        }
    }

    private static byte[] Hash(byte fill) => [.. Enumerable.Repeat(fill, 32)];

    private static string Worker(Guid id, string name, byte hash, Guid operatorId) => $"""
        INSERT INTO pipeline_workers (id, name, token_prefix, token_hash, capabilities, operator_user_id, token_set_by,
            token_set_at, created_by, created_at)
        VALUES ('{id}', '{name}', 'sgw_invented', '\x{Convert.ToHexString(Hash(hash))}', ARRAY['therion'], '{operatorId}',
            '{operatorId}', now(), '{operatorId}', now());
        """;

    private static string Offer(Guid attempt, Guid step, Guid run, Guid worker) => $"""
        INSERT INTO pipeline_worker_tasks (id, attempt_id, step_run_id, run_id, project_id, capability, step_type,
            resource_class, discloses_location, timeout_seconds, input_bytes, max_output_bytes, max_output_files, inputs,
            state, worker_id)
        VALUES ('{Guid.CreateVersion7()}', '{attempt}', '{step}', '{run}', '{Guid.CreateVersion7()}', 'therion',
            'therion.compile@4', 'heavy', true, 1800, 10, 100, 10, '[]', 1, '{worker}');
        """;

    /// <summary>A link of a cave with a finished build and one under way, a step in each; the ids of the one under way and of its step.</summary>
    private static async Task<(Guid Run, Guid Step)> SeedAsync(string connectionString, string account, string typeCode, int order)
    {
        var (owner, cave, link) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var (done, underWay, step) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            {MigrationFixtureSql.User(owner, account)}
            {CaveSql(owner, cave, "pestera 11", typeCode, order)}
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
        var name = $"silexgis_workermig_{Guid.NewGuid():N}";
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
