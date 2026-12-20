// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// Two releases of a link side by side: each output equal or different by its files' hashes, or in one
/// release only; each target's figures and how much they changed.
/// </summary>
/// <remarks>
/// Releases are written straight into the tables, with invented bytes and invented figures.
/// </remarks>
public sealed class PipelineReleaseCompareTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly string filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-releasecompare-{Guid.NewGuid():N}");
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly SilexGisApiFactory factory;

    private HttpClient owner = null!;
    private HttpClient stranger = null!;
    private long caveTypeId;

    public PipelineReleaseCompareTests(PostgresFixture postgres)
    {
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>
            {
                ["Files:Root"] = filesRoot,
                ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
                ["Pipeline:Enabled"] = "true",
                ["Pipeline:AllowLocalRepositories"] = "true",
            },
            JobWorkers.RemoveFrom);
    }

    public async ValueTask InitializeAsync()
    {
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"pipe-compare-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"pipe-compare-{suffix}@t.local");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"pipe-compare-other-{suffix}@t.local");
        stranger = await AuthHelper.BearerClientAsync(factory, $"pipe-compare-other-{suffix}@t.local");
        await using var scope = factory.Services.CreateAsyncScope();
        caveTypeId = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().CaveTypes.Select(t => t.Id).FirstAsync();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        factory.Dispose();
        UntrustedFiles.DeleteTree(filesRoot);
    }

    [Fact]
    public async Task Each_output_is_equal_different_or_in_one_release_only_and_each_targets_figures_are_set_side_by_side()
    {
        var (projectId, caveId) = await LinkAsync();
        var older = await ReleaseAsync(projectId, caveId,
        [
            new("main", "plan", "document", Bytes("the same plan"), "plan.pdf"),
            new("main", "model", "model", Bytes("an older model"), "cave.lox"),
            new("main", "archive", "none", Bytes("an archive"), "cave.zip"),
            new("south", "plan", "document", Bytes("a south plan"), "plan.pdf"),
        ]);
        var newer = await ReleaseAsync(projectId, caveId,
        [
            new("main", "plan", "document", Bytes("the same plan"), "plan.pdf"),
            new("main", "model", "model", Bytes("a newer, longer model"), "cave.lox"),
            new("main", "sheet", "map-sheet", Bytes("a sheet"), "sheet.pdf"),
        ]);
        await WithDbAsync(db => db.PipelineReleases.Where(r => r.Id == newer.Id).ExecuteUpdateAsync(x => x.SetProperty(
            r => r.Figures, """{"main":{"lengthM":1300.0,"depthM":70.3,"georeferenced":false}}""")));

        var answer = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/releases/{newer.Number}/compare?with={older.Number}");

        answer.StatusCode.ShouldBe(HttpStatusCode.OK, await answer.Content.ReadAsStringAsync());
        var comparison = await answer.Content.ReadFromJsonAsync<JsonElement>();
        comparison.GetProperty("number").GetInt32().ShouldBe(newer.Number);
        comparison.GetProperty("with").GetInt32().ShouldBe(older.Number);
        comparison.GetProperty("outputs").EnumerateArray()
            .Select(o => (o.GetProperty("targetId").GetString(), o.GetProperty("outputId").GetString(), o.GetProperty("state").GetString()))
            .ShouldBe([
                ("main", "archive", "onlyThere"),
                ("main", "model", "different"),
                ("main", "plan", "equal"),
                ("main", "sheet", "onlyHere"),
                ("south", "plan", "onlyThere"),
            ]);
        var model = comparison.GetProperty("outputs").EnumerateArray().Single(o => o.GetProperty("outputId").GetString() == "model");
        model.GetProperty("sizeBytes").GetInt64().ShouldBe(Bytes("a newer, longer model").Length);
        model.GetProperty("withSizeBytes").GetInt64().ShouldBe(Bytes("an older model").Length);
        var sheet = comparison.GetProperty("outputs").EnumerateArray().Single(o => o.GetProperty("outputId").GetString() == "sheet");
        sheet.GetProperty("withSizeBytes").ValueKind.ShouldBe(JsonValueKind.Null);

        var targets = comparison.GetProperty("targets").EnumerateArray().ToDictionary(t => t.GetProperty("targetId").GetString()!);
        targets.Keys.ShouldBe(["main", "south"]);
        var main = targets["main"];
        main.GetProperty("figures").GetProperty("lengthM").GetDecimal().ShouldBe(1300.0m);
        main.GetProperty("withFigures").GetProperty("lengthM").GetDecimal().ShouldBe(1234.5m);
        main.GetProperty("lengthChangeM").GetDecimal().ShouldBe(65.5m);
        main.GetProperty("depthChangeM").GetDecimal().ShouldBe(2.5m);
        main.GetProperty("figures").GetProperty("georeferenced").GetBoolean().ShouldBeFalse();
        var south = targets["south"];
        south.GetProperty("figures").ValueKind.ShouldBe(JsonValueKind.Null);
        south.GetProperty("withFigures").GetProperty("depthM").GetDecimal().ShouldBe(67.8m);
        south.GetProperty("lengthChangeM").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_release_compared_with_itself_is_equal_throughout_and_with_none_or_an_unknown_one_is_refused()
    {
        var (projectId, caveId) = await LinkAsync();
        var release = await ReleaseAsync(projectId, caveId, [new("main", "plan", "document", Bytes("a plan"), "plan.pdf")]);
        var url = $"/api/v1/pipeline-projects/{projectId}/releases/{release.Number}/compare";

        var itself = await owner.GetFromJsonAsync<JsonElement>($"{url}?with={release.Number}");
        itself.GetProperty("outputs").EnumerateArray().ShouldAllBe(o => o.GetProperty("state").GetString() == "equal");
        itself.GetProperty("targets")[0].GetProperty("lengthChangeM").GetDecimal().ShouldBe(0m);

        (await owner.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await owner.GetAsync($"{url}?with=0")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var unknown = await owner.GetAsync($"{url}?with={release.Number + 5}");
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await unknown.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe(PublishCodes.ReleaseNotFound);
        (await stranger.GetAsync($"{url}?with={release.Number}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private async Task<PipelineRelease> ReleaseAsync(Guid projectId, Guid caveId, IReadOnlyList<MadeUpOutput> outputs)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await PublishingTestData.ReleaseAsync(
            scope.ServiceProvider.GetRequiredService<SilexGisDbContext>(),
            scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>(),
            projectId,
            outputs,
            coveredCaves: [caveId]);
    }

    private async Task<T> WithDbAsync<T>(Func<SilexGisDbContext, Task<T>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    private async Task<(Guid ProjectId, Guid CaveId)> LinkAsync()
    {
        var cave = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Pipeline Cave {Guid.NewGuid():N}"[..30],
            caveTypeId,
            visibility = "authenticated",
            locationProtected = true,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        cave.StatusCode.ShouldBe(HttpStatusCode.Created, await cave.Content.ReadAsStringAsync());
        var caveId = (await cave.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var repository = TestGitRepository.Create(filesRoot);
        repository.Commit(("main.thconfig", "encoding utf-8\n"));
        var link = await owner.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", new
        {
            name = "Invented repository",
            repositoryUrl = repository.Url,
            branch = "main",
            username = (string?)null,
            token = (string?)null,
            clearToken = false,
            definition = DefaultSettings.Document("main.thconfig"),
            watching = false,
        });
        link.StatusCode.ShouldBe(HttpStatusCode.Created, await link.Content.ReadAsStringAsync());
        return ((await link.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid(), caveId);
    }
}
