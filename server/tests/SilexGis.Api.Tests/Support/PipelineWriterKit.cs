// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// What the tests of the slot writers share: a host with the pipeline on, an editor who creates the
/// caves and links (and so may place them), a viewer who reads the caves without their exact position,
/// a cave, a link to an invented repository, a release with its build, and a pass of a writer.
/// </summary>
public sealed class PipelineWriterKit : IAsyncDisposable
{
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private long caveTypeId;

    private PipelineWriterKit(string connectionString, string label, IReadOnlyDictionary<string, string?>? settings)
    {
        FilesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-{label}-{Guid.NewGuid():N}");
        var all = new Dictionary<string, string?>
        {
            ["Files:Root"] = FilesRoot,
            ["Keys:Path"] = Path.Combine(FilesRoot, "keys"),
            ["Pipeline:Enabled"] = "true",
            ["Pipeline:AllowLocalRepositories"] = "true",
        };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            all[key] = value;
        }

        Factory = new SilexGisApiFactory(connectionString, all, JobWorkers.RemoveFrom);
        Label = label;
    }

    public SilexGisApiFactory Factory { get; }

    public string FilesRoot { get; }

    public string Label { get; }

    /// <summary>An editor: creates the caves and the links, publishes, and may place every cave it made.</summary>
    public Guid OwnerId { get; private set; }

    public HttpClient Owner { get; private set; } = null!;

    /// <summary>A viewer: reads the caves, and a protected cave's position only as the grid shows it.</summary>
    public Guid ViewerId { get; private set; }

    public HttpClient Viewer { get; private set; } = null!;

    public SlotWriterHarness Harness => new(Factory.Services);

    public static async Task<PipelineWriterKit> StartAsync(
        string connectionString, string label, IReadOnlyDictionary<string, string?>? settings = null)
    {
        var kit = new PipelineWriterKit(connectionString, label, settings);
        kit.OwnerId = await AuthHelper.CreateUserAsync(kit.Factory, GlobalRoles.Editor, $"{label}-{kit.suffix}@t.local");
        kit.Owner = await AuthHelper.BearerClientAsync(kit.Factory, $"{label}-{kit.suffix}@t.local");
        kit.ViewerId = await AuthHelper.CreateUserAsync(kit.Factory, GlobalRoles.Viewer, $"{label}-viewer-{kit.suffix}@t.local");
        kit.Viewer = await AuthHelper.BearerClientAsync(kit.Factory, $"{label}-viewer-{kit.suffix}@t.local");
        kit.caveTypeId = await kit.DbAsync(db => db.CaveTypes.Select(t => t.Id).FirstAsync());
        return kit;
    }

    /// <summary>A cave the owner made, open to signed-in readers, protected or not.</summary>
    public async Task<Guid> CaveAsync(bool locationProtected)
    {
        var cave = await Owner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Pestera inventata {Guid.NewGuid():N}"[..30],
            caveTypeId,
            visibility = "authenticated",
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        cave.StatusCode.ShouldBe(HttpStatusCode.Created, await cave.Content.ReadAsStringAsync());
        return (await cave.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>A link of <paramref name="caveId"/> to an invented repository.</summary>
    public async Task<Guid> LinkAsync(Guid caveId)
    {
        var repository = TestGitRepository.Create(FilesRoot);
        repository.Commit(("main.thconfig", "encoding utf-8\n"));
        var link = await Owner.PostAsJsonAsync($"/api/v1/caves/{caveId}/pipeline-projects", new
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
        return (await link.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>A release of the link covering the cave, with the build that recorded it.</summary>
    public async Task<PipelineRelease> ReleaseAsync(
        Guid projectId, Guid caveId, string commitSha, params MadeUpOutput[] outputs)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var release = await PublishingTestData.ReleaseAsync(
            db, scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>(), projectId, outputs, coveredCaves: [caveId],
            commitSha: commitSha);
        await ReleaseBuildTestData.BuildOfAsync(db, release);
        return release;
    }

    /// <summary>Gives every target of the release the coordinate system its compile's log named, as the release step records it.</summary>
    public async Task PlaceAsync(PipelineRelease release, int epsg)
    {
        await DbAsync(async db =>
        {
            var tracked = await db.PipelineReleases.SingleAsync(r => r.Id == release.Id);
            var figures = System.Text.Json.Nodes.JsonNode.Parse(tracked.Figures)!.AsObject();
            foreach (var (_, target) in figures)
            {
                target!.AsObject()["epsg"] = epsg;
            }

            tracked.Figures = figures.ToJsonString();
            await db.SaveChangesAsync();
            release.Figures = tracked.Figures;
        });
    }

    /// <summary>The release's one row for <paramref name="outputId"/>.</summary>
    public Task<PipelineReleaseOutput> OutputAsync(PipelineRelease release, string outputId) =>
        DbAsync(db => db.PipelineReleaseOutputs.AsNoTracking()
            .SingleAsync(o => o.PipelineReleaseId == release.Id && o.OutputId == outputId));

    /// <summary>
    /// A document the owner made by hand, with one revision holding <paramref name="content"/>; tracked
    /// and saved. Answers the document and its file.
    /// </summary>
    public async Task<(Guid DocumentId, Guid FileId)> HandDocumentAsync(string name, byte[] content, Guid? uploadBatchId = null)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var intake = scope.ServiceProvider.GetRequiredService<ContentIntake>();
        using var stream = new MemoryStream(content);
        var stored = await intake.FromStreamAsync(stream, name, null, CancellationToken.None);
        var made = scope.ServiceProvider.GetRequiredService<DocumentWriteService>().Create(stored, name, OwnerId, OwnerId);
        if (uploadBatchId is { } batch)
        {
            db.Documents.Local.First(d => d.Id == made.Version.DocumentId).UploadBatchId = batch;
        }

        await db.SaveChangesAsync();
        return (made.Version.DocumentId, made.File.Id);
    }

    /// <summary>A new revision of a document, added by hand by the owner.</summary>
    public async Task<Guid> HandRevisionAsync(Guid documentId, string name, byte[] content)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var intake = scope.ServiceProvider.GetRequiredService<ContentIntake>();
        var head = await db.DocumentVersions.AsNoTracking().SingleAsync(v => v.DocumentId == documentId && v.IsCurrent);
        using var stream = new MemoryStream(content);
        var stored = await intake.FromStreamAsync(stream, name, null, CancellationToken.None);
        var made = await scope.ServiceProvider.GetRequiredService<DocumentWriteService>().AddVersionAsync(head.Id, stored, OwnerId);
        await db.SaveChangesAsync();
        return made.File.Id;
    }

    /// <summary>The ids of every file of every revision of a document.</summary>
    public Task<List<Guid>> FilesOfAsync(Guid documentId) =>
        DbAsync(db => (
                from version in db.DocumentVersions.AsNoTracking()
                where version.DocumentId == documentId
                join file in db.StoredFiles.AsNoTracking() on version.Id equals file.DocumentVersionId
                select file.Id)
            .ToListAsync());

    public async Task<T> DbAsync<T>(Func<SilexGisDbContext, Task<T>> work)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    public async Task DbAsync(Func<SilexGisDbContext, Task> work)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await work(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    public ValueTask DisposeAsync()
    {
        Owner?.Dispose();
        Viewer?.Dispose();
        Factory.Dispose();
        UntrustedFiles.DeleteTree(FilesRoot);
        return ValueTask.CompletedTask;
    }
}
