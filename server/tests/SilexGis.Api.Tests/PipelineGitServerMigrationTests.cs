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
/// The update that adds the installation's own git server: its accounts, tokens, repositories and
/// the caves those are held to. Over a database holding links (one with a stored token), builds and
/// a target bound to another cave, it only adds: every row of every table is still there with every
/// value it had, the links' new columns take their defaults and the new tables are empty. With it in
/// place, the keys do what the server's reconciliation counts on.
/// </summary>
public sealed class PipelineGitServerMigrationTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string BeforeGitServer = "20261221115131_GeodataCaveTieWithoutKey";

    private static readonly string[] NewTables =
    [
        "git_accounts", "git_tokens", "git_hosted_repositories", "git_hosted_repository_caves", "git_server_state",
    ];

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
    public async Task The_git_server_adds_to_a_database_with_links_builds_and_bindings_and_changes_none_of_its_rows()
    {
        var connectionString = await DatabaseAtAsync(BeforeGitServer);
        var owner = Guid.CreateVersion7();
        var cave = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var plain = Guid.CreateVersion7();
        var withToken = Guid.CreateVersion7();
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            {MigrationFixtureSql.User(owner, "migration-git-owner")}
            {CaveSql(owner, cave, "pestera 8", "invented_git_a", 997)}
            {CaveSql(owner, other, "pestera 9", "invented_git_b", 998)}
            INSERT INTO pipeline_projects (id, kind, cave_feature_id, name, repository_url, branch, definition, watching,
                created_by, owner_user_id, visibility, created_at, updated_at)
            VALUES ('{plain}', 0, '{cave}', 'invented', 'https://git.invalid/plain.git', 'main', '{"{}"}', true, '{owner}',
                '{owner}', 0, now(), now());
            INSERT INTO pipeline_projects (id, kind, cave_feature_id, name, repository_url, branch, username, protected_token,
                definition, watching, created_by, owner_user_id, visibility, created_at, updated_at)
            VALUES ('{withToken}', 0, '{cave}', 'invented token', 'https://git.invalid/token.git', 'main', 'reader',
                'invented-protected-text', '{"{}"}', false, '{owner}', '{owner}', 0, now(), now());
            INSERT INTO pipeline_runs (id, pipeline_project_id, trigger, ref, status, commit_sha, created_at, updated_at, finished_at)
            VALUES ('{Guid.CreateVersion7()}', '{plain}', 1, 'refs/heads/main', 2, '{new string('a', 40)}', now(), now(), now());
            INSERT INTO pipeline_project_targets (pipeline_project_id, target_id, cave_feature_id, bound_by, created_at, updated_at)
            VALUES ('{plain}', 'upper', '{other}', '{owner}', now(), now());
            """);

        var before = await FingerprintAsync(connectionString, columns: null);
        before.Keys.ShouldNotContain("git_accounts");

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
            var links = await db.PipelineProjects.AsNoTracking().Where(p => p.CaveFeatureId == cave).ToListAsync();
            links.Count.ShouldBe(2);
            links.ShouldAllBe(p => p.HostedRepository == null && !p.ProtectBranch, "an existing link is a link to an address somebody typed");
            links.Single(p => p.Id == withToken).ProtectedToken.ShouldBe("invented-protected-text");
        }
    }

    [Fact]
    public async Task The_keys_hold_one_server_row_no_token_on_a_hosted_link_and_a_repositorys_caves_past_the_caves_own_row()
    {
        var connectionString = await DatabaseAtAsync(target: null);
        var owner = Guid.CreateVersion7();
        var cave = Guid.CreateVersion7();
        var link = Guid.CreateVersion7();
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            {MigrationFixtureSql.User(owner, "migration-git-keys")}
            {CaveSql(owner, cave, "pestera 10", "invented_git_c", 999)}
            INSERT INTO git_hosted_repositories (name, state, created_by, created_at, updated_at)
            VALUES ('invented-survey', 0, '{owner}', now(), now());
            INSERT INTO git_hosted_repository_caves (repository_name, cave_feature_id, added_at, added_by_project)
            VALUES ('invented-survey', '{cave}', now(), '{link}');
            INSERT INTO pipeline_projects (id, kind, cave_feature_id, name, repository_url, branch, hosted_repository,
                definition, watching, created_by, owner_user_id, visibility, created_at, updated_at)
            VALUES ('{link}', 0, '{cave}', 'invented hosted', 'http://git:3000/silexgis/invented-survey.git', 'main',
                'invented-survey', '{"{}"}', true, '{owner}', '{owner}', 0, now(), now());
            INSERT INTO git_accounts (user_id, remote_id, username, state, created_at, updated_at)
            VALUES ('{owner}', 7, 'invented-caver', 0, now(), now());
            INSERT INTO git_tokens (id, user_id, name, remote_id, last_eight, access, expires_at, created_at)
            VALUES ('{Guid.CreateVersion7()}', '{owner}', 'laptop', 3, 'abcd1234', 1, now() + interval '1 year', now());
            INSERT INTO git_server_state (id, updated_at) VALUES (1, now());
            """);

        // One row of the server's state; its findings start empty.
        (await MigrationFixtureSql.TextAsync(connectionString, "SELECT findings::text FROM git_server_state")).ShouldBe("{}");
        await Should.ThrowAsync<PostgresException>(() =>
            MigrationFixtureSql.ExecuteAsync(connectionString, "INSERT INTO git_server_state (id, updated_at) VALUES (2, now());"));

        // A hosted link stores no token.
        var refused = await Should.ThrowAsync<PostgresException>(() => MigrationFixtureSql.ExecuteAsync(
            connectionString, $"UPDATE pipeline_projects SET protected_token = 'invented' WHERE id = '{link}';"));
        refused.ConstraintName.ShouldBe("ck_pipeline_projects_hosted_without_token");

        // A repository a link names is not removed from under it.
        await Should.ThrowAsync<PostgresException>(() => MigrationFixtureSql.ExecuteAsync(
            connectionString, "DELETE FROM git_hosted_repositories WHERE name = 'invented-survey';"));

        // Two tokens of one person do not share a label while both are live; a revoked one frees it.
        await Should.ThrowAsync<PostgresException>(() => MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            INSERT INTO git_tokens (id, user_id, name, access, expires_at, created_at)
            VALUES ('{Guid.CreateVersion7()}', '{owner}', 'laptop', 0, now() + interval '1 day', now());
            """));
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            UPDATE git_tokens SET revoked_at = now() WHERE user_id = '{owner}';
            INSERT INTO git_tokens (id, user_id, name, access, expires_at, created_at)
            VALUES ('{Guid.CreateVersion7()}', '{owner}', 'laptop', 0, now() + interval '1 day', now());
            """);

        // The cave's row going takes the link with it, and leaves the repository held to the cave.
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            DELETE FROM caves WHERE id = '{cave}';
            DELETE FROM features WHERE id = '{cave}';
            """);
        (await MigrationFixtureSql.CountAsync(connectionString, $"SELECT count(*) FROM pipeline_projects WHERE id = '{link}'")).ShouldBe(0L);
        (await MigrationFixtureSql.CountAsync(connectionString,
            $"SELECT count(*) FROM git_hosted_repository_caves WHERE cave_feature_id = '{cave}'")).ShouldBe(1L);

        // The person's account going takes their git account and its tokens; the repository they made stays.
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"DELETE FROM users WHERE id = '{owner}';");
        (await MigrationFixtureSql.CountAsync(connectionString, "SELECT count(*) FROM git_accounts")).ShouldBe(0L);
        (await MigrationFixtureSql.CountAsync(connectionString, "SELECT count(*) FROM git_tokens")).ShouldBe(0L);
        (await MigrationFixtureSql.CountAsync(connectionString,
            "SELECT count(*) FROM git_hosted_repositories WHERE name = 'invented-survey' AND created_by IS NULL")).ShouldBe(1L);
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
        var name = $"silexgis_gitmig_{Guid.NewGuid():N}";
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
