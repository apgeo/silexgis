// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// Which areas a reader is told a set of trips reached, asked of the database in one statement.
/// The answer is held against the same walk written out step by step — read the named features,
/// drop what may not be read, drop what may not be placed, and again for every area above — for
/// readers whose access differs in each way the two gates look at.
/// </summary>
public sealed class TripAreaWalkTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly CommandCounter commands = new();
    private readonly string marker = Guid.NewGuid().ToString("N")[..8];
    private readonly List<(string Name, Guid Id, HttpClient Client)> readers = [];
    private readonly Dictionary<string, Guid> places = [];

    private TripFixtures fixtures = null!;

    public TripAreaWalkTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            // Past anything this class creates, so what is compared is the walk and not the cap.
            new Dictionary<string, string?> { ["TripList:MaxOpenFacetValues"] = "500" },
            services =>
            {
                JobWorkers.RemoveFrom(services);
                services.ConfigureDbContext<SilexGisDbContext>(options => options.AddInterceptors(commands));
            });

    public async ValueTask InitializeAsync()
    {
        var owner = await ReaderAsync("owner", GlobalRoles.Editor);
        fixtures = new TripFixtures(factory, owner.Client, owner.Id);
        await ReaderAsync("administrator", GlobalRoles.Admin);
        await ReaderAsync("stranger", GlobalRoles.Viewer);
        var clubmate = await ReaderAsync("clubmate", GlobalRoles.Viewer);
        var trusted = await ReaderAsync("trusted with one position", GlobalRoles.Viewer);
        var denied = await ReaderAsync("denied one valley", GlobalRoles.Viewer);
        var readsOne = await ReaderAsync("allowed one private area", GlobalRoles.Viewer);

        Guid club;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var group = new CavingGroup { Name = $"Walk club {marker}", Slug = $"walk-club-{marker}" };
            db.CavingGroups.Add(group);
            await db.SaveChangesAsync();
            club = group.Id;
            await RosterHelper.AddMemberAsync(db, club, clubmate.Id);
        }

        await PlaceAsync("massif");
        await PlaceAsync("valley", inside: "massif");
        await PlaceAsync("guarded", inside: "massif", locationProtected: true);
        await PlaceAsync("inside guarded", inside: "guarded");
        // Not inside the massif: a place anybody may read lends that to everything in it.
        await PlaceAsync("private", visibility: Visibility.Private);
        await PlaceAsync("open inside private", inside: "private");
        await PlaceAsync("club only", visibility: Visibility.CavingGroup, group: club);
        await PlaceAsync("deleted", inside: "massif");
        await PlaceAsync("open cave", FeatureKind.Cave, inside: "valley");
        await PlaceAsync("guarded cave", FeatureKind.Cave, inside: "valley", locationProtected: true);
        await PlaceAsync("cave in guarded", FeatureKind.Cave, inside: "inside guarded");
        await PlaceAsync("cave in private", FeatureKind.Cave, inside: "open inside private");
        await PlaceAsync("elsewhere");

        await fixtures.EntryAsync(
            trusted.Id, AccessEffect.Allow, AccessAction.Read | AccessAction.ViewExactLocation,
            AccessScopeKind.Subtree, places["guarded"]);
        await fixtures.EntryAsync(
            denied.Id, AccessEffect.Deny, AccessAction.Read, AccessScopeKind.Subtree, places["valley"]);
        await fixtures.EntryAsync(
            readsOne.Id, AccessEffect.Allow, AccessAction.Read, AccessScopeKind.Object, places["private"]);

        // One trip per place, a second to the busiest of them, one trip to several places at once
        // and one place under two roles, a trip nobody but its owner reads, and one that names
        // nothing.
        foreach (var (name, id) in places)
        {
            await fixtures.NameAsync(await fixtures.TripAsync($"To {name} {marker}"), id, RoleFor(name));
        }

        var several = await fixtures.TripAsync($"Round trip {marker}");
        await fixtures.NameAsync(several, places["open cave"], "trip-visited");
        await fixtures.NameAsync(several, places["open cave"], "trip-surveyed");
        await fixtures.NameAsync(several, places["guarded cave"], "trip-visited");
        await fixtures.NameAsync(several, places["elsewhere"]);
        await fixtures.NameAsync(
            await fixtures.TripAsync($"Kept back {marker}", visibility: "private"), places["valley"]);
        await fixtures.TripAsync($"Nowhere {marker}");

        await using var closing = factory.Services.CreateAsyncScope();
        var tables = closing.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await tables.Features.Where(f => f.Id == places["deleted"])
            .ExecuteUpdateAsync(f => f.SetProperty(x => x.DeletedAt, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task Every_reader_is_told_of_the_areas_the_step_by_step_walk_admits_and_no_others()
    {
        var answers = new Dictionary<string, string>();
        foreach (var reader in readers)
        {
            var expected = await StepByStepAsync(reader.Id);

            var facets = await TripFixtures.JsonAsync(reader.Client, $"/api/v1/trip-logs/facets?search={marker}");
            Counts(facets.GetProperty("areas")).ShouldBe(expected.Counts, ignoreOrder: true, reader.Name);

            var grouping = await TripFixtures.JsonAsync(
                reader.Client, $"/api/v1/trip-logs/grouping?search={marker}&groupBy=area");
            Counts(grouping.GetProperty("groups")).ShouldBe(expected.Counts, ignoreOrder: true, reader.Name);

            // And as a narrowing, over every place there is: the areas this reader may be told
            // about, the ones they may not, and the caves, which are no area at all.
            foreach (var (name, id) in places)
            {
                var narrowed = await TripFixtures.JsonAsync(
                    reader.Client, $"/api/v1/trip-logs/?search={marker}&areaIds={id}&pageSize=200");
                narrowed.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid())
                    .ShouldBe(expected.TripsWithin[id], ignoreOrder: true, $"{reader.Name}: {name}");
            }

            answers[reader.Name] = string.Join(",", expected.Counts.OrderBy(x => x).Select(x => $"{x.Value}={x.Count}"));
        }

        // The readers really are told different things, so agreement above is not agreement about
        // one answer everybody gets.
        answers["stranger"].ShouldNotBe(answers["owner"]);
        answers["stranger"].ShouldNotBe(answers["clubmate"]);
        answers["stranger"].ShouldNotBe(answers["trusted with one position"]);
        answers["stranger"].ShouldNotBe(answers["denied one valley"]);
        answers["stranger"].ShouldNotBe(answers["allowed one private area"]);
        answers["stranger"].ShouldNotContain(places["guarded"].ToString());
        answers["stranger"].ShouldNotContain(places["private"].ToString());
    }

    /// <summary>
    /// Several areas chosen are alternatives, and one of them a reader may not be told about stops
    /// the whole answer.
    /// </summary>
    [Fact]
    public async Task Several_areas_are_one_question_and_one_withheld_among_them_empties_it()
    {
        var stranger = readers.Single(r => r.Name == "stranger");
        var expected = await StepByStepAsync(stranger.Id);

        (await ListedAsync(stranger.Client, places["valley"], places["elsewhere"])).ShouldBe(
            expected.TripsWithin[places["valley"]].Union(expected.TripsWithin[places["elsewhere"]]), ignoreOrder: true);
        (await ListedAsync(stranger.Client, places["valley"], places["guarded"])).ShouldBeEmpty();
        (await ListedAsync(stranger.Client, places["valley"], places["open cave"])).ShouldBeEmpty();
    }

    /// <summary>
    /// The walk costs the same number of statements however much of it there is: two for the counts
    /// and their names, and two for a narrowing whether it names one area or several.
    /// </summary>
    [Fact]
    public async Task The_walk_costs_the_same_statements_for_one_area_as_for_many()
    {
        var owner = readers.Single(r => r.Name == "owner");
        var stranger = readers.Single(r => r.Name == "stranger");
        foreach (var reader in new[] { owner, stranger })
        {
            var one = await StatementsAsync(reader.Client, $"/api/v1/trip-logs/?search={marker}&areaIds={places["valley"]}");
            var two = await StatementsAsync(
                reader.Client, $"/api/v1/trip-logs/?search={marker}&areaIds={places["valley"]},{places["elsewhere"]}");
            two.ShouldBe(one);

            var facets = await StatementsAsync(reader.Client, $"/api/v1/trip-logs/facets?search={marker}");
            var none = await StatementsAsync(reader.Client, "/api/v1/trip-logs/facets?search=nothing-has-this-title");
            // Naming the areas is the one statement an answer with none of them does without, and
            // the same goes for the people.
            (facets - none).ShouldBeLessThanOrEqualTo(3);

            commands.Reset();
            _ = await StepByStepAsync(reader.Id, countsOnly: true);
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"{reader.Name}: step by step {commands.Count}, facets {facets}, facets over nothing {none}, "
                + $"one area {one}, two areas {two}");
        }
    }

    private async Task<int> StatementsAsync(HttpClient client, string url)
    {
        // Read once first, so the count carries no first request's one-off reads.
        await TripFixtures.JsonAsync(client, url);
        commands.Reset();
        await TripFixtures.JsonAsync(client, url);
        return commands.Count;
    }

    private async Task<List<Guid>> ListedAsync(HttpClient client, params Guid[] areaIds) =>
        [.. (await TripFixtures.JsonAsync(
                client, $"/api/v1/trip-logs/?search={marker}&areaIds={string.Join(',', areaIds)}&pageSize=200"))
            .GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid())];

    /// <summary>The counts by area; the slice of trips that reached none is not one of them.</summary>
    private static List<(Guid Value, int Count)> Counts(JsonElement values) =>
        [.. values.EnumerateArray()
            .Where(x => x.GetProperty("value").GetString()!.Length > 0)
            .Select(x => (x.GetProperty("value").GetGuid(), x.GetProperty("count").GetInt32()))];

    private sealed record Walked(List<(Guid Value, int Count)> Counts, Dictionary<Guid, List<Guid>> TripsWithin);

    /// <summary>
    /// The walk spelled out, one gate at a time and in this process, sharing nothing with the
    /// statement under test but the two rules themselves: the listing walk for what may be read,
    /// and the batch evaluator for what may be placed.
    /// </summary>
    private async Task<Walked> StepByStepAsync(Guid userId, bool countsOnly = false)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var protection = scope.ServiceProvider.GetRequiredService<FeatureProtection>();
        var ctx = await RosterHelper.AccessContextOfAsync(db, userId);

        async Task<List<Feature>> AdmittedAsync(IReadOnlyCollection<Guid> ids)
        {
            var readable = await db.Features.AsNoTracking()
                .VisibleTo(ctx, db.Features, db.FeatureSetMembers)
                .Where(f => ids.Contains(f.Id) && f.DeletedAt == null)
                .ToListAsync();
            var redacted = await protection.RedactedLinkTargetIdsAsync(ctx, [.. readable.Select(f => f.Id)]);
            return [.. readable.Where(f => !redacted.Contains(f.Id))];
        }

        var trips = db.TripLogs.AsNoTracking().VisibleTo(ctx, AccessDomain.TripLogs)
            .Where(t => t.Title.Contains(marker)).Select(t => t.Id);
        var pairs = await TripRoleLinks.PairsIn(db, trips).Distinct().ToListAsync();
        var named = (await AdmittedAsync([.. pairs.Select(p => p.FeatureId).Distinct()])).ToDictionary(f => f.Id);
        var areas = (await AdmittedAsync([.. named.Values.SelectMany(f => f.AncestorIds).Distinct()]))
            .Where(f => f.Kind == FeatureKind.Generic).Select(f => f.Id).ToHashSet();
        var reached = pairs.Where(p => named.ContainsKey(p.FeatureId))
            .SelectMany(p => named[p.FeatureId].AncestorIds.Where(areas.Contains).Select(a => (p.TripId, Area: a)))
            .Distinct().ToList();
        List<(Guid Value, int Count)> counts = [.. reached.GroupBy(x => x.Area).Select(g => (g.Key, g.Count()))];
        if (countsOnly)
        {
            return new Walked(counts, []);
        }

        // As a narrowing the area is asked about whether or not a trip reached it, and a trip is
        // kept for naming the area or anything admitted inside it.
        var tellable = (await AdmittedAsync(places.Values))
            .Where(f => f.Kind == FeatureKind.Generic).Select(f => f.Id).ToHashSet();
        var within = places.Values.ToDictionary(
            area => area,
            area => tellable.Contains(area)
                ? pairs.Where(p => named.TryGetValue(p.FeatureId, out var f) && f.AncestorIds.Contains(area))
                    .Select(p => p.TripId).Distinct().ToList()
                : []);
        return new Walked(counts, within);
    }

    private static string RoleFor(string name) =>
        name.Contains("cave", StringComparison.Ordinal) ? "trip-visited" : "trip-work-area";

    private async Task PlaceAsync(
        string name,
        FeatureKind kind = FeatureKind.Generic,
        string? inside = null,
        Visibility visibility = Visibility.Public,
        bool locationProtected = false,
        Guid? group = null) =>
        places[name] = await fixtures.FeatureAsync(
            $"{name} {marker}", kind, inside is null ? null : places[inside], visibility, locationProtected, group);

    private async Task<(string Name, Guid Id, HttpClient Client)> ReaderAsync(string name, string role)
    {
        var email = $"walk-{readers.Count}-{marker}@t.local";
        var id = await AuthHelper.CreateUserAsync(factory, role, email);
        var reader = (name, id, await AuthHelper.BearerClientAsync(factory, email));
        readers.Add(reader);
        return reader;
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        foreach (var reader in readers)
        {
            reader.Client.Dispose();
        }

        factory.Dispose();
    }
}
