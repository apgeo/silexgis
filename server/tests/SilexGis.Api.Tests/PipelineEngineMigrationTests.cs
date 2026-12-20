// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The step engine's migration over a database holding builds of the first engine: a finished build
/// stays as history with its steps' placement moved to its own column; a build under way or waiting
/// cannot be carried on and is failed, and its job removed. And the update that lets a build be kept
/// and a repository have a space limit of its own, over a database holding builds: it only adds.
/// </summary>
public sealed class PipelineEngineMigrationTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Before = "20261217002859_AddPipelineProjects";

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
    public async Task Builds_of_the_first_engine_are_kept_when_finished_and_failed_with_their_jobs_removed_when_not()
    {
        var connectionString = await DatabaseAtAsync(Before);
        var owner = Guid.CreateVersion7();
        var cave = Guid.CreateVersion7();
        var otherCave = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var otherProject = Guid.CreateVersion7();
        var finished = Guid.CreateVersion7();
        var running = Guid.CreateVersion7();
        var queued = Guid.CreateVersion7();
        var finishedStep = Guid.CreateVersion7();
        var runningStep = Guid.CreateVersion7();
        var waitingStep = Guid.CreateVersion7();
        var finishedAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

        // One active build per project, so the running one and the queued one are of two projects.
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            {MigrationFixtureSql.User(owner, "migration-owner")}
            INSERT INTO features (id, kind, category, name, owner_user_id, visibility, location_protected,
                is_protected_effective, ancestor_ids, created_at, updated_at)
            VALUES ('{cave}', {(short)FeatureKind.Cave}, 0, 'pestera 1', '{owner}', 0, false, false, '{"{}"}', now(), now()),
                   ('{otherCave}', {(short)FeatureKind.Cave}, 0, 'pestera 2', '{owner}', 0, false, false, '{"{}"}', now(), now());
            INSERT INTO cave_types (code, name, sort_order, created_at, updated_at)
            VALUES ('invented_pipeline_class', 'Invented class', 991, now(), now());
            INSERT INTO caves (id, cave_type_id, exploration_status, is_show_cave, entrance_count)
            SELECT v.id, t.id, 0, false, 0
            FROM cave_types t, (VALUES ('{cave}'::uuid), ('{otherCave}'::uuid)) AS v(id)
            WHERE t.code = 'invented_pipeline_class';
            INSERT INTO pipeline_projects (id, kind, cave_feature_id, name, repository_url, branch, definition, watching,
                created_by, created_at, updated_at)
            VALUES ('{project}', 0, '{cave}', 'invented', 'https://git.invalid/one.git', 'main', '{"{}"}', true, '{owner}', now(), now()),
                   ('{otherProject}', 0, '{otherCave}', 'invented', 'https://git.invalid/two.git', 'main', '{"{}"}', true, '{owner}', now(), now());
            INSERT INTO pipeline_runs (id, pipeline_project_id, trigger, ref, status, commit_sha, created_at, updated_at, finished_at)
            VALUES ('{finished}', '{project}', 1, 'refs/heads/main', 2, '{new string('a', 40)}', now(), now(), '{finishedAt:O}'),
                   ('{running}', '{project}', 1, 'refs/heads/main', 1, NULL, now(), now(), NULL),
                   ('{queued}', '{otherProject}', 0, 'refs/heads/main', 0, NULL, now(), now(), NULL);
            INSERT INTO pipeline_step_runs (id, pipeline_run_id, step_id, step_type, position, status, attempt, worker,
                created_at, updated_at)
            VALUES ('{finishedStep}', '{finished}', 'fetch', 'git.fetch@1', 0, 2, 1, 'api', now(), now()),
                   ('{runningStep}', '{running}', 'fetch', 'git.fetch@1', 0, 1, 1, 'api', now(), now()),
                   ('{waitingStep}', '{running}', 'compile', 'therion.compile@1', 1, 0, 0, 'worker:therion', now(), now());
            INSERT INTO processing_jobs (kind, payload, status, attempts, created_at) VALUES
                ('pipeline-run', '{"{"}"pipelineRunId": "{running}"{"}"}', 1, 1, now()),
                ('pipeline-run', '{"{"}"pipelineRunId": "{queued}"{"}"}', 0, 0, now()),
                ('pipeline-run', '{"{"}"pipelineRunId": "{finished}"{"}"}', 2, 1, now()),
                ('text-extraction', '{"{}"}', 0, 0, now());
            """);

        await using (var db = Context(connectionString))
        {
            await db.GetService<IMigrator>().MigrateAsync();
            (await db.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();
        }

        await using (var db = Context(connectionString))
        {
            var runs = await db.PipelineRuns.AsNoTracking().ToDictionaryAsync(r => r.Id);
            runs[finished].Status.ShouldBe(PipelineStatus.Succeeded);
            runs[finished].ErrorCode.ShouldBeNull();
            runs[finished].FinishedAt.ShouldBe(finishedAt);
            foreach (var id in new[] { running, queued })
            {
                runs[id].Status.ShouldBe(PipelineStatus.Failed);
                runs[id].ErrorCode.ShouldBe(PipelineFailureSentences.InterruptedByUpgrade);
                runs[id].ErrorMessage.ShouldBe(PipelineFailureSentences.For(PipelineFailureSentences.InterruptedByUpgrade));
                runs[id].FinishedAt.ShouldNotBeNull();
            }

            var steps = await db.PipelineStepRuns.AsNoTracking().ToDictionaryAsync(s => s.Id);
            steps[finishedStep].Status.ShouldBe(PipelineStatus.Succeeded);
            steps[finishedStep].Placement.ShouldBe("api");
            steps[finishedStep].Worker.ShouldBeNull();
            steps[runningStep].Status.ShouldBe(PipelineStatus.Skipped);
            steps[waitingStep].Status.ShouldBe(PipelineStatus.Skipped);
            steps[runningStep].FinishedAt.ShouldNotBeNull();
            steps[waitingStep].FinishedAt.ShouldNotBeNull();
            steps[waitingStep].Placement.ShouldBe("worker:therion");

            var jobs = await db.ProcessingJobs.AsNoTracking().ToListAsync();
            jobs.Where(j => j.Kind == "pipeline-run")
                .ShouldAllBe(j => j.Status != ProcessingJobStatus.Queued && j.Status != ProcessingJobStatus.Running);
            jobs.Count(j => j.Kind == "pipeline-run").ShouldBe(1);
            jobs.Count(j => j.Kind == ProcessingJobKinds.TextExtraction).ShouldBe(1);

            // Nothing is left active, so both projects can build again.
            (await db.PipelineRuns.CountAsync(r => r.Status == PipelineStatus.Queued || r.Status == PipelineStatus.Running)).ShouldBe(0);
        }
    }

    private const string BeforeKept = "20261218114556_PipelineSandboxAndStore";

    [Fact]
    public async Task Kept_builds_and_repository_limits_add_to_a_database_with_builds_and_change_none_of_its_rows()
    {
        var connectionString = await DatabaseAtAsync(BeforeKept);
        var owner = Guid.CreateVersion7();
        var cave = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var ended = Guid.CreateVersion7();
        var finishedAt = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            {MigrationFixtureSql.User(owner, "migration-kept-owner")}
            INSERT INTO features (id, kind, category, name, owner_user_id, visibility, location_protected,
                is_protected_effective, ancestor_ids, created_at, updated_at)
            VALUES ('{cave}', {(short)FeatureKind.Cave}, 0, 'pestera 3', '{owner}', 0, false, false, '{"{}"}', now(), now());
            INSERT INTO cave_types (code, name, sort_order, created_at, updated_at)
            VALUES ('invented_kept_class', 'Invented class', 992, now(), now());
            INSERT INTO caves (id, cave_type_id, exploration_status, is_show_cave, entrance_count)
            SELECT '{cave}', t.id, 0, false, 0 FROM cave_types t WHERE t.code = 'invented_kept_class';
            INSERT INTO pipeline_projects (id, kind, cave_feature_id, name, repository_url, branch, definition, watching,
                created_by, created_at, updated_at)
            VALUES ('{project}', 0, '{cave}', 'invented', 'https://git.invalid/kept.git', 'main', '{"{}"}', true, '{owner}', now(), now());
            INSERT INTO pipeline_runs (id, pipeline_project_id, trigger, ref, status, commit_sha, created_at, updated_at, finished_at)
            VALUES ('{ended}', '{project}', 1, 'refs/heads/main', 2, '{new string('b', 40)}', now(), now(), '{finishedAt:O}');
            INSERT INTO storage_alert_states (limit_kind, level, changed_at) VALUES (0, 1, now()), (4, 2, now());
            """);

        // Through every later migration too: the rows are read through today's model, which has the
        // columns the later migrations add.
        await using (var db = Context(connectionString))
        {
            await db.GetService<IMigrator>().MigrateAsync();
        }

        await using (var db = Context(connectionString))
        {
            var run = await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == ended);
            run.Status.ShouldBe(PipelineStatus.Succeeded);
            run.FinishedAt.ShouldBe(finishedAt);
            run.KeptAt.ShouldBeNull("no build was kept before there was a way to keep one");
            run.KeptBy.ShouldBeNull();
            run.KeptNote.ShouldBeNull();
            (await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == project)).StoreMaxBytes.ShouldBeNull();
            (await db.PipelineProjectStoreStates.CountAsync()).ShouldBe(0);
            (await db.StorageAlertStates.AsNoTracking().OrderBy(s => s.LimitKind).Select(s => (short)s.LimitKind).ToListAsync())
                .ShouldBe([0, 4]);
        }

        // The widened check takes the repository builds' own ceiling, and still refuses past it.
        await MigrationFixtureSql.ExecuteAsync(connectionString, "INSERT INTO storage_alert_states (limit_kind, level, changed_at) VALUES (5, 1, now());");
        await Should.ThrowAsync<PostgresException>(() => MigrationFixtureSql.ExecuteAsync(
            connectionString, "INSERT INTO storage_alert_states (limit_kind, level, changed_at) VALUES (6, 1, now());"));

        // The level of a repository goes with it.
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            INSERT INTO pipeline_project_store_states (pipeline_project_id, level, changed_at) VALUES ('{project}', 2, now());
            DELETE FROM pipeline_projects WHERE id = '{project}';
            """);
        await using (var db = Context(connectionString))
        {
            (await db.PipelineProjectStoreStates.CountAsync()).ShouldBe(0);
        }
    }

    private const string BeforeTrial = "20261219104219_PipelineKeptBuildsAndRepositoryLimits";

    [Fact]
    public async Task Trial_builds_add_to_a_database_with_builds_and_change_none_of_its_rows()
    {
        var connectionString = await DatabaseAtAsync(BeforeTrial);
        var owner = Guid.CreateVersion7();
        var cave = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var ended = Guid.CreateVersion7();
        var finishedAt = new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            {MigrationFixtureSql.User(owner, "migration-trial-owner")}
            INSERT INTO features (id, kind, category, name, owner_user_id, visibility, location_protected,
                is_protected_effective, ancestor_ids, created_at, updated_at)
            VALUES ('{cave}', {(short)FeatureKind.Cave}, 0, 'pestera 4', '{owner}', 0, false, false, '{"{}"}', now(), now());
            INSERT INTO cave_types (code, name, sort_order, created_at, updated_at)
            VALUES ('invented_trial_class', 'Invented class', 993, now(), now());
            INSERT INTO caves (id, cave_type_id, exploration_status, is_show_cave, entrance_count)
            SELECT '{cave}', t.id, 0, false, 0 FROM cave_types t WHERE t.code = 'invented_trial_class';
            INSERT INTO pipeline_projects (id, kind, cave_feature_id, name, repository_url, branch, definition, watching,
                created_by, owner_user_id, visibility, created_at, updated_at)
            VALUES ('{project}', 0, '{cave}', 'invented', 'https://git.invalid/trial.git', 'main', '{"{}"}', true, '{owner}',
                '{owner}', 0, now(), now());
            INSERT INTO pipeline_runs (id, pipeline_project_id, trigger, ref, status, commit_sha, created_at, updated_at, finished_at)
            VALUES ('{ended}', '{project}', 1, 'refs/heads/main', 2, '{new string('c', 40)}', now(), now(), '{finishedAt:O}');
            """);

        await using (var db = Context(connectionString))
        {
            await db.GetService<IMigrator>().MigrateAsync();
        }

        await using (var db = Context(connectionString))
        {
            var run = await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == ended);
            run.TrialScale.ShouldBeNull("every build before trials is an ordinary build");
            run.Status.ShouldBe(PipelineStatus.Succeeded);
            run.FinishedAt.ShouldBe(finishedAt);
            run.CommitSha.ShouldBe(new string('c', 40));
        }

        // The scale a trial is given stays in the range a build draws at.
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"UPDATE pipeline_runs SET trial_scale = 2000 WHERE id = '{ended}';");
        await Should.ThrowAsync<PostgresException>(() => MigrationFixtureSql.ExecuteAsync(
            connectionString, $"UPDATE pipeline_runs SET trial_scale = 10 WHERE id = '{ended}';"));
    }

    private async Task<string> DatabaseAtAsync(string target)
    {
        var name = $"silexgis_pipeengine_{Guid.NewGuid():N}";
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
