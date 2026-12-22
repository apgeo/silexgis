// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;

namespace SilexGis.Api.Tests;

/// <summary>
/// A lead made from a survey's flagged station is a place under its cave: protected with the cave by
/// the hierarchy, as an entrance is, and shown through the cave rather than by a visibility of its
/// own. Under a protected cave its position is withheld from a reader who may not place the cave —
/// on the map, in the features' list and by its own address; under an unprotected cave it is shown
/// exactly as the cave's entrance is, and no more.
/// </summary>
/// <remarks>
/// Each test's cave is put somewhere of its own, so a lead an earlier test of the class left in the
/// database cannot carry the coordinates this one looks for. Every account, cave, repository and
/// place is invented.
/// </remarks>
public sealed class PipelineLeadProtectionTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private StationTestWorld world = null!;

    private readonly string tag = Guid.NewGuid().ToString("N")[..8];

    public async ValueTask InitializeAsync()
    {
        var at = (25 + Random.Shared.NextDouble(), 45 + Random.Shared.NextDouble());
        world = await StationTestWorld.CreateAsync(postgres.ConnectionString, caveAt: at);
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    /// <summary>Where the survey places <c>lead.1</c>.</summary>
    private (double Longitude, double Latitude) LeadAt => (world.StationsAt.Longitude + 0.0002, world.StationsAt.Latitude + 0.0001);

    private string Bbox => string.Create(CultureInfo.InvariantCulture,
        $"{world.CaveAt.Longitude - 0.05},{world.CaveAt.Latitude - 0.05},{world.CaveAt.Longitude + 0.05},{world.CaveAt.Latitude + 0.05}");

    [Fact]
    public async Task A_lead_made_under_a_protected_cave_is_not_placed_for_a_reader_who_may_not_place_the_cave()
    {
        await ProtectCaveAsync();
        var reader = await world.World.World.AddAsync("lead-reader", GlobalRoles.Viewer);
        var lead = await MakeLeadAsync();

        // Protected with the cave by the hierarchy, not by a mark of its own.
        var row = await world.World.World.DbAsync(db => db.Features.AsNoTracking().SingleAsync(f => f.Id == lead));
        row.IsProtectedEffective.ShouldBeTrue();
        row.LocationProtected.ShouldBeFalse();
        row.AncestorIds.ShouldContain(world.CaveId);
        row.Visibility.ShouldBe(Visibility.Private);

        // Its own address.
        var own = await reader.Client.GetAsync($"/api/v1/features/{lead}");
        if (own.StatusCode == HttpStatusCode.OK)
        {
            var envelope = await own.Content.ReadFromJsonAsync<JsonElement>();
            envelope.GetProperty("feature").GetProperty("approximateLocation").GetBoolean().ShouldBeTrue();
            ShouldNotPlace(await own.Content.ReadAsStringAsync());
        }
        else
        {
            own.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        // The features' list.
        var list = await reader.Client.GetAsync($"/api/v1/features?pageSize=100&search={tag}");
        list.StatusCode.ShouldBe(HttpStatusCode.OK);
        var listed = (await list.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray()
            .Where(i => i.GetProperty("id").GetGuid() == lead).ToList();
        listed.ShouldAllBe(i => i.GetProperty("approximateLocation").GetBoolean());
        ShouldNotPlace(await list.Content.ReadAsStringAsync());

        // The map.
        var map = await reader.Client.GetAsync($"/api/v1/map/features?bbox={Bbox}");
        map.StatusCode.ShouldBe(HttpStatusCode.OK);
        ShouldNotPlace(await map.Content.ReadAsStringAsync());

        // The fixture: whoever may place the cave is shown the lead where the survey put it.
        var exact = await world.Owner.GetFromJsonAsync<JsonElement>($"/api/v1/features/{lead}");
        exact.GetProperty("feature").GetProperty("approximateLocation").GetBoolean().ShouldBeFalse();
        exact.GetProperty("feature").GetProperty("geometry").GetProperty("coordinates")[0].GetDouble().ShouldBe(LeadAt.Longitude, 1e-9);
    }

    [Fact]
    public async Task A_lead_made_under_an_unprotected_cave_is_shown_exactly_as_its_entrance_is()
    {
        var reader = await world.World.World.AddAsync("lead-reader", GlobalRoles.Viewer);
        var stranger = await world.World.World.AddAsync("lead-stranger", GlobalRoles.Viewer);
        await world.World.World.GrantOnCaveAsync(world.CaveId, (stranger.Id, "read", "deny"));
        var lead = await MakeLeadAsync();

        // Shown through the cave: whoever reads the cave reads its entrance and the lead, placed.
        (await reader.Client.GetAsync($"/api/v1/features/{world.EntranceId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var shown = await reader.Client.GetFromJsonAsync<JsonElement>($"/api/v1/features/{lead}");
        shown.GetProperty("feature").GetProperty("approximateLocation").GetBoolean().ShouldBeFalse();

        // And whoever is denied the cave is shown the lead exactly as the entrance: no more.
        var entranceSeen = await stranger.Client.GetAsync($"/api/v1/features/{world.EntranceId}");
        var leadSeen = await stranger.Client.GetAsync($"/api/v1/features/{lead}");
        leadSeen.StatusCode.ShouldBe(entranceSeen.StatusCode);
        if (entranceSeen.StatusCode == HttpStatusCode.OK)
        {
            (await leadSeen.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("feature").GetProperty("approximateLocation").GetBoolean()
                .ShouldBe((await entranceSeen.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("feature").GetProperty("approximateLocation").GetBoolean());
        }

        // On the map the reader is shown it where the survey put it.
        var map = await reader.Client.GetFromJsonAsync<JsonElement>($"/api/v1/map/features?bbox={Bbox}");
        var drawn = map.GetProperty("features").EnumerateArray().Single(f => f.GetProperty("properties").GetProperty("id").GetGuid() == lead);
        drawn.GetProperty("properties").GetProperty("approximate").GetBoolean().ShouldBeFalse();
        drawn.GetProperty("geometry").GetProperty("coordinates")[0].GetDouble().ShouldBe(LeadAt.Longitude, 1e-9);
    }

    private async Task<Guid> MakeLeadAsync()
    {
        var made = await world.ActAsync("lead.1", new { action = "create", name = $"Invented lead {tag}" });
        made.StatusCode.ShouldBe(HttpStatusCode.OK, await made.Content.ReadAsStringAsync());
        return (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("bound").GetProperty("id").GetGuid();
    }

    /// <summary>Protects the cave, and its entrance with it, as switching the cave's protection on does.</summary>
    private Task ProtectCaveAsync() => world.World.World.DbAsync(async db =>
    {
        await db.Features.Where(f => f.Id == world.CaveId).ExecuteUpdateAsync(set => set
            .SetProperty(f => f.LocationProtected, true)
            .SetProperty(f => f.IsProtectedEffective, true));
        await db.Features.Where(f => f.AncestorIds.Contains(world.CaveId)).ExecuteUpdateAsync(set => set
            .SetProperty(f => f.IsProtectedEffective, true));
    });

    /// <summary>No number of the answer is either of the lead's exact coordinates.</summary>
    private void ShouldNotPlace(string body)
    {
        using var document = JsonDocument.Parse(body);
        var numbers = new List<double>();
        Numbers(document.RootElement, numbers);
        numbers.ShouldNotContain(n => Math.Abs(n - LeadAt.Longitude) < 1e-9 || Math.Abs(n - LeadAt.Latitude) < 1e-9);
    }

    private static void Numbers(JsonElement element, List<double> into)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                into.Add(element.GetDouble());
                break;
            case JsonValueKind.String when double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var spelled):
                into.Add(spelled);
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Numbers(item, into);
                }

                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    Numbers(property.Value, into);
                }

                break;
        }
    }
}
