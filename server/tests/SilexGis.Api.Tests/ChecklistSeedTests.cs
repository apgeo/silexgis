// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Settings;
using SilexGis.Domain.Trips;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The checklist the product ships: seeded once, owned by the administrator, readable by every
/// account, and put back whole when it is gone — but never line by line, because the list is the
/// administrator's to adapt.
/// </summary>
public sealed class ChecklistSeedTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];

    private Guid adminId;
    private HttpClient reader = null!;

    public ChecklistSeedTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString);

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
    /// The shipped list is named on the purposes the product ships, once: a purpose somebody has
    /// saved since keeps what they left on it, no list included, and a choice made afterwards is
    /// never overruled by a later start.
    /// </summary>
    [Fact]
    public async Task The_shipped_list_is_offered_to_untouched_shipped_purposes_once_and_never_again()
    {
        const string edited = "survey";
        const string ownList = "exploration";
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var codes = TripTypeSeeds.All.Select(s => s.Code).ToList();
        codes.ShouldContain(edited);
        codes.ShouldContain(ownList);

        // As an installation that has never been offered the list: the shipped purposes as they
        // were seeded, one a person has saved with no list, one that names a list of theirs, and
        // one the installation added.
        await db.AppSettings.Where(s => s.Key == AppSettingSections.ChecklistOfferedTripTypes).ExecuteDeleteAsync();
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

        static Task<Dictionary<string, Guid?>> NamedAsync(SilexGisDbContext db) =>
            db.TripTypes.AsNoTracking().ToDictionaryAsync(t => t.Code, t => t.DefaultChecklistId);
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

    private async Task SeedTwiceAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await ChecklistSeeder.SeedAsync(db, adminId);
        await ChecklistSeeder.SeedAsync(db, adminId);
    }
}
