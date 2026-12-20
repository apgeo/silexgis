// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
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
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// "Latest" is answered per target and per output, from what was published of each — never from the
/// link's one stage row, which names the newest publication's release even for a target that
/// publication left out and an output it withheld.
/// </summary>
/// <remarks>
/// Releases and publications are written straight into the tables, as a publication job would leave
/// them; each release has the build that recorded it, so its files are in the store. Every file is a
/// few invented bytes.
/// </remarks>
public sealed class PipelineLatestPerTargetTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private const string Sha = "89abcdef0123456789abcdef0123456789abcdef";

    private readonly string filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-latesttarget-{Guid.NewGuid():N}");
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly SilexGisApiFactory factory;

    private HttpClient owner = null!;
    private Guid ownerId;
    private long caveTypeId;

    public PipelineLatestPerTargetTests(PostgresFixture postgres)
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
        ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"pipe-latest-{suffix}@t.local");
        owner = await AuthHelper.BearerClientAsync(factory, $"pipe-latest-{suffix}@t.local");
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
    public async Task Latest_for_a_target_the_newest_publication_left_out_answers_the_release_that_last_covered_it()
    {
        var (projectId, caveId) = await LinkAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>();

        // The first release is published for both targets; the second is never published; the
        // third is published for the north target only.
        var first = await ReleaseAsync(db, store, projectId, caveId, "first", "north", "south");
        var publishedFirst = await PublishingTestData.PublicationAsync(db, first, ownerId);
        var north = await PublishingTestData.SlotAsync(
            db, projectId, caveId, "north", "plan", PipelineSlotRole.Document, null, first, publishedFirst, ShaOf(db, first, "north"));
        await PublishingTestData.SlotAsync(
            db, projectId, caveId, "south", "plan", PipelineSlotRole.Document, null, first, publishedFirst, ShaOf(db, first, "south"));
        await ReleaseAsync(db, store, projectId, caveId, "second", "north", "south");
        var third = await ReleaseAsync(db, store, projectId, caveId, "third", "north", "south");
        var publishedThird = await PublishingTestData.PublicationAsync(db, third, ownerId, targets: ["north"]);
        await MoveSlotAsync(db, north.Id, third, publishedThird);
        await PublishingTestData.StageAsync(db, publishedThird, caveId);

        var south = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/latest/plan?target=south");

        south.StatusCode.ShouldBe(HttpStatusCode.OK, await south.Content.ReadAsStringAsync());
        (await south.Content.ReadAsStringAsync()).ShouldBe("first south plan");
        Header(south, "X-SilexGIS-Release").ShouldBe(first.Number.ToString(CultureInfo.InvariantCulture));
        Header(south, "X-SilexGIS-Publication").ShouldBe(publishedFirst.Number.ToString(CultureInfo.InvariantCulture));
        Header(south, "X-SilexGIS-Commit").ShouldBe(Sha);

        var northAnswer = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/latest/plan?target=north");
        northAnswer.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await northAnswer.Content.ReadAsStringAsync()).ShouldBe("third north plan");
        Header(northAnswer, "X-SilexGIS-Release").ShouldBe(third.Number.ToString(CultureInfo.InvariantCulture));
        Header(northAnswer, "X-SilexGIS-Publication").ShouldBe(publishedThird.Number.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task An_output_withheld_in_the_newest_publication_answers_what_its_slot_holds()
    {
        var (projectId, caveId) = await LinkAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>();

        var first = await ReleaseAsync(db, store, projectId, caveId, "first", "north");
        var publishedFirst = await PublishingTestData.PublicationAsync(db, first, ownerId);
        var plan = await PublishingTestData.SlotAsync(
            db, projectId, caveId, "north", "plan", PipelineSlotRole.Document, null, first, publishedFirst, ShaOf(db, first, "north"));
        var model = await PublishingTestData.SlotAsync(
            db, projectId, caveId, "north", "model", PipelineSlotRole.Model, null, first, publishedFirst);
        var second = await ReleaseAsync(db, store, projectId, caveId, "second", "north");
        var publishedSecond = await PublishingTestData.PublicationAsync(db, second, ownerId);
        await db.PipelinePublicationOutputs
            .Where(o => o.PipelinePublicationId == publishedSecond.Id && o.OutputId == "plan")
            .ExecuteUpdateAsync(x => x.SetProperty(o => o.Outcome, PipelinePublishOutcome.Withheld).SetProperty(o => o.Code, "entity_busy"));
        await MoveSlotAsync(db, model.Id, second, publishedSecond);
        await PublishingTestData.StageAsync(db, publishedSecond, caveId);

        var withheld = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/latest/plan");
        var written = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/latest/model");

        withheld.StatusCode.ShouldBe(HttpStatusCode.OK, await withheld.Content.ReadAsStringAsync());
        (await withheld.Content.ReadAsStringAsync()).ShouldBe("first north plan");
        Header(withheld, "X-SilexGIS-Release").ShouldBe(first.Number.ToString(CultureInfo.InvariantCulture));
        Header(withheld, "X-SilexGIS-Publication").ShouldBe(publishedFirst.Number.ToString(CultureInfo.InvariantCulture));
        written.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await written.Content.ReadAsStringAsync()).ShouldBe("second north model");
        plan.Id.ShouldNotBe(model.Id);
    }

    [Fact]
    public async Task A_download_only_output_answers_the_newest_publication_that_covered_its_target()
    {
        var (projectId, caveId) = await LinkAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>();

        var first = await ReleaseAsync(db, store, projectId, caveId, "first", "north", "south");
        var publishedFirst = await PublishingTestData.PublicationAsync(db, first, ownerId);
        await ReleaseAsync(db, store, projectId, caveId, "second", "north", "south");
        var third = await ReleaseAsync(db, store, projectId, caveId, "third", "north", "south");
        var publishedThird = await PublishingTestData.PublicationAsync(db, third, ownerId, targets: ["north"]);
        await PublishingTestData.StageAsync(db, publishedThird, caveId);

        var south = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/latest/archive?target=south");
        var north = await owner.GetAsync($"/api/v1/pipeline-projects/{projectId}/latest/archive?target=north");

        south.StatusCode.ShouldBe(HttpStatusCode.OK, await south.Content.ReadAsStringAsync());
        (await south.Content.ReadAsStringAsync()).ShouldBe("first south archive");
        Header(south, "X-SilexGIS-Release").ShouldBe(first.Number.ToString(CultureInfo.InvariantCulture));
        Header(south, "X-SilexGIS-Publication").ShouldBe(publishedFirst.Number.ToString(CultureInfo.InvariantCulture));
        north.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await north.Content.ReadAsStringAsync()).ShouldBe("third north archive");
        Header(north, "X-SilexGIS-Publication").ShouldBe(publishedThird.Number.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// A release of the link whose every target has a plan (a document), a model and an archive (a
    /// download only), each file holding its release's word, its target and its output — with the
    /// build that recorded it.
    /// </summary>
    private static async Task<PipelineRelease> ReleaseAsync(
        SilexGisDbContext db, PipelineArtefactStore store, Guid projectId, Guid caveId, string word, params string[] targets)
    {
        var outputs = targets.SelectMany(t => new[]
        {
            new MadeUpOutput(t, "plan", "document", Encoding.UTF8.GetBytes($"{word} {t} plan"), "plan.pdf"),
            new MadeUpOutput(t, "model", "model", Encoding.UTF8.GetBytes($"{word} {t} model"), "cave.lox"),
            new MadeUpOutput(t, "archive", "none", Encoding.UTF8.GetBytes($"{word} {t} archive"), "cave.zip"),
        }).ToList();
        var release = await PublishingTestData.ReleaseAsync(db, store, projectId, outputs, coveredCaves: [caveId], commitSha: Sha);
        await ReleaseBuildTestData.BuildOfAsync(db, release);
        return release;
    }

    private static string ShaOf(SilexGisDbContext db, PipelineRelease release, string target) =>
        db.PipelineReleaseOutputs.AsNoTracking()
            .Single(o => o.PipelineReleaseId == release.Id && o.TargetId == target && o.OutputId == "plan").Sha256;

    /// <summary>Moves a slot to a newer release, as a publication that wrote it leaves it.</summary>
    private static Task MoveSlotAsync(SilexGisDbContext db, Guid slotId, PipelineRelease release, PipelinePublication publication) =>
        db.PipelineSlots.Where(s => s.Id == slotId).ExecuteUpdateAsync(x => x
            .SetProperty(s => s.LastReleaseId, release.Id)
            .SetProperty(s => s.LastPublicationId, publication.Id)
            .SetProperty(s => s.UpdatedAt, DateTimeOffset.UtcNow));

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.Single() : null;

    private async Task<(Guid ProjectId, Guid CaveId)> LinkAsync()
    {
        var cave = await owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Pipeline Cave {Guid.NewGuid():N}"[..30],
            caveTypeId,
            visibility = "authenticated",
            locationProtected = false,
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
