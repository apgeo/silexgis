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
/// What is asked before test data is generated: does this installation already hold somebody's
/// data? A fresh installation holds none, a run's own rows are never somebody's, and anything a
/// person puts in is — a club's list of members as much as its caves.
/// </summary>
/// <remarks>One test on purpose: it begins with the class's database as an installation starts.</remarks>
public sealed class TestDataExistingContentTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Base = "/api/v1/admin/test-data";

    private readonly SilexGisApiFactory factory;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];

    private Guid adminId;
    private HttpClient admin = null!;

    public TestDataExistingContentTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString, configureServices: JobWorkers.RemoveFrom);

    public async ValueTask InitializeAsync()
    {
        adminId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"tdc-{suffix}@t.local");
        admin = await AuthHelper.BearerClientAsync(factory, $"tdc-{suffix}@t.local");
    }

    [Fact]
    public async Task Everything_somebody_puts_in_is_counted_and_nothing_a_run_or_the_installation_wrote_is()
    {
        // What an installation ships with is not somebody's data.
        (await ExistingAsync()).ShouldBeEmpty("a fresh installation");

        // Nor is anything a run wrote, or that was worked out from it, so another run asks nothing.
        await GenerateAsync(seed: 71);
        (await ExistingAsync()).ShouldBeEmpty("after a run");

        // One row of a kind at a time, each of them enough on its own to be asked about.
        await AddedCountsAsync("people", db => db.Cavers.Add(new Caver { FullName = "Ion Exemplu" }));
        await AddedCountsAsync("gatherings", db => db.Expeditions.Add(new Expedition
        {
            Name = "Tabără exemplu", StartDate = new DateOnly(2036, 7, 1), OwnerUserId = adminId,
        }));
        await AddedCountsAsync("documents", db =>
        {
            var shelf = new Cabinet { Name = "Raft exemplu" };
            shelf.AncestorIds = [shelf.Id];
            db.Cabinets.Add(shelf);
            db.Entry(shelf).Property("Path").CurrentValue = new LTree($"c{shelf.Id:N}"); // a shelf at the root
        });
        await AddedCountsAsync("trips", db => db.TripLogs.Add(new TripLog
        {
            Title = "Tură exemplu", TripDate = new DateOnly(2036, 7, 2), OwnerUserId = adminId,
        }));

        // The administrator is told what there is, and asked.
        var refused = await admin.PostAsJsonAsync($"{Base}/runs", new { profile = Profile(72) });
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict, await refused.Content.ReadAsStringAsync());
        var problem = await refused.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe("testdata.existing_data_confirm_required");
        problem.GetProperty("existing").GetProperty("people").GetInt32().ShouldBe(1);
        problem.GetProperty("existing").GetProperty("caves").GetInt32().ShouldBe(0);
    }

    /// <summary>Puts one row in and reads that it is counted, under its kind and no other.</summary>
    private async Task AddedCountsAsync(string kind, Action<SilexGisDbContext> add)
    {
        var before = await ExistingAsync();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            add(db);
            await db.SaveChangesAsync();
        }

        var after = await ExistingAsync();
        after.GetValueOrDefault(kind).ShouldBe(before.GetValueOrDefault(kind) + 1, kind);
        after.Values.Sum().ShouldBe(before.Values.Sum() + 1, kind);
    }

    /// <summary>What the page is told is there already, the kinds with nothing left out.</summary>
    private async Task<Dictionary<string, int>> ExistingAsync()
    {
        var overview = await TripFixtures.JsonAsync(admin, Base);
        return overview.GetProperty("existing").EnumerateObject()
            .Where(p => p.Value.GetInt32() > 0)
            .ToDictionary(p => p.Name, p => p.Value.GetInt32());
    }

    private async Task GenerateAsync(long seed)
    {
        // Not confirmed: that the run starts at all is half of what is asked here.
        var response = await admin.PostAsJsonAsync($"{Base}/runs", new { profile = Profile(seed) });
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var run = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var job = (await QueuedJob.OfKindAsync(factory.Services, ProcessingJobKinds.TestDataGenerate))
            .First(j => j.Payload.Contains(run.ToString(), StringComparison.Ordinal));
        await QueuedJob.RunAsync(factory.Services, job.Id);
        (await TripFixtures.JsonAsync(admin, $"{Base}/runs/{run}")).GetProperty("status").GetString().ShouldBe("succeeded");
    }

    private static object Profile(long seed) => new
    {
        seed,
        regions = new[] { "bucegi", "praid" },
        caves = new { count = 6 },
        people = new { clubs = 2, organisations = 1, cavers = 14, accounts = 10 },
    };

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        admin?.Dispose();
        factory.Dispose();
    }
}
