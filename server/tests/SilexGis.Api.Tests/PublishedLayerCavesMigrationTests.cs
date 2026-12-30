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

namespace SilexGis.Api.Tests;

/// <summary>
/// The update that has a vector layer keep the caves a repository's builds may have drawn into it, made over
/// a database that holds such layers already: each is given every cave its repository is known by, a layer
/// somebody uploaded is given none, and no row is lost.
/// </summary>
public sealed class PublishedLayerCavesMigrationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string Before = "20261229234924_ScansOfLinkedRepositories";

    [Fact]
    public async Task Layers_published_before_it_are_given_every_cave_their_repository_is_known_by()
    {
        var name = $"silexgis_layercaves_{Guid.NewGuid():N}";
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
            (await MigrationFixtureSql.CountAsync(connectionString, "SELECT count(*) FROM geofiles")).ShouldBe(3);
            (await MigrationFixtureSql.CountAsync(
                connectionString, "SELECT count(*) FROM information_schema.columns WHERE table_name = 'geofiles' AND column_name = 'build_caves'")).ShouldBe(0);

            await migrator.MigrateAsync();

            var layers = await db.Geofiles.AsNoTracking().ToDictionaryAsync(g => g.Id);
            layers.Count.ShouldBe(3);
            layers[seeded.Many].BuildCaves.ShouldNotBeNull().ShouldBe(
                [
                    seeded.Own, seeded.Bound, seeded.OfPublication, seeded.OfRelease, seeded.OfHosted, seeded.TiedTo, Guid.Empty,
                ],
                ignoreOrder: true);
            layers[seeded.Many].CaveFeatureId.ShouldBe(seeded.TiedTo);
            layers[seeded.One].BuildCaves.ShouldBe([seeded.Own]);
            layers[seeded.Uploaded].BuildCaves.ShouldBeNull();
            layers[seeded.Uploaded].CaveFeatureId.ShouldBe(seeded.Own);
            (await db.Documents.CountAsync(d => d.LayerCaves == null)).ShouldBe(3);
        }
        finally
        {
            await MigrationFixtureSql.ExecuteAsync(postgres.ConnectionString, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
        }
    }

    private sealed record Seeded(
        Guid Many, Guid One, Guid Uploaded, Guid Own, Guid Bound, Guid OfPublication, Guid OfRelease, Guid OfHosted, Guid TiedTo);

    /// <summary>
    /// One layer of a link that knows its caves from every place there is one, one of a link of a single cave,
    /// and one somebody uploaded; everything invented.
    /// </summary>
    private static async Task<Seeded> SeedAsync(SilexGisDbContext db, string connectionString)
    {
        var owner = Guid.CreateVersion7();
        var caves = Enumerable.Range(0, 6).Select(_ => Guid.CreateVersion7()).ToArray();
        var files = Enumerable.Range(0, 3).Select(_ => Guid.CreateVersion7()).ToArray();
        await MigrationFixtureSql.ExecuteAsync(connectionString, $"""
            {MigrationFixtureSql.User(owner, "migration-layer-owner")}
            INSERT INTO cave_types (code, name, sort_order, created_at, updated_at)
            VALUES ('invented_layer_type', 'Invented class', 993, now(), now());
            {string.Concat(caves.Select((cave, i) => $"""
                INSERT INTO features (id, kind, category, name, owner_user_id, visibility, location_protected,
                    is_protected_effective, ancestor_ids, created_at, updated_at)
                VALUES ('{cave}', {(short)FeatureKind.Cave}, 0, 'pestera {i}', '{owner}', 0, false, false, '{"{}"}', now(), now());
                INSERT INTO caves (id, cave_type_id, exploration_status, is_show_cave, entrance_count)
                SELECT '{cave}', t.id, 0, false, 0 FROM cave_types t WHERE t.code = 'invented_layer_type';
                """))}
            {string.Concat(files.Select((file, i) => MigrationFixtureSql.DocumentWithFile(
                owner, Guid.CreateVersion7(), Guid.CreateVersion7(), file, $"Invented {i}", (short)FileKind.Vector, $"invented{i}.kml")))}
            """);

        Geofile Layer(int file, Guid? tie) => new()
        {
            Name = $"invented {file}", FileId = files[file], Format = GeofileFormat.Kml, OwnerUserId = owner, CaveFeatureId = tie,
        };
        var (own, bound, ofPublication, ofRelease, ofHosted, tiedTo) = (caves[0], caves[1], caves[2], caves[3], caves[4], caves[5]);
        var (many, one, uploaded) = (Layer(0, tiedTo), Layer(1, own), Layer(2, own));
        db.GitHostedRepositories.Add(new GitHostedRepository { Name = "invented-hosted", CreatedBy = owner, Generation = 1 });
        db.GitHostedRepositoryCaves.Add(new GitHostedRepositoryCave
        {
            RepositoryName = "invented-hosted", CaveFeatureId = ofHosted, AddedAt = DateTimeOffset.UtcNow, AddedByProject = Guid.CreateVersion7(),
        });
        var of = Link(own, owner, "invented-hosted");
        var single = Link(own, owner, hosted: null);
        db.AddRange(many, one, uploaded, of, single);
        db.PipelineProjectTargets.AddRange(
            new PipelineProjectTarget { PipelineProjectId = of.Id, TargetId = "north", CaveFeatureId = bound, BoundBy = owner },
            new PipelineProjectTarget { PipelineProjectId = of.Id, TargetId = "gone", CaveFeatureId = null, BoundBy = owner });
        await db.SaveChangesAsync();

        // The first publication covered more than the second, which the slot names.
        var (firstRelease, secondRelease) = (Release(of, 1, [own, ofRelease]), Release(of, 2, [own]));
        db.AddRange(firstRelease, secondRelease);
        var slot = Slot(of, own, many.Id);
        slot.LastReleaseId = secondRelease.Id;
        db.AddRange(slot, Slot(single, own, one.Id));
        await db.SaveChangesAsync();
        var (first, second) = (Publication(of, firstRelease, 1, [own, ofPublication], owner), Publication(of, secondRelease, 2, [own], owner));
        db.AddRange(first, second);
        await db.SaveChangesAsync();
        db.PipelinePublicationOutputs.Add(new PipelinePublicationOutput
        {
            PipelinePublicationId = first.Id, TargetId = "main", OutputId = "outline", Role = PipelineSlotRole.VectorLayer,
            Outcome = PipelinePublishOutcome.Created, PipelineSlotId = slot.Id,
        });
        slot.LastPublicationId = second.Id;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return new Seeded(many.Id, one.Id, uploaded.Id, own, bound, ofPublication, ofRelease, ofHosted, tiedTo);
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

    private static PipelineSlot Slot(PipelineProject link, Guid cave, Guid layer) => new()
    {
        PipelineProjectId = link.Id, TargetId = "main", OutputId = "outline", Role = PipelineSlotRole.VectorLayer, CaveFeatureId = cave, GeofileId = layer,
    };
}
