// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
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
/// The "latest" route as a client meets it: the file with the release, commit and publication in
/// headers; the newest release's file with <c>stage=preview</c>; a target that must be named when more
/// than one has the output; the file's hash as its tag, so an unchanged file is not sent again; a
/// personal access key refused; nothing published, or a caller who may not place the link's cave, not found.
/// </summary>
/// <remarks>
/// Releases and publications are written straight into the tables, each release with the build that
/// recorded it; every file is a few invented bytes.
/// </remarks>
public sealed class PipelineLatestRouteTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Sha = "fedcba9876543210fedcba9876543210fedcba98";

    private readonly string filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-latestroute-{Guid.NewGuid():N}");
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly SilexGisApiFactory factory;

    private HttpClient owner = null!;
    private HttpClient stranger = null!;
    private Guid ownerId;
    private long caveTypeId;

    public PipelineLatestRouteTests(PostgresFixture postgres)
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
        ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"pipe-lroute-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"pipe-lroute-{suffix}@t.local");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"pipe-lroute-other-{suffix}@t.local");
        stranger = await AuthHelper.BearerClientAsync(factory, $"pipe-lroute-other-{suffix}@t.local");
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
    public async Task The_published_file_comes_with_its_release_commit_and_publication_and_a_preview_with_the_newest_release()
    {
        var (projectId, caveId) = await LinkAsync();
        var first = await ReleaseAsync(projectId, caveId, "first", "main");
        var published = await PublishAsync(first);
        await ReleaseAsync(projectId, caveId, "second", "main");

        var answer = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/latest/plan");

        answer.StatusCode.ShouldBe(HttpStatusCode.OK, await answer.Content.ReadAsStringAsync());
        (await answer.Content.ReadAsStringAsync()).ShouldBe("first main plan");
        Header(answer, "X-SilexGIS-Release").ShouldBe(first.Number.ToString(CultureInfo.InvariantCulture));
        Header(answer, "X-SilexGIS-Commit").ShouldBe(Sha);
        Header(answer, "X-SilexGIS-Publication").ShouldBe(published.Number.ToString(CultureInfo.InvariantCulture));
        answer.Content.Headers.ContentType!.MediaType.ShouldBe("application/octet-stream");
        answer.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
        answer.Content.Headers.ContentDisposition!.FileName.ShouldNotBeNull().Trim('"').ShouldBe("plan.pdf");

        // The preview is the newest release's file, published or not, and names no publication.
        var preview = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/latest/plan?stage=preview");
        preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
        (await preview.Content.ReadAsStringAsync()).ShouldBe("second main plan");
        Header(preview, "X-SilexGIS-Release").ShouldBe((first.Number + 1).ToString(CultureInfo.InvariantCulture));
        Header(preview, "X-SilexGIS-Publication").ShouldBeNull();

        // Any other stage is refused.
        var other = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/latest/plan?stage=live");
        other.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_output_more_than_one_target_has_needs_the_target_named_and_an_output_none_has_is_unknown()
    {
        var (projectId, caveId) = await LinkAsync();
        var release = await ReleaseAsync(projectId, caveId, "both", "north", "south");
        await PublishAsync(release);

        var ambiguous = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/latest/plan");
        var named = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/latest/plan?target=south");
        var unknown = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/latest/elevation");
        var notThatTarget = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/latest/plan?target=west");

        ambiguous.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = await ambiguous.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe(PublishCodes.LatestTargetRequired);
        problem.GetProperty("targets").EnumerateArray().Select(t => t.GetString()).ShouldBe(["north", "south"]);
        named.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await named.Content.ReadAsStringAsync()).ShouldBe("both south plan");
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await unknown.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe(PublishCodes.LatestOutputUnknown);
        notThatTarget.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await notThatTarget.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe(PublishCodes.LatestOutputUnknown);
    }

    [Fact]
    public async Task The_files_hash_is_its_tag_and_a_client_holding_it_is_told_nothing_changed()
    {
        var (projectId, caveId) = await LinkAsync();
        var release = await ReleaseAsync(projectId, caveId, "tagged", "main");
        await PublishAsync(release);
        var sha = await WithDbAsync(db => db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == release.Id && o.OutputId == "plan").Select(o => o.Sha256).SingleAsync());
        var url = $"/api/v1/pipeline-projects/{projectId}/latest/plan";

        var first = await owner.GetAsync(url);
        first.Headers.ETag.ShouldNotBeNull().Tag.ShouldBe($"\"{sha}\"");
        using var again = new HttpRequestMessage(HttpMethod.Get, url);
        again.Headers.IfNoneMatch.Add(new EntityTagHeaderValue($"\"{sha}\""));
        var unchanged = await owner.SendAsync(again);
        using var stale = new HttpRequestMessage(HttpMethod.Get, url);
        stale.Headers.IfNoneMatch.Add(new EntityTagHeaderValue($"\"{new string('0', 64)}\""));
        var changed = await owner.SendAsync(stale);

        unchanged.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        (await unchanged.Content.ReadAsByteArrayAsync()).ShouldBeEmpty();
        changed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await changed.Content.ReadAsStringAsync()).ShouldBe("tagged main plan");
    }

    [Fact]
    public async Task Nothing_published_a_personal_access_key_and_a_caller_who_may_not_place_the_cave_are_each_refused()
    {
        var (projectId, caveId) = await LinkAsync();
        await ReleaseAsync(projectId, caveId, "unpublished", "main");
        var url = $"/api/v1/pipeline-projects/{projectId}/latest/plan";

        // Built and not published: there is nothing to answer, though the preview has a file.
        var none = await owner.GetAsync(url);
        none.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await none.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe(PublishCodes.LatestNotPublished);
        (await owner.GetAsync(url + "?stage=preview")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // A personal access key opens a field device's own routes, and this is none of them.
        var key = await AuthHelper.CreateAccessKeyAsync(owner, $"phone-{suffix}");
        using var device = AuthHelper.AccessKeyClient(factory, key);
        var keyed = await device.GetAsync(url + "?stage=preview");
        keyed.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await keyed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe("auth.access_key_not_accepted");

        // Someone who may not place the link's cave is told nothing is there, whatever the stage.
        (await stranger.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.GetAsync(url + "?stage=preview")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.GetAsync($"/api/v1/pipeline-projects/{projectId}/releases/1/outputs/plan")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // And nobody signed in is not answered at all.
        using var anonymous = factory.CreateClient();
        (await anonymous.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    /// <summary>A release of the link whose every target has a plan, with the build that recorded it.</summary>
    private async Task<PipelineRelease> ReleaseAsync(Guid projectId, Guid caveId, string word, params string[] targets)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var outputs = targets
            .Select(t => new MadeUpOutput(t, "plan", "document", Encoding.UTF8.GetBytes($"{word} {t} plan"), "plan.pdf"))
            .ToList();
        var release = await PublishingTestData.ReleaseAsync(
            db, scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>(), projectId, outputs, coveredCaves: [caveId], commitSha: Sha);
        await ReleaseBuildTestData.BuildOfAsync(db, release);
        return release;
    }

    /// <summary>
    /// A publication of every target of <paramref name="release"/>, with the slot of each target's plan
    /// left on it, as the publication job leaves a document it wrote.
    /// </summary>
    private async Task<PipelinePublication> PublishAsync(PipelineRelease release)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var publication = await PublishingTestData.PublicationAsync(db, release, ownerId);
        var plans = await db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == release.Id && o.OutputId == "plan").ToListAsync();
        foreach (var plan in plans)
        {
            await PublishingTestData.SlotAsync(
                db, release.PipelineProjectId, release.CoveredCaves[0], plan.TargetId, "plan", PipelineSlotRole.Document, null,
                release, publication, plan.Sha256);
        }

        return publication;
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.Single() : null;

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
