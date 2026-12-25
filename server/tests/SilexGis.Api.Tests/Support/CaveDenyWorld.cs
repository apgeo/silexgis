// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ImageMagick;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// One invented cave with an entrance, and a deny of Read on it — the action the sharing dialog
/// writes and nothing else — for an editor and a viewer. The editor's role gives writing and
/// sharing over the whole domain, which is what makes a deny of Read alone worth testing.
/// </summary>
internal sealed class CaveDenyWorld : IDisposable
{
    private readonly string filesRoot;

    private CaveDenyWorld(
        string connectionString, Action<IServiceCollection>? configureServices, Dictionary<string, string?>? settings)
    {
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-cdw-{Guid.NewGuid():N}");
        Factory = new SilexGisApiFactory(connectionString, new Dictionary<string, string?>(settings ?? [])
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
        }, configureServices);
    }

    public SilexGisApiFactory Factory { get; }

    public string Marker { get; } = Guid.NewGuid().ToString("N")[..8];

    public Guid OwnerId { get; private set; }

    public Guid DeniedEditorId { get; private set; }

    public Guid DeniedViewerId { get; private set; }

    public HttpClient Owner { get; private set; } = null!;

    public HttpClient DeniedEditor { get; private set; } = null!;

    public HttpClient DeniedViewer { get; private set; } = null!;

    /// <summary>An editor nobody denied anything: every refusal is paired with what they are answered.</summary>
    public HttpClient Bystander { get; private set; } = null!;

    public Guid Cave { get; private set; }

    public Guid Entrance { get; private set; }

    public Guid OtherCave { get; private set; }

    public long CaveTypeId { get; private set; }

    public long EntranceTypeId { get; private set; }

    public static async Task<CaveDenyWorld> CreateAsync(
        string connectionString,
        Action<IServiceCollection>? configureServices = null,
        Dictionary<string, string?>? settings = null)
    {
        var world = new CaveDenyWorld(connectionString, configureServices, settings);
        (world.OwnerId, world.Owner) = await world.UserAsync(GlobalRoles.Editor, "own");
        (world.DeniedEditorId, world.DeniedEditor) = await world.UserAsync(GlobalRoles.Editor, "ded");
        (world.DeniedViewerId, world.DeniedViewer) = await world.UserAsync(GlobalRoles.Viewer, "dvw");
        (_, world.Bystander) = await world.UserAsync(GlobalRoles.Editor, "bys");
        await world.DbAsync(async db =>
        {
            world.CaveTypeId = await db.CaveTypes.Select(t => t.Id).FirstAsync();
            world.EntranceTypeId = await db.EntranceTypes.Where(t => t.Code == "natural").Select(t => t.Id).SingleAsync();
        });
        world.Cave = await world.CaveAsync("Invented cave");
        world.OtherCave = await world.CaveAsync("Invented neighbour");
        world.Entrance = await CreatedIdAsync(await world.Owner.PostAsJsonAsync(
            $"/api/v1/caves/{world.Cave}/entrances", world.EntranceBody()));
        await world.DenyAsync(world.DeniedEditorId, world.Cave);
        await world.DenyAsync(world.DeniedViewerId, world.Cave);
        return world;
    }

    public object CaveBody(string name) => new
    {
        name = $"{name} {Marker}",
        caveTypeId = CaveTypeId,
        visibility = "authenticated",
        locationProtected = false,
        explorationStatus = "unknown",
        isShowCave = false,
    };

    public object EntranceBody() => new
    {
        name = $"Invented entrance {Marker}",
        entranceTypeId = EntranceTypeId,
        isMain = true,
        geom = new { type = "Point", coordinates = new[] { 25.6123, 45.6123 } },
        positionQuality = "gps",
    };

    public async Task<Guid> CaveAsync(string name) =>
        await CreatedIdAsync(await Owner.PostAsJsonAsync("/api/v1/caves", CaveBody(name)));

    /// <summary>Writes a deny of Read, or of the given actions, on one feature for one person.</summary>
    public Task DenyAsync(Guid subject, Guid feature, AccessAction actions = AccessAction.Read) =>
        EntryAsync(subject, AccessEffect.Deny, AccessDomain.Features, actions, feature);

    public Task EntryAsync(Guid subject, AccessEffect effect, AccessDomain domain, AccessAction actions, Guid target) =>
        DbAsync(async db =>
        {
            db.AccessEntries.Add(new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User,
                SubjectId = subject,
                Effect = effect,
                Domain = domain,
                Actions = actions,
                ScopeKind = AccessScopeKind.Object,
                ScopeFeatureId = domain == AccessDomain.Features ? target : null,
                ScopeId = domain == AccessDomain.Features ? null : target,
            });
            await db.SaveChangesAsync();
        });

    public async Task DbAsync(Func<SilexGisDbContext, Task> work)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        await work(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    public async Task<T> DbAsync<T>(Func<SilexGisDbContext, Task<T>> work)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    // ---- documents ------------------------------------------------------------------------------

    internal sealed record Stored(Guid FileId, Guid DocumentId);

    public async Task<Stored> AttachedDocumentAsync(string fileName, Guid feature, string? text = null, string role = "document")
    {
        var file = await UploadAsync(
            Owner, fileName, Encoding.UTF8.GetBytes(text ?? $"invented {fileName} {Guid.NewGuid():N}"), "text/plain");
        await AttachAsync(file, "feature", feature, role);
        return await OpenToEveryAccountAsync(file);
    }

    public async Task<Stored> AttachedPhotoAsync(Guid feature)
    {
        using var image = new MagickImage(MagickColors.SlateGray, 32, 32);
        image.Comment = $"invented {Guid.NewGuid()}";
        var file = await UploadAsync(Owner, $"photo-{Marker}.png", image.ToByteArray(MagickFormat.Png), "image/png");
        await AttachAsync(file, "feature", feature, "photoInterior");
        return await OpenToEveryAccountAsync(file);
    }

    public async Task<Guid> AttachAsync(Guid file, string entityType, Guid entityId, string role = "document") =>
        await CreatedIdAsync(await Owner.PostAsJsonAsync("/api/v1/attachments/", new
        {
            fileId = file,
            entityType,
            entityId,
            role,
            sortOrder = 0,
        }));

    public static async Task<Guid> UploadAsync(HttpClient client, string fileName, byte[] bytes, string mediaType)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new(mediaType);
        using var form = new MultipartFormDataContent { { content, "file", fileName } };
        return await CreatedIdAsync(await client.PostAsync("/api/v1/files/?allowDuplicate=true", form));
    }

    /// <summary>A document stored the way the survey and pipeline writers store one, tied to nothing.</summary>
    public async Task<Stored> StoredDocumentAsync(string name, string extension = ".lox")
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<IFileStore>();
        var bytes = Encoding.UTF8.GetBytes($"invented file {name} {Guid.NewGuid():N}");
        string path;
        await using (var content = new MemoryStream(bytes))
        {
            path = await store.SaveAsync(content, extension);
        }

        var created = scope.ServiceProvider.GetRequiredService<DocumentWriteService>().Create(
            new StoredContent(path, name + extension, "application/octet-stream", bytes.Length,
                Convert.ToHexStringLower(SHA256.HashData(bytes)), FileKind.Survey),
            $"{name} {Marker}",
            OwnerId,
            OwnerId);
        await db.SaveChangesAsync();
        return await OpenToEveryAccountAsync(created.File.Id);
    }

    /// <summary>
    /// Gives the document the audience every signed-in account falls inside, so that nothing but the
    /// cave's deny keeps it from anybody.
    /// </summary>
    public Task<Stored> OpenToEveryAccountAsync(Guid fileId) => DbAsync(async db =>
    {
        var documentId = await (from f in db.StoredFiles.AsNoTracking()
                                join v in db.DocumentVersions.AsNoTracking() on f.DocumentVersionId equals v.Id
                                where f.Id == fileId
                                select v.DocumentId).SingleAsync();
        await db.Documents.Where(d => d.Id == documentId)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.Visibility, Visibility.Authenticated));
        return new Stored(fileId, documentId);
    });

    /// <summary>A layer imported from an invented track and tied to the cave as the publishing writer ties one.</summary>
    public async Task<(Guid Id, Stored Source)> LayerOfTheCaveAsync()
    {
        const string gpx = """
            <?xml version="1.0" encoding="UTF-8"?>
            <gpx version="1.1" creator="test" xmlns="http://www.topografix.com/GPX/1/1">
              <wpt lat="45.61" lon="25.61"><name>Invented spring</name></wpt>
            </gpx>
            """;
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(gpx));
        content.Headers.ContentType = new("application/octet-stream");
        using var form = new MultipartFormDataContent { { content, "file", $"outline-{Marker}.gpx" } };
        var layer = await CreatedIdAsync(await Owner.PostAsync("/api/v1/geofiles", form));
        var file = await DbAsync(async db =>
        {
            await db.Geofiles.Where(g => g.Id == layer).ExecuteUpdateAsync(s => s
                .SetProperty(g => g.CaveFeatureId, Cave)
                .SetProperty(g => g.Visibility, Visibility.Authenticated));
            return await db.Geofiles.Where(g => g.Id == layer).Select(g => g.FileId).SingleAsync();
        });
        return (layer, await OpenToEveryAccountAsync(file));
    }

    /// <summary>A survey line of the cave, short and beside its entrance.</summary>
    public async Task<Guid> SurveyLineOfTheCaveAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var line = new Feature
        {
            Kind = FeatureKind.Centerline,
            Name = $"Invented survey line {Marker}",
            Geom = new GeometryFactory(new PrecisionModel(), 4326)
                .CreateMultiLineString([new LineString([new Coordinate(25.612, 45.612), new Coordinate(25.613, 45.613)])]),
            Visibility = Visibility.Authenticated,
            OwnerUserId = OwnerId,
        };
        await scope.ServiceProvider.GetRequiredService<FeatureWriteService>().CreateCenterlineAsync(
            line, new Centerline { CaveFeatureId = Cave, PathCount = 1, Source = CenterlineSource.Uploaded }, default);
        await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().SaveChangesAsync();
        return line.Id;
    }

    // ---- trips ----------------------------------------------------------------------------------

    /// <summary>A trip every signed-in account may read, about the given caves.</summary>
    public async Task<Guid> TripAsync(string title, params Guid[] caveIds) =>
        await CreatedIdAsync(await Owner.PostAsJsonAsync("/api/v1/trip-logs/", TripBody(title, caveIds)));

    public object TripBody(string title, params Guid[] caveIds) => new
    {
        title = $"{title} {Marker}",
        tripDate = "2026-07-02",
        caveIds,
        participants = new[] { new { newCaverName = $"Invented caver {Marker}" } },
        visibility = "authenticated",
    };

    /// <summary>The write-up the route builds, filed on its trip or camp and given every account's audience.</summary>
    public async Task<Stored> FiledReportAsync(string route)
    {
        var report = await ReadJsonAsync(await Owner.PostAsync(route, null));
        return await OpenToEveryAccountAsync(report.GetProperty("fileId").GetGuid());
    }

    // ---- people and answers ---------------------------------------------------------------------

    public async Task<(Guid Id, HttpClient Client)> UserAsync(string role, string tag)
    {
        var email = $"cdw-{tag}-{Guid.NewGuid():N}"[..20] + "@t.local";
        var id = await AuthHelper.CreateUserAsync(Factory, role, email);
        return (id, await AuthHelper.BearerClientAsync(Factory, email));
    }

    public static async Task<Guid> CreatedIdAsync(HttpResponseMessage response)
    {
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement.GetProperty("id").GetGuid();
    }

    public static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var payload = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.ShouldBeTrue($"{(int)response.StatusCode} {payload}");
        return JsonDocument.Parse(payload).RootElement;
    }

    /// <summary>The stable code of a refusal, or null when the answer carries none.</summary>
    public static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        var payload = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(payload) || payload[0] != '{')
        {
            return null;
        }

        var body = JsonDocument.Parse(payload).RootElement;
        return body.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String ? code.GetString() : null;
    }

    public void Dispose()
    {
        Factory.Dispose();
        try
        {
            if (Directory.Exists(filesRoot))
            {
                Directory.Delete(filesRoot, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}
