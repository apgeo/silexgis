// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// A map sheet tied to a cave whose location is protected is withheld, on every path that reaches a
/// sheet by its id, from whoever may not place the cave — its own routes, what is attached to it, its
/// history, its access rules and a notice about it — and a holder of Write on it who may not place the
/// cave is told it is not there rather than allowed to change it or clear the tie.
/// </summary>
/// <remarks>
/// Both sheets here are uploaded by <c>writer</c>, who owns them and so holds Write and Delete on them,
/// and are open to every signed-in account; what keeps the tied one from the writer and the reader is
/// the tie alone. The cave's owner, who may place the cave, reads it whole.
/// </remarks>
public sealed class GeoreferencedMapCaveLinkTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string filesRoot;

    private HttpClient caveOwner = null!;
    private HttpClient writer = null!;
    private HttpClient reader = null!;
    private HttpClient admin = null!;
    private Guid writerId;
    private Guid readerId;
    private string tag = null!;
    private long caveTypeId;

    /// <summary>Tied to a cave whose location is protected, which the writer and the reader may not place.</summary>
    private Guid tied;

    /// <summary>Tied to nothing.</summary>
    private Guid untied;

    private Guid protectedCave;
    private Guid onTied;
    private Guid onUntied;

    public GeoreferencedMapCaveLinkTests(PostgresFixture postgres)
    {
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-files-{Guid.NewGuid():N}");
        factory = new SilexGisApiFactory(postgres.ConnectionString, new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
        });
    }

    public async ValueTask InitializeAsync()
    {
        tag = Guid.NewGuid().ToString("N")[..8];
        var caveOwnerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"gmcl-cave-{tag}@t.local");
        writerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Editor, $"gmcl-write-{tag}@t.local");
        readerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, $"gmcl-read-{tag}@t.local");
        await AuthHelper.CreateUserAsync(factory, GlobalRoles.Admin, $"gmcl-admin-{tag}@t.local");
        caveOwner = await AuthHelper.BearerClientAsync(factory, $"gmcl-cave-{tag}@t.local");
        writer = await AuthHelper.BearerClientAsync(factory, $"gmcl-write-{tag}@t.local");
        reader = await AuthHelper.BearerClientAsync(factory, $"gmcl-read-{tag}@t.local");
        admin = await AuthHelper.BearerClientAsync(factory, $"gmcl-admin-{tag}@t.local");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            caveTypeId = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().CaveTypes.Select(t => t.Id).FirstAsync();
        }

        protectedCave = await CreateCaveAsync(locationProtected: true);

        tied = await UploadAsync($"Tied {tag}");
        untied = await UploadAsync($"Untied {tag}");

        // Drawn on and filed against before the tie, as a sheet a publication re-ties would have been.
        (await writer.PutAsJsonAsync($"/api/v1/georeferenced-maps/{tied}", Update($"Tied {tag}", null)))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await writer.PutAsJsonAsync($"/api/v1/georeferenced-maps/{untied}", Update($"Untied {tag}", null)))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        onTied = await AttachedFileAsync(tied, "on-tied.png");
        onUntied = await AttachedFileAsync(untied, "on-untied.png");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.GeoreferencedMaps.Where(m => m.Id == tied)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.CaveFeatureId, protectedCave));

            // The state under test, constructed rather than assumed: the cave's owner may place the
            // protected cave, the writer and the reader may not.
            var protection = scope.ServiceProvider.GetRequiredService<FeatureProtection>();
            foreach (var (id, places) in new[] { (caveOwnerId, true), (writerId, false), (readerId, false) })
            {
                (await protection.ExactViewIdsAsync(await AccessContextResolver.ResolveAsync(db, id), [protectedCave]))
                    .Contains(protectedCave).ShouldBe(places);
            }
        }
    }

    [Fact]
    public async Task The_sheet_is_not_found_by_whoever_may_not_place_its_cave()
    {
        (await writer.GetAsync($"/api/v1/georeferenced-maps/{tied}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.GetAsync($"/api/v1/georeferenced-maps/{tied}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.GetAsync($"/api/v1/georeferenced-maps/{untied}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await caveOwner.GetAsync($"/api/v1/georeferenced-maps/{tied}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>
    /// The writer holds Write and Delete on the sheet and may not place its cave: a change or a removal
    /// is answered as for a sheet that is not there, nothing of the sheet comes back, and the tie stays.
    /// </summary>
    [Fact]
    public async Task A_holder_of_write_who_may_not_place_the_cave_can_neither_change_nor_untie_nor_delete_it()
    {
        var clearing = await writer.PutAsJsonAsync($"/api/v1/georeferenced-maps/{tied}", Update($"Tied {tag}", null));
        clearing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await clearing.Content.ReadAsStringAsync()).ShouldNotContain("bbox", Case.Insensitive);
        (await writer.PutAsJsonAsync($"/api/v1/georeferenced-maps/{tied}", Update($"Tied {tag}", protectedCave)))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await writer.DeleteAsync($"/api/v1/georeferenced-maps/{tied}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var row = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().GeoreferencedMaps.AsNoTracking()
                .SingleAsync(m => m.Id == tied);
            row.CaveFeatureId.ShouldBe(protectedCave);
            row.Name.ShouldBe($"Tied {tag}");
        }

        // The writer's rights are real: the untied sheet takes the same change, and a reader without
        // them is refused it rather than told it is not there.
        (await writer.PutAsJsonAsync($"/api/v1/georeferenced-maps/{untied}", Update($"Untied {tag}", null)))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await reader.PutAsJsonAsync($"/api/v1/georeferenced-maps/{untied}", Update($"Untied {tag}", null)))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await reader.DeleteAsync($"/api/v1/georeferenced-maps/{untied}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    /// <summary>The rows written while the sheet was drawn and placed carry its footprint and its placement.</summary>
    [Fact]
    public async Task The_history_of_the_sheet_is_not_found()
    {
        (await writer.GetAsync(History(tied))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.GetAsync(History(tied))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.GetAsync(History(untied))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await caveOwner.GetAsync(History(tied))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>A file attached to the sheet and to nothing else reaches no one the sheet is withheld from.</summary>
    [Fact]
    public async Task What_is_attached_to_the_sheet_is_not_reached_through_it_nor_attached_to_it()
    {
        (await reader.GetAsync(Attachments(tied))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.GetAsync(Attachments(untied))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await reader.GetAsync($"/api/v1/files/{onTied}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.GetAsync($"/api/v1/files/{onUntied}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await caveOwner.GetAsync(Attachments(tied))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await reader.GetAsync($"/api/v1/taggings?entityType=georeferencedMap&entityId={tied}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.GetAsync($"/api/v1/taggings?entityType=georeferencedMap&entityId={untied}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The writer may attach to the untied sheet, and not to the tied one.
        (await AttachAsync(writer, await UploadFileAsync("again-untied.png"), untied)).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await AttachAsync(writer, await UploadFileAsync("again-tied.png"), tied)).StatusCode.ShouldNotBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task The_rules_of_the_sheet_are_not_found()
    {
        (await writer.GetAsync($"/api/v1/objects/georeferencedmap/{tied}/access")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await writer.GetAsync($"/api/v1/objects/georeferencedmap/{untied}/access")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.GetAsync($"/api/v1/objects/georeferencedmap/{tied}/access")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_notice_about_the_sheet_withholds_it()
    {
        var aboutTied = await NoticeAsync(tied);
        var aboutUntied = await NoticeAsync(untied);

        var shut = await reader.GetFromJsonAsync<JsonElement>($"/api/v1/notifications/{aboutTied}");
        shut.GetProperty("targetWithheld").GetBoolean().ShouldBeTrue();
        shut.GetProperty("url").ValueKind.ShouldBe(JsonValueKind.Null);
        var open = await reader.GetFromJsonAsync<JsonElement>($"/api/v1/notifications/{aboutUntied}");
        open.GetProperty("targetWithheld").GetBoolean().ShouldBeFalse();
    }

    /// <summary>
    /// A cave purged for good does not untie its sheets. A sheet a repository wrote for the cave goes with
    /// it; any other stays tied to the cave that is gone — placed by nobody, so shown to full
    /// administrators alone, who may tie it elsewhere or delete it — rather than shown whole to its
    /// audience.
    /// </summary>
    [Fact]
    public async Task A_cave_purged_for_good_takes_its_repository_sheet_and_leaves_the_others_to_administrators()
    {
        var cave = await CreateCaveAsync(locationProtected: false);
        var byHand = await UploadAsync($"By hand {tag}");
        var written = await UploadAsync($"Written {tag}");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await db.GeoreferencedMaps.Where(m => m.Id == byHand || m.Id == written)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.CaveFeatureId, cave));
            await SlotAsync(db, cave, written);
        }

        (await reader.GetAsync($"/api/v1/georeferenced-maps/{byHand}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await PurgeAsync(cave);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            (await db.GeoreferencedMaps.AnyAsync(m => m.Id == written)).ShouldBeFalse("a sheet a repository wrote for the cave goes with it");
            (await db.GeoreferencedMaps.AsNoTracking().SingleAsync(m => m.Id == byHand)).CaveFeatureId.ShouldBe(cave);
        }

        (await reader.GetAsync($"/api/v1/georeferenced-maps/{byHand}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await writer.GetAsync($"/api/v1/georeferenced-maps/{byHand}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await caveOwner.GetAsync($"/api/v1/georeferenced-maps/{byHand}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ListedAsync(reader)).ShouldNotContain(byHand);
        (await admin.GetAsync($"/api/v1/georeferenced-maps/{byHand}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ListedAsync(admin)).ShouldContain(byHand);
    }

    // ---- set-up and reading -----------------------------------------------------------------------

    private async Task<Guid> CreateCaveAsync(bool locationProtected)
    {
        var response = await caveOwner.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"Invented cave {Guid.NewGuid():N}"[..30],
            caveTypeId,
            visibility = "authenticated",
            locationProtected,
            explorationStatus = "Unknown",
            isShowCave = false,
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>An invented picture uploaded by the writer as a sheet, open to every signed-in account once drawn.</summary>
    private async Task<Guid> UploadAsync(string name)
    {
        var content = new ByteArrayContent(PdfSheetFixtures.Png());
        content.Headers.ContentType = new("image/png");
        using var form = new MultipartFormDataContent { { content, "file", $"{name}.png" } };
        var response = await writer.PostAsync("/api/v1/georeferenced-maps/", form);
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        var id = JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();

        // Settled before anything else touches the row, so the drawing job's own save never races it.
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (true)
        {
            var status = (await writer.GetFromJsonAsync<JsonElement>($"/api/v1/georeferenced-maps/{id}")).GetProperty("status").GetString();
            if (status is not ("uploaded" or "processing"))
            {
                status.ShouldNotBe("failed");
                break;
            }

            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, "the sheet was not drawn");
            await Task.Delay(150);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().GeoreferencedMaps.Where(m => m.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Visibility, Visibility.Authenticated));
        return id;
    }

    private static object Update(string name, Guid? caveFeatureId) => new
    {
        name,
        description = (string?)null,
        mapKind = "other",
        minZoom = (int?)null,
        maxZoom = (int?)null,
        attribution = (string?)null,
        defaultOpacity = 0.8,
        caveFeatureId,
        cavingGroupId = (Guid?)null,
        visibility = "authenticated",
    };

    private static string History(Guid id) => $"/api/v1/history?entityType=georeferencedMap&entityId={id}";

    private static string Attachments(Guid id) => $"/api/v1/attachments/?entityType=georeferencedMap&entityId={id}";

    private async Task<Guid> UploadFileAsync(string fileName)
    {
        var content = new ByteArrayContent(PdfSheetFixtures.Png());
        content.Headers.ContentType = new("image/png");
        using var form = new MultipartFormDataContent { { content, "file", fileName } };
        var uploaded = await writer.PostAsync("/api/v1/files/?allowDuplicate=true", form);
        var payload = await uploaded.Content.ReadAsStringAsync();
        uploaded.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> AttachAsync(HttpClient client, Guid fileId, Guid mapId) =>
        client.PostAsJsonAsync("/api/v1/attachments/", new
        {
            fileId,
            entityType = "georeferencedMap",
            entityId = mapId,
            role = "document",
            caption = (string?)null,
            sortOrder = 0,
        });

    private async Task<Guid> AttachedFileAsync(Guid mapId, string fileName)
    {
        var fileId = await UploadFileAsync(fileName);
        var attached = await AttachAsync(writer, fileId, mapId);
        attached.StatusCode.ShouldBe(HttpStatusCode.Created, await attached.Content.ReadAsStringAsync());
        return fileId;
    }

    private async Task<long> NoticeAsync(Guid mapId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        NotificationQueue.Enqueue(
            db,
            readerId,
            NotificationCategory.JobCompleted,
            MessageTemplateCatalog.NotifyJobCompleted,
            new Dictionary<string, string>(),
            NotificationTargetKind.GeoreferencedMap,
            mapId);
        await db.SaveChangesAsync();
        return await db.Notifications.Where(n => n.RecipientUserId == readerId && n.TargetId == mapId)
            .OrderByDescending(n => n.Id).Select(n => n.Id).FirstAsync();
    }

    private async Task<List<Guid>> ListedAsync(HttpClient client)
    {
        var page = await client.GetFromJsonAsync<JsonElement>("/api/v1/georeferenced-maps/?pageSize=200");
        return [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];
    }

    /// <summary>A link of the cave and a slot of it naming the sheet, as a publication leaves them.</summary>
    private async Task SlotAsync(SilexGisDbContext db, Guid cave, Guid mapId)
    {
        var project = new PipelineProject
        {
            CaveFeatureId = cave,
            Name = $"invented-sheets-{tag}",
            RepositoryUrl = $"https://git.invalid/sheets-{tag}.git",
            Branch = "main",
            Watching = false,
            CreatedBy = writerId,
            OwnerUserId = writerId,
            Visibility = Visibility.Private,
        };
        db.PipelineProjects.Add(project);
        db.PipelineSlots.Add(new PipelineSlot
        {
            PipelineProjectId = project.Id,
            TargetId = "main",
            OutputId = "plan",
            Role = PipelineSlotRole.MapSheet,
            CaveFeatureId = cave,
            GeoreferencedMapId = mapId,
        });
        await db.SaveChangesAsync();
    }

    /// <summary>The cave purged for good, through the one purge there is, as its caller holds it.</summary>
    private async Task PurgeAsync(Guid cave)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await scope.ServiceProvider.GetRequiredService<FeatureWriteService>().PurgeAsync(cave);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        factory.Dispose();
        try
        {
            if (Directory.Exists(filesRoot))
            {
                Directory.Delete(filesRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // Temp files; best effort.
        }
    }
}
