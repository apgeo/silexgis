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
/// Whether every known entrance of a cave has a record of its own: three answers, of which "nobody
/// has said" is the one a cave starts with, kept in the history and never handed out by a link.
/// </summary>
public sealed class CaveEntrancesRecordedTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Field = "allEntrancesRecorded";

    private readonly SilexGisApiFactory factory;
    private HttpClient owner = null!;
    private long caveTypeId;

    public CaveEntrancesRecordedTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString, configureServices: JobWorkers.RemoveFrom);

    public async ValueTask InitializeAsync()
    {
        var email = $"ent-own-{Guid.NewGuid().ToString("N")[..8]}@t.local";
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, email);
        owner = await AuthHelper.BearerClientAsync(factory, email);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        caveTypeId = await db.CaveTypes.OrderBy(t => t.Id).Select(t => t.Id).FirstAsync();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        owner?.Dispose();
        factory.Dispose();
    }

    [Fact]
    public async Task A_cave_starts_with_nobody_having_said_and_keeps_each_of_the_three_answers()
    {
        var cave = await CreateAsync(new { name = "Entrances", caveTypeId, visibility = "authenticated", explorationStatus = "Unknown", isShowCave = false, locationProtected = false });
        (await AnswerAsync(cave)).ShouldBe(JsonValueKind.Null);

        await WriteAsync(cave, true);
        (await AnswerAsync(cave)).ShouldBe(JsonValueKind.True);
        await WriteAsync(cave, false);
        (await AnswerAsync(cave)).ShouldBe(JsonValueKind.False);
        await WriteAsync(cave, null);
        (await AnswerAsync(cave)).ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task The_answer_is_in_the_history_and_can_be_put_back()
    {
        var cave = await CreateAsync(new { name = "Entrances", caveTypeId, visibility = "authenticated", explorationStatus = "Unknown", isShowCave = false, locationProtected = false });
        await WriteAsync(cave, true);
        await WriteAsync(cave, false);

        long edit;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var entry = await db.AuditEntries.AsNoTracking()
                .Where(a => a.EntityId == cave.ToString() && a.Action == AuditActions.Updated)
                .OrderByDescending(a => a.Id).FirstAsync();
            entry.Changes.ShouldNotBeNull().ShouldContain(nameof(Cave.AllEntrancesRecorded));
            edit = entry.Id;
        }

        var response = await owner.PostAsJsonAsync("/api/v1/history/restore", new
        {
            entityType = "feature",
            entityId = cave,
            auditEntryId = edit,
            fields = new[] { nameof(Cave.AllEntrancesRecorded) },
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await AnswerAsync(cave)).ShouldBe(JsonValueKind.True);
    }

    [Fact]
    public async Task A_link_to_the_cave_does_not_say()
    {
        var cave = await CreateAsync(new { name = "Entrances", caveTypeId, visibility = "authenticated", explorationStatus = "Unknown", isShowCave = false, locationProtected = false, discoverer = "Somebody invented" });
        await WriteAsync(cave, true);

        var minted = await owner.PostAsJsonAsync($"/api/v1/features/{cave}/shares", new { mode = "public", includeSubtree = true });
        var payload = await minted.Content.ReadAsStringAsync();
        minted.IsSuccessStatusCode.ShouldBeTrue(payload);
        var token = JsonDocument.Parse(payload).RootElement.GetProperty("token").GetString();

        using var anonymous = factory.CreateClient();
        var shared = await anonymous.GetAsync($"/api/v1/shared/features/{token}");
        var body = await shared.Content.ReadAsStringAsync();
        shared.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        // It is a note about how complete this register is, for the people who keep it.
        body.ShouldContain("Entrances");
        body.ShouldNotContain(Field, Case.Insensitive);
    }

    private async Task<Guid> CreateAsync(object body)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/caves", body);
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    private async Task WriteAsync(Guid cave, bool? allEntrancesRecorded)
    {
        var response = await owner.PutWithIfMatchAsync($"/api/v1/caves/{cave}", new
        {
            name = "Entrances",
            caveTypeId,
            visibility = "authenticated",
            explorationStatus = "Unknown",
            isShowCave = false,
            locationProtected = false,
            allEntrancesRecorded,
        });
        response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
    }

    private async Task<JsonValueKind> AnswerAsync(Guid cave)
    {
        var body = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{cave}");
        return body.GetProperty(Field).ValueKind;
    }
}
