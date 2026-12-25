// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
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
/// Finding a person or an area by name in the trip filters. The one property that matters is that
/// typing discovers nothing: a value is found when the same reader could have been offered it as an
/// option, and everybody and everything else answers as a name nobody has.
/// </summary>
public sealed class TripFacetSearchTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string marker = Guid.NewGuid().ToString("N")[..8];

    private HttpClient owner = null!;
    private HttpClient stranger = null!; // Viewer, on no roster and granted nothing.
    private TripFixtures fixtures = null!;

    public TripFacetSearchTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            // One offered value, so a search is the only way to the rest.
            new Dictionary<string, string?> { ["TripList:MaxOpenFacetValues"] = "1" },
            JobWorkers.RemoveFrom);

    public async ValueTask InitializeAsync()
    {
        var ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"fs-own-{marker}@t.local");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"fs-str-{marker}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"fs-own-{marker}@t.local");
        stranger = await AuthHelper.BearerClientAsync(factory, $"fs-str-{marker}@t.local");
        fixtures = new TripFixtures(factory, owner, ownerId);
    }

    [Fact]
    public async Task A_person_past_the_offered_ones_is_found_by_part_of_their_name_whatever_the_accents()
    {
        await fixtures.TripAsync($"First {marker}", participants: [Person($"Ana Busy{marker}")]);
        var ana = await CaverIdAsync($"Ana Busy{marker}");
        await fixtures.TripAsync($"Second {marker}", participants: [new { caverId = ana }, Person($"Ștefan Țurcan{marker}")]);

        var offered = await TripFixtures.JsonAsync(stranger, $"/api/v1/trip-logs/facets?search={marker}");
        offered.GetProperty("moreParticipants").GetBoolean().ShouldBeTrue();

        var found = await SearchAsync(stranger, "participant", $"stefan turcan{marker}");
        var one = found.GetProperty("values").EnumerateArray().ShouldHaveSingleItem();
        one.GetProperty("label").GetString().ShouldBe($"Ștefan Țurcan{marker}");
        one.GetProperty("count").GetInt32().ShouldBe(1);
        found.GetProperty("more").GetBoolean().ShouldBeFalse();

        // What was found is a value the filter takes, and hands back what the count said.
        var id = one.GetProperty("value").GetGuid();
        (await TripFixtures.JsonAsync(stranger, $"/api/v1/trip-logs/?search={marker}&participantIds={id}"))
            .GetProperty("totalItems").GetInt32().ShouldBe(1);

        // The other narrowings still apply, and the facet's own choices do not.
        Values(await SearchAsync(stranger, "participant", $"turcan{marker}", "from=2031-01-01")).ShouldBeEmpty();
        Values(await SearchAsync(stranger, "participant", $"turcan{marker}", $"participantIds={ana}")).ShouldBe([id]);
    }

    /// <summary>
    /// Somebody named only on a trip this reader may not open is not on the roster as far as the
    /// filter can tell, and nor is somebody who has been on no trip at all.
    /// </summary>
    [Fact]
    public async Task A_person_outside_the_readers_trips_is_not_found_by_typing_their_name()
    {
        await fixtures.TripAsync(
            $"Kept back {marker}", visibility: "private", participants: [Person($"Mircea Hidden{marker}")]);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            db.Cavers.Add(new Caver { FullName = $"Radu Idle{marker}" });
            await db.SaveChangesAsync();
        }

        // The owner, who reads the trip, finds the first; nobody finds the second here.
        Values(await SearchAsync(owner, "participant", $"Hidden{marker}")).Count.ShouldBe(1);
        Values(await SearchAsync(owner, "participant", $"Idle{marker}")).ShouldBeEmpty();

        var hidden = await SearchAsync(stranger, "participant", $"Hidden{marker}");
        var nobody = await SearchAsync(stranger, "participant", $"Nobody{marker}");
        hidden.GetRawText().ShouldBe(nobody.GetRawText());
    }

    /// <summary>
    /// A person is found by the name the reader is shown. Where an account's own name is shown in
    /// place of the one the roster stores, typing the stored one finds nobody.
    /// </summary>
    [Fact]
    public async Task A_stored_name_the_reader_is_not_shown_finds_nobody()
    {
        var accountId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"fs-acc-{marker}@t.local");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.Users.SingleAsync(u => u.Id == accountId)).DisplayName = $"Shown{marker}";
            (await db.Cavers.SingleAsync(c => c.UserId == accountId)).FullName = $"Stored{marker}";
            await db.SaveChangesAsync();
        }

        var caver = await RosterHelper.CaverIdForAsync(factory, accountId);
        await fixtures.TripAsync($"Together {marker}", participants: [new { caverId = caver }]);

        Values(await SearchAsync(stranger, "participant", $"Shown{marker}")).ShouldBe([caver]);
        Values(await SearchAsync(stranger, "participant", $"Stored{marker}")).ShouldBeEmpty();
    }

    /// <summary>
    /// An area is found by name exactly when the facet could have offered it: not when its
    /// position is guarded, not when it may not be read, and not when no trip reached it — even
    /// though the last of those is a public feature anybody may open.
    /// </summary>
    [Fact]
    public async Task An_area_is_found_only_where_its_count_could_have_been_offered()
    {
        var massif = await fixtures.FeatureAsync($"Munții Găină{marker}");
        var valley = await fixtures.FeatureAsync($"Valea Găinii{marker}", parentId: massif);
        var guarded = await fixtures.FeatureAsync($"Guarded gaina{marker}", locationProtected: true);
        var shut = await fixtures.FeatureAsync($"Shut gaina{marker}", visibility: Visibility.Private);
        await fixtures.FeatureAsync($"Unvisited gaina{marker}");
        foreach (var place in new[] { valley, guarded, shut })
        {
            await fixtures.NameAsync(await fixtures.TripAsync($"Out {marker}"), place);
        }

        Values(await SearchAsync(stranger, "area", $"munTII gaina{marker}")).ShouldBe([massif]);
        Values(await SearchAsync(stranger, "area", $"gain")).ShouldBe([massif, valley], ignoreOrder: true);

        // The fixture, from the side that may place them: both withheld areas were reached.
        Values(await SearchAsync(owner, "area", $"gaina{marker}")).ShouldBe([massif, guarded, shut], ignoreOrder: true);

        var nothing = (await SearchAsync(stranger, "area", $"No such place{marker}")).GetRawText();
        foreach (var name in new[] { $"Guarded gaina{marker}", $"Shut gaina{marker}", $"Unvisited gaina{marker}" })
        {
            (await SearchAsync(stranger, "area", name)).GetRawText().ShouldBe(nothing, name);
        }
    }

    [Fact]
    public async Task A_filter_naming_what_the_reader_may_not_read_finds_nothing_at_all()
    {
        var shut = await fixtures.FeatureAsync($"Closed{marker}", visibility: Visibility.Private);
        await fixtures.TripAsync($"Open {marker}", participants: [Person($"Ioana Found{marker}")]);

        Values(await SearchAsync(stranger, "participant", $"Found{marker}")).Count.ShouldBe(1);
        Values(await SearchAsync(stranger, "participant", $"Found{marker}", $"areaIds={shut}")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Words_that_cannot_be_searched_are_refused_by_name()
    {
        const string Route = "/api/v1/trip-logs/facets/values";
        (await TripFixtures.RefusalAsync(stranger, $"{Route}?facet=state&q=a")).ShouldBe("trip_log.facet_invalid");
        (await TripFixtures.RefusalAsync(stranger, $"{Route}?q=a")).ShouldBe("trip_log.facet_invalid");
        (await TripFixtures.RefusalAsync(stranger, $"{Route}?facet=area")).ShouldBe("trip_log.facet_search_invalid");
        (await TripFixtures.RefusalAsync(stranger, $"{Route}?facet=area&q=%20")).ShouldBe("trip_log.facet_search_invalid");
        (await TripFixtures.RefusalAsync(stranger, $"{Route}?facet=area&q={new string('a', 201)}"))
            .ShouldBe("trip_log.facet_search_invalid");
        (await TripFixtures.RefusalAsync(stranger, $"{Route}?facet=area&q=a&states=nonsense"))
            .ShouldBe("trip_log.state_invalid");

        using var anonymous = factory.CreateClient();
        (await anonymous.GetAsync($"{Route}?facet=area&q=a")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private Task<JsonElement> SearchAsync(HttpClient client, string facet, string q, string? more = null) =>
        TripFixtures.JsonAsync(
            client,
            $"/api/v1/trip-logs/facets/values?facet={facet}&q={Uri.EscapeDataString(q)}&search={marker}"
            + (more is null ? string.Empty : $"&{more}"));

    private static List<Guid> Values(JsonElement found) =>
        [.. found.GetProperty("values").EnumerateArray().Select(x => x.GetProperty("value").GetGuid())];

    private static object Person(string name) => new { newCaverName = name };

    private async Task<Guid> CaverIdAsync(string name)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        return (await db.Cavers.AsNoTracking().SingleAsync(c => c.FullName == name)).Id;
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
