// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Migrations;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The update that has a published plan and a map sheet keep the caves a repository's builds may have drawn
/// into them, made over a database that holds such things already: each is given every cave its repository is
/// known by and a plan is marked as the repository's, one in the bin too; what a person uploaded or saved is
/// left as it was, and no row is lost.
/// </summary>
public sealed class PublishedDrawingCavesMigrationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Before = "20261230115747_CavesOfPublishedLayers";

    [Fact]
    public async Task Things_published_before_it_are_given_every_cave_their_repository_is_known_by()
    {
        var name = $"silexgis_drawncaves_{Guid.NewGuid():N}";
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

            // The pipeline's own rows are written through the model, whose columns the step before has too;
            // then the step is taken back and made again over them, as an installation meets it.
            await migrator.MigrateAsync();
            var seeded = await SeedAsync(db, connectionString);
            await migrator.MigrateAsync(Before);
            (await MigrationFixtureSql.CountAsync(connectionString, "SELECT count(*) FROM georeferenced_maps")).ShouldBe(2);
            (await MigrationFixtureSql.CountAsync(
                connectionString,
                "SELECT count(*) FROM information_schema.columns WHERE (table_name = 'georeferenced_maps' AND column_name = 'build_caves')"
                + " OR (table_name = 'documents' AND column_name = 'written_by_repository')")).ShouldBe(0);

            await migrator.MigrateAsync();

            var plans = await db.Documents.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(d => d.Id);
            var sheets = await db.GeoreferencedMaps.AsNoTracking().ToDictionaryAsync(m => m.Id);
            plans.Count.ShouldBe(6);
            sheets.Count.ShouldBe(2);
            Guid[] known = [seeded.Own, seeded.Bound, seeded.OfPublication, seeded.OfRelease, seeded.OfHosted, Guid.Empty];
            plans[seeded.Plan].BuildCaves.ShouldNotBeNull().ShouldBe(known, ignoreOrder: true);
            plans[seeded.Plan].WrittenByRepository.ShouldBeTrue();
            plans[seeded.Plan].DeletedAt.ShouldNotBeNull("in the bin before, and after");
            sheets[seeded.Sheet].BuildCaves.ShouldNotBeNull().ShouldBe([.. known, seeded.TiedTo], ignoreOrder: true);
            sheets[seeded.Sheet].CaveFeatureId.ShouldBe(seeded.TiedTo);
            plans[seeded.PlanOfOne].BuildCaves.ShouldBe([seeded.Own]);
            plans[seeded.PlanOfOne].WrittenByRepository.ShouldBeTrue();
            sheets[seeded.Uploaded].BuildCaves.ShouldBeNull();
            sheets[seeded.Uploaded].CaveFeatureId.ShouldBe(seeded.Own);
            plans[seeded.Saved].BuildCaves.ShouldBe([seeded.Own, seeded.Bound]);
            plans.Values.Count(d => d.WrittenByRepository).ShouldBe(2, "neither what a person saved nor what keeps a sheet's file");

            // Run again it finds nothing to do, whatever was published or unlinked since.
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            foreach (var statement in new[] { DrawnCavesOfPlansAndSheetsSql.Documents, DrawnCavesOfPlansAndSheetsSql.Sheets })
            {
                await using var again = new NpgsqlCommand(statement, connection);
                (await again.ExecuteNonQueryAsync()).ShouldBe(0, statement);
            }
        }
        finally
        {
            await MigrationFixtureSql.ExecuteAsync(postgres.ConnectionString, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
        }
    }

    private sealed record Seeded(
        Guid Plan, Guid PlanOfOne, Guid Saved, Guid Sheet, Guid Uploaded, Guid Own, Guid Bound, Guid OfPublication, Guid OfRelease, Guid OfHosted, Guid TiedTo);

    /// <summary>
    /// A plan, in the bin, and a sheet of a link that knows its caves from every place there is one, a plan of a
    /// link of a single cave, a sheet somebody uploaded and a document somebody saved out of a build;
    /// everything invented.
    /// </summary>
    private static async Task<Seeded> SeedAsync(SilexGisDbContext db, string connectionString)
    {
        var owner = Guid.CreateVersion7();
        var caves = Enumerable.Range(0, 6).Select(_ => Guid.CreateVersion7()).ToArray();
        var documents = Enumerable.Range(0, 6).Select(_ => Guid.CreateVersion7()).ToArray();
        var files = Enumerable.Range(0, 6).Select(_ => Guid.CreateVersion7()).ToArray();
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            {MigrationFixtureSql.User(owner, "migration-plan-owner")}
            INSERT INTO cave_types (code, name, sort_order, created_at, updated_at)
            VALUES ('invented_plan_type', 'Invented class', 993, now(), now());
            {string.Concat(caves.Select((cave, i) => $"""
                INSERT INTO features (id, kind, category, name, owner_user_id, visibility, location_protected,
                    is_protected_effective, ancestor_ids, created_at, updated_at)
                VALUES ('{cave}', {(short)FeatureKind.Cave}, 0, 'pestera {i}', '{owner}', 0, false, false, '{"{}"}', now(), now());
                INSERT INTO caves (id, cave_type_id, exploration_status, is_show_cave, entrance_count)
                SELECT '{cave}', t.id, 0, false, 0 FROM cave_types t WHERE t.code = 'invented_plan_type';
                """))}
            {string.Concat(files.Select((file, i) => MigrationFixtureSql.DocumentWithFile(
                owner, documents[i], Guid.CreateVersion7(), file, $"Invented {i}", (short)FileKind.Document, $"invented{i}.pdf")))}
            """);

        GeoreferencedMap Sheet(int file, Guid tie) => new()
        {
            Name = $"invented {file}", FileId = files[file], SourceFileId = files[file], MapKind = MapKind.CaveMap, OwnerUserId = owner, CaveFeatureId = tie,
        };
        var (own, bound, ofPublication, ofRelease, ofHosted, tiedTo) = (caves[0], caves[1], caves[2], caves[3], caves[4], caves[5]);
        var (sheet, uploaded) = (Sheet(3, tiedTo), Sheet(4, own));
        var (plan, planOfOne, saved) = (documents[0], documents[1], documents[2]);
        db.GitHostedRepositories.Add(new GitHostedRepository { Name = "invented-hosted", CreatedBy = owner, Generation = 1 });
        db.GitHostedRepositoryCaves.Add(new GitHostedRepositoryCave
        {
            RepositoryName = "invented-hosted", CaveFeatureId = ofHosted, AddedAt = DateTimeOffset.UtcNow, AddedByProject = Guid.CreateVersion7(),
        });
        var of = Link(own, owner, "invented-hosted");
        var single = Link(own, owner, hosted: null);
        db.AddRange(sheet, uploaded, of, single);
        db.PipelineProjectTargets.AddRange(
            new PipelineProjectTarget { PipelineProjectId = of.Id, TargetId = "north", CaveFeatureId = bound, BoundBy = owner },
            new PipelineProjectTarget { PipelineProjectId = of.Id, TargetId = "gone", CaveFeatureId = null, BoundBy = owner });
        await db.SaveChangesAsync();

        // The first publication covered more than the second, which the slot names.
        var (firstRelease, secondRelease) = (Release(of, 1, [own, ofRelease]), Release(of, 2, [own]));
        db.AddRange(firstRelease, secondRelease);
        PipelineSlot[] slots = [Slot(of, own, PipelineSlotRole.Document, plan), Slot(of, own, PipelineSlotRole.MapSheet, sheet.Id)];
        foreach (var slot in slots)
        {
            slot.LastReleaseId = secondRelease.Id;
        }

        db.AddRange([.. slots, Slot(single, own, PipelineSlotRole.Document, planOfOne)]);
        await db.SaveChangesAsync();
        var (first, second) = (Publication(of, firstRelease, 1, [own, ofPublication], owner), Publication(of, secondRelease, 2, [own], owner));
        db.AddRange(first, second);
        await db.SaveChangesAsync();
        foreach (var slot in slots)
        {
            db.PipelinePublicationOutputs.Add(new PipelinePublicationOutput
            {
                PipelinePublicationId = first.Id, TargetId = "main", OutputId = "plan", Role = slot.Role,
                Outcome = PipelinePublishOutcome.Created, PipelineSlotId = slot.Id,
            });
            slot.LastPublicationId = second.Id;
        }

        await db.Documents.Where(d => d.Id == saved).ExecuteUpdateAsync(s => s.SetProperty(d => d.BuildCaves, new[] { own, bound }));
        await db.Documents.Where(d => d.Id == plan).ExecuteUpdateAsync(s => s.SetProperty(d => d.DeletedAt, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return new Seeded(plan, planOfOne, saved, sheet.Id, uploaded.Id, own, bound, ofPublication, ofRelease, ofHosted, tiedTo);
    }

    private static PipelineProject Link(Guid cave, Guid owner, string? hosted) => new()
    {
        CaveFeatureId = cave, Name = "invented", RepositoryUrl = $"https://git.invalid/{Guid.NewGuid():N}.git", Branch = "main",
        OwnerUserId = owner, HostedRepository = hosted,
    };

    private static PipelineRelease Release(PipelineProject link, int number, Guid[] covered) => new()
    {
        PipelineProjectId = link.Id, Number = number, SourceRef = "refs/heads/main", CommitSha = new string('a', 40),
        DefinitionHash = new string('b', 64), CoveredCaves = covered,
    };

    private static PipelinePublication Publication(PipelineProject link, PipelineRelease release, int number, Guid[] covered, Guid by) => new()
    {
        PipelineProjectId = link.Id, PipelineReleaseId = release.Id, Number = number, CoveredCaves = covered, PublishedBy = by,
        Status = PipelinePublicationStatus.Applied,
    };

    private static PipelineSlot Slot(PipelineProject link, Guid cave, PipelineSlotRole role, Guid thing) => new()
    {
        PipelineProjectId = link.Id, TargetId = "main", OutputId = "plan", Role = role, CaveFeatureId = cave,
        DocumentId = role == PipelineSlotRole.Document ? thing : null,
        GeoreferencedMapId = role == PipelineSlotRole.MapSheet ? thing : null,
    };
}
