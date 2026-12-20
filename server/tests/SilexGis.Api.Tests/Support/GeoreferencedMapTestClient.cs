// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Documents;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// What the tests of map sheets' files do through the routes: upload, read, wait for the drawing to
/// settle, replace a sheet's file, place a sheet by its corners — and put bytes into the file store
/// the way a route does, for a test that calls the service itself.
/// </summary>
internal static class GeoreferencedMapTestClient
{
    public static MultipartFormDataContent Form(string fileName, byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new(
            fileName.EndsWith(".pdf", StringComparison.Ordinal) ? "application/pdf"
            : fileName.EndsWith(".png", StringComparison.Ordinal) ? "image/png"
            : "image/tiff");
        return new MultipartFormDataContent { { content, "file", fileName } };
    }

    public static async Task<JsonElement> UploadAsync(HttpClient client, string fileName, byte[] bytes)
    {
        using var form = Form(fileName, bytes);
        var response = await client.PostAsync("/api/v1/georeferenced-maps/", form);
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, payload);
        return JsonDocument.Parse(payload).RootElement;
    }

    public static async Task<HttpResponseMessage> ReplaceAsync(HttpClient client, Guid id, string fileName, byte[] bytes)
    {
        using var form = Form(fileName, bytes);
        return await client.PostAsync($"/api/v1/georeferenced-maps/{id}/source", form);
    }

    public static async Task<JsonElement> GetAsync(HttpClient client, Guid id)
    {
        var response = await client.GetAsync($"/api/v1/georeferenced-maps/{id}");
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        return JsonDocument.Parse(payload).RootElement;
    }

    /// <summary>Waits until the map's jobs have settled and asserts where they settled.</summary>
    public static async Task<JsonElement> WaitAsync(HttpClient client, Guid id, string expected)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(90);
        while (true)
        {
            var map = await GetAsync(client, id);
            var status = map.GetProperty("status").GetString();
            if (status is "ready" or "failed" or "unplaced")
            {
                status.ShouldBe(expected, map.ToString());
                return map;
            }

            DateTimeOffset.UtcNow.ShouldBeLessThan(deadline, "the sheet's job did not finish in time");
            await Task.Delay(250);
        }
    }

    /// <summary>Places the sheet by its four corners in longitude and latitude.</summary>
    public static async Task<JsonElement> PlaceAsync(HttpClient client, Guid id, double west, double north, double east, double south)
    {
        var response = await client.PutAsJsonAsync($"/api/v1/georeferenced-maps/{id}/placement", new
        {
            version = 1,
            transformation = "affine",
            crs = "EPSG:4326",
            gcps = new object[]
            {
                new { u = 0.0, v = 0.0, x = west, y = north, label = "NW" },
                new { u = 1.0, v = 0.0, x = east, y = north, label = "NE" },
                new { u = 1.0, v = 1.0, x = east, y = south, label = "SE" },
                new { u = 0.0, v = 1.0, x = west, y = south, label = "SW" },
            },
        });
        var payload = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, payload);
        return JsonDocument.Parse(payload).RootElement;
    }

    /// <summary>Writes <paramref name="bytes"/> into the application's file store as a route would.</summary>
    public static async Task<StoredContent> StoreAsync(IServiceProvider services, byte[] bytes, string fileName)
    {
        var store = services.GetRequiredService<IFileStore>();
        string path;
        using (var stream = new MemoryStream(bytes))
        {
            path = await store.SaveAsync(stream, Path.GetExtension(fileName));
        }

        var pdf = fileName.EndsWith(".pdf", StringComparison.Ordinal);
        return new StoredContent(
            path,
            fileName,
            pdf ? "application/pdf" : "image/png",
            bytes.Length,
            Convert.ToHexStringLower(SHA256.HashData(bytes)),
            pdf ? FileKind.Document : FileKind.Image);
    }
}
