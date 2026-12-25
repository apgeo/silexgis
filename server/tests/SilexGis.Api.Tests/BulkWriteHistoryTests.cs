// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Identity;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// A write that goes straight to the database, past the change tracker, still leaves its row in
/// the change history: staged beside the statement, saved by the caller's own save, and stamped
/// with who did it like any other row.
/// </summary>
public sealed class BulkWriteHistoryTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private HttpClient owner = null!;
    private Guid ownerId;

    public BulkWriteHistoryTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString);

    public async ValueTask InitializeAsync()
    {
        var email = $"bulk-history-{Guid.NewGuid():N}@t.local";
        ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, email);
        owner = await AuthHelper.BearerClientAsync(factory, email);
    }

    [Fact]
    public async Task A_view_losing_the_home_mark_to_another_records_it_as_the_callers_act()
    {
        var first = await CreateViewAsync("First home", isHome: true);
        var second = await CreateViewAsync("Second home", isHome: true);

        var row = (await RowsAsync(nameof(MapView), first, AuditActions.Updated)).ShouldHaveSingleItem();
        row.UserId.ShouldBe(ownerId);
        row.ChangeSetId.ShouldNotBeNull();
        var change = JsonSerializer.Deserialize<JsonElement>(row.Changes!).GetProperty(nameof(MapView.IsHome));
        change.GetProperty("old").GetBoolean().ShouldBeTrue();
        change.GetProperty("new").GetBoolean().ShouldBeFalse();

        // The view that took the mark was saved through the tracker and is recorded as created.
        (await RowsAsync(nameof(MapView), second, AuditActions.Created)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Children_removed_in_bulk_are_one_row_of_counts_and_nothing_when_there_were_none()
    {
        var parent = Guid.NewGuid().ToString();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            BulkWriteHistory.ChildrenRemoved(db, nameof(Document), parent, new Dictionary<string, int>
            {
                [nameof(Attachment)] = 0,
            });
            db.ChangeTracker.Entries<AuditEntry>().ShouldBeEmpty();

            BulkWriteHistory.ChildrenRemoved(db, nameof(Document), parent, new Dictionary<string, int>
            {
                [nameof(Attachment)] = 3,
                [nameof(Tagging)] = 0,
            });
            await db.SaveChangesAsync();
        }

        var row = (await RowsAsync(nameof(Document), Guid.Parse(parent), BulkWriteHistory.ChildrenRemovedAction))
            .ShouldHaveSingleItem();
        var changes = JsonSerializer.Deserialize<JsonElement>(row.Changes!);
        changes.EnumerateObject().Select(p => p.Name).ShouldBe([nameof(Attachment)]);
        changes.GetProperty(nameof(Attachment)).GetProperty("old").GetInt32().ShouldBe(3);
        changes.GetProperty(nameof(Attachment)).GetProperty("new").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task What_the_database_removes_with_a_record_is_counted_on_the_record()
    {
        long tagId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var tag = NewTag();
            db.Tags.Add(tag);
            await db.SaveChangesAsync();
            tagId = tag.Id;
            db.Taggings.AddRange(TaggingOf(tagId), TaggingOf(tagId));
            await db.SaveChangesAsync();
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            // One of them held by the save, which deletes it itself and says so on its own row.
            await db.Taggings.Where(t => t.TagId == tagId).OrderBy(t => t.Id).Take(1).LoadAsync();
            db.Tags.Remove(await db.Tags.SingleAsync(t => t.Id == tagId));
            await db.SaveChangesAsync();
        }

        var removed = (await RowsAsync(nameof(Tag), tagId.ToString(), BulkWriteHistory.ChildrenRemovedAction)).ShouldHaveSingleItem();
        CountOf(removed, nameof(Tagging)).ShouldBe(1);
        removed.ChangeSetId.ShouldBe((await RowsAsync(nameof(Tag), tagId.ToString(), AuditActions.Deleted)).ShouldHaveSingleItem().ChangeSetId);
    }

    [Fact]
    public void The_synchronous_save_counts_them_too()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var tag = NewTag();
        db.Tags.Add(tag);
        db.SaveChanges();
        db.Taggings.Add(TaggingOf(tag.Id));
        db.SaveChanges();
        db.ChangeTracker.Clear();

        db.Tags.Remove(db.Tags.Single(t => t.Id == tag.Id));
        db.SaveChanges();

        var id = tag.Id.ToString();
        var removed = db.AuditEntries.AsNoTracking()
            .Single(a => a.EntityType == nameof(Tag) && a.EntityId == id && a.Action == BulkWriteHistory.ChildrenRemovedAction);
        CountOf(removed, nameof(Tagging)).ShouldBe(1);
    }

    [Fact]
    public async Task Deleting_an_account_says_what_of_its_own_went_with_it()
    {
        var email = $"bulk-gone-{Guid.NewGuid():N}@t.local";
        var goneId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, email);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            db.SavedFilters.Add(new SavedFilter { OwnerUserId = goneId, Name = "Mine", Document = "{}" });
            await db.SaveChangesAsync();
            db.Users.Remove(await db.Users.SingleAsync(u => u.Id == goneId));
            db.ChangeTracker.Entries<SavedFilter>().ToList().ForEach(e => e.State = EntityState.Detached);
            await db.SaveChangesAsync();
        }

        var removed = (await RowsAsync(nameof(SilexGisUser), goneId, BulkWriteHistory.ChildrenRemovedAction)).ShouldHaveSingleItem();
        CountOf(removed, nameof(SavedFilter)).ShouldBe(1);
    }

    [Fact]
    public async Task Two_removals_staged_for_one_record_are_one_row()
    {
        var parent = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            BulkWriteHistory.ChildrenRemoved(db, nameof(Document), parent.ToString(), new Dictionary<string, int> { [nameof(Tagging)] = 2 });
            BulkWriteHistory.ChildrenRemoved(db, nameof(Document), parent.ToString(), new Dictionary<string, int>
            {
                [nameof(Tagging)] = 1,
                [nameof(Attachment)] = 4,
            });
            await db.SaveChangesAsync();
        }

        var row = (await RowsAsync(nameof(Document), parent, BulkWriteHistory.ChildrenRemovedAction)).ShouldHaveSingleItem();
        CountOf(row, nameof(Tagging)).ShouldBe(3);
        CountOf(row, nameof(Attachment)).ShouldBe(4);
    }

    [Fact]
    public async Task A_new_record_the_database_numbers_is_recorded_under_its_number()
    {
        Tag first = NewTag(), second = NewTag();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            db.Tags.AddRange(first, second);
            await db.SaveChangesAsync();
        }

        first.Id.ShouldBeGreaterThan(0);
        second.Id.ShouldNotBe(first.Id);
        foreach (var tag in new[] { first, second })
        {
            var created = (await RowsAsync(nameof(Tag), tag.Id.ToString(), AuditActions.Created)).ShouldHaveSingleItem();
            JsonSerializer.Deserialize<JsonElement>(created.Changes!).GetProperty(nameof(Tag.Slug)).GetProperty("new")
                .GetString().ShouldBe(tag.Slug);
        }
    }

    private static int CountOf(AuditEntry row, string kind) =>
        JsonSerializer.Deserialize<JsonElement>(row.Changes!).GetProperty(kind).GetProperty("old").GetInt32();

    private static Tag NewTag()
    {
        var name = $"bulk-{Guid.NewGuid():N}";
        return new Tag { Name = name, Slug = name };
    }

    private static Tagging TaggingOf(long tagId) =>
        new() { TagId = tagId, EntityType = AttachedEntityType.Document, EntityId = Guid.NewGuid() };

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose() => factory.Dispose();

    private async Task<Guid> CreateViewAsync(string name, bool isHome)
    {
        using var response = await owner.PostAsJsonAsync("/api/v1/map-views", new
        {
            name = $"{name} {Guid.NewGuid():N}"[..30],
            config = new { center = new[] { 25.6, 45.5 }, zoom = 10 },
            isHome,
            visibility = "private",
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    private Task<List<AuditEntry>> RowsAsync(string entityType, Guid id, string action) =>
        RowsAsync(entityType, id.ToString(), action);

    private async Task<List<AuditEntry>> RowsAsync(string entityType, string id, string action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == entityType && a.EntityId == id && a.Action == action)
            .OrderBy(a => a.Id)
            .ToListAsync();
    }
}
