// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The register's distribution counts the whole narrowed result of a list request, not the page
/// on screen, and counts it under the list's own visibility rule: a cave the caller cannot read
/// moves no count. Every assertion is over caves this class made in a region of its own.
/// </summary>
public sealed class CaveListDistributionTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string tag = Guid.NewGuid().ToString("N")[..8];
    private HttpClient author = null!;
    private HttpClient reader = null!;
    private long caveTypeId;
    private long otherCaveTypeId;

    public CaveListDistributionTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString);

    private string Region => $"Distrib {tag}";

    public async ValueTask InitializeAsync()
    {
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"cld-author-{tag}@t.local");
        author = await AuthHelper.BearerClientAsync(factory, $"cld-author-{tag}@t.local");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"cld-reader-{tag}@t.local");
        reader = await AuthHelper.BearerClientAsync(factory, $"cld-reader-{tag}@t.local");

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var types = await db.CaveTypes.OrderBy(t => t.Id).Select(t => t.Id).Take(2).ToListAsync();
        caveTypeId = types[0];
        otherCaveTypeId = types[1];
    }

    [Fact]
    public async Task Counts_every_cave_of_the_narrowed_result_the_caller_may_read_not_one_page()
    {
        // Readable by any signed-in account: 5 m, 12 m, 12 m, 40 m, 2,500 m, and one unmeasured.
        foreach (var length in new decimal?[] { 5m, 12m, 12m, 40m, 2500m, null })
        {
            await CreateCaveAsync("authenticated", length, caveTypeId);
        }

        await CreateCaveAsync("authenticated", 150m, otherCaveTypeId);

        // Private caves of somebody else: the reader may not read them, so they move no count.
        await CreateCaveAsync("private", 12m, caveTypeId);
        await CreateCaveAsync("private", 90_000m, otherCaveTypeId);

        var region = Uri.EscapeDataString(Region);

        // The page the list hands out holds two caves; the distribution counts all seven.
        var page = await reader.GetFromJsonAsync<JsonElement>($"/api/v1/caves?region={region}&pageSize=2");
        page.GetProperty("items").GetArrayLength().ShouldBe(2);
        page.GetProperty("totalItems").GetInt32().ShouldBe(7);

        var answer = await reader.GetFromJsonAsync<JsonElement>($"/api/v1/caves/distribution?region={region}");
        answer.GetProperty("total").GetInt32().ShouldBe(7);
        answer.GetProperty("measured").GetInt32().ShouldBe(6);

        var lengths = answer.GetProperty("lengths").EnumerateArray()
            .Select(i => (Lower: i.GetProperty("lowerBound").GetDouble(),
                Upper: i.GetProperty("upperBound").GetDouble(),
                Count: i.GetProperty("count").GetInt32()))
            .ToList();

        // Every interval of the 1–3–10 series from the shortest cave's to the longest's, the
        // empty ones included, and nothing past 2,500 m: the 90 km cave is not this reader's.
        lengths.ShouldBe(new List<(double Lower, double Upper, int Count)>
        {
            (3, 10, 1),
            (10, 30, 2),
            (30, 100, 1),
            (100, 300, 1),
            (300, 1000, 0),
            (1000, 3000, 1),
        });

        var byType = answer.GetProperty("byType").EnumerateArray()
            .ToDictionary(i => i.GetProperty("caveTypeId").GetInt64(), i => i.GetProperty("count").GetInt32());
        byType[caveTypeId].ShouldBe(6);
        byType[otherCaveTypeId].ShouldBe(1);

        // The author owns the private caves, so the same question counts them.
        var authorAnswer = await author.GetFromJsonAsync<JsonElement>($"/api/v1/caves/distribution?region={region}");
        authorAnswer.GetProperty("total").GetInt32().ShouldBe(9);
    }

    [Fact]
    public async Task Narrows_exactly_as_the_list_does_and_refuses_what_the_list_refuses()
    {
        await CreateCaveAsync("authenticated", 20m, caveTypeId);
        await CreateCaveAsync("authenticated", 20m, otherCaveTypeId);
        var region = Uri.EscapeDataString(Region);

        var narrowed = await reader.GetFromJsonAsync<JsonElement>(
            $"/api/v1/caves/distribution?region={region}&caveTypeId={otherCaveTypeId}");
        var listed = await reader.GetFromJsonAsync<JsonElement>(
            $"/api/v1/caves?region={region}&caveTypeId={otherCaveTypeId}");
        narrowed.GetProperty("total").GetInt32().ShouldBe(listed.GetProperty("totalItems").GetInt32());
        narrowed.GetProperty("byType").EnumerateArray()
            .Select(i => i.GetProperty("caveTypeId").GetInt64()).ShouldBe([otherCaveTypeId]);

        (await reader.GetAsync("/api/v1/caves/distribution?bbox=not-a-box"))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await factory.CreateClient().GetAsync("/api/v1/caves/distribution"))
            .StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private async Task CreateCaveAsync(string visibility, decimal? length, long typeId)
    {
        var response = await author.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Distrib {Guid.NewGuid():N}"[..30],
            caveTypeId = typeId,
            region = Region,
            visibility,
            surveyedLength = length,
            locationProtected = false,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose() => factory.Dispose();
}
