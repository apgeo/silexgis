// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Filters;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The cave registry reading one filter document — the list, its count and its pages, the vector
/// export and the interchange export all narrowed by the same conditions through the same seam.
/// </summary>
/// <remarks>
/// <para>
/// The reader is a Viewer throughout, because the seeded Editors group reads past visibility at the
/// widest scope and a test run only as an Editor would prove nothing about which rows a filter can
/// reach. The author is an Editor so the fixture can be built through the ordinary routes.
/// </para>
/// <para>
/// The fixture is six caves differing in one respect each from the one the filter is after, so a
/// condition dropped anywhere along the way lets exactly one of them through and the assertion names
/// which.
/// </para>
/// </remarks>
public sealed class CaveRegistryFilterTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const double ExactLon = 22.61873;
    private const double ExactLat = 46.58219;
    private const double ProtectedLon = 22.71436;
    private const double ProtectedLat = 46.49127;

    private readonly SilexGisApiFactory factory;
    private string tag = null!;
    private HttpClient author = null!;
    private HttpClient reader = null!;

    public CaveRegistryFilterTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString);

    public async ValueTask InitializeAsync()
    {
        tag = Guid.NewGuid().ToString("N")[..8];
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"crf-author-{tag}@t.local");
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"crf-reader-{tag}@t.local");
        author = await AuthHelper.BearerClientAsync(factory, $"crf-author-{tag}@t.local");
        reader = await AuthHelper.BearerClientAsync(factory, $"crf-reader-{tag}@t.local");
    }

    // ---------- the list ----------

    [Fact]
    public async Task A_filter_narrows_the_list_and_its_count_to_matching_caves_the_reader_may_see()
    {
        await SeedAsync();

        var page = await ListAsync(reader, Token(RegionTagAndLength()));

        // Exactly the two that match every condition and that a Viewer may read. The private one
        // matches too — the author's own answer below proves the filter is not what keeps it out —
        // and it is neither listed nor counted: a total that included it would say there is a cave
        // here this reader is not shown.
        Names(page).ShouldBe([Name("match"), Name("at-the-minimum")], ignoreOrder: true);
        page.GetProperty("totalItems").GetInt32().ShouldBe(2);

        var ownersPage = await ListAsync(author, Token(RegionTagAndLength()));
        Names(ownersPage).ShouldBe(
            [Name("match"), Name("at-the-minimum"), Name("private")], ignoreOrder: true);
    }

    [Fact]
    public async Task At_least_a_length_takes_the_cave_recorded_at_exactly_that_length_and_more_than_does_not()
    {
        await SeedAsync();

        // The same question with the strict comparison, so the cave at exactly 300 m is shown to be
        // let in by "at least" itself and not by some other condition of the fixture.
        var atLeast = await ListAsync(reader, Token(RegionTagAndLength(FilterOp.GreaterOrEqual)));
        var moreThan = await ListAsync(reader, Token(RegionTagAndLength(FilterOp.GreaterThan)));

        Names(atLeast).ShouldBe([Name("match"), Name("at-the-minimum")], ignoreOrder: true);
        atLeast.GetProperty("totalItems").GetInt32().ShouldBe(2);
        Names(moreThan).ShouldBe([Name("match")]);
        moreThan.GetProperty("totalItems").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task Pages_are_taken_from_the_narrowed_set_and_the_total_does_not_move_between_them()
    {
        await SeedAsync();
        var token = Token(RegionTagAndLength());

        var first = await ListAsync(reader, token, "&page=1&pageSize=1&sort=name");
        var second = await ListAsync(reader, token, "&page=2&pageSize=1&sort=name");

        first.GetProperty("totalItems").GetInt32().ShouldBe(2);
        second.GetProperty("totalItems").GetInt32().ShouldBe(2);
        Names(first).Concat(Names(second))
            .ShouldBe([Name("at-the-minimum"), Name("match")]);
    }

    /// <summary>
    /// Older rows hold "no region" as nothing, as an empty text or as spaces. The condition and the
    /// sort read all three the same way.
    /// </summary>
    [Fact]
    public async Task A_cave_without_a_region_is_found_and_sorted_as_one_however_the_row_says_it()
    {
        foreach (var (what, region) in new[] { ("alba", "Alba"), ("empty", ""), ("spaces", "  "), ("nothing", null), ("vrancea", "Vrancea") })
        {
            await CreateCaveAsync(Name(what), "Bihor", 10, tagged: false);
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var name = Name(what);
            (await db.Caves.Where(c => db.Features.Any(f => f.Id == c.Id && f.Name == name))
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.Region, region))).ShouldBe(1);
        }

        string TokenOf(FilterOp op) => Token(new FilterDocument
        {
            Scope =
            [
                new WorldScope("feature", new AllOfNode(
                [
                    new ConditionNode(FeatureFilterFields.Region, op, []),
                    new ConditionNode(FeatureFilterFields.Name, FilterOp.Contains, [new TextValue(tag)]),
                ])),
            ],
        });
        Names(await ListAsync(reader, TokenOf(FilterOp.IsEmpty)))
            .ShouldBe([Name("empty"), Name("spaces"), Name("nothing")], ignoreOrder: true);
        Names(await ListAsync(reader, TokenOf(FilterOp.IsNotEmpty)))
            .ShouldBe([Name("alba"), Name("vrancea")], ignoreOrder: true);

        var up = Names(await ListAsync(reader, null, $"&search={tag}&sort=region&pageSize=100"));
        up.Count.ShouldBe(5);
        up[..2].ShouldBe([Name("alba"), Name("vrancea")]);
        var down = Names(await ListAsync(reader, null, $"&search={tag}&sort=-region&pageSize=100"));
        down[3..].ShouldBe([Name("vrancea"), Name("alba")]);
    }

    [Fact]
    public async Task A_link_that_cannot_be_read_is_refused_rather_than_answered_with_everything()
    {
        var response = await reader.GetAsync("/api/v1/caves?filter=eyJ2ZXJzaW9uIjox");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain("filter.malformed");
    }

    /// <summary>
    /// Links whose document parses but has a member left out, which the reader fills with null.
    /// Each used to reach the validator and fault there, so the answer was a server error.
    /// </summary>
    public static TheoryData<string> LinksWithAHole => new()
    {
        Token(new FilterDocument { Scope = [new WorldScope("feature", new AllOfNode(null!))] }),
        Token(new FilterDocument
        {
            Scope = [new WorldScope("feature", new ConditionNode(FeatureFilterFields.Region, FilterOp.Contains, null!))],
        }),
        Token(new FilterDocument
        {
            Scope =
            [
                new WorldScope("feature", new ConditionNode(
                    FeatureFilterFields.Region, FilterOp.Contains, [new TextValue(null!)])),
            ],
        }),
    };

    [Theory]
    [MemberData(nameof(LinksWithAHole))]
    public async Task A_link_with_a_member_missing_is_refused_as_unreadable_rather_than_failing(string token)
    {
        var response = await reader.GetAsync($"/api/v1/caves?filter={token}");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadAsStringAsync()).ShouldContain("filter.malformed");
    }

    [Fact]
    public async Task A_filter_naming_a_position_or_an_altitude_is_refused_not_ignored()
    {
        // Altitude and a raw geometry are not in the vocabulary; position is, but only with its own
        // operators — within a distance, inside an outline — so a comparison on it is refused like
        // the others. None may be dropped quietly: dropped, the condition would answer a wider
        // question than the one asked; obeyed as a comparison, it would be a way to ask where a
        // protected cave is.
        foreach (var field in new[] { FeatureFilterFields.Position, "altitude", "geom" })
        {
            var document = new FilterDocument
            {
                Scope = [new WorldScope("feature", new ConditionNode(field, FilterOp.LessThan, [new NumberValue(800)]))],
            };

            var response = await reader.GetAsync($"/api/v1/caves?filter={Token(document)}");

            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, field);
            var problem = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            problem.GetProperty("code").GetString().ShouldBe("filter.invalid", field);
            // A list read through a link answers with the same problem list as the query route.
            problem.GetProperty("problems")[0].GetProperty("path").GetString().ShouldBe("/scope/0/where", field);
        }
    }

    [Fact]
    public async Task A_filter_about_another_kind_of_thing_is_refused_here()
    {
        var aboutTrips = new FilterDocument { Scope = [new WorldScope("tripLog", null)] };

        var response = await reader.GetAsync($"/api/v1/caves?filter={Token(aboutTrips)}");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain("filter.wrong_world");
    }

    [Fact]
    public async Task A_filter_and_a_saved_filter_together_are_refused_as_ambiguous()
    {
        var response = await reader.GetAsync(
            $"/api/v1/caves?filter={Token(RegionTagAndLength())}&savedFilterId={Guid.NewGuid()}");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain("filter.ambiguous");
    }

    [Fact]
    public async Task A_saved_filter_runs_on_the_list_by_its_id_under_the_runners_own_access()
    {
        await SeedAsync();
        var saved = await author.PostAsJsonAsync("/api/v1/saved-filters", new
        {
            name = $"Bihor long ones {tag}",
            document = RegionTagAndLength(),
            visibility = "private",
        }, Wire);
        saved.StatusCode.ShouldBe(HttpStatusCode.Created, await saved.Content.ReadAsStringAsync());
        var id = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var ownersPage = await ListAsync(author, null, $"&pageSize=100&savedFilterId={id}");
        Names(ownersPage).ShouldBe(
            [Name("match"), Name("at-the-minimum"), Name("private")], ignoreOrder: true);

        // Private to its author, so to anybody else there is no such filter — and the refusal is
        // the one an invented id gets.
        var others = await reader.GetAsync($"/api/v1/caves?savedFilterId={id}");
        var invented = await reader.GetAsync($"/api/v1/caves?savedFilterId={Guid.NewGuid()}");
        others.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        invented.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await others.Content.ReadAsStringAsync()).ShouldContain("saved_filter.not_found");
    }

    // ---------- the exports agree with the list ----------

    [Fact]
    public async Task The_vector_export_holds_exactly_the_caves_the_list_shows()
    {
        await SeedAsync();
        var token = Token(RegionTagAndLength());
        var listed = Names(await ListAsync(reader, token));

        // Every format reads the same narrowing; GeoJSON is the one whose rows are easy to name.
        var response = await reader.GetAsync($"/api/v1/export/caves?format=geojson&filter={token}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var file = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var exported = file.GetProperty("features").EnumerateArray()
            .Select(f => f.GetProperty("properties").GetProperty("name").GetString())
            .ToList();

        exported.ShouldBe(listed, ignoreOrder: true);

        var csv = await reader.GetAsync($"/api/v1/export/caves?format=csv&filter={token}");
        csv.StatusCode.ShouldBe(HttpStatusCode.OK);
        var text = await csv.Content.ReadAsStringAsync();
        foreach (var name in listed)
        {
            text.ShouldContain(name!);
        }

        text.ShouldNotContain(Name("short"));
        text.ShouldNotContain(Name("elsewhere"));
        text.ShouldNotContain(Name("untagged"));
    }

    [Fact]
    public async Task The_interchange_export_and_its_preview_hold_exactly_the_caves_the_list_shows()
    {
        await SeedAsync();
        var token = Token(RegionTagAndLength());
        var listed = Names(await ListAsync(reader, token));

        var preview = await reader.PostAsJsonAsync("/api/v1/export/caves/karstlink/preview", new { filter = token });
        preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
        (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("caveCount").GetInt32()
            .ShouldBe(listed.Count);

        var response = await reader.PostAsJsonAsync(
            "/api/v1/export/caves/karstlink", new { filter = token, treatmentForAll = "grid_position" });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var exported = document.GetProperty("@graph").EnumerateArray()
            .Where(n => n.TryGetProperty("name", out _))
            .Select(n => n.GetProperty("name").GetString())
            .Where(n => n!.EndsWith(tag, StringComparison.Ordinal))
            .ToList();

        exported.ShouldBe(listed, ignoreOrder: true);
    }

    /// <summary>
    /// The bare <c>region</c> and <c>search</c> parameters are one rule on all three routes: a
    /// fragment of the text, without regard to case or diacritics. The vector export once matched
    /// the whole region exactly, so "bihor" listed four caves and exported none; the list and the
    /// interchange export did not fold diacritics, so "muntii" found nothing anywhere.
    /// </summary>
    [Theory]
    [InlineData("bihor", new[] { "match", "at-the-minimum", "short", "untagged" })]
    [InlineData("MUNTII", new[] { "at-the-minimum" })]
    public async Task The_bare_region_parameter_finds_the_same_caves_on_the_list_and_on_both_exports(
        string region, string[] expected)
    {
        await SeedAsync();
        // The search narrows to this test's caves (the class's tests share one database) through the
        // same parameter on every route, so it is checked alongside.
        var query = $"region={Uri.EscapeDataString(region)}&search={tag}";
        var wanted = expected.Select(Name).ToList();

        // The private cave is in Bihor too; the reader is a Viewer, so it is in none of the answers.
        var listed = Names(await ListAsync(reader, null, $"&{query}&pageSize=100"));
        listed.ShouldBe(wanted, ignoreOrder: true);

        var vector = await reader.GetAsync($"/api/v1/export/caves?format=geojson&{query}");
        vector.StatusCode.ShouldBe(HttpStatusCode.OK, await vector.Content.ReadAsStringAsync());
        JsonDocument.Parse(await vector.Content.ReadAsStringAsync()).RootElement
            .GetProperty("features").EnumerateArray()
            .Select(f => f.GetProperty("properties").GetProperty("name").GetString())
            .ToList()
            .ShouldBe(wanted, ignoreOrder: true);

        var body = new { region, search = tag, treatmentForAll = "grid_position" };
        var preview = await reader.PostAsJsonAsync("/api/v1/export/caves/karstlink/preview", body);
        preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
        (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("caveCount").GetInt32()
            .ShouldBe(wanted.Count);

        var interchange = await reader.PostAsJsonAsync("/api/v1/export/caves/karstlink", body);
        interchange.StatusCode.ShouldBe(HttpStatusCode.OK, await interchange.Content.ReadAsStringAsync());
        JsonDocument.Parse(await interchange.Content.ReadAsStringAsync()).RootElement
            .GetProperty("@graph").EnumerateArray()
            .Where(n => n.TryGetProperty("name", out _))
            .Select(n => n.GetProperty("name").GetString())
            .Where(n => n!.EndsWith(tag, StringComparison.Ordinal))
            .ToList()
            .ShouldBe(wanted, ignoreOrder: true);
    }

    [Fact]
    public async Task Every_export_refuses_a_filter_it_cannot_read_or_find_rather_than_writing_the_whole_registry()
    {
        await SeedAsync();
        var cutShort = "eyJ2ZXJzaW9uIjox";
        var holed = Token(new FilterDocument { Scope = [new WorldScope("feature", new AllOfNode(null!))] });
        var unknown = Guid.NewGuid();

        foreach (var token in new[] { cutShort, holed })
        {
            await ShouldRefuseAsync(
                await reader.GetAsync($"/api/v1/export/caves?format=geojson&filter={token}"),
                HttpStatusCode.BadRequest, "filter.malformed");
            await ShouldRefuseAsync(
                await reader.PostAsJsonAsync("/api/v1/export/caves/karstlink/preview", new { filter = token }),
                HttpStatusCode.BadRequest, "filter.malformed");
            await ShouldRefuseAsync(
                await reader.PostAsJsonAsync(
                    "/api/v1/export/caves/karstlink", new { filter = token, treatmentForAll = "grid_position" }),
                HttpStatusCode.BadRequest, "filter.malformed");
        }

        await ShouldRefuseAsync(
            await reader.GetAsync($"/api/v1/export/caves?format=geojson&savedFilterId={unknown}"),
            HttpStatusCode.NotFound, "saved_filter.not_found");
        await ShouldRefuseAsync(
            await reader.PostAsJsonAsync("/api/v1/export/caves/karstlink/preview", new { savedFilterId = unknown }),
            HttpStatusCode.NotFound, "saved_filter.not_found");
        await ShouldRefuseAsync(
            await reader.PostAsJsonAsync(
                "/api/v1/export/caves/karstlink", new { savedFilterId = unknown, treatmentForAll = "grid_position" }),
            HttpStatusCode.NotFound, "saved_filter.not_found");
    }

    /// <summary>
    /// A refusal, and nothing of the registry in it: a file of everything answered for a filter that
    /// could not be read is the failure these refusals exist to prevent.
    /// </summary>
    private async Task ShouldRefuseAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, body);
        JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().ShouldBe(code);
        body.ShouldNotContain(Name("match"));
    }

    [Fact]
    public async Task A_protected_cave_the_filter_finds_is_exported_on_the_grid_never_at_its_position()
    {
        await SeedAsync();
        var protectedName = Name("protected");
        // At a surveyed point of its own, so "the file does not contain this number" cannot be
        // failed by an open cave entitled to publish the same coordinates.
        await CreateCaveAsync(
            protectedName, "Bihor de jos", 800, tagged: true, locationProtected: true,
            lon: ProtectedLon, lat: ProtectedLat);

        var token = Token(RegionTagAndLength());

        // Listed and counted like any other cave the reader may read, with an approximate position.
        var page = await ListAsync(reader, token);
        var row = page.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("name").GetString() == protectedName);
        row.GetProperty("approximateLocation").GetBoolean().ShouldBeTrue();

        var response = await reader.GetAsync($"/api/v1/export/caves?format=geojson&filter={token}");
        var file = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var feature = file.GetProperty("features").EnumerateArray()
            .Single(f => f.GetProperty("properties").GetProperty("name").GetString() == protectedName);
        var coordinates = feature.GetProperty("geometry").GetProperty("coordinates");

        feature.GetProperty("properties").GetProperty("approximate").GetString().ShouldBe("yes");
        Math.Abs(coordinates[0].GetDouble() - ProtectedLon).ShouldBeGreaterThan(1e-6);
        Math.Abs(coordinates[1].GetDouble() - ProtectedLat).ShouldBeGreaterThan(1e-6);
        (await response.Content.ReadAsStringAsync()).ShouldNotContain(
            ProtectedLon.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task A_box_on_the_list_follows_the_published_point_of_a_protected_cave_never_its_surveyed_one()
    {
        var name = Name("boxed");
        await CreateCaveAsync(name, "Bihor", 800, tagged: false, locationProtected: true);
        double grid;
        using (var scope = factory.Services.CreateScope())
        {
            grid = scope.ServiceProvider
                .GetRequiredService<Microsoft.Extensions.Options.IOptions<SilexGis.Api.Common.AccessOptions>>()
                .Value.LocationGridMeters;
        }

        var exact = new NetTopologySuite.Geometries.Point(ExactLon, ExactLat) { SRID = 4326 };
        var published = SilexGis.Domain.Geo.LocationProtection.Snap(exact, grid);
        published.Distance(exact).ShouldBeGreaterThan(0.002, "the fixture needs the two points apart");

        // A tiny box around the surveyed point and nowhere near the published one. Answered from the
        // surveyed point, the count would say the cave is in it — and moving the edges would walk
        // the cave onto the map. Answered from the published point, it is not there.
        var aroundTheSurvey = Box(ExactLon, ExactLat);
        var aroundThePublished = Box(published.X, published.Y);

        (await CountAsync(reader, name, aroundTheSurvey)).ShouldBe(0);
        (await CountAsync(reader, name, aroundThePublished)).ShouldBe(1);

        // A cave nobody protects is narrowed by where it really is, which is what makes the two
        // answers above about protection rather than about a box that matches nothing.
        var open = Name("boxed-open");
        await CreateCaveAsync(open, "Bihor", 800, tagged: false);
        (await CountAsync(reader, open, aroundTheSurvey)).ShouldBe(1);
    }

    [Fact]
    public async Task Listing_what_is_in_the_maps_view_places_a_protected_cave_by_its_published_point_however_the_view_is_cut()
    {
        // "List what is in view" sends the map's filter and the map's window together. However a
        // reader cuts the window — halving it between two points, or walking it in on the surveyed
        // point — the list's total must move only with the point the reader is shown.
        var hidden = Name("in-view");
        var open = Name("in-view-open");
        await CreateCaveAsync(hidden, "Bihor", 800, tagged: false, locationProtected: true);
        await CreateCaveAsync(open, "Bihor", 800, tagged: false);
        double grid;
        using (var scope = factory.Services.CreateScope())
        {
            grid = scope.ServiceProvider
                .GetRequiredService<Microsoft.Extensions.Options.IOptions<SilexGis.Api.Common.AccessOptions>>()
                .Value.LocationGridMeters;
        }

        var exact = new NetTopologySuite.Geometries.Point(ExactLon, ExactLat) { SRID = 4326 };
        var published = SilexGis.Domain.Geo.LocationProtection.Snap(exact, grid);
        published.Distance(exact).ShouldBeGreaterThan(0.002, "the fixture needs the two points apart");

        var hiddenOnly = Token(NamedExactly(hidden));
        var openOnly = Token(NamedExactly(open));

        // A window holding both points lists the protected cave once.
        var west = Math.Min(exact.X, published.X) - 0.01;
        var east = Math.Max(exact.X, published.X) + 0.01;
        var south = Math.Min(exact.Y, published.Y) - 0.01;
        var north = Math.Max(exact.Y, published.Y) + 0.01;
        (await InViewAsync(hiddenOnly, west, south, east, north)).ShouldBe(1);

        // Cut between the two points along the axis they are furthest apart on: the half with the
        // published point holds it, the half with the surveyed point does not, and the halves add
        // up to the whole — the cave is never in both, never in neither.
        var alongX = Math.Abs(exact.X - published.X) >= Math.Abs(exact.Y - published.Y);
        var cut = alongX ? (exact.X + published.X) / 2 : (exact.Y + published.Y) / 2;
        var lowHalf = alongX
            ? await InViewAsync(hiddenOnly, west, south, cut, north)
            : await InViewAsync(hiddenOnly, west, south, east, cut);
        var highHalf = alongX
            ? await InViewAsync(hiddenOnly, cut, south, east, north)
            : await InViewAsync(hiddenOnly, west, cut, east, north);
        var publishedIsHigh = alongX ? published.X > cut : published.Y > cut;
        (publishedIsHigh ? highHalf : lowHalf).ShouldBe(1);
        (publishedIsHigh ? lowHalf : highHalf).ShouldBe(0);

        // Walked in on the surveyed point, the window never finds the protected cave — while the
        // open cave standing on the very same point is found at every step, which is what makes
        // the zeros about protection rather than about windows that match nothing.
        for (var half = 0.0008; half >= 0.0001; half /= 2)
        {
            (await InViewAsync(hiddenOnly, exact.X - half, exact.Y - half, exact.X + half, exact.Y + half))
                .ShouldBe(0, $"a window {half * 2:0.0000} degrees wide around the surveyed point");
            (await InViewAsync(openOnly, exact.X - half, exact.Y - half, exact.X + half, exact.Y + half))
                .ShouldBe(1, $"the open cave in a window {half * 2:0.0000} degrees wide");
        }

        // The file asked for from that list holds what the list holds, on the grid.
        var around = FormattableString.Invariant(
            $"{published.X - 0.001},{published.Y - 0.001},{published.X + 0.001},{published.Y + 0.001}");
        var response = await reader.GetAsync($"/api/v1/export/caves?format=geojson&filter={hiddenOnly}&bbox={around}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var text = await response.Content.ReadAsStringAsync();
        var feature = JsonDocument.Parse(text).RootElement.GetProperty("features").EnumerateArray().Single();
        feature.GetProperty("properties").GetProperty("approximate").GetString().ShouldBe("yes");
        text.ShouldNotContain(ExactLon.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var aroundTheSurvey = Box(ExactLon, ExactLat);
        var none = await reader.GetAsync($"/api/v1/export/caves?format=geojson&filter={hiddenOnly}&bbox={aroundTheSurvey}");
        JsonDocument.Parse(await none.Content.ReadAsStringAsync()).RootElement
            .GetProperty("features").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task A_window_that_is_not_a_box_is_refused_rather_than_answered_with_every_cave()
    {
        await CreateCaveAsync(Name("windowless"), "Bihor", 100, tagged: false);
        var token = Token(NamedExactly(Name("windowless")));

        foreach (var bbox in new[] { "1,2,3", "a,b,c,d", "23,46,22,47", "-200,46,22,47" })
        {
            var refused = await reader.GetAsync($"/api/v1/caves?filter={token}&bbox={bbox}");
            await ShouldRefuseAsync(refused, HttpStatusCode.BadRequest, "map.invalid_bbox");
        }

        // The same filter with a well-formed window, and with none, is answered.
        (await InViewAsync(token, ExactLon - 0.01, ExactLat - 0.01, ExactLon + 0.01, ExactLat + 0.01)).ShouldBe(1);
        (await ListAsync(reader, token)).GetProperty("totalItems").GetInt32().ShouldBe(1);
    }

    /// <summary>
    /// The interchange export and its preview refuse a box that is not a box with the list's own
    /// code. They used to drop it silently, so a file asked for as one part of the map held every
    /// cave the filter found, while the preview counted the same unbounded set.
    /// </summary>
    [Fact]
    public async Task The_interchange_export_refuses_a_window_that_is_not_a_box_rather_than_dropping_it()
    {
        await CreateCaveAsync(Name("windowless"), "Bihor", 100, tagged: false);
        var token = Token(NamedExactly(Name("windowless")));

        foreach (var bbox in new[] { "1,2,3", "a,b,c,d", "23,46,22,47", "-200,46,22,47" })
        {
            var body = new { filter = token, bbox, treatmentForAll = "grid_position" };
            await ShouldRefuseAsync(
                await reader.PostAsJsonAsync("/api/v1/export/caves/karstlink/preview", body),
                HttpStatusCode.BadRequest,
                "map.invalid_bbox");
            await ShouldRefuseAsync(
                await reader.PostAsJsonAsync("/api/v1/export/caves/karstlink", body),
                HttpStatusCode.BadRequest,
                "map.invalid_bbox");
        }

        // A real box around the cave, and no box at all, are answered with the cave.
        foreach (var bbox in new[] { Box(ExactLon, ExactLat), null })
        {
            var preview = await reader.PostAsJsonAsync(
                "/api/v1/export/caves/karstlink/preview", new { filter = token, bbox });
            preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
            (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("caveCount").GetInt32()
                .ShouldBe(1);
        }
    }

    /// <summary>The map's filter as it would hand it over: a feature-world document naming one cave.</summary>
    private static FilterDocument NamedExactly(string name) => new()
    {
        Scope =
        [
            new WorldScope("feature", new AllOfNode(
            [
                new ConditionNode(FeatureFilterFields.Name, FilterOp.Contains, [new TextValue(name)]),
            ])),
        ],
    };

    private async Task<int> InViewAsync(string token, double west, double south, double east, double north)
    {
        var bbox = FormattableString.Invariant($"{west},{south},{east},{north}");
        var response = await reader.GetAsync($"/api/v1/caves?filter={token}&bbox={bbox}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totalItems").GetInt32();
    }

    private static string Box(double lon, double lat) =>
        FormattableString.Invariant($"{lon - 0.0005},{lat - 0.0005},{lon + 0.0005},{lat + 0.0005}");

    private static async Task<int> CountAsync(HttpClient client, string name, string bbox)
    {
        var response = await client.GetAsync($"/api/v1/caves?search={Uri.EscapeDataString(name)}&bbox={bbox}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totalItems").GetInt32();
    }

    // ---------- fixture ----------

    /// <summary>
    /// "In Bihor, tagged, at least 300 m long" — the three narrowings the old export dropped — plus
    /// the cave kind, which a document saved from the registry carries so it means the same thing
    /// wherever it is run.
    /// </summary>
    private FilterDocument RegionTagAndLength(FilterOp lengthOp = FilterOp.GreaterOrEqual) => new()
    {
        Scope =
        [
            new WorldScope("feature", new AllOfNode(
            [
                new ConditionNode(FeatureFilterFields.Kind, FilterOp.Equals, [new IdValue("cave")]),
                new ConditionNode(FeatureFilterFields.Region, FilterOp.Contains, [new TextValue("bihor")]),
                new ConditionNode(FeatureFilterFields.Tag, FilterOp.Equals, [new IdValue(TagSlug)]),
                // "At least", as the registry's length box writes it.
                new ConditionNode(FeatureFilterFields.SurveyedLength, lengthOp, [new NumberValue(300)]),
                // Scoped to this test's caves; the class's tests share one database.
                new ConditionNode(FeatureFilterFields.Name, FilterOp.Contains, [new TextValue(tag)]),
            ])),
        ],
    };

    private string TagSlug => $"kf-{tag}";

    private string Name(string what) => $"KF {what} {tag}";

    private async Task SeedAsync()
    {
        await CreateCaveAsync(Name("match"), "Bihor Nord", 500, tagged: true);
        await CreateCaveAsync(Name("at-the-minimum"), "Munții Bihor", 300, tagged: true);
        await CreateCaveAsync(Name("short"), "Bihor", 50, tagged: true);
        await CreateCaveAsync(Name("elsewhere"), "Alba", 900, tagged: true);
        await CreateCaveAsync(Name("untagged"), "Bihor", 900, tagged: false);
        await CreateCaveAsync(Name("private"), "Bihor", 700, tagged: true, visibility: "private");
    }

    private async Task CreateCaveAsync(
        string name,
        string region,
        decimal length,
        bool tagged,
        string visibility = "authenticated",
        bool locationProtected = false,
        double lon = ExactLon,
        double lat = ExactLat)
    {
        long caveTypeId;
        long entranceTypeId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            caveTypeId = await db.CaveTypes.Where(t => t.Code == "cave").Select(t => t.Id).SingleAsync();
            entranceTypeId = await db.EntranceTypes.Where(t => t.Code == "natural").Select(t => t.Id).SingleAsync();
        }

        var created = await author.PostAsJsonAsync("/api/v1/caves", new
        {
            name,
            region,
            caveTypeId,
            visibility,
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
            surveyedLength = length,
        });
        var payload = await created.Content.ReadAsStringAsync();
        created.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        var id = JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();

        var entrance = await author.PostAsJsonAsync($"/api/v1/caves/{id}/entrances", new
        {
            entranceTypeId,
            isMain = true,
            geom = new { type = "Point", coordinates = new[] { lon, lat } },
            positionQuality = "Gps",
        });
        entrance.StatusCode.ShouldBe(HttpStatusCode.Created, await entrance.Content.ReadAsStringAsync());

        if (tagged)
        {
            var tagging = await author.PostAsJsonAsync("/api/v1/taggings", new
            {
                tagName = TagSlug,
                entityType = "feature",
                entityId = id,
            });
            tagging.IsSuccessStatusCode.ShouldBeTrue(await tagging.Content.ReadAsStringAsync());
        }
    }

    private static string Token(FilterDocument document) => FilterToken.Encode(document);

    private static async Task<JsonElement> ListAsync(
        HttpClient client, string? token, string extra = "&pageSize=100")
    {
        var query = token is null ? extra.TrimStart('&') : $"filter={token}{extra}";
        var response = await client.GetAsync($"/api/v1/caves?{query}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static List<string?> Names(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString())];

    /// <summary>The wire's own conventions, so a document is written here the way a browser writes it.</summary>
    private static readonly JsonSerializerOptions Wire = FilterDocument.SerializerOptions;

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose() => factory.Dispose();
}
