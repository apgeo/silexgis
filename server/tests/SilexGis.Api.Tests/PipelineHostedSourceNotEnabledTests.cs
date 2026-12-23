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
/// The link's routes on an installation without a git server of its own: a repository there is
/// asked for in place of an address and answered that there is none; asked for beside an address,
/// refused as two sources; who may push a hosted link's branch, the same. A link to an address is
/// made and shown as before, with nothing hosted about it.
/// </summary>
public sealed class PipelineHostedSourceNotEnabledTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly string filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-hostedoff-{Guid.NewGuid():N}");
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly SilexGisApiFactory factory;
    private HttpClient owner = null!;
    private long caveTypeId;

    public PipelineHostedSourceNotEnabledTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            new Dictionary<string, string?>
            {
                ["Files:Root"] = filesRoot,
                ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
                ["Pipeline:Enabled"] = "true",
            },
            services => JobWorkers.RemoveFrom(services));

    public async ValueTask InitializeAsync()
    {
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"hosted-off-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"hosted-off-{suffix}@t.local");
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
        if (Directory.Exists(filesRoot))
        {
            Directory.Delete(filesRoot, recursive: true);
        }
    }

    [Fact]
    public async Task A_hosted_repository_is_answered_not_enabled_and_beside_an_address_refused_as_two_sources()
    {
        var cave = await CreateCaveAsync();

        var hosted = await owner.PostAsJsonAsync($"/api/v1/caves/{cave}/pipeline-projects", Link(url: "", hosted: new { name = "invented-survey" }));
        hosted.StatusCode.ShouldBe(HttpStatusCode.Conflict, await hosted.Content.ReadAsStringAsync());
        (await CodeAsync(hosted)).ShouldBe("git_server.not_enabled");

        var both = await owner.PostAsJsonAsync(
            $"/api/v1/caves/{cave}/pipeline-projects", Link(url: "https://example.invalid/repo.git", hosted: new { name = "invented-survey" }));
        both.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await both.Content.ReadAsStringAsync());
        (await CodeAsync(both)).ShouldBe("pipeline_project.source_ambiguous");
    }

    [Fact]
    public async Task A_link_to_an_address_is_made_as_before_and_who_pushes_its_branch_is_answered_not_enabled()
    {
        var cave = await CreateCaveAsync();
        var made = await owner.PostAsJsonAsync($"/api/v1/caves/{cave}/pipeline-projects", Link(url: "https://example.invalid/repo.git"));
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        var link = await made.Content.ReadFromJsonAsync<JsonElement>();
        link.GetProperty("hosted").ValueKind.ShouldBe(JsonValueKind.Null);
        var id = link.GetProperty("id").GetGuid();

        var hosted = await owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{id}", Link(url: "", hosted: new { name = "invented-survey" }));
        hosted.StatusCode.ShouldBe(HttpStatusCode.Conflict, await hosted.Content.ReadAsStringAsync());
        (await CodeAsync(hosted)).ShouldBe("git_server.not_enabled");

        var settings = await owner.PutAsJsonAsync($"/api/v1/pipeline-projects/{id}/draft-settings", new { protectBranch = false });
        settings.StatusCode.ShouldBe(HttpStatusCode.Conflict, await settings.Content.ReadAsStringAsync());
        (await CodeAsync(settings)).ShouldBe("git_server.not_enabled");

        var options = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{cave}/pipeline-projects/link-options");
        options.GetProperty("gitServer").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    private static object Link(string url, object? hosted = null) => new
    {
        name = "Invented repository",
        repositoryUrl = url,
        branch = "main",
        username = (string?)null,
        token = (string?)null,
        clearToken = false,
        watching = false,
        definition = DefaultSettings.Document(),
        hosted,
    };

    private async Task<Guid> CreateCaveAsync()
    {
        var response = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Hosted Cave {Guid.NewGuid():N}"[..28],
            caveTypeId,
            visibility = "authenticated",
            locationProtected = false,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage answer) =>
        (await answer.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var code) ? code.GetString() : null;
}
