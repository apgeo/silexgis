// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The archive of an account's own data names what the account made and what it opened by the
/// names those records have today, so each name is given only while the account may still read the
/// record. What it may no longer read is still listed, as its kind and its date.
/// </summary>
/// <remarks>
/// Three accounts hold the same things — a cave, a file attached to it, a trip and a reading of
/// the file: one refused Read on the cave and the trip, one refused nothing, and a full
/// administrator refused exactly what the first is. So every name kept back from the first is
/// seen in the archive of the other two, over the same fixture. An account's archive goes to that
/// account alone, so there is no visitor to ask about.
/// </remarks>
public sealed class AccountExportReadabilityTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly string filesRoot;
    private readonly string tag = Guid.NewGuid().ToString("N")[..8];
    private long caveTypeId;

    public AccountExportReadabilityTests(PostgresFixture postgres)
    {
        filesRoot = Path.Combine(TestScratch.Root, $"silexgis-test-aer-{Guid.NewGuid():N}");
        factory = new SilexGisApiFactory(postgres.ConnectionString, new Dictionary<string, string?>
        {
            ["Files:Root"] = filesRoot,
            ["Keys:Path"] = Path.Combine(filesRoot, "keys"),
        });
    }

    public async ValueTask InitializeAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        caveTypeId = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().CaveTypes.Select(t => t.Id).FirstAsync();
    }

    [Fact]
    public async Task What_the_account_may_no_longer_read_is_its_kind_and_its_date_and_everything_else_is_whole()
    {
        var denied = await HolderAsync(GlobalRoles.Editor, "denied");
        var undenied = await HolderAsync(GlobalRoles.Editor, "undenied");
        var administrator = await HolderAsync(GlobalRoles.Admin, "admin");

        // Before any rule is written the first account's archive names everything too, so what goes
        // missing below goes missing because of the rules.
        await ExpectWholeAsync(denied);

        await DenyAsync(denied);
        await DenyAsync(administrator);

        await ExpectWholeAsync(undenied);
        await ExpectWholeAsync(administrator);

        var (content, reading) = await ExportAsync(denied);
        foreach (var text in new[] { content.GetRawText(), reading.GetRawText() })
        {
            foreach (var secret in Secrets(denied))
            {
                text.ShouldNotContain(secret, Case.Insensitive);
            }
        }

        // Still listed: that there was a cave, a file, a trip and a reading, and when.
        KindAndDate(content.GetProperty("features").EnumerateArray().ShouldHaveSingleItem(), "createdAt")
            .ShouldBe(nameof(FeatureKind.Cave));
        KindAndDate(content.GetProperty("tripLogs").EnumerateArray().ShouldHaveSingleItem(), "createdAt")
            .ShouldBe(nameof(TripLog));
        KindAndDate(content.GetProperty("files").EnumerateArray().ShouldHaveSingleItem(), "createdAt").ShouldBe("File");
        KindAndDate(reading.EnumerateArray().ShouldHaveSingleItem(), "at").ShouldBe(nameof(Document));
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
            Directory.Delete(filesRoot, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    // ---- helpers

    private sealed record Holder(Guid UserId, HttpClient Client, string Who, Guid Cave, Guid Trip, Guid File, Guid Document);

    private static string[] Secrets(Holder of) =>
    [
        $"cave of {of.Who}", $"trip of {of.Who}", $"file of {of.Who}",
        of.Cave.ToString(), of.Trip.ToString(), of.File.ToString(), of.Document.ToString(),
    ];

    /// <summary>The kind of an entry that holds its kind and its date and nothing else.</summary>
    private static string? KindAndDate(JsonElement entry, string date)
    {
        entry.EnumerateObject().Select(p => p.Name).ShouldBe(["kind", date], ignoreOrder: true);
        entry.GetProperty(date).GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddHours(-1));
        return entry.GetProperty("kind").GetString();
    }

    private async Task ExpectWholeAsync(Holder holder)
    {
        var (content, reading) = await ExportAsync(holder);
        var feature = content.GetProperty("features").EnumerateArray().ShouldHaveSingleItem(holder.Who);
        feature.GetProperty("id").GetGuid().ShouldBe(holder.Cave);
        feature.GetProperty("name").GetString().ShouldBe($"cave of {holder.Who} {tag}");
        var trip = content.GetProperty("tripLogs").EnumerateArray().ShouldHaveSingleItem(holder.Who);
        trip.GetProperty("id").GetGuid().ShouldBe(holder.Trip);
        trip.GetRawText().ShouldContain($"trip of {holder.Who} {tag}");
        var file = content.GetProperty("files").EnumerateArray().ShouldHaveSingleItem(holder.Who);
        file.GetProperty("id").GetGuid().ShouldBe(holder.File);
        file.GetProperty("originalName").GetString().ShouldBe($"file of {holder.Who} {tag}.txt");
        var read = reading.EnumerateArray().ShouldHaveSingleItem(holder.Who);
        read.GetProperty("documentId").GetGuid().ShouldBe(holder.Document);
        read.GetProperty("title").GetString().ShouldNotBeNullOrEmpty();
    }

    private async Task<Holder> HolderAsync(string role, string who)
    {
        var email = $"aer-{who}-{tag}@t.local";
        var userId = await AuthHelper.CreateUserAsync(factory, role, email);
        var client = await AuthHelper.BearerClientAsync(factory, email);
        var cave = await CreatedAsync(await client.PostAsJsonAsync("/api/v1/caves", new
        {
            name = $"cave of {who} {tag}",
            caveTypeId,
            visibility = "authenticated",
            locationProtected = false,
            explorationStatus = "Unknown",
            isShowCave = false,
        }));
        var trip = await CreatedAsync(await client.PostAsJsonAsync("/api/v1/trip-logs/", new
        {
            title = $"trip of {who} {tag}",
            tripDate = "2026-07-02",
            caveIds = Array.Empty<Guid>(),
            participants = new[] { new { newCaverName = $"Invented caver {who} {tag}" } },
            visibility = "authenticated",
        }));

        var bytes = new ByteArrayContent(Encoding.UTF8.GetBytes($"invented text {who} {tag}"));
        bytes.Headers.ContentType = new("text/plain");
        using var form = new MultipartFormDataContent { { bytes, "file", $"file of {who} {tag}.txt" } };
        var file = await CreatedAsync(await client.PostAsync("/api/v1/files/?allowDuplicate=true", form));
        await CreatedAsync(await client.PostAsJsonAsync("/api/v1/attachments/", new
        {
            fileId = file, entityType = "feature", entityId = cave, role = "document", sortOrder = 0,
        }));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var document = await (from f in db.StoredFiles
                              join v in db.DocumentVersions on f.DocumentVersionId equals v.Id
                              where f.Id == file
                              select v.DocumentId).SingleAsync();
        db.FileAccessEvents.Add(new FileAccessEvent
        {
            UserId = userId, DocumentId = document, FileId = file, At = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
        return new Holder(userId, client, who, cave, trip, file, document);
    }

    private async Task DenyAsync(Holder holder)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.AccessEntries.AddRange(
            new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User, SubjectId = holder.UserId, Effect = AccessEffect.Deny,
                Domain = AccessDomain.Features, Actions = AccessAction.Read,
                ScopeKind = AccessScopeKind.Object, ScopeFeatureId = holder.Cave,
            },
            new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User, SubjectId = holder.UserId, Effect = AccessEffect.Deny,
                Domain = AccessDomain.TripLogs, Actions = AccessAction.Read,
                ScopeKind = AccessScopeKind.Object, ScopeId = holder.Trip,
            });
        await db.SaveChangesAsync();
    }

    private async Task<(JsonElement Content, JsonElement Reading)> ExportAsync(Holder holder)
    {
        var requested = await holder.Client.PostAsync("/api/v1/me/data-export/", null);
        var body = await requested.Content.ReadAsStringAsync();
        requested.IsSuccessStatusCode.ShouldBeTrue(body);
        var exportId = JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid();
        long jobId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            jobId = await db.ProcessingJobs
                .Where(j => j.Kind == ProcessingJobKinds.AccountDataExport && j.RequestedBy == holder.UserId)
                .MaxAsync(j => j.Id);
        }

        await QueuedJob.RunAsync(factory.Services, jobId);
        var download = await holder.Client.GetAsync($"/api/v1/me/data-export/{exportId}/download");
        download.StatusCode.ShouldBe(HttpStatusCode.OK, await download.Content.ReadAsStringAsync());
        using var archive = new ZipArchive(await download.Content.ReadAsStreamAsync());
        return (await EntryAsync(archive, "content.json"), await EntryAsync(archive, "reading.json"));
    }

    private static async Task<JsonElement> EntryAsync(ZipArchive archive, string name)
    {
        using var reader = new StreamReader(archive.GetEntry(name)!.Open());
        return JsonDocument.Parse(await reader.ReadToEndAsync()).RootElement;
    }

    private static async Task<Guid> CreatedAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid();
    }
}
