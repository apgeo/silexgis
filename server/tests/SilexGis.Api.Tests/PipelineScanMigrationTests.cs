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
/// The update that lets a scan be compared with the survey of a release, taken back and made again over
/// a database that holds such a comparison: it goes with the columns that say what it is of, the
/// comparison with a line plot stays as it was, and the update can be made again.
/// </summary>
public sealed class PipelineScanMigrationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string BeforeReleaseScans = "20261229211603_PipelineJoins";

    [Fact]
    public async Task Taken_back_and_made_again_it_drops_the_comparisons_with_releases_and_keeps_those_with_line_plots()
    {
        var name = $"silexgis_scanmig_{Guid.NewGuid():N}";
        await MigrationFixtureSql.ExecuteAsync(postgres.ConnectionString, $"CREATE DATABASE \"{name}\"");
        try
        {
            var connectionString = new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = name, Pooling = false }.ConnectionString;
            await using var db = new SilexGisDbContext(new DbContextOptionsBuilder<SilexGisDbContext>()
                .UseNpgsql(connectionString, o => o.UseNetTopologySuite())
                .UseSnakeCaseNamingConvention()
                .UseOpenIddict()
                .Options);
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync();
            var plotted = await SeedAsync(db, connectionString);
            const string All = "SELECT count(*) FROM scan_comparisons";
            (await MigrationFixtureSql.CountAsync(connectionString, All)).ShouldBe(2);

            await migrator.MigrateAsync(BeforeReleaseScans);
            (await MigrationFixtureSql.CountAsync(connectionString, All)).ShouldBe(1);
            await migrator.MigrateAsync();
            (await MigrationFixtureSql.CountAsync(connectionString, $"{All} WHERE id = '{plotted}' AND pipeline_release_id IS NULL")).ShouldBe(1);
        }
        finally
        {
            await MigrationFixtureSql.ExecuteAsync(postgres.ConnectionString, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
        }
    }

    /// <summary>A comparison of one model with a line plot, whose id is answered, and one with a release; everything invented.</summary>
    private static async Task<Guid> SeedAsync(SilexGisDbContext db, string connectionString)
    {
        var (owner, cave, file) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var (scan, plot) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            {MigrationFixtureSql.User(owner, "migration-scan-owner")}
            INSERT INTO features (id, kind, category, name, owner_user_id, visibility, location_protected,
                is_protected_effective, ancestor_ids, created_at, updated_at)
            VALUES ('{cave}', {(short)FeatureKind.Cave}, 0, 'pestera 14', '{owner}', 0, false, false, '{"{}"}', now(), now());
            INSERT INTO cave_types (code, name, sort_order, created_at, updated_at)
            VALUES ('invented_scan_type', 'Invented class', 994, now(), now());
            INSERT INTO caves (id, cave_type_id, exploration_status, is_show_cave, entrance_count)
            SELECT '{cave}', t.id, 0, false, 0 FROM cave_types t WHERE t.code = 'invented_scan_type';
            {MigrationFixtureSql.DocumentWithFile(owner, Guid.CreateVersion7(), Guid.CreateVersion7(), file, "Invented", (short)FileKind.Survey, "invented.lox")}
            {MigrationFixtureSql.SurveyModel(scan, cave, file, "Invented scan")}
            {MigrationFixtureSql.SurveyModel(plot, cave, file, "Invented plot")}
            """);
        var link = new PipelineProject
        {
            CaveFeatureId = cave, Name = "invented", RepositoryUrl = "https://git.invalid/scan.git", Branch = "main", OwnerUserId = owner,
        };
        var release = new PipelineRelease
        {
            PipelineProjectId = link.Id, Number = 1, SourceRef = "refs/heads/main", CommitSha = new string('a', 40), DefinitionHash = new string('b', 64),
        };
        var withPlot = new ScanComparisonRow { CaveFeatureId = cave, ScanModelId = scan, LineModelId = plot };
        db.AddRange(link, release, withPlot, new ScanComparisonRow
        {
            CaveFeatureId = cave, ScanModelId = scan, PipelineReleaseId = release.Id, TargetId = "main",
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return withPlot.Id;
    }
}
