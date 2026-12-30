// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Settings;
using SilexGis.Domain.Trips;
using SilexGis.Infrastructure.Identity;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The checklist the product ships: seeded once, owned by the administrator, readable by every
/// account, and put back whole when it is gone — but never line by line, because the list is the
/// administrator's to adapt.
/// </summary>
public sealed class ChecklistSeedTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string MigrationBeforeTheMark = "20261223230800_PipelineShareLook";

    private readonly SilexGisApiFactory factory;
    private readonly string serverConnectionString;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];

    private Guid adminId;
    private HttpClient reader = null!;

    public ChecklistSeedTests(PostgresFixture postgres)
    {
        serverConnectionString = postgres.ConnectionString;
        factory = new SilexGisApiFactory(serverConnectionString);
    }

    public async ValueTask InitializeAsync()
    {
        adminId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"cls-adm-{suffix}@t.local");
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"cls-read-{suffix}@t.local");
        reader = await AuthHelper.BearerClientAsync(factory, $"cls-read-{suffix}@t.local");
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        reader.Dispose();
        factory.Dispose();
    }

    [Fact]
    public async Task The_shipped_list_is_seeded_once_published_to_every_account_and_put_back_whole_when_lost()
    {
        // The class shares one database, and any test of it that ran first may have left a shipped
        // list that belongs to its own administrator.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().Checklists.ExecuteDeleteAsync();
        }

        await SeedTwiceAsync();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var lists = await db.Checklists.Where(c => c.Title == ChecklistSeeds.DefaultTitle).ToListAsync();
            var list = lists.ShouldHaveSingleItem();
            list.OwnerUserId.ShouldBe(adminId);
            list.Visibility.ShouldBe(Visibility.Authenticated);
            (await db.ChecklistItems.CountAsync(i => i.ChecklistId == list.Id)).ShouldBe(ChecklistSeeds.DefaultItems.Count);
        }

        // Published: a plain reader with no grant of any kind sees it, lines and all.
        var listed = await reader.GetFromJsonAsync<JsonElement>("/api/v1/checklists/");
        var shipped = listed.EnumerateArray()
            .Single(x => x.GetProperty("title").GetString() == ChecklistSeeds.DefaultTitle);
        shipped.GetProperty("items").GetArrayLength().ShouldBe(ChecklistSeeds.DefaultItems.Count);

        // A line the administrator took off stays off: the seeder puts back the list, not its lines.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var listId = await db.Checklists.Where(c => c.Title == ChecklistSeeds.DefaultTitle).Select(c => c.Id).SingleAsync();
            await db.ChecklistItems.Where(i => i.ChecklistId == listId && i.SortOrder == 0).ExecuteDeleteAsync();
            await ChecklistSeeder.SeedAsync(db, adminId);
            (await db.ChecklistItems.CountAsync(i => i.ChecklistId == listId)).ShouldBe(ChecklistSeeds.DefaultItems.Count - 1);

            // The whole list gone is a loss, and the next start puts the shipped one back whole.
            await db.Checklists.Where(c => c.Id == listId).ExecuteDeleteAsync();
            await ChecklistSeeder.SeedAsync(db, adminId);
            var restored = await db.Checklists.Where(c => c.Title == ChecklistSeeds.DefaultTitle).SingleAsync();
            (await db.ChecklistItems.CountAsync(i => i.ChecklistId == restored.Id)).ShouldBe(ChecklistSeeds.DefaultItems.Count);

            // Renamed, it is still the shipped list: the next start writes no second one.
            await db.Checklists.Where(c => c.Id == restored.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Title, "Our club's trip list"));
            await ChecklistSeeder.SeedAsync(db, adminId);
            (await db.Checklists.CountAsync(c => c.Title == ChecklistSeeds.DefaultTitle)).ShouldBe(0, "a renamed shipped list was seeded again");

            // A list of somebody's own under the shipped title does not stand in for the shipped one.
            db.Checklists.Add(new Checklist { Title = ChecklistSeeds.DefaultTitle, OwnerUserId = adminId });
            await db.SaveChangesAsync();
            await db.Checklists.Where(c => c.Id == restored.Id).ExecuteDeleteAsync();
            await ChecklistSeeder.SeedAsync(db, adminId);
            (await db.Checklists.CountAsync(c => c.Title == ChecklistSeeds.DefaultTitle)).ShouldBe(2);
            (await db.Checklists.CountAsync(c => c.IsSeeded)).ShouldBe(1);
        }
    }

    /// <summary>
    /// A fresh installation has the shipped list named on the purposes the product ships, except one
    /// somebody has already saved or given a list of their own. Later starts change nothing, and a
    /// list put back after being deleted is named nowhere.
    /// </summary>
    [Fact]
    public async Task A_fresh_installation_names_the_shipped_list_on_untouched_shipped_purposes_and_later_starts_do_not()
    {
        const string edited = "survey";
        const string ownList = "exploration";
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var codes = TripTypeSeeds.All.Select(s => s.Code).ToList();
        codes.ShouldContain(edited);
        codes.ShouldContain(ownList);

        // As a fresh installation: the shipped purposes as they
        // were seeded, one a person has saved with no list, one that names a list of theirs, and
        // one the installation added.
        await db.AppSettings.Where(s => s.Key == AppSettingSections.ShippedChecklistGiven).ExecuteDeleteAsync();
        await db.Checklists.Where(c => c.IsSeeded).ExecuteDeleteAsync();
        await db.TripTypes.Where(t => codes.Contains(t.Code))
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.DefaultChecklistId, (Guid?)null)
                .SetProperty(t => t.UpdatedAt, t => t.CreatedAt));
        var theirs = new Checklist { Title = $"Club list {suffix}", OwnerUserId = adminId };
        db.Checklists.Add(theirs);
        db.TripTypes.Add(new TripType { Code = $"cls-{suffix}", Name = "Added here" });
        await db.SaveChangesAsync();
        await db.TripTypes.Where(t => t.Code == edited)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UpdatedAt, t => t.CreatedAt.AddMinutes(1)));
        await db.TripTypes.Where(t => t.Code == ownList)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.DefaultChecklistId, theirs.Id));
        db.ChangeTracker.Clear();

        await ChecklistSeeder.SeedAsync(db, adminId);

        var shipped = await db.Checklists.Where(c => c.IsSeeded).Select(c => c.Id).SingleAsync();
        var named = await NamedAsync(db);
        named[edited].ShouldBeNull("a purpose somebody saved without a list was given one");
        named[ownList].ShouldBe(theirs.Id);
        named[$"cls-{suffix}"].ShouldBeNull("a purpose the installation added was given a list");
        foreach (var code in codes.Except([edited, ownList]))
        {
            named[code].ShouldBe(shipped, code);
        }

        // A second start changes nothing, a purpose the administrator has since cleared included.
        var cleared = codes.Except([edited, ownList]).First();
        await db.TripTypes.Where(t => t.Code == cleared)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.DefaultChecklistId, (Guid?)null));
        named[cleared] = null;
        db.ChangeTracker.Clear();
        await ChecklistSeeder.SeedAsync(db, adminId);
        (await NamedAsync(db)).OrderBy(p => p.Key).ShouldBe(named.OrderBy(p => p.Key));

        // The list deleted, which leaves the purposes that named it naming none: a start puts the
        // list back and leaves the purposes alone, even where their stamps look untouched again.
        await db.Checklists.Where(c => c.Id == shipped).ExecuteDeleteAsync();
        await db.TripTypes.Where(t => codes.Contains(t.Code))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UpdatedAt, t => t.CreatedAt));
        db.ChangeTracker.Clear();
        await ChecklistSeeder.SeedAsync(db, adminId);
        (await db.Checklists.CountAsync(c => c.IsSeeded)).ShouldBe(1);
        var after = await NamedAsync(db);
        foreach (var code in codes.Except([ownList]))
        {
            after[code].ShouldBeNull(code);
        }

        // The list is this test's administrator's, and the class shares one database.
        await db.Checklists.Where(c => c.IsSeeded).ExecuteDeleteAsync();
    }

    /// <summary>
    /// An installation that has the list and purposes naming none keeps them that way, with no record
    /// to say so: having the list is enough.
    /// </summary>
    [Fact]
    public async Task An_installation_that_already_has_the_list_keeps_its_purposes_without_one()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await db.Checklists.Where(c => c.IsSeeded).ExecuteDeleteAsync();
        await db.AppSettings.Where(s => s.Key == AppSettingSections.ShippedChecklistGiven).ExecuteDeleteAsync();
        await db.TripTypes.ExecuteUpdateAsync(s => s
            .SetProperty(t => t.DefaultChecklistId, (Guid?)null)
            .SetProperty(t => t.UpdatedAt, t => t.CreatedAt));
        db.Checklists.Add(new Checklist { Title = "Kept", OwnerUserId = adminId, IsSeeded = true });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await ChecklistSeeder.SeedAsync(db, adminId);

        (await NamedAsync(db)).Values.ShouldAllBe(id => id == null);
        await db.Checklists.Where(c => c.IsSeeded).ExecuteDeleteAsync();
    }

    /// <summary>
    /// The update marks an installation that has been started before, so one whose administrator had
    /// deleted the list gets it back named nowhere. A database created by the same migrations has
    /// never been started, and is fresh.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_installation_in_use_before_the_update_is_not_taken_for_a_fresh_one(bool inUseBefore)
    {
        var databaseName = $"silexgis_checklists_{Guid.NewGuid():N}";
        await ExecuteAsync($"CREATE DATABASE \"{databaseName}\"");
        try
        {
            await using var db = new SilexGisDbContext(new DbContextOptionsBuilder<SilexGisDbContext>()
                .UseNpgsql(
                    new NpgsqlConnectionStringBuilder(serverConnectionString) { Database = databaseName }.ConnectionString,
                    o => o.UseNetTopologySuite())
                .UseSnakeCaseNamingConvention()
                .UseOpenIddict()
                .Options);
            if (inUseBefore)
            {
                await db.GetService<IMigrator>().MigrateAsync(MigrationBeforeTheMark);
                await TaxonomySeeder.SeedAsync(db);
            }

            await db.Database.MigrateAsync();
            await TaxonomySeeder.SeedAsync(db);
            var owner = new SilexGisUser { UserName = "owner@t.local", Email = "owner@t.local" };
            db.Users.Add(owner);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            await ChecklistSeeder.SeedAsync(db, owner.Id);

            var shipped = await db.Checklists.Where(c => c.IsSeeded).Select(c => c.Id).SingleAsync();
            Guid? expected = inUseBefore ? null : shipped;
            var named = await NamedAsync(db);
            foreach (var code in TripTypeSeeds.All.Select(s => s.Code))
            {
                named[code].ShouldBe(expected, code);
            }
        }
        finally
        {
            await ExecuteAsync($"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)");
        }
    }

    /// <summary>
    /// A purpose is seeded with one moment in both its stamps, and saving it moves the second —
    /// which is all the seeder has to tell an untouched purpose from one somebody arranged.
    /// </summary>
    [Fact]
    public async Task Saving_a_shipped_purpose_is_what_marks_it_as_arranged()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var fresh = new TripType { Code = $"clt-{suffix}", Name = "Untouched" };
        db.TripTypes.Add(fresh);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var stored = await db.TripTypes.SingleAsync(t => t.Code == fresh.Code);
        stored.UpdatedAt.ShouldBe(stored.CreatedAt);
        stored.SortOrder++;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        stored = await db.TripTypes.SingleAsync(t => t.Code == fresh.Code);
        stored.UpdatedAt.ShouldBeGreaterThan(stored.CreatedAt);
    }

    private static Task<Dictionary<string, Guid?>> NamedAsync(SilexGisDbContext db) =>
        db.TripTypes.AsNoTracking().ToDictionaryAsync(t => t.Code, t => t.DefaultChecklistId);

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(serverConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task SeedTwiceAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await ChecklistSeeder.SeedAsync(db, adminId);
        await ChecklistSeeder.SeedAsync(db, adminId);
    }
}
