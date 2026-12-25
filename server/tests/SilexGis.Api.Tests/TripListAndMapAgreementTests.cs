// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The trip list and the trip map take the same filter, and one carried from the first to the
/// second has to mean the same trips there. Every narrowing the list knows is asked of both, for a
/// reader who may open everything and for one who may not, over trips that all have a position —
/// so a trip in one answer and not in the other is a narrowing one of them does not have.
/// </summary>
public sealed class TripListAndMapAgreementTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string World = "-180,-90,180,90";

    private readonly SilexGisApiFactory factory;
    private readonly string marker = Guid.NewGuid().ToString("N")[..8];

    private HttpClient owner = null!;
    private HttpClient stranger = null!;

    /// <summary>Each narrowing, and how many trips it leaves the owner and the stranger.</summary>
    private readonly List<(string Query, int Owner, int Stranger)> narrowings = [];

    public TripListAndMapAgreementTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString, configureServices: JobWorkers.RemoveFrom);

    public async ValueTask InitializeAsync()
    {
        var ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"lm-own-{marker}@t.local");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"lm-str-{marker}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"lm-own-{marker}@t.local");
        stranger = await AuthHelper.BearerClientAsync(factory, $"lm-str-{marker}@t.local");
        var fixtures = new TripFixtures(factory, owner, ownerId);

        long survey, dig;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            survey = await db.TripTypes.Where(t => t.Code == "survey").Select(t => t.Id).FirstAsync();
            dig = await db.TripTypes.Where(t => t.Code == "exploration").Select(t => t.Id).FirstAsync();
        }

        var massif = await fixtures.FeatureAsync($"Massif {marker}");
        var valley = await fixtures.FeatureAsync($"Valley {marker}", parentId: massif);
        var guardedArea = await fixtures.FeatureAsync($"Guarded {marker}", locationProtected: true);
        var cave = await fixtures.FeatureAsync($"Cave {marker}", FeatureKind.Cave, valley);
        var guardedCave = await fixtures.FeatureAsync(
            $"Guarded cave {marker}", FeatureKind.Cave, valley, locationProtected: true);

        var first = await fixtures.TripAsync(
            $"Alpha {marker}", "2034-05-01", "2034-05-04", at: (25.1, 45.1), tripTypeId: survey, hadIncident: true,
            participants: [new { newCaverName = $"Ana {marker}" }]);
        var second = await fixtures.TripAsync(
            $"Beta {marker}", "2034-05-10", at: (25.2, 45.2), tripTypeId: dig,
            participants: [new { newCaverName = $"Dan {marker}" }]);
        var third = await fixtures.TripAsync(
            $"Gamma {marker}", "2034-06-01", meetingAt: (25.3, 45.3), tripTypeId: survey, visibility: "public");
        var kept = await fixtures.TripAsync(
            $"Kept back {marker}", "2034-05-02", at: (25.4, 45.4), tripTypeId: survey, visibility: "private",
            hadIncident: true, participants: [new { newCaverName = $"Mihai {marker}" }]);
        await fixtures.NameAsync(first, cave, "trip-visited");
        await fixtures.NameAsync(second, valley);
        await fixtures.NameAsync(third, guardedCave, "trip-visited");
        await fixtures.NameAsync(third, guardedArea);
        await fixtures.NameAsync(kept, cave, "trip-visited");

        Guid camp;
        Dictionary<string, Guid> people;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.TripLogs.Where(t => t.Id == second)
                .ExecuteUpdateAsync(t => t.SetProperty(x => x.State, ActivityState.Done));
            await db.TripLogs.Where(t => t.Id == first || t.Id == third || t.Id == kept)
                .ExecuteUpdateAsync(t => t.SetProperty(x => x.State, ActivityState.Planned));
            var expedition = new Expedition
            {
                Name = $"Camp {marker}",
                StartDate = new DateOnly(2034, 5, 1),
                OwnerUserId = ownerId,
                Visibility = Visibility.Authenticated,
            };
            db.Expeditions.Add(expedition);
            db.ExpeditionTrips.Add(new ExpeditionTrip { ExpeditionId = expedition.Id, TripLogId = first });
            db.ExpeditionTrips.Add(new ExpeditionTrip { ExpeditionId = expedition.Id, TripLogId = kept });
            await db.SaveChangesAsync();
            camp = expedition.Id;
            people = await db.Cavers.Where(c => c.FullName.EndsWith(marker))
                .ToDictionaryAsync(c => c.FullName.Split(' ')[0], c => c.Id);
        }

        narrowings.AddRange(
        [
            (string.Empty, 4, 3),
            ("from=2034-05-03&to=2034-05-31", 2, 2),
            ("to=2034-05-02", 2, 1),
            ("from=2034-05-11", 1, 1),
            ($"types={survey}", 3, 2),
            ($"types={survey},{dig}", 4, 3),
            ("states=done", 1, 1),
            ("states=planned", 3, 2),
            ("visibilities=public", 1, 1),
            ("visibilities=private", 1, 0),
            ("visibilities=authenticated,private", 3, 2),
            ("hadIncident=true", 2, 1),
            ("hadIncident=false", 2, 2),
            ($"participantIds={people["Ana"]}", 1, 1),
            ($"participantIds={people["Ana"]},{people["Dan"]}", 2, 2),
            ($"participantIds={people["Mihai"]}", 1, 0),
            ($"participantIds={Guid.NewGuid()}", 0, 0),
            ($"areaIds={valley}", 4, 2),
            ($"areaIds={massif}", 4, 2),
            ($"areaIds={guardedArea}", 1, 0),
            ($"areaIds={valley},{guardedArea}", 4, 0),
            ($"caveId={cave}", 2, 1),
            ($"caveId={guardedCave}", 1, 0),
            ($"expeditionId={camp}", 2, 1),
            ($"areaIds={massif}&types={survey}&hadIncident=true", 2, 1),
            ($"participantIds={people["Dan"]}&states=planned", 0, 0),
        ]);
    }

    [Fact]
    public async Task Every_narrowing_leaves_the_same_trips_on_the_list_and_on_the_map()
    {
        foreach (var (query, forOwner, forStranger) in narrowings)
        {
            // The number is written out as well as compared: two answers that both ignored a
            // narrowing would agree with each other perfectly.
            foreach (var (reader, expected) in new[] { (owner, forOwner), (stranger, forStranger) })
            {
                var filter = $"search={marker}&{query}";
                var listed = await IdsAsync(reader, $"/api/v1/trip-logs/?pageSize=200&{filter}", onList: true);
                var drawn = await IdsAsync(reader, $"/api/v1/map/trip-logs?bbox={World}&{filter}", onList: false);

                listed.Count.ShouldBe(expected, query);
                drawn.ShouldBe(listed, ignoreOrder: true, query);
            }
        }
    }

    /// <summary>A search is a narrowing too, and it reads a percent sign as one on both.</summary>
    [Theory]
    [InlineData("ALPHA {0}", 1)]
    [InlineData("Kept back {0}", 0)]
    [InlineData("%{0}", 0)]
    public async Task A_title_search_leaves_the_same_trips_on_both(string typed, int expected)
    {
        var filter = $"search={Uri.EscapeDataString(string.Format(CultureInfo.InvariantCulture, typed, marker))}";
        var listed = await IdsAsync(stranger, $"/api/v1/trip-logs/?pageSize=200&{filter}", onList: true);
        var drawn = await IdsAsync(stranger, $"/api/v1/map/trip-logs?bbox={World}&{filter}", onList: false);
        listed.Count.ShouldBe(expected);
        drawn.ShouldBe(listed, ignoreOrder: true);
    }

    /// <summary>The map refuses a word it cannot read with the code the list gives it.</summary>
    [Fact]
    public async Task Both_refuse_the_same_words_with_the_same_codes()
    {
        foreach (var query in new[] { "areaIds=bucegi", "participantIds=ana", "states=x", "types=x", "from=2034-02-01&to=2034-01-01" })
        {
            (await TripFixtures.RefusalAsync(stranger, $"/api/v1/map/trip-logs?bbox={World}&{query}"))
                .ShouldBe(await TripFixtures.RefusalAsync(stranger, $"/api/v1/trip-logs/?{query}"), query);
        }
    }

    private static async Task<HashSet<Guid>> IdsAsync(HttpClient client, string url, bool onList)
    {
        var answer = await TripFixtures.JsonAsync(client, url);
        return onList
            ? [.. answer.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid())]
            : [.. answer.GetProperty("features").EnumerateArray()
                .Select(x => x.GetProperty("properties").GetProperty("id").GetGuid())];
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        owner?.Dispose();
        stranger?.Dispose();
        factory.Dispose();
    }
}
