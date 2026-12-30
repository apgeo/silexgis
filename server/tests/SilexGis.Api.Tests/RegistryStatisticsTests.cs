// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Statistics;

namespace SilexGis.Api.Tests;

/// <summary>
/// The registry answered as a dataset, over real HTTP.
///
/// <para>
/// Every request here names a region minted for this class alone. The registry statistics count
/// every cave in the installation that the caller may read, and the tests of this class share its
/// database — so an unscoped assertion would be a claim about every other test's fixtures as well,
/// and would pass or fail depending on which of them ran first.
/// </para>
/// <para>
/// The withheld caller is always a genuine <c>Viewer</c>, or a caller carrying an explicit deny.
/// The seeded Editors group holds Read over every content domain at the widest scope there is, so
/// an Editor who "cannot see" something proves nothing whatever. And every refusal below is paired
/// with the same request being answered for somebody entitled to it, over the same fixture, so a
/// zero is a withholding and not an empty seed.
/// </para>
/// </summary>
public sealed class RegistryStatisticsTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;

    private HttpClient owner = null!;
    private HttpClient viewer = null!;
    private HttpClient anonymous = null!;
    private Guid viewerId;
    private long caveTypeId;
    private long otherCaveTypeId;
    private long karstAreaTypeId;
    private string suffix = null!;

    public RegistryStatisticsTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(
            postgres.ConnectionString, configureServices: JobWorkers.RemoveFrom);

    public async ValueTask InitializeAsync()
    {
        suffix = Guid.NewGuid().ToString("N")[..8];
        _ = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"reg-own-{suffix}@t.local");
        viewerId = await AuthHelper.CreateUserAsync(
            factory, GlobalRoles.Viewer, $"reg-view-{suffix}@t.local");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            caveTypeId = await db.CaveTypes.OrderBy(t => t.Id).Select(t => t.Id).FirstAsync();
            otherCaveTypeId = await db.CaveTypes.OrderBy(t => t.Id).Select(t => t.Id).Skip(1).FirstAsync();
            karstAreaTypeId = await db.FeatureTypes
                .Where(t => t.Code == "karst_area").Select(t => t.Id).SingleAsync();
        }

        owner = await AuthHelper.BearerClientAsync(factory, $"reg-own-{suffix}@t.local");
        viewer = await AuthHelper.BearerClientAsync(factory, $"reg-view-{suffix}@t.local");
        anonymous = factory.CreateClient();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        owner?.Dispose();
        viewer?.Dispose();
        anonymous?.Dispose();
        factory.Dispose();
    }

    /// <summary>
    /// Every registry statistic takes the same scope, so every one bounds the region the same way:
    /// a name wider than regions are stored at is refused on each, not only on some.
    /// </summary>
    [Theory]
    [InlineData("distribution?measure=surveyedLength")]
    [InlineData("correlation?x=surveyedLength&y=depth")]
    [InlineData("clustering?measures=surveyedLength")]
    [InlineData("categories?measure=surveyedLength&category=caveType")]
    [InlineData("regions?")]
    [InlineData("correlation/pairs?x=surveyedLength&y=depth")]
    [InlineData("facets?")]
    public async Task An_over_long_region_is_refused_by_every_statistic(string query)
    {
        var response = await viewer.GetAsync($"/api/v1/stats/registry/{query}&region={new string('r', 201)}");
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, text);
        System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("code").GetString().ShouldBe("validation.failed");
    }

    [Fact]
    public async Task A_thin_sector_is_joined_to_its_neighbour_and_an_empty_one_is_left_standing()
    {
        // Five short caves, three around eight hundred and fifty metres, and two near a thousand.
        // Over ten sectors the last one holds two caves, which is under the floor, and the eight
        // sectors between the two groups hold nothing at all.
        var region = await SeedAsync("SH", [10m, 20m, 30m, 40m, 50m, 850m, 860m, 870m, 995m, 1000m]);

        var body = await ReadJsonAsync(
            viewer, $"distribution?measure=surveyedLength&bins=10&region={region}");

        body.GetProperty("measuredCount").GetInt32().ShouldBe(10);
        var bins = body.GetProperty("bins").EnumerateArray().ToList();

        // Nothing was suppressed: the sectors still cover the range end to end with no gap in it,
        // and every cave is still inside one of them. A hole in an even axis is a statement that
        // something rare sits exactly there.
        bins.Sum(b => b.GetProperty("count").GetInt32()).ShouldBe(10);
        for (var i = 1; i < bins.Count; i++)
        {
            bins[i].GetProperty("lowerBound").GetDouble()
                .ShouldBe(bins[i - 1].GetProperty("upperBound").GetDouble(), 1e-9);
        }

        // Every published sector holds either nothing or at least the floor. A sector holding one
        // or two caves on an axis of lengths describes them closely enough to name them.
        foreach (var bin in bins)
        {
            var count = bin.GetProperty("count").GetInt32();
            (count == 0 || count >= 3).ShouldBeTrue($"a sector of {count} caves was published.");
        }

        // The thin one was joined rather than dropped, and says so.
        bins.ShouldContain(b => b.GetProperty("merged").GetBoolean());

        // And the empty stretch between the two groups survived: it describes nothing and
        // identifies nobody, and it is the shape the histogram was drawn for.
        bins.ShouldContain(b => b.GetProperty("count").GetInt32() == 0);
    }

    [Fact]
    public async Task The_saved_file_states_the_same_figures_the_screen_does_for_the_same_caller()
    {
        var region = await SeedAsync("EX", [10m, 20m, 30m, 40m, 50m, 850m, 860m, 870m, 995m, 1000m]);
        var query = $"distribution?measure=surveyedLength&bins=10&region={region}";

        var onScreen = await ReadJsonAsync(viewer, query);
        var sheet = await SheetAsync(viewer, query);

        Figure(sheet, "Caves in scope").ShouldBe(onScreen.GetProperty("caveCount").GetInt32());
        Figure(sheet, "Caves recording it").ShouldBe(onScreen.GetProperty("measuredCount").GetInt32());
        Figure(sheet, "Smallest recorded").ShouldBe(onScreen.GetProperty("minimum").GetDouble(), 1e-6);
        Figure(sheet, "Largest recorded").ShouldBe(onScreen.GetProperty("maximum").GetDouble(), 1e-6);

        // The histogram itself, sector by sector. A file that agreed on the totals and disagreed on
        // the sectors would be the more dangerous of the two disagreements: a finer axis in a file
        // than on the screen is the screen's refusal handed over anyway.
        var onPaper = BinRows(sheet);
        var expected = onScreen.GetProperty("bins").EnumerateArray().ToList();
        onPaper.Count.ShouldBe(expected.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            onPaper[i].Lower.ShouldBe(expected[i].GetProperty("lowerBound").GetDouble(), 1e-6);
            onPaper[i].Upper.ShouldBe(expected[i].GetProperty("upperBound").GetDouble(), 1e-6);
            onPaper[i].Count.ShouldBe(expected[i].GetProperty("count").GetInt32());
        }
    }

    [Fact]
    public async Task A_cave_the_caller_may_not_read_is_counted_for_neither_of_them()
    {
        var region = await SeedAsync("SE", [100m, 200m, 300m]);
        var hidden = await CreateCaveAsync(region, 400m, visibility: "private");

        // The fixture proves itself first: the owner really does have four caves here, so the
        // viewer's three are a withholding and not an empty region.
        var seenByOwner = await ReadJsonAsync(
            owner, $"distribution?measure=surveyedLength&region={region}");
        seenByOwner.GetProperty("measuredCount").GetInt32().ShouldBe(4);
        seenByOwner.GetProperty("maximum").GetDouble().ShouldBe(400, 1e-6);

        var seenByViewer = await ReadJsonAsync(
            viewer, $"distribution?measure=surveyedLength&region={region}");
        seenByViewer.GetProperty("caveCount").GetInt32().ShouldBe(3);
        seenByViewer.GetProperty("measuredCount").GetInt32().ShouldBe(3);

        // Not merely absent from the count: absent from the range as well, which is where a filter
        // applied after the arithmetic would have left it.
        seenByViewer.GetProperty("maximum").GetDouble().ShouldBe(300, 1e-6);

        hidden.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task A_cave_the_caller_may_read_and_may_not_place_is_in_the_totals_and_under_no_region()
    {
        var region = await SeedAsync("PL", [100m, 200m]);
        var guarded = await CreateCaveAsync(region, 300m, locationProtected: true);

        // The half that has to be true first: the viewer can read this cave. Without it the test
        // below would be measuring readability and not placement.
        var caveResponse = await viewer.GetAsync($"/api/v1/caves/{guarded}");
        caveResponse.StatusCode.ShouldBe(
            HttpStatusCode.OK, await caveResponse.Content.ReadAsStringAsync());
        JsonDocument.Parse(await caveResponse.Content.ReadAsStringAsync())
            .RootElement.GetProperty("locationProtected").GetBoolean().ShouldBeTrue();

        // Counted in the totals. Leaving it out would make every total one smaller for each cave
        // whose position is closed, and the difference against the list the caller can see is the
        // disclosure.
        var distribution = await ReadJsonAsync(
            viewer, $"distribution?measure=surveyedLength&region={region}");
        distribution.GetProperty("caveCount").GetInt32().ShouldBe(3);
        distribution.GetProperty("maximum").GetDouble().ShouldBe(300, 1e-6);

        // And standing under no place, because a count under a named region including it would say
        // where it is.
        var breakdown = await ReadJsonAsync(viewer, $"regions?region={region}");
        breakdown.GetProperty("caveCount").GetInt32().ShouldBe(3);
        var rows = breakdown.GetProperty("regions").EnumerateArray().ToList();
        rows.Count.ShouldBe(1);
        rows[0].GetProperty("region").GetString().ShouldBe(region);
        rows[0].GetProperty("caveCount").GetInt32().ShouldBe(2);

        // Both halves of the rule, over one fixture: the owner may place it, so for them the row
        // and the total agree. A count that was simply wrong would be wrong for everybody.
        var ownerBreakdown = await ReadJsonAsync(owner, $"regions?region={region}");
        ownerBreakdown.GetProperty("regions").EnumerateArray()
            .Single().GetProperty("caveCount").GetInt32().ShouldBe(3);
    }

    /// <summary>
    /// The column is free text, and rows written over time hold "no region" as nothing, as an empty
    /// text and as spaces. All of them are one row of the breakdown, and a region written with a
    /// space after it stands under the region itself.
    /// </summary>
    [Fact]
    public async Task Every_way_of_recording_no_region_is_one_row_of_the_breakdown()
    {
        var region = Unique("NR");
        var areaId = await CreateKarstAreaAsync();
        string?[] stored = [null, "", "  ", region, $"{region} "];
        foreach (var value in stored)
        {
            await StoreRegionAsync(await CreateCaveAsync(region, 100m), value, areaId);
        }

        var rows = (await ReadJsonAsync(owner, $"regions?areaId={areaId}"))
            .GetProperty("regions").EnumerateArray()
            .Select(r => (r.GetProperty("region").GetString(), r.GetProperty("caveCount").GetInt32()))
            .ToList();
        rows.ShouldBe([(region, 2), (null, 3)]);

        // The row can be asked about as it is named, with and without a space around it.
        foreach (var asked in new[] { region, $" {region} " })
        {
            (await ReadJsonAsync(owner, $"regions?areaId={areaId}&region={Uri.EscapeDataString(asked)}"))
                .GetProperty("caveCount").GetInt32().ShouldBe(2);
        }

        // The count beside the control is what choosing that region leaves: one entry, both caves.
        (await ReadJsonAsync(owner, $"facets?areaId={areaId}")).GetProperty("regions").EnumerateArray()
            .Select(r => (r.GetProperty("region").GetString(), r.GetProperty("caveCount").GetInt32()))
            .ShouldBe([(region, 2)]);

        var sheet = RegionRows(await SheetAsync(owner, $"regions?areaId={areaId}"));
        sheet.ShouldBe([(region, 2), ("(no region recorded)", 3)]);
    }

    [Fact]
    public async Task A_cave_saved_with_a_cleared_region_stores_nothing()
    {
        foreach (var typed in new[] { "", "   " })
        {
            var id = await CreateCaveAsync(typed, 100m);
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.Caves.Where(c => c.Id == id).Select(c => c.Region).SingleAsync()).ShouldBeNull();
        }
    }

    [Fact]
    public async Task The_breakdown_is_ordered_by_the_region_and_never_by_how_many_stand_under_it()
    {
        // Three regions whose alphabetical order matches neither their order by size nor its
        // reverse. Two would not do: with a small AA and a large ZZ, alphabetical and
        // ascending-by-count give the same sequence, so the test would pass over an ordering by a
        // withheld quantity in one of the two directions — and an ordering over withheld
        // quantities publishes their relative sizes whichever way it runs.
        //
        // Alphabetical:      AA(3), MM(1), ZZ(2)
        // Ascending count:   MM(1), ZZ(2), AA(3)
        // Descending count:  AA(3), ZZ(2), MM(1)
        var first = await SeedAsync("AA", [10m, 20m, 30m]);
        var middle = await SeedAsync("MM", [10m]);
        var last = await SeedAsync("ZZ", [10m, 20m]);

        var body = await ReadJsonAsync(viewer, "regions");
        var names = body.GetProperty("regions").EnumerateArray()
            .Select(r => r.GetProperty("region").GetString()).ToList();

        var firstAt = names.IndexOf(first);
        var middleAt = names.IndexOf(middle);
        var lastAt = names.IndexOf(last);
        firstAt.ShouldBeGreaterThanOrEqualTo(0);
        middleAt.ShouldBeGreaterThanOrEqualTo(0);
        lastAt.ShouldBeGreaterThanOrEqualTo(0);
        firstAt.ShouldBeLessThan(middleAt);
        middleAt.ShouldBeLessThan(lastAt);
    }

    [Fact]
    public async Task Two_measures_that_move_together_exactly_are_reported_as_doing_so()
    {
        // Depth as the square of length, so on logarithmic axes the points lie on one line of slope
        // two — a figure that can be checked by hand rather than against the code that produced it.
        var region = Unique("CO");
        foreach (var (length, depth) in new[]
                 {
                     (10m, 100m), (20m, 400m), (40m, 1600m), (80m, 6400m),
                 })
        {
            await CreateCaveAsync(region, length, depth: depth);
        }

        var body = await ReadJsonAsync(
            viewer, $"correlation?x=surveyedLength&y=depth&region={region}");

        body.GetProperty("count").GetInt32().ShouldBe(4);
        body.GetProperty("slope").GetDouble().ShouldBe(2, 1e-9);
        body.GetProperty("rSquared").GetDouble().ShouldBe(1, 1e-9);
        body.GetProperty("logarithmic").GetBoolean().ShouldBeTrue();
        body.GetProperty("basis").GetString().ShouldNotBeNullOrWhiteSpace();
        body.GetProperty("basisKind").GetString().ShouldBe("readable");
    }

    [Fact]
    public async Task A_request_the_bounds_refuse_is_refused_on_the_screen_and_on_the_file_alike()
    {
        var region = await SeedAsync("VA", [10m, 20m, 30m]);

        // One sector is not a histogram; a floor of one is the rule that keeps a sector from
        // describing a single cave, asked to stand down; and a descending list of quantiles would
        // publish a median before its own first quartile.
        foreach (var query in new[]
                 {
                     $"distribution?measure=surveyedLength&bins=1&region={region}",
                     $"distribution?measure=surveyedLength&bins=1000&region={region}",
                     $"distribution?measure=surveyedLength&minimumBinCaveCount=1&region={region}",
                     $"distribution?measure=surveyedLength&percentiles=0.9,0.1&region={region}",
                     $"distribution?measure=surveyedLength&percentiles=1.5&region={region}",

                     // A measure this registry does not publish, and no measure at all. Altitude
                     // is deliberately not among the names: a height above sea level is a
                     // coordinate, and a distribution of coordinates asked one range at a time is
                     // a way of placing a cave whose position is closed to the caller.
                     $"distribution?measure=altitude&region={region}",
                     $"distribution?region={region}",
                 })
        {
            foreach (var route in new[] { query, Exported(query) })
            {
                var response = await viewer.GetAsync($"/api/v1/stats/registry/{route}");
                var payload = await response.Content.ReadAsStringAsync();
                response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, payload);
                JsonDocument.Parse(payload).RootElement.GetProperty("code").GetString()
                    .ShouldBe("validation.failed", payload);
            }
        }

        // The same request with the bounds respected is answered, so what is refused above is the
        // rule and not the route.
        (await viewer.GetAsync(
                $"/api/v1/stats/registry/distribution?measure=surveyedLength&bins=4&region={region}"))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // A measure correlated with itself fits a perfect line through every cave and says nothing,
        // and two spellings of one measure are still one measure.
        // The refusal is the whole-request rule, which names no single field: a refusal of x or y
        // alone would mean the second spelling was not read as a measure at all.
        (await (await viewer.GetAsync("/api/v1/stats/registry/correlation?x=depth&y=Depth"))
            .RefusedFieldsAsync()).ShouldBe([""]);

        // And a name the registry does not publish is refused rather than answered as whichever
        // measure happened to be first.
        (await (await viewer.GetAsync("/api/v1/stats/registry/correlation?x=altitude&y=depth"))
            .RefusedFieldsAsync()).ShouldBe(["X"]);
    }

    [Fact]
    public async Task A_measure_is_compared_across_cave_types_and_a_thin_group_keeps_only_its_counts()
    {
        var region = await SeedAsync("CT", [100m, 200m, 300m, 400m, 500m, 600m]);
        await CreateCaveAsync(region, 1000m, type: otherCaveTypeId);
        await CreateCaveAsync(region, 2000m, type: otherCaveTypeId);

        var answer = await ReadJsonAsync(
            owner, $"categories?measure=surveyedLength&category=caveType&region={region}");

        answer.GetProperty("minimumGroupCaveCount").GetInt32().ShouldBe(6);
        var groups = answer.GetProperty("groups").EnumerateArray().ToList();
        groups.Count.ShouldBe(2);

        var wide = groups.Single(g => g.GetProperty("categoryId").GetInt64() == caveTypeId);
        wide.GetProperty("caveCount").GetInt32().ShouldBe(6);
        wide.GetProperty("measuredCount").GetInt32().ShouldBe(6);
        // Continuous percentiles over 100…600: the box and whiskers, never the least and greatest.
        wide.GetProperty("lowerDecile").GetDouble().ShouldBe(150, 1e-6);
        wide.GetProperty("lowerQuartile").GetDouble().ShouldBe(225, 1e-6);
        wide.GetProperty("median").GetDouble().ShouldBe(350, 1e-6);
        wide.GetProperty("upperQuartile").GetDouble().ShouldBe(475, 1e-6);
        wide.GetProperty("upperDecile").GetDouble().ShouldBe(550, 1e-6);

        // Two caves: their figures would be the two caves' own lengths, so only the counts stand.
        var thin = groups.Single(g => g.GetProperty("categoryId").GetInt64() == otherCaveTypeId);
        thin.GetProperty("caveCount").GetInt32().ShouldBe(2);
        thin.GetProperty("measuredCount").GetInt32().ShouldBe(2);
        foreach (var figure in new[] { "lowerDecile", "lowerQuartile", "median", "upperQuartile", "upperDecile" })
        {
            thin.GetProperty(figure).ValueKind.ShouldBe(JsonValueKind.Null, figure);
        }
    }

    [Fact]
    public async Task A_cave_the_caller_may_not_read_is_in_no_group_of_a_comparison()
    {
        var region = await SeedAsync("CH", [100m, 200m, 300m, 400m, 500m, 600m]);
        await CreateCaveAsync(region, 5000m, visibility: "private");

        var seenByOwner = await ReadJsonAsync(
            owner, $"categories?measure=surveyedLength&category=caveType&region={region}");
        var seenByViewer = await ReadJsonAsync(
            viewer, $"categories?measure=surveyedLength&category=caveType&region={region}");

        // The fixture first: the owner's group really holds the seventh cave, and its long length
        // pulls the box up — so the viewer's figures are a withholding, not a smaller seed.
        var ownerGroup = seenByOwner.GetProperty("groups").EnumerateArray().Single();
        ownerGroup.GetProperty("caveCount").GetInt32().ShouldBe(7);
        var viewerGroup = seenByViewer.GetProperty("groups").EnumerateArray().Single();
        viewerGroup.GetProperty("caveCount").GetInt32().ShouldBe(6);
        viewerGroup.GetProperty("upperDecile").GetDouble().ShouldBe(550, 1e-6);
        ownerGroup.GetProperty("upperDecile").GetDouble().ShouldBeGreaterThan(550);
    }

    [Fact]
    public async Task A_comparison_names_a_measure_and_a_category_it_knows()
    {
        // Each refusal names the one field it is about, so a request refused for another reason
        // cannot pass for the rule its row pins.
        foreach (var (query, field) in new[]
                 {
                     ("categories?measure=surveyedLength", "Category"),
                     ("categories?measure=surveyedLength&category=region", "Category"),
                     ("categories?measure=colour&category=caveType", "Measure"),
                 })
        {
            var response = await owner.GetAsync($"/api/v1/stats/registry/{query}");
            (await response.RefusedFieldsAsync()).ShouldBe([field], query);
        }

        // The positive twin: a well-formed request over the same routes is answered.
        (await owner.GetAsync("/api/v1/stats/registry/categories?measure=surveyedLength&category=rockType"))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Nothing_here_is_answered_to_a_caller_who_is_not_signed_in()
    {
        foreach (var route in new[]
                 {
                     "distribution?measure=surveyedLength",
                     "distribution/export?measure=surveyedLength",
                     "correlation?x=surveyedLength&y=depth",
                     "correlation/export?x=surveyedLength&y=depth",
                     "regions",
                     "regions/export",
                     "categories?measure=surveyedLength&category=caveType",
                 })
        {
            (await anonymous.GetAsync($"/api/v1/stats/registry/{route}"))
                .StatusCode.ShouldBe(HttpStatusCode.Unauthorized, route);
        }
    }

    [Fact]
    public async Task An_unusable_area_is_refused_by_the_shared_gate()
    {
        var areaId = await CreateKarstAreaAsync();
        var query = $"distribution?measure=surveyedLength&areaId={areaId}";

        // Positive half before the deny: the viewer is answered about this area.
        (await viewer.GetAsync($"/api/v1/stats/registry/{query}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await DenyReadAsync(owner, areaId, viewerId);

        await StudyAreaRefusal.ShouldBeTheSharedRefusalAsync(
            await viewer.GetAsync($"/api/v1/stats/registry/{query}"), "an area denied to the viewer");
        await StudyAreaRefusal.ShouldBeTheSharedRefusalAsync(
            await viewer.GetAsync(
                $"/api/v1/stats/registry/distribution?measure=surveyedLength&areaId={Guid.NewGuid()}"),
            "an area that does not exist");
    }

    [Fact]
    public async Task An_area_the_caller_may_not_read_is_answered_as_one_that_is_not_there()
    {
        var areaId = await CreateKarstAreaAsync();
        var query = $"distribution?measure=surveyedLength&areaId={areaId}";

        // The fixture proves itself: before the deny, this viewer is answered about this area.
        (await viewer.GetAsync($"/api/v1/stats/registry/{query}"))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        // The unreadable state, built explicitly. It has to be an object-scoped deny rather than a
        // private visibility, because readability cascades down the containment chain and a
        // Viewer is otherwise shown anything marked as readable by every signed-in account.
        await DenyReadAsync(owner, areaId, viewerId);

        foreach (var route in new[] { query, Exported(query) })
        {
            var response = await viewer.GetAsync($"/api/v1/stats/registry/{route}");
            var payload = await response.Content.ReadAsStringAsync();
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound, payload);
            JsonDocument.Parse(payload).RootElement.GetProperty("code").GetString()
                .ShouldBe("feature.not_found", payload);
        }

        // And the owner is still answered, so the refusal is the missing right and not a broken
        // route. An area that does not exist is refused in the same words, deliberately: a refusal
        // that told the two apart would report which areas are protected.
        (await owner.GetAsync($"/api/v1/stats/registry/{query}"))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await viewer.GetAsync(
                $"/api/v1/stats/registry/distribution?measure=surveyedLength&areaId={Guid.NewGuid()}"))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_saved_file_says_what_it_was_counted_over()
    {
        var region = await SeedAsync("BA", [10m, 20m, 30m]);

        var response = await viewer.GetAsync(
            $"/api/v1/stats/registry/distribution/export?measure=surveyedLength&region={region}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType
            .ShouldBe("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        response.Content.Headers.ContentDisposition!.FileName
            .ShouldNotBeNull().ShouldContain("registry-statistics-distribution");

        var text = string.Join(
            '\n', Rows(await response.Content.ReadAsByteArrayAsync()).SelectMany(r => r));
        text.ShouldContain("Computed over the caves you may read");
    }

    [Fact]
    public async Task The_saved_fit_states_the_same_figures_the_screen_does_for_the_same_caller()
    {
        // Depth as the square of length again, so the fit is a figure that can be checked by hand:
        // on logarithmic axes the points lie on one line of slope two.
        var region = Unique("CX");
        foreach (var (length, depth) in new[]
                 {
                     (10m, 100m), (20m, 400m), (40m, 1600m), (80m, 6400m),
                 })
        {
            await CreateCaveAsync(region, length, depth: depth);
        }

        var query = $"correlation?x=surveyedLength&y=depth&region={region}";
        var onScreen = await ReadJsonAsync(viewer, query);
        var sheet = await SheetAsync(viewer, query);

        Stated(sheet, "Caves recording both").ShouldBe(onScreen.GetProperty("count").GetInt32());
        Stated(sheet, "Slope").ShouldBe(onScreen.GetProperty("slope").GetDouble(), 1e-9);
        Stated(sheet, "Intercept").ShouldBe(onScreen.GetProperty("intercept").GetDouble(), 1e-9);
        Stated(sheet, "Variation accounted for")
            .ShouldBe(onScreen.GetProperty("rSquared").GetDouble(), 1e-9);
        Stated(sheet, "Correlation")
            .ShouldBe(onScreen.GetProperty("correlation").GetDouble(), 1e-9);

        // The axes the fit was taken on, which is the difference between a slope of two and a
        // number with no meaning, and the basis it was computed under.
        Text(sheet).ShouldContain("logarithmic");
        Text(sheet).ShouldContain(onScreen.GetProperty("basis").GetString()!);
    }

    [Fact]
    public async Task A_fit_with_too_few_pairs_states_nothing_rather_than_a_figure_of_its_own()
    {
        // One cave records both measures, which is the ordinary state of a thinly-measured
        // registry rather than an edge case. A line through one point has no slope, and the file
        // has to leave the cell empty: a zero written where there is no figure is a figure.
        var region = Unique("CT");
        await CreateCaveAsync(region, 10m, depth: 100m);

        var query = $"correlation?x=surveyedLength&y=depth&region={region}";
        var onScreen = await ReadJsonAsync(viewer, query);
        onScreen.GetProperty("count").GetInt32().ShouldBe(1);
        foreach (var figure in new[] { "slope", "intercept", "rSquared", "correlation" })
        {
            onScreen.GetProperty(figure).ValueKind.ShouldBe(JsonValueKind.Null, figure);
        }

        var sheet = await SheetAsync(viewer, query);
        Stated(sheet, "Caves recording both").ShouldBe(1);
        foreach (var label in new[]
                 {
                     "Slope", "Intercept", "Variation accounted for", "Correlation",
                 })
        {
            string.IsNullOrEmpty(Cell(sheet, label)).ShouldBeTrue(
                $"the file stated {label} where the screen stated nothing.");
        }
    }

    [Fact]
    public async Task The_saved_breakdown_states_the_same_rows_the_screen_does_for_the_same_caller()
    {
        var region = await SeedAsync("RX", [10m, 20m, 30m]);
        await CreateCaveAsync(region, 40m, locationProtected: true);

        var onScreen = await ReadJsonAsync(viewer, $"regions?region={region}");
        var sheet = await SheetAsync(viewer, $"regions?region={region}");

        // The total first. It is the figure a reader adds the rows up against, and it is the one
        // the caves they may read but may not place are counted in.
        Stated(sheet, "Caves in scope").ShouldBe(onScreen.GetProperty("caveCount").GetInt32());
        onScreen.GetProperty("caveCount").GetInt32().ShouldBe(4);

        var expected = onScreen.GetProperty("regions").EnumerateArray()
            .Select(r => (
                Name: r.GetProperty("region").GetString() ?? "(no region recorded)",
                Count: (double)r.GetProperty("caveCount").GetInt32()))
            .ToList();
        expected.ShouldContain(row => row.Name == region && row.Count == 3);

        // Row for row and in the same order. A file naming a region the screen did not, or
        // counting one cave more under it, is the screen's answer given anyway.
        RegionRows(sheet).ShouldBe(expected);
        Text(sheet).ShouldContain(onScreen.GetProperty("basis").GetString()!);
    }

    [Fact]
    public async Task A_breakdown_narrowed_to_an_area_says_that_its_total_is_narrowed_too()
    {
        var areaId = await CreateKarstAreaAsync();

        // Unnarrowed, the total counts every cave in scope the caller may read — including one
        // whose position is closed to them, which then stands under no region — and the answer
        // says exactly that.
        var whole = await ReadJsonAsync(viewer, "regions");
        whole.GetProperty("basis").GetString().ShouldNotBeNull()
            .ShouldContain("is counted in the registry's totals");
        whole.GetProperty("basisKind").GetString().ShouldBe("placeable");

        // Narrowed to an area, the same cave is out of the total as well, because a count inside a
        // named area would say it is there. A reader told otherwise would add the rows up, find
        // them reconciled against the total, and read that as proof nothing was withheld.
        var inArea = await ReadJsonAsync(viewer, $"regions?areaId={areaId}");
        var basis = inArea.GetProperty("basis").GetString().ShouldNotBeNull();
        basis.ShouldContain("absent from these figures altogether");
        basis.ShouldNotBe(whole.GetProperty("basis").GetString());
        inArea.GetProperty("basisKind").GetString().ShouldBe("area");

        // And the file says it in the same words the screen did.
        Text(await SheetAsync(viewer, $"regions?areaId={areaId}")).ShouldContain(basis);
    }

    [Fact]
    public async Task A_grouping_says_how_many_caves_it_left_out_and_which_measure_left_them_out()
    {
        // Twelve caves record a length; only nine of them also record a depth. That is the shape a
        // real register has — most caves have no survey — and it is the whole reason this answer
        // carries a population account: grouping on both measures describes nine caves, and every
        // figure it produces is internally consistent and about a different set than "the caves in
        // this region".
        var region = Unique("CLPOP");
        for (var i = 0; i < 12; i++)
        {
            await CreateCaveAsync(region, 100m + (i * 50m), depth: i < 9 ? 10m + (i * 3m) : null);
        }

        var onLengthAlone = await ReadJsonAsync(
            viewer, $"clustering?measures=surveyedLength&clusters=2&region={region}");
        var onBoth = await ReadJsonAsync(
            viewer, $"clustering?measures=surveyedLength,depth&clusters=2&region={region}");

        // The same scope, two column choices, two different populations — and the caller can see
        // both before reading either grouping, which is the point of letting them choose.
        onLengthAlone.GetProperty("population").GetProperty("considered").GetInt32().ShouldBe(12);
        onLengthAlone.GetProperty("population").GetProperty("eligible").GetInt32().ShouldBe(12);
        onLengthAlone.GetProperty("population").GetProperty("excluded").GetInt32().ShouldBe(0);

        var population = onBoth.GetProperty("population");
        population.GetProperty("considered").GetInt32().ShouldBe(12);
        population.GetProperty("eligible").GetInt32().ShouldBe(9);

        // Published rather than left to be subtracted: a figure a reader has to compute is one a
        // reader skips.
        population.GetProperty("excluded").GetInt32().ShouldBe(3);

        var measures = population.GetProperty("measures").EnumerateArray().ToList();
        measures.Count.ShouldBe(2);

        var length = measures.Single(m => m.GetProperty("measure").GetString() == "surveyedLength");
        length.GetProperty("recorded").GetInt32().ShouldBe(12);
        length.GetProperty("missing").GetInt32().ShouldBe(0);
        length.GetProperty("soleReason").GetInt32().ShouldBe(0);

        // The figure that answers "what did asking for this column cost me". Three caves are
        // outside this grouping and would have been inside it had depth not been named.
        var depth = measures.Single(m => m.GetProperty("measure").GetString() == "depth");
        depth.GetProperty("recorded").GetInt32().ShouldBe(9);
        depth.GetProperty("missing").GetInt32().ShouldBe(3);
        depth.GetProperty("soleReason").GetInt32().ShouldBe(3);

        // And the measures the distances were actually taken over are named in the answer, in the
        // order they were asked for, so the clusters cannot be read as being about anything else.
        onBoth.GetProperty("measures").EnumerateArray().Select(m => m.GetString())
            .ShouldBe(["surveyedLength", "depth"]);

        // What each column was divided by, which is how a reader can see that the standardisation
        // happened at all — without it the metre-scaled column would decide every group by itself.
        var scaling = onBoth.GetProperty("scaling").EnumerateArray().ToList();
        scaling.Count.ShouldBe(2);
        foreach (var column in scaling)
        {
            column.GetProperty("standardDeviation").GetDouble().ShouldBeGreaterThan(0d);
        }
    }

    [Fact]
    public async Task A_grouping_publishes_the_spread_that_can_contradict_it()
    {
        // A grouping always returns the number of groups it was asked for, on any data whatever.
        // These twelve caves lie on one even ramp with no groups in them, so the answer has to
        // carry the figure that says so — a within-group spread of the same order as the distance
        // between groups is the reading "there is no structure here", and it is the only thing in
        // the answer able to contradict the fact that three groups came back.
        var region = await SeedAsync("CLSEP", [.. Enumerable.Range(0, 12).Select(i => 100m + (i * 100m))]);

        var body = await ReadJsonAsync(
            viewer, $"clustering?measures=surveyedLength&clusters=3&region={region}");

        body.GetProperty("clusters").GetArrayLength().ShouldBe(3);

        var separation = body.GetProperty("separation");
        separation.GetProperty("meanWithinDistance").GetDouble().ShouldBeGreaterThan(0d);
        separation.GetProperty("meanBetweenDistance").GetDouble().ShouldBeGreaterThan(0d);
        separation.GetProperty("ratio").GetDouble().ShouldBeGreaterThan(0d);
    }

    [Fact]
    public async Task A_group_too_small_to_describe_a_population_publishes_its_count_and_nothing_else()
    {
        // Ten caves of much the same length and two lone giants. Asked for three groups, the two
        // giants each end up alone — and a mean over one cave is that cave's reading with an
        // arithmetic step in front of it. The count stands, because a thin group is itself a
        // finding and removing it would stop the counts adding up to the eligible total; the
        // measurements do not.
        var lengths = new List<decimal>();
        for (var i = 0; i < 10; i++)
        {
            lengths.Add(1000m + (i * 10m));
        }

        lengths.Add(50_000m);
        lengths.Add(100_000m);
        var region = await SeedAsync("CLTHIN", lengths);

        var body = await ReadJsonAsync(
            viewer, $"clustering?measures=surveyedLength&clusters=3&region={region}");

        var floor = body.GetProperty("minimumPublishableClusterSize").GetInt32();
        floor.ShouldBeGreaterThan(1);

        var clusters = body.GetProperty("clusters").EnumerateArray().ToList();
        clusters.Count.ShouldBe(3);
        clusters.Sum(c => c.GetProperty("count").GetInt32()).ShouldBe(12);

        // At least one group is under the floor here by construction; if the arrangement ever
        // stopped producing one, this test would stop testing anything, so it is asserted.
        clusters.Any(c => c.GetProperty("count").GetInt32() < floor).ShouldBeTrue();

        foreach (var cluster in clusters)
        {
            var count = cluster.GetProperty("count").GetInt32();
            var published = cluster.GetProperty("centre").ValueKind is not JsonValueKind.Null;
            published.ShouldBe(
                count >= floor,
                $"a group of {count} caves published its centre against a floor of {floor}.");

            // The scaled middle and the group's own width are withheld under the same rule, or
            // a reader could recover the first from either of them.
            (cluster.GetProperty("scaledCentre").ValueKind is not JsonValueKind.Null)
                .ShouldBe(count >= floor);
            (cluster.GetProperty("meanDistanceToCentre").ValueKind is not JsonValueKind.Null)
                .ShouldBe(count >= floor);
        }
    }

    [Fact]
    public async Task A_group_of_exactly_the_publishable_size_publishes_its_measurements()
    {
        // Three tight groups of four, four and three caves, far apart. The group of three sits on
        // the floor itself: it is large enough to describe, so its centre, scaled centre and
        // spread are published like the larger groups'.
        var lengths = new List<decimal>();
        for (var i = 0; i < 4; i++)
        {
            lengths.Add(1000m + (i * 10m));
            lengths.Add(5000m + (i * 10m));
        }

        for (var i = 0; i < 3; i++)
        {
            lengths.Add(20_000m + (i * 10m));
        }

        var region = await SeedAsync("CLFLOOR", lengths);

        var body = await ReadJsonAsync(
            viewer, $"clustering?measures=surveyedLength&clusters=3&region={region}");

        var floor = body.GetProperty("minimumPublishableClusterSize").GetInt32();
        floor.ShouldBe(3, "the seeded groups are sized against a floor of three");

        var clusters = body.GetProperty("clusters").EnumerateArray().ToList();
        clusters.Select(c => c.GetProperty("count").GetInt32()).Order().ShouldBe([3, 4, 4]);

        foreach (var cluster in clusters)
        {
            var count = cluster.GetProperty("count").GetInt32();
            cluster.GetProperty("centre").ValueKind.ShouldNotBe(
                JsonValueKind.Null, $"a group of {count} caves withheld its centre against a floor of {floor}.");
            cluster.GetProperty("scaledCentre").ValueKind.ShouldNotBe(JsonValueKind.Null);
            cluster.GetProperty("meanDistanceToCentre").ValueKind.ShouldNotBe(JsonValueKind.Null);
        }
    }

    [Fact]
    public async Task A_cave_the_caller_may_not_read_is_not_in_the_grouping_at_all()
    {
        // Twelve caves; the viewer is denied Read on three of them. The grouping the viewer gets
        // must have considered nine, not twelve with three quietly dropped afterwards: a population
        // account computed over rows the caller may not read would state the registry's size to
        // somebody who is not entitled to know it. Nine is also above the floor a grouping is
        // attempted over, so the viewer really does get groups and assignments to check — over
        // seven the answer would be empty and the assignment check below would pass on nothing.
        var region = Unique("CLACL");
        var denied = new List<Guid>();
        for (var i = 0; i < 12; i++)
        {
            var id = await CreateCaveAsync(region, 100m + (i * 25m), depth: 5m + i);
            if (i < 3)
            {
                denied.Add(id);
            }
        }

        foreach (var id in denied)
        {
            await DenyReadAsync(owner, id, viewerId);
        }

        var seen = await ReadJsonAsync(
            viewer, $"clustering?measures=surveyedLength,depth&clusters=2&region={region}");
        var whole = await ReadJsonAsync(
            owner, $"clustering?measures=surveyedLength,depth&clusters=2&region={region}");

        // Paired against the same fixture read by somebody entitled to it, so seven is a
        // withholding rather than an empty seed.
        whole.GetProperty("population").GetProperty("considered").GetInt32().ShouldBe(12);
        seen.GetProperty("population").GetProperty("considered").GetInt32().ShouldBe(9);
        seen.GetProperty("population").GetProperty("eligible").GetInt32().ShouldBe(9);

        // And no assignment names a cave the viewer may not read — asserted against a list that is
        // not empty, or the intersection below would be vacuous.
        var named = seen.GetProperty("assignments").EnumerateArray()
            .Select(a => a.GetProperty("caveId").GetGuid()).ToList();
        named.Count.ShouldBe(9);
        named.Intersect(denied).ShouldBeEmpty();

        // Both answers say in words what they were computed over, because two callers get
        // different groupings of one registry and both are right.
        seen.GetProperty("basis").GetString().ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task A_grouping_publishes_the_axes_its_caves_are_drawn_on_over_the_grouped_caves_only()
    {
        // Twelve caves whose depth does not follow their length, so the two axes are not the
        // measures themselves under another name. Three of them record no depth: they are not
        // grouped, so they must not be positioned either.
        var region = Unique("CLAXES");
        for (var i = 0; i < 12; i++)
        {
            await CreateCaveAsync(
                region, 100m + (i * 50m), depth: i < 9 ? 10m + ((i * 7) % 5 * 6m) + i : null);
        }

        var body = await ReadJsonAsync(
            viewer, $"clustering?measures=surveyedLength,depth&clusters=2&region={region}");

        var projection = body.GetProperty("projection");
        projection.GetProperty("measures").EnumerateArray().Select(m => m.GetString())
            .ShouldBe(["surveyedLength", "depth"]);
        projection.GetProperty("droppedMeasures").GetArrayLength().ShouldBe(0);

        var first = projection.GetProperty("first");
        var second = projection.GetProperty("second");
        first.GetProperty("loadings").GetArrayLength().ShouldBe(2);
        second.GetProperty("loadings").GetArrayLength().ShouldBe(2);

        // Over two measures the axes between them carry everything, and the first carries at
        // least as much as the second.
        var firstShare = first.GetProperty("explainedShare").GetDouble();
        var secondShare = second.GetProperty("explainedShare").GetDouble();
        (firstShare + secondShare).ShouldBe(1d, 1e-6);
        firstShare.ShouldBeGreaterThanOrEqualTo(secondShare);

        // The same nine caves the grouping placed — no more, no fewer — so the picture and the
        // colours are about one population.
        var positioned = projection.GetProperty("positions").EnumerateArray()
            .Select(p => p.GetProperty("caveId").GetGuid()).OrderBy(g => g).ToList();
        var grouped = body.GetProperty("assignments").EnumerateArray()
            .Select(a => a.GetProperty("caveId").GetGuid()).OrderBy(g => g).ToList();
        grouped.Count.ShouldBe(9);
        positioned.ShouldBe(grouped);
    }

    [Fact]
    public async Task No_axes_are_published_where_the_grouping_itself_did_not_run()
    {
        // Four caves is under the floor a grouping is attempted over, so there is nothing to
        // project; the same twelve caves asked over one measure group fine but have no second
        // axis to draw.
        var few = await SeedAsync("CLAXFEW", [100m, 200m, 300m, 400m]);
        var tooFew = await ReadJsonAsync(
            viewer, $"clustering?measures=surveyedLength,depth&clusters=2&region={few}");
        tooFew.GetProperty("clusters").GetArrayLength().ShouldBe(0);
        tooFew.GetProperty("projection").ValueKind.ShouldBe(JsonValueKind.Null);

        var many = await SeedAsync("CLAXONE", [.. Enumerable.Range(0, 12).Select(i => 100m + (i * 50m))]);
        var oneMeasure = await ReadJsonAsync(
            viewer, $"clustering?measures=surveyedLength&clusters=2&region={many}");
        oneMeasure.GetProperty("clusters").GetArrayLength().ShouldBe(2);
        oneMeasure.GetProperty("projection").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task The_axes_position_no_cave_the_caller_may_not_read()
    {
        // Same shape as the grouping's own visibility test, asked of the projection: the three
        // denied caves would be positioned for the owner and must be absent for the viewer, and
        // the owner's answer is read as the positive case so an empty seed cannot pass.
        var region = Unique("CLAXVIS");
        var denied = new List<Guid>();
        for (var i = 0; i < 12; i++)
        {
            var id = await CreateCaveAsync(region, 100m + (i * 25m), depth: 5m + ((i * 5) % 7 * 4m) + i);
            if (i < 3)
            {
                denied.Add(id);
            }
        }

        foreach (var id in denied)
        {
            await DenyReadAsync(owner, id, viewerId);
        }

        var query = $"clustering?measures=surveyedLength,depth&clusters=2&region={region}";
        var whole = await ReadJsonAsync(owner, query);
        var seen = await ReadJsonAsync(viewer, query);

        var wholeIds = whole.GetProperty("projection").GetProperty("positions").EnumerateArray()
            .Select(p => p.GetProperty("caveId").GetGuid()).ToList();
        wholeIds.Count.ShouldBe(12);
        wholeIds.Intersect(denied).Count().ShouldBe(3);

        var seenIds = seen.GetProperty("projection").GetProperty("positions").EnumerateArray()
            .Select(p => p.GetProperty("caveId").GetGuid()).ToList();
        seenIds.Count.ShouldBe(9);
        seenIds.Intersect(denied).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_population_too_small_to_group_is_answered_with_the_account_of_why()
    {
        // Four caves, which is under the floor a grouping is attempted over. The answer is not an
        // error and not an empty object: it is the population account with no groups in it, so a
        // reader can see how far short the registry fell rather than being told the request was
        // bad.
        var region = await SeedAsync("CLFEW", [100m, 200m, 300m, 400m]);

        var body = await ReadJsonAsync(
            viewer, $"clustering?measures=surveyedLength&clusters=3&region={region}");

        body.GetProperty("clusters").GetArrayLength().ShouldBe(0);
        body.GetProperty("assignments").GetArrayLength().ShouldBe(0);
        body.GetProperty("separation").ValueKind.ShouldBe(JsonValueKind.Null);
        body.GetProperty("population").GetProperty("considered").GetInt32().ShouldBe(4);
        body.GetProperty("population").GetProperty("eligible").GetInt32().ShouldBe(4);
        body.GetProperty("minimumEligibleCount").GetInt32().ShouldBeGreaterThan(4);
    }

    [Fact]
    public async Task A_grouping_is_not_answered_to_a_caller_who_is_not_signed_in()
    {
        var region = await SeedAsync("CLANON", [100m, 200m, 300m]);

        var response = await anonymous.GetAsync(
            $"/api/v1/stats/registry/clustering?measures=surveyedLength&region={region}");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("measures=altitude", "Measures")]
    [InlineData("measures=2", "Measures")]
    [InlineData("measures=surveyedLength,surveyedLength", "Measures")]
    [InlineData("measures=", "Measures")]
    [InlineData("measures=surveyedLength&clusters=1", "Clusters")]
    [InlineData("measures=surveyedLength&clusters=7", "Clusters")]
    [InlineData("measures=surveyedLength&clusters=99", "Clusters")]
    public async Task A_grouping_asked_for_in_terms_the_registry_does_not_offer_is_refused(string query, string field)
    {
        // Altitude is not a measure here at all — a height above sea level is a coordinate — and a
        // measure named by its underlying number is not a name. A measure named twice would be
        // counted twice in every distance, which is a weighting nobody asked for and which the
        // answer could not show. One group is the population and ninety-nine of them is a list of
        // caves.
        var response = await viewer.GetAsync($"/api/v1/stats/registry/clustering?{query}");

        // The refusal names the one field it is about, so a request refused for some other reason
        // cannot stand in for the rule each row pins.
        (await response.RefusedFieldsAsync()).ShouldBe([field]);
    }

    /// <summary>The edges of the accepted group counts are answered, beside the refusals above.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(6)]
    public async Task A_grouping_at_either_end_of_the_offered_counts_is_answered(int clusters)
    {
        var response = await viewer.GetAsync(
            $"/api/v1/stats/registry/clustering?measures=surveyedLength&clusters={clusters}");

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_grouping_scoped_to_an_area_the_caller_may_not_read_is_answered_as_absent()
    {
        var areaId = await CreateKarstAreaAsync();
        await DenyReadAsync(owner, areaId, viewerId);

        var response = await viewer.GetAsync(
            $"/api/v1/stats/registry/clustering?measures=surveyedLength&areaId={areaId}");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).ShouldContain("feature.not_found");
    }

    [Fact]
    public async Task A_karstnet_figure_is_counted_only_where_it_was_run_with_the_values_first_offered()
    {
        // Seven caves with a survey: the ordinary run on six, and on the seventh one of other values,
        // one still waiting and one that failed. An eighth cave has no survey at all.
        var region = Unique("KN");
        var usual = KarstAnalysisRules.Complete(KarstAnalysisKinds.FractalDimension, null);
        for (var i = 0; i < 6; i++)
        {
            await SurveyedAsync(region, 0.1 * (i + 1), (usual, KarstAnalysisStatus.Ready, 1.1 + (0.1 * i)));
        }

        await SurveyedAsync(
            region,
            0.9,
            (usual with { Seed = 4711 }, KarstAnalysisStatus.Ready, 2.9),
            (usual, KarstAnalysisStatus.Failed, null));
        await CreateCaveAsync(region, 100);

        var dimension = await ReadJsonAsync(viewer, $"distribution?measure=fractalDimension&bins=2&region={region}");
        dimension.GetProperty("caveCount").GetInt32().ShouldBe(8);
        dimension.GetProperty("measuredCount").GetInt32().ShouldBe(6);
        dimension.GetProperty("maximum").GetDouble().ShouldBe(1.6, 1e-9);

        // The network's own figure needs no run, so the seventh cave has it.
        var evenness = await ReadJsonAsync(viewer, $"distribution?measure=orientationEntropy3D&bins=2&region={region}");
        evenness.GetProperty("measuredCount").GetInt32().ShouldBe(7);

        // Nobody ran this one.
        var exponent = await ReadJsonAsync(viewer, $"distribution?measure=conductanceExponent&region={region}");
        exponent.GetProperty("caveCount").GetInt32().ShouldBe(8);
        exponent.GetProperty("measuredCount").GetInt32().ShouldBe(0);

        // Two of them, and one of them beside a figure somebody typed in, read together.
        var together = await ReadJsonAsync(
            viewer, $"correlation?x=orientationEntropy3D&y=fractalDimension&logarithmic=false&region={region}");
        together.GetProperty("count").GetInt32().ShouldBe(6);
        together.GetProperty("slope").GetDouble().ShouldBe(1, 1e-6);
        (await ReadJsonAsync(viewer, $"correlation?x=surveyedLength&y=fractalDimension&region={region}"))
            .GetProperty("count").GetInt32().ShouldBe(6);

        // The two statements of a shape of their own read it from the same place.
        var byType = await ReadJsonAsync(viewer, $"categories?measure=fractalDimension&category=caveType&region={region}");
        byType.GetProperty("groups").EnumerateArray().Sum(g => g.GetProperty("measuredCount").GetInt32()).ShouldBe(6);
        _ = await ReadJsonAsync(viewer, $"clustering?measures=orientationEntropy3D,fractalDimension&region={region}");
    }

    [Fact]
    public async Task The_caves_behind_a_line_are_the_ones_it_was_fitted_through()
    {
        // Six caves, of which one records no depth and one records a depth of nothing: neither has
        // a place on logarithmic axes, so neither is in the fit and neither may be in the list.
        var region = Unique("PP");
        var fitted = new List<Guid>();
        foreach (var (length, depth) in new[] { (10m, 100m), (20m, 400m), (40m, 1600m), (80m, 6400m) })
        {
            fitted.Add(await CreateCaveAsync(region, length, depth: depth));
        }

        await CreateCaveAsync(region, 160m);
        var flat = await CreateCaveAsync(region, 320m, depth: 0m);

        var query = $"x=surveyedLength&y=depth&region={region}";
        var fit = await ReadJsonAsync(viewer, $"correlation?{query}");
        var pairs = await ReadJsonAsync(viewer, $"correlation/pairs?{query}");

        pairs.GetProperty("count").GetInt32().ShouldBe(fit.GetProperty("count").GetInt32());
        pairs.GetProperty("truncated").GetBoolean().ShouldBeFalse();
        pairs.GetProperty("xMinimum").GetDouble().ShouldBe(10, 1e-9);
        pairs.GetProperty("xMaximum").GetDouble().ShouldBe(80, 1e-9);
        pairs.GetProperty("basisKind").GetString().ShouldBe("readable");
        CaveIds(pairs).ShouldBe(fitted, ignoreOrder: true);

        // Each with the readings it recorded, so every point is on the line of slope two.
        foreach (var pair in pairs.GetProperty("pairs").EnumerateArray())
        {
            pair.GetProperty("name").GetString().ShouldNotBeNullOrWhiteSpace();
            pair.GetProperty("y").GetDouble().ShouldBe(Math.Pow(pair.GetProperty("x").GetDouble(), 2), 1e-6);
        }

        // On plain axes the flat cave has a place again, in the fit and in the list alike.
        var plain = await ReadJsonAsync(viewer, $"correlation/pairs?{query}&logarithmic=false");
        plain.GetProperty("count").GetInt32().ShouldBe(5);
        CaveIds(plain).ShouldContain(flat);
        (await ReadJsonAsync(viewer, $"correlation?{query}&logarithmic=false"))
            .GetProperty("count").GetInt32().ShouldBe(5);
    }

    [Fact]
    public async Task A_cave_the_caller_may_not_read_is_neither_behind_the_line_nor_in_its_count()
    {
        var region = Unique("PH");
        foreach (var length in new[] { 10m, 20m, 40m })
        {
            await CreateCaveAsync(region, length, depth: length);
        }

        var hidden = await CreateCaveAsync(region, 80m, depth: 5m, visibility: "private");
        var query = $"correlation/pairs?x=surveyedLength&y=depth&region={region}";

        var seenByOwner = await ReadJsonAsync(owner, query);
        seenByOwner.GetProperty("count").GetInt32().ShouldBe(4);
        CaveIds(seenByOwner).ShouldContain(hidden);

        // Out of the list, out of the count, and out of the range the line is drawn over: an end at
        // eighty metres would give the length of a cave the caller does not know exists.
        var seenByViewer = await ReadJsonAsync(viewer, query);
        seenByViewer.GetProperty("count").GetInt32().ShouldBe(3);
        CaveIds(seenByViewer).ShouldNotContain(hidden);
        seenByViewer.GetProperty("xMaximum").GetDouble().ShouldBe(40, 1e-9);
    }

    [Fact]
    public async Task Narrowed_to_an_area_the_list_leaves_out_a_cave_whose_position_is_closed()
    {
        // Being listed inside an area says the cave is there, which is the thing withheld.
        var region = Unique("PA");
        var areaId = await CreateKarstAreaAsync();
        var open = await CreateCaveAsync(region, 10m, depth: 10m, parentId: areaId);
        var guarded = await CreateCaveAsync(
            region, 20m, depth: 20m, locationProtected: true, parentId: areaId);

        var everywhere = $"correlation/pairs?x=surveyedLength&y=depth&region={region}";
        CaveIds(await ReadJsonAsync(viewer, everywhere)).ShouldBe([open, guarded], ignoreOrder: true);

        var inside = await ReadJsonAsync(viewer, $"{everywhere}&areaId={areaId}");
        CaveIds(inside).ShouldBe([open]);
        inside.GetProperty("count").GetInt32().ShouldBe(1);
        inside.GetProperty("basisKind").GetString().ShouldBe("area");
        CaveIds(await ReadJsonAsync(owner, $"{everywhere}&areaId={areaId}"))
            .ShouldBe([open, guarded], ignoreOrder: true);

        // The counts beside the controls hold to the same line, or subtracting one from the other
        // gives it back.
        var counts = await ReadJsonAsync(viewer, $"facets?region={region}&areaId={areaId}");
        FacetCount(counts, "caveTypes", caveTypeId).ShouldBe(1);
        FacetCount(
            await ReadJsonAsync(owner, $"facets?region={region}&areaId={areaId}"), "caveTypes", caveTypeId)
            .ShouldBe(2);
    }

    [Fact]
    public async Task A_list_too_long_to_send_says_so_and_still_counts_every_cave()
    {
        var region = Unique("PT");
        foreach (var length in new[] { 10m, 20m, 30m, 40m, 50m })
        {
            await CreateCaveAsync(region, length, depth: length);
        }

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        async Task<RegistryCorrelationPairs> Pairs(int limit) => await RegistryStatisticsQuery.CorrelationPairsAsync(
            db,
            new AccessContext(viewerId, isFullAdmin: true, [], []),
            new RegistryStatisticsScope(Region: region),
            RegistryMeasure.SurveyedLength,
            RegistryMeasure.Depth,
            logarithmic: true,
            TestContext.Current.CancellationToken,
            limit);

        var cut = await Pairs(2);
        cut.Truncated.ShouldBeTrue();
        cut.Count.ShouldBe(5);
        cut.Pairs.Count.ShouldBe(2);

        // The range is over all five, and not over whichever two came back.
        cut.XMinimum.ShouldBe(10);
        cut.XMaximum.ShouldBe(50);

        // The same two every time, or a reader reloading the page sees other caves.
        (await Pairs(2)).Pairs.Select(p => p.CaveId).ShouldBe(cut.Pairs.Select(p => p.CaveId));
        (await Pairs(5)).Truncated.ShouldBeFalse();
    }

    [Fact]
    public async Task A_fit_over_a_cut_sample_says_so_and_keeps_caves_from_the_whole_range()
    {
        var region = await SeedAsync("CS", [.. Enumerable.Range(1, 40).Select(i => i * 10m)]);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        async Task<RegistryDistribution> Fits(int limit) => await RegistryStatisticsQuery.DistributionAsync(
            db,
            new AccessContext(viewerId, isFullAdmin: true, [], []),
            new RegistryStatisticsScope(Region: region),
            RegistryMeasure.SurveyedLength,
            binCount: 4,
            minimumBinCaveCount: 1,
            fractions: [0.5],
            TestContext.Current.CancellationToken,
            limit);

        var whole = await Fits(40);
        whole.FitSampleCut.ShouldBeFalse();
        whole.FitSampleCount.ShouldBe(40);

        var cut = await Fits(20);
        cut.FitSampleCut.ShouldBeTrue();
        cut.FitSampleCount.ShouldBe(20);

        // Only the fits are over a sample. Everything else is still every cave.
        cut.MeasuredCount.ShouldBe(40);
        cut.Maximum.ShouldBe(400);
        cut.Bins.Sum(b => b.Count).ShouldBe(40);

        // And the answer over HTTP states both, uncut.
        var body = await ReadJsonAsync(viewer, $"distribution?measure=surveyedLength&region={region}");
        body.GetProperty("fitSampleCut").GetBoolean().ShouldBeFalse();
        body.GetProperty("fitSampleCount").GetInt32().ShouldBe(40);
    }

    [Fact]
    public async Task A_count_beside_a_control_is_what_choosing_that_entry_would_leave()
    {
        var region = Unique("FC");
        var elsewhere = Unique("FD");
        await CreateCaveAsync(region, 10m);
        await CreateCaveAsync(region, 20m);
        await CreateCaveAsync(region, 30m, type: otherCaveTypeId);
        await CreateCaveAsync(elsewhere, 40m);

        // With a type already chosen, the other type still shows what it would give: the control's
        // own choice is taken out before its entries are counted.
        var counts = await ReadJsonAsync(viewer, $"facets?region={region}&caveTypeId={caveTypeId}");
        FacetCount(counts, "caveTypes", caveTypeId).ShouldBe(2);
        FacetCount(counts, "caveTypes", otherCaveTypeId).ShouldBe(1);
        counts.GetProperty("basisKind").GetString().ShouldBe("facets");
        counts.GetProperty("basis").GetString().ShouldNotBeNull().ShouldContain("by region");

        // The other controls' choices are not taken out, in either direction.
        RegionCount(counts, region).ShouldBe(2);
        RegionCount(counts, elsewhere).ShouldBe(1);
        RegionCount(
            await ReadJsonAsync(viewer, $"facets?caveTypeId={otherCaveTypeId}"), elsewhere).ShouldBeNull();

        // And the promise itself: the screen answers over as many caves as the count said.
        (await ReadJsonAsync(
                viewer, $"distribution?measure=surveyedLength&region={region}&caveTypeId={otherCaveTypeId}"))
            .GetProperty("caveCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task The_counts_beside_the_controls_leave_out_what_the_caller_may_not_see()
    {
        var region = Unique("FH");
        await CreateCaveAsync(region, 10m);
        await CreateCaveAsync(region, 20m, locationProtected: true);
        await CreateCaveAsync(region, 30m, visibility: "private");

        var seenByOwner = await ReadJsonAsync(owner, $"facets?region={region}");
        FacetCount(seenByOwner, "caveTypes", caveTypeId).ShouldBe(3);
        RegionCount(seenByOwner, region).ShouldBe(3);

        // The cave whose position is closed is in the count by type, as it is in every total, and
        // not in the count by region, as it is in no row of the breakdown. The private one is in
        // neither.
        var seenByViewer = await ReadJsonAsync(viewer, $"facets?region={region}");
        FacetCount(seenByViewer, "caveTypes", caveTypeId).ShouldBe(2);
        RegionCount(seenByViewer, region).ShouldBe(1);

        // A region all of whose caves are closed has no row at all: its name would be a place.
        var closed = Unique("FZ");
        await CreateCaveAsync(closed, 10m, locationProtected: true);
        RegionCount(await ReadJsonAsync(viewer, "facets"), closed).ShouldBeNull();
        RegionCount(await ReadJsonAsync(owner, "facets"), closed).ShouldBe(1);
    }

    [Fact]
    public async Task The_new_answers_refuse_a_stranger_and_an_area_that_may_not_be_read()
    {
        var areaId = await CreateKarstAreaAsync();
        var cave = await CreateCaveAsync(Unique("NR"), 10m);
        var scoped = new[] { "facets?", "correlation/pairs?x=surveyedLength&y=depth&" };

        foreach (var route in scoped.Append($"caves?caves={cave}&"))
        {
            (await anonymous.GetAsync($"/api/v1/stats/registry/{route}"))
                .StatusCode.ShouldBe(HttpStatusCode.Unauthorized, route);
        }

        foreach (var route in scoped)
        {
            (await viewer.GetAsync($"/api/v1/stats/registry/{route}areaId={areaId}"))
                .StatusCode.ShouldBe(HttpStatusCode.OK, route);
        }

        await DenyReadAsync(owner, areaId, viewerId);
        foreach (var route in scoped)
        {
            await StudyAreaRefusal.ShouldBeTheSharedRefusalAsync(
                await viewer.GetAsync($"/api/v1/stats/registry/{route}areaId={areaId}"), route);
        }
    }

    [Fact]
    public async Task Compared_caves_come_back_in_the_order_they_were_named()
    {
        var region = Unique("CM");
        var first = await CreateCaveAsync(region, 10m, depth: 1m);
        var second = await CreateCaveAsync(region, 20m);
        var hidden = await CreateCaveAsync(region, 30m, visibility: "private");
        var nowhere = Guid.NewGuid();

        var body = await ReadJsonAsync(viewer, $"caves?caves={second},{hidden},{nowhere},{first}");

        // The private cave and the one that never was are absent alike, and nothing counts them.
        CaveIds(body, "caves").ShouldBe([second, first]);
        body.GetProperty("maximumCaveCount").GetInt32().ShouldBe(RegistryStatisticsLimits.MaximumComparedCaveCount);
        CaveIds(await ReadJsonAsync(owner, $"caves?caves={second},{hidden},{nowhere},{first}"), "caves")
            .ShouldBe([second, hidden, first]);

        // One reading per measure, in the order the answer names them.
        var measures = body.GetProperty("measures").EnumerateArray().Select(m => m.GetString()).ToList();
        measures.Count.ShouldBe(Enum.GetValues<RegistryMeasure>().Length);
        var cave = body.GetProperty("caves")[1];
        var values = cave.GetProperty("values").EnumerateArray().ToList();
        values.Count.ShouldBe(measures.Count);
        values[measures.IndexOf("surveyedLength")].GetDouble().ShouldBe(10, 1e-9);
        values[measures.IndexOf("depth")].GetDouble().ShouldBe(1, 1e-9);

        // No survey: no reading and no rose, rather than a zero and an empty one.
        values[measures.IndexOf("measuredLength")].ValueKind.ShouldBe(JsonValueKind.Null);
        cave.GetProperty("rose").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_comparison_names_between_one_and_twelve_different_caves()
    {
        var cave = Guid.NewGuid();
        var thirteen = string.Join(',', Enumerable.Range(0, 13).Select(_ => Guid.NewGuid()));
        foreach (var caves in new[] { "", "?", $"{cave},{cave}", $"{cave},third", thirteen })
        {
            var response = await viewer.GetAsync(
                $"/api/v1/stats/registry/caves?caves={Uri.EscapeDataString(caves)}");
            var payload = await response.Content.ReadAsStringAsync();
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, payload);
            payload.ShouldContain("Caves");
        }

        // Twelve is a comparison, even of twelve caves that are not there.
        var twelve = string.Join(',', Enumerable.Range(0, 12).Select(_ => Guid.NewGuid()));
        CaveIds(await ReadJsonAsync(viewer, $"caves?caves={twelve}"), "caves").ShouldBeEmpty();
    }

    /// <summary>The caves of a list, in the order it gives them.</summary>
    private static List<Guid> CaveIds(JsonElement body, string list = "pairs") =>
        [.. body.GetProperty(list).EnumerateArray().Select(p => p.GetProperty("caveId").GetGuid())];

    private static int? FacetCount(JsonElement body, string list, long id) =>
        body.GetProperty(list).EnumerateArray()
            .Where(f => f.GetProperty("id").GetInt64() == id)
            .Select(f => (int?)f.GetProperty("caveCount").GetInt32())
            .SingleOrDefault();

    private static int? RegionCount(JsonElement body, string region) =>
        body.GetProperty("regions").EnumerateArray()
            .Where(f => f.GetProperty("region").GetString() == region)
            .Select(f => (int?)f.GetProperty("caveCount").GetInt32())
            .SingleOrDefault();

    /// <summary>A cave with a survey, the network read from it, and what the worker made of it.</summary>
    private async Task SurveyedAsync(
        string region,
        double evenness,
        params (KarstAnalysisParameters Parameters, KarstAnalysisStatus Status, double? Value)[] runs)
    {
        var cave = await CreateCaveAsync(region, 100);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var file = ConformanceSeeds.File(db, viewerId, FileKind.Survey, "lox");
        var model = new SurveyModel
        {
            CaveFeatureId = cave, Name = "Invented survey", FileId = file.Id, Format = SurveyModelFormat.Lox,
        };
        db.SurveyModels.Add(model);
        db.SurveyTopologies.Add(new SurveyTopology
        {
            SurveyModelId = model.Id,
            NodeCount = 10,
            EdgeCount = 9,
            ComponentCount = 1,
            OrientationEntropy3D = evenness,
            ComputedAt = DateTime.UtcNow,
        });
        foreach (var (parameters, status, value) in runs)
        {
            db.KarstAnalyses.Add(new KarstAnalysis
            {
                SurveyModelId = model.Id,
                Kind = KarstAnalysisKinds.FractalDimension,
                Parameters = parameters.Serialize(),
                Status = status,
                Result = value is { } figure
                    ? JsonSerializer.Serialize(
                        new KarstAnalysisResult(figure, null, null, null, 10, 10, 9, 1), JsonSerializerOptions.Web)
                    : null,
            });
        }

        await db.SaveChangesAsync();
    }

    private static string Exported(string query)
    {
        var split = query.IndexOf('?', StringComparison.Ordinal);
        return string.Concat(query[..split], "/export", query[split..]);
    }

    private string Unique(string prefix) => $"{prefix}-{suffix}";

    /// <summary>A region of this class's own, holding one cave per length given.</summary>
    private async Task<string> SeedAsync(string prefix, IReadOnlyList<decimal> lengths)
    {
        var region = Unique(prefix);
        foreach (var length in lengths)
        {
            await CreateCaveAsync(region, length);
        }

        return region;
    }

    private async Task<Guid> CreateCaveAsync(
        string region,
        decimal surveyedLength,
        decimal? depth = null,
        string visibility = "authenticated",
        bool locationProtected = false,
        long? type = null,
        Guid? parentId = null)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Reg {Guid.NewGuid():N}"[..30],
            caveTypeId = type ?? caveTypeId,
            region,
            surveyedLength,
            depth,
            visibility,
            locationProtected,
            parentId,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>Puts a cave under an area and gives it a region as an older row may hold it.</summary>
    private async Task StoreRegionAsync(Guid caveId, string? region, Guid areaId)
    {
        var placed = await owner.PutAsJsonAsync($"/api/v1/features/{caveId}/parents", new
        {
            parents = new[] { new { parentId = areaId, isPrimary = true } },
        });
        placed.IsSuccessStatusCode.ShouldBeTrue(await placed.Content.ReadAsStringAsync());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        (await db.Caves.Where(c => c.Id == caveId)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.Region, region))).ShouldBe(1);
    }

    private async Task<Guid> CreateKarstAreaAsync()
    {
        var response = await owner.PostAsJsonAsync("/api/v1/features", new
        {
            kind = "generic",
            name = $"Reg area {Guid.NewGuid():N}"[..30],
            featureTypeId = karstAreaTypeId,
            visibility = "authenticated",
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>An object-scoped deny of Read for one user, which overrides every cascade above it.</summary>
    private static async Task DenyReadAsync(HttpClient client, Guid featureId, Guid subjectId)
    {
        var response = await client.PutAsJsonAsync($"/api/v1/objects/feature/{featureId}/access", new
        {
            entries = new[]
            {
                new
                {
                    subjectKind = "user",
                    subjectId,
                    effect = "deny",
                    actions = "Read",
                    scopeKind = "object",
                },
            },
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpClient client, string route)
    {
        var response = await client.GetAsync($"/api/v1/stats/registry/{route}");
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        return JsonDocument.Parse(payload).RootElement.Clone();
    }

    private static async Task<IReadOnlyList<IReadOnlyList<string>>> SheetAsync(
        HttpClient client, string query)
    {
        var response = await client.GetAsync($"/api/v1/stats/registry/{Exported(query)}");
        var payload = await response.Content.ReadAsByteArrayAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return Rows(payload);
    }

    /// <summary>The sheet as text, a number written the way the invariant culture writes it.</summary>
    private static IReadOnlyList<IReadOnlyList<string>> Rows(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var workbook = new XSSFWorkbook(stream);
        var sheet = workbook.GetSheetAt(0);
        var rows = new List<IReadOnlyList<string>>();
        for (var r = 0; r <= sheet.LastRowNum; r++)
        {
            var row = sheet.GetRow(r);
            if (row is null)
            {
                rows.Add([]);
                continue;
            }

            var cells = new List<string>();
            for (var c = 0; c < row.LastCellNum; c++)
            {
                var cell = row.GetCell(c);
                cells.Add(cell?.CellType switch
                {
                    CellType.Numeric => cell.NumericCellValue.ToString(
                        "R", CultureInfo.InvariantCulture),
                    CellType.String => cell.StringCellValue,
                    _ => string.Empty,
                });
            }

            rows.Add(cells);
        }

        return rows;
    }

    /// <summary>The whole sheet as one block of text, for the sentences rather than the figures.</summary>
    private static string Text(IReadOnlyList<IReadOnlyList<string>> sheet) =>
        string.Join('\n', sheet.SelectMany(r => r));

    /// <summary>
    /// The cell beside a label, as it was written — empty or absent where the answer stated no
    /// figure, which is a different thing from a figure of nought and has to stay different.
    /// </summary>
    private static string? Cell(IReadOnlyList<IReadOnlyList<string>> sheet, string label)
    {
        var row = sheet.Single(r => r.Count > 0 && r[0] == label);
        return row.Count > 1 ? row[1] : null;
    }

    /// <summary>The figure beside a label, which the caller has asserted is there.</summary>
    private static double Stated(IReadOnlyList<IReadOnlyList<string>> sheet, string label)
    {
        var written = Cell(sheet, label).ShouldNotBeNull($"the file stated no {label}.");
        written.ShouldNotBeEmpty($"the file stated no {label}.");
        return double.Parse(written, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The breakdown's rows: everything under the pair of column titles that still reads as a name
    /// beside a number, in the order the file wrote them.
    /// </summary>
    private static IReadOnlyList<(string Name, double Count)> RegionRows(
        IReadOnlyList<IReadOnlyList<string>> sheet)
    {
        var rows = new List<(string, double)>();
        var started = false;
        foreach (var row in sheet)
        {
            if (!started)
            {
                started = row.Count > 1 && row[0] == "Region" && row[1] == "Caves";
                continue;
            }

            if (row.Count < 2
                || !double.TryParse(
                    row[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var count))
            {
                break;
            }

            rows.Add((row[0], count));
        }

        return rows;
    }

    private static double Figure(IReadOnlyList<IReadOnlyList<string>> sheet, string label) =>
        double.Parse(
            sheet.Single(r => r.Count > 1 && r[0] == label)[1], CultureInfo.InvariantCulture);

    /// <summary>The histogram rows: three numbers where the first column is itself a number.</summary>
    private static IReadOnlyList<(double Lower, double Upper, int Count)> BinRows(
        IReadOnlyList<IReadOnlyList<string>> sheet) =>
        [.. sheet
            .Where(r => r.Count >= 3
                && double.TryParse(r[0], NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                && double.TryParse(r[1], NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                && double.TryParse(r[2], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            .Select(r => (
                double.Parse(r[0], CultureInfo.InvariantCulture),
                double.Parse(r[1], CultureInfo.InvariantCulture),
                (int)double.Parse(r[2], CultureInfo.InvariantCulture)))];
}
