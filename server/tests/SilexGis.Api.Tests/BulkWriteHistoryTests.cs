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

    private async Task<List<AuditEntry>> RowsAsync(string entityType, Guid id, string action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return await db.AuditEntries.AsNoTracking()
            .Where(a => a.EntityType == entityType && a.EntityId == id.ToString() && a.Action == action)
            .OrderBy(a => a.Id)
            .ToListAsync();
    }
}
