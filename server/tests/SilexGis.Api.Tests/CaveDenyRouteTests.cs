// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Features;

namespace SilexGis.Api.Tests;

/// <summary>
/// Every route addressed by a cave, a part of one, or a document, layer or map sheet that belongs
/// to one, asked by an editor whom the cave is denied to: each answers that there is no such thing,
/// or that it is not theirs. The routes are read from the running application, so one added later
/// is asked too, and has to refuse or be named below with the reason it need not.
/// </summary>
/// <remarks>
/// <para>
/// A refusal alone proves little: a request that is wrong in itself is refused to everybody. So the
/// cave's owner sends the same requests afterwards, and each has to be answered differently — again
/// unless the route is named below. What is deleted is deleted last, and the cave after the rest.
/// </para>
/// <para>
/// What this does not see is a route that names the cave somewhere other than its address: in its
/// body, or through a trip or a repository. Those have tests of their own.
/// </para>
/// </remarks>
public sealed class CaveDenyRouteTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Prefix = "/api/v1/";

    /// <summary>Routes that answer the denied person, and why that is right.</summary>
    private static readonly Dictionary<string, string> Answered = new(StringComparer.Ordinal)
    {
        ["GET survey-models/{id}/stations"] = EmptyPage,
        ["GET survey-models/{id}/shots"] = EmptyPage,
    };

    /// <summary>Routes the owner is refused in the same words here, and why the refusal still stands.</summary>
    private static readonly Dictionary<string, string> SameForTheOwner = new(StringComparer.Ordinal)
    {
        ["GET files/{id}/content"] = SignedAddress,
        ["GET files/{id}/thumbnail"] = SignedAddress,
        ["GET files/{id}/pages/{page}/render"] = SignedAddress,
        ["GET files/{id}/pages/{page}/text"] = SignedAddress,
        ["GET survey-models/{id}/tiles/{path}"] = "the invented model has no tiles, and the route asks for the model first",
        ["GET features/{id}/passages-beneath"] = "asked of a feature that is not a cave's own part, and answered alike for every other",
        ["PUT photos/{documentId}/public"] = "the public gallery is a full administrator's",
        ["GET features/{id}/morphometry"] = "an entrance has no outline to measure, and only a feature the caller may read is measured",
    };

    private const string EmptyPage =
        "a survey withheld answers one empty page whatever was asked, so nothing about it can be told apart";

    private const string SignedAddress =
        "opened by the signed address a readable document carries, never by an account";

    /// <summary>What a route reads from its query rather than its body.</summary>
    private static readonly Dictionary<string, string> Queries = new(StringComparer.Ordinal)
    {
        ["GET geofiles/{id}/export"] = "?format=geojson",
        ["GET survey-models/{surveyModelId}/tracked-trips/replay"] = "?tripLogIds=" + Guid.Empty,
        ["PUT photos/{documentId}/public"] = "?published=true",
    };

    private CaveDenyWorld world = null!;
    private readonly Dictionary<string, Guid> targets = new(StringComparer.Ordinal);
    private Guid depthPlace;
    private Guid comment;
    private Guid picture;

    public async ValueTask InitializeAsync() => world = await CaveDenyWorld.CreateAsync(
        postgres.ConnectionString, settings: new Dictionary<string, string?> { ["Pipeline:Enabled"] = "true" });

    public ValueTask DisposeAsync()
    {
        world.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Every_route_addressed_by_something_of_the_cave_refuses_a_person_it_is_denied_to()
    {
        await MakeOneOfEachAsync();
        var routes = Routes();
        routes.Count.ShouldBeGreaterThan(120, "the routes were not read from the application");

        var bodies = Bodies();
        bodies.Keys.Except(routes.Select(r => r.Key)).ShouldBeEmpty("a body for a route that is not there");
        Answered.Keys.Concat(SameForTheOwner.Keys).Except(routes.Select(r => r.Key)).ShouldBeEmpty("a reason for a route that is not there");

        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        List<string> wrong = [];
        foreach (var route in routes)
        {
            var (status, said) = await SendAsync(world.DeniedEditor, route, bodies);
            refused[route.Key] = said;
            if (status is not (HttpStatusCode.NotFound or HttpStatusCode.Forbidden) && !Answered.ContainsKey(route.Key))
            {
                wrong.Add($"{route.Key} answered the denied editor: {said}");
            }
        }

        foreach (var route in routes)
        {
            var (_, said) = await SendAsync(world.Owner, route, bodies);
            if (said == refused[route.Key] && !SameForTheOwner.ContainsKey(route.Key) && !Answered.ContainsKey(route.Key))
            {
                wrong.Add($"{route.Key} says the same to the owner: {said}");
            }
        }

        wrong.ShouldBeEmpty(string.Join('\n', wrong));
    }

    private sealed record Route(string Key, string Method, string Path);

    /// <summary>The routes whose first segment names one of the things made here and whose second is its id.</summary>
    private List<Route> Routes() =>
    [
        .. world.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(method => (Method: method, Pattern: "/" + (e.RoutePattern.RawText ?? string.Empty).Trim('/'))))
            .Where(r => r.Pattern.StartsWith(Prefix, StringComparison.Ordinal))
            .Select(r => (r.Method, r.Pattern, Segments: r.Pattern[Prefix.Length..].Split('/')))
            .Where(r => r.Segments.Length > 1 && targets.ContainsKey(r.Segments[0]) && r.Segments[1].StartsWith('{'))
            .Select(r => new Route(
                $"{r.Method} {string.Join('/', r.Segments.Select(s => s.StartsWith('{') ? $"{{{s.Trim('{', '}', '*').Split(':')[0]}}}" : s))}",
                r.Method,
                Prefix + string.Join('/', r.Segments.Select((s, i) => i switch
                {
                    1 => targets[r.Segments[0]].ToString(),
                    _ when s.StartsWith('{') => Value(r.Segments, i),
                    _ => s,
                }))))
            .DistinctBy(r => r.Key)
            .OrderBy(r => r.Method switch { "GET" => 0, "PUT" => 1, "POST" => 2, _ => 3 })
            .ThenByDescending(r => r.Path.Split('/').Length)
            .ThenBy(r => r.Key.StartsWith("DELETE caves", StringComparison.Ordinal))
            .ThenBy(r => r.Key, StringComparer.Ordinal),
    ];

    /// <summary>What stands for the other parameters of an address: a real thing where one was made.</summary>
    private string Value(string[] segments, int index) => (segments[0], segments[index - 1]) switch
    {
        ("caves", "depth-places") => depthPlace.ToString(),
        ("caves", "external-ids") => "grottocenter",
        ("caves", "closest-approach") => world.OtherCave.ToString(),
        ("documents", "comments") => comment.ToString(),
        ("albums", "items") => picture.ToString(),
        (_, "pages") => "1",
        (_, "tiles") => "tileset.json",
        _ => Guid.NewGuid().ToString(),
    };

    private static async Task<(HttpStatusCode Status, string Said)> SendAsync(
        HttpClient client, Route route, Dictionary<string, Func<HttpContent>> bodies)
    {
        using var request = new HttpRequestMessage(
            new HttpMethod(route.Method), route.Path + Queries.GetValueOrDefault(route.Key));
        if (route.Method is "PUT" or "POST" or "PATCH")
        {
            request.Content = bodies.TryGetValue(route.Key, out var body) ? body() : JsonContent.Create(new { });
        }

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        var code = response.IsSuccessStatusCode ? null : await CaveDenyWorld.CodeAsync(response);
        return (response.StatusCode, $"{(int)response.StatusCode} {code}".TrimEnd());
    }

    // ---- one of each ------------------------------------------------------------------------------

    private async Task MakeOneOfEachAsync()
    {
        var document = await world.AttachedDocumentAsync("invented.txt", world.Cave);
        var attached = await world.AttachedDocumentAsync("attached.txt", world.Cave);
        var filed = await world.AttachedDocumentAsync("filed.txt", world.Cave);
        var annotated = await world.AttachedDocumentAsync("annotated.txt", world.Cave);
        var photo = await world.AttachedPhotoAsync(world.Cave);
        picture = photo.DocumentId;
        var (layer, _) = await world.LayerOfTheCaveAsync();
        var model = await world.StoredDocumentAsync("model");
        var sheet = await world.StoredDocumentAsync("sheet", ".png");
        var source = await world.StoredDocumentAsync("source", ".th");
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGis.Infrastructure.Persistence.SilexGisDbContext>();

        var line = new Feature
        {
            Kind = FeatureKind.Centerline,
            Name = $"Invented survey line {world.Marker}",
            Geom = new GeometryFactory(new PrecisionModel(), 4326)
                .CreateMultiLineString([new LineString([new Coordinate(25.612, 45.612), new Coordinate(25.613, 45.613)])]),
            Visibility = Visibility.Authenticated,
            OwnerUserId = world.OwnerId,
        };
        await scope.ServiceProvider.GetRequiredService<FeatureWriteService>().CreateCenterlineAsync(
            line, new Centerline { CaveFeatureId = world.Cave, PathCount = 1, Source = CenterlineSource.Uploaded }, default);

        // The figures over the ground take the right to read the terrain, which nobody here holds by
        // their role: given to both, so that what tells them apart is the cave.
        foreach (var person in new[] { world.OwnerId, world.DeniedEditorId })
        {
            db.AccessEntries.Add(new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User,
                SubjectId = person,
                Effect = AccessEffect.Allow,
                Domain = AccessDomain.Terrain,
                Actions = AccessAction.Read,
                ScopeKind = AccessScopeKind.All,
            });
        }

        // An entrance of its own for the routes over any feature: the other one is deleted by its own.
        var second = await CaveDenyWorld.CreatedIdAsync(await world.Owner.PostAsJsonAsync($"/api/v1/caves/{world.Cave}/entrances", new
        {
            name = $"Invented second entrance {world.Marker}",
            entranceTypeId = world.EntranceTypeId,
            isMain = false,
            geom = new { type = "Point", coordinates = new[] { 25.6125, 45.6125 } },
            positionQuality = "gps",
        }));

        var surveyModel = new SurveyModel
        {
            CaveFeatureId = world.Cave, Name = $"Invented model {world.Marker}", FileId = model.FileId,
            Format = SurveyModelFormat.Lox, Status = SurveyModelStatus.Ready,
        };
        var surveySource = new SurveySource
        {
            CaveFeatureId = world.Cave, DocumentId = source.DocumentId, Name = "Invented source", OriginalFileName = "invented.th",
        };
        var map = new GeoreferencedMap
        {
            Name = $"Invented sheet {world.Marker}", FileId = sheet.FileId, OwnerUserId = world.OwnerId,
            CaveFeatureId = world.Cave, Visibility = Visibility.Authenticated,
        };
        var place = new CaveDepthPlace { CaveFeatureId = world.Cave, DepthM = 12, ViewerStationName = "a.1" };
        var remark = new DocumentComment { DocumentId = document.DocumentId, Body = "An invented remark.", AuthorId = world.DeniedEditorId };
        db.AddRange(surveyModel, surveySource, map, place, remark);
        await db.SaveChangesAsync();
        depthPlace = place.Id;
        comment = remark.Id;

        targets["caves"] = world.Cave;
        targets["cave-entrances"] = world.Entrance;
        targets["features"] = second;
        targets["centerlines"] = line.Id;
        targets["survey-models"] = surveyModel.Id;
        targets["survey-sources"] = surveySource.Id;
        targets["documents"] = document.DocumentId;
        targets["annotated-texts"] = annotated.DocumentId;
        targets["files"] = filed.FileId;
        targets["attachments"] = await db.Attachments.Where(a => a.FileId == attached.FileId).Select(a => a.Id).SingleAsync();
        targets["photos"] = photo.DocumentId;
        targets["geofiles"] = layer;
        targets["georeferenced-maps"] = map.Id;
    }

    /// <summary>A request each route would accept from the owner, so that what refuses it is the person.</summary>
    private Dictionary<string, Func<HttpContent>> Bodies()
    {
        var placement = new
        {
            version = 1,
            transformation = "affine",
            crs = "EPSG:4326",
            gcps = Array.Empty<object>(),
            mask = (object?)null,
        };
        return new(StringComparer.Ordinal)
        {
            ["PUT caves/{id}"] = Json(world.CaveBody("Invented cave")),
            ["POST caves/{caveId}/entrances"] = Json(world.EntranceBody()),
            ["PUT cave-entrances/{id}"] = Json(world.EntranceBody()),
            ["POST caves/{caveId}/survey-models"] = Upload("model.lox"),
            ["POST caves/{caveId}/survey-sources"] = Upload("source.th"),
            ["POST caves/{caveId}/centerlines"] = Upload("line.geojson"),
            ["PUT caves/{caveId}/external-ids/{system}"] = Json(new { value = "12345" }),
            ["PUT caves/{caveId}/depth-places"] = Json(new { depthM = 12.5, stationName = "a.2", placeLabel = "Invented place", note = (string?)null }),
            ["PUT caves/{id}/level-bands"] = Json(new { bands = new[] { new { fromM = 600, toM = 640, label = "Invented level" } }, note = (string?)null }),
            ["POST caves/{caveId}/karst-analyses"] = Json(new { kind = "fractal-dimension", parameters = (object?)null, confirmed = false }),
            ["POST caves/{caveId}/pipeline-projects"] = Json(new
            {
                name = "Invented project",
                repositoryUrl = "https://git.example.org/invented/cave.git",
                branch = "main",
                username = (string?)null,
                token = (string?)null,
                clearToken = false,
                watching = false,
                definition = new { },
            }),
            ["PUT survey-models/{id}"] = Json(new { name = "Invented model", description = (string?)null, surveyedAt = (string?)null }),
            ["PUT survey-models/{id}/placement"] = Json(new { sourceEpsg = (int?)null, originLongitude = 25.61, originLatitude = 45.61, originHeightM = 700 }),
            ["PUT survey-models/{id}/estimated-passages"] = Json(new { enabled = true, diameterM = 1.5, color = "#808080" }),
            ["PUT survey-models/{id}/scan-placement"] = Json(new { longitude = 25.61, latitude = 45.61, heightM = 700, headingDeg = 0 }),
            ["PUT survey-models/{id}/scan-placement/control-points"] = Json(new
            {
                pairs = new[] { 0, 1, 2 }.Select(i => new { scanX = i, scanY = i * i, scanZ = 0, station = $"a.{i}" }),
                fitTilt = false,
            }),
            ["PUT centerlines/{id}"] = Json(new { name = "Invented line", description = (string?)null, surveyModelId = (Guid?)null, isDefault = true }),
            ["PUT features/{id}"] = Json(new
            {
                name = "Invented entrance",
                featureTypeId = 1,
                geometry = new { type = "Point", coordinates = new[] { 25.6, 45.6 } },
                description = (string?)null,
                properties = (object?)null,
                locationProtected = false,
                cavingGroupId = (Guid?)null,
                visibility = "authenticated",
            }),
            ["PUT features/{id}/parents"] = Json(new { parents = new[] { new { parentId = world.OtherCave, isPrimary = true } } }),
            ["PUT features/{id}/links"] = Json(new { links = Array.Empty<object>() }),
            ["POST features/{id}/shares"] = Json(new { mode = "public", includeSubtree = true }),
            ["POST features/{id}/position-from-photo"] = Json(new { fileId = targets["files"] }),
            ["PUT geofiles/{id}"] = Json(new { name = "Invented layer", description = (string?)null, style = (object?)null, cavingGroupId = (Guid?)null, visibility = "authenticated" }),
            ["POST geofiles/{id}/file"] = Upload("outline-again.gpx"),
            ["PUT geofiles/{geofileId}/import/session"] = Json(new { options = new { }, decisions = new { } }),
            ["POST geofiles/{geofileId}/import/preview"] = Json(new { options = new { } }),
            ["POST geofiles/{geofileId}/import/commit"] = Json(new { options = new { }, selection = new[] { 0 }, decisions = new { }, withoutReview = false }),
            ["PUT files/{id}"] = Json(new { documentDate = (string?)null }),
            ["PUT files/{id}/position"] = Json(new { position = new[] { 25.6, 45.6 }, replaceRecordedFix = true }),
            ["POST files/{id}/versions"] = Upload("invented.txt"),
            ["PUT documents/{id}"] = Json(new
            {
                title = "Invented title",
                documentTypeId = (long?)null,
                metadata = (object?)null,
                visibility = "authenticated",
                cavingGroupId = (Guid?)null,
                language = (string?)null,
            }),
            ["PUT annotated-texts/{documentId}"] = Json(new { blocks = new[] { new { type = "p", text = "Invented." } } }),
            ["POST documents/{documentId}/comments"] = Json(new
            {
                parentId = (Guid?)null,
                body = "Invented remark.",
                anchorKind = "whole",
                anchor = (object?)null,
                anchorFileId = (Guid?)null,
            }),
            ["PUT documents/{documentId}/comments/{id}"] = Json(new { body = "Another invented remark." }),
            ["PUT attachments/{id}"] = Json(new { role = "document", caption = "Invented", sortOrder = 0 }),
            ["PUT photos/{documentId}/credit"] = Json(new
            {
                photographerCaverId = (Guid?)null,
                photographerName = "Invented Person",
                caption = (string?)null,
                licenceCode = (string?)null,
                placeName = (string?)null,
            }),
            ["PUT georeferenced-maps/{id}"] = Json(new
            {
                name = "Invented sheet",
                description = (string?)null,
                mapKind = "caveMap",
                minZoom = (int?)null,
                maxZoom = (int?)null,
                attribution = (string?)null,
                defaultOpacity = 1,
                caveFeatureId = (Guid?)null,
                cavingGroupId = (Guid?)null,
                visibility = "authenticated",
            }),
            ["POST georeferenced-maps/{id}/render"] = Json(new { page = (int?)null, layers = (string[]?)null, dpi = (int?)null, allLayers = false }),
            ["POST georeferenced-maps/{id}/source"] = Upload("sheet.png"),
            ["PUT georeferenced-maps/{id}/placement"] = Json(placement),
            ["POST georeferenced-maps/{id}/placement/preview"] = Json(placement),
        };
    }

    private static Func<HttpContent> Json(object body) => () => JsonContent.Create(body);

    private static Func<HttpContent> Upload(string fileName) => () =>
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes($"invented {fileName} {Guid.NewGuid():N}"));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return new MultipartFormDataContent { { content, "file", fileName } };
    };
}
