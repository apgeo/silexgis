// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests.Support;

/// <summary>A share written straight into the tables over a link, its release and its publication.</summary>
public sealed record MadeShare(
    Guid CaveId, Guid ProjectId, PipelineRelease Release, PipelinePublication Publication, PipelineShare Share, string Token)
{
    public string Page => $"/api/v1/public/builds/{Token}";

    public string File(string slug) => $"/api/v1/public/builds/{Token}/files/{slug}";
}

/// <summary>
/// An installation that shares build files publicly, with an editor who makes caves and links and a
/// reader, for the tests of the public share routes. Shares, releases and publications are written
/// straight into the tables; every file is a few invented bytes, published as a download unless a
/// test says otherwise.
/// </summary>
public sealed class ShareWorld : IAsyncDisposable
{
    public const string Sha = "a1b2c3d4e5f60718293a4b5c6d7e8f9012345678";

    private ShareWorld(PipelineWriterKit kit) => Kit = kit;

    public PipelineWriterKit Kit { get; }

    public static async Task<ShareWorld> StartAsync(
        string connectionString, string label, IReadOnlyDictionary<string, string?>? settings = null)
    {
        var all = new Dictionary<string, string?> { ["Pipeline:PublicSharing"] = "true" };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            all[key] = value;
        }

        return new ShareWorld(await PipelineWriterKit.StartAsync(connectionString, label, all));
    }

    /// <summary>A client with no session.</summary>
    public HttpClient Public() => Kit.Factory.CreateClient();

    /// <summary>The plan of target <c>main</c>, a PDF published as a download.</summary>
    public static MadeUpOutput Plan(string words = "invented plan") =>
        new("main", "plan", "none", Encoding.UTF8.GetBytes(words), "plan.pdf");

    /// <summary>
    /// A cave, a link of it, a release of <paramref name="outputs"/> (the plan when none is given), its
    /// publication, and a share of every output listed — opened by a full administrator unless asked
    /// otherwise, and confirmed for the link's own cave.
    /// </summary>
    public async Task<MadeShare> ShareAsync(
        bool locationProtected = false,
        bool opened = true,
        Guid[]? releaseCaves = null,
        params MadeUpOutput[] outputs)
    {
        var caveId = await Kit.CaveAsync(locationProtected);
        var projectId = await Kit.LinkAsync(caveId);
        outputs = outputs.Length == 0 ? [Plan()] : outputs;
        var release = await ReleaseAsync(projectId, [caveId, .. releaseCaves ?? []], outputs);
        var publication = await PublishAsync(release);
        var (share, token) = await Kit.DbAsync(db => DataOutTestData.ShareAsync(
            db, publication, Kit.OwnerId, [.. outputs.Select(o => (o.TargetId, o.OutputId))],
            openedBy: opened ? Kit.OwnerId : null, coveredCaves: [caveId]));
        return new MadeShare(caveId, projectId, release, publication, share, token);
    }

    /// <summary>A release of the link, with the build that recorded it, held to <paramref name="caves"/>.</summary>
    public async Task<PipelineRelease> ReleaseAsync(Guid projectId, Guid[] caves, params MadeUpOutput[] outputs)
    {
        await using var scope = Kit.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var release = await PublishingTestData.ReleaseAsync(
            db, scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>(), projectId, outputs, coveredCaves: caves, commitSha: Sha);
        await ReleaseBuildTestData.BuildOfAsync(db, release);
        return release;
    }

    /// <summary>An applied publication of every target of the release.</summary>
    public Task<PipelinePublication> PublishAsync(PipelineRelease release) =>
        Kit.DbAsync(db => PublishingTestData.PublicationAsync(db, release, Kit.OwnerId));

    /// <summary>Protects a cave, or lifts its protection, straight in the table: both the mark and the derived column.</summary>
    public Task ProtectAsync(Guid caveId, bool on) => Kit.DbAsync(db => db.Features.IgnoreQueryFilters()
        .Where(f => f.Id == caveId)
        .ExecuteUpdateAsync(s => s.SetProperty(f => f.LocationProtected, on).SetProperty(f => f.IsProtectedEffective, on)));

    /// <summary>Puts a cave in the bin.</summary>
    public Task BinAsync(Guid caveId) => Kit.DbAsync(db => db.Features
        .Where(f => f.Id == caveId)
        .ExecuteUpdateAsync(s => s.SetProperty(f => f.DeletedAt, DateTimeOffset.UtcNow)));

    /// <summary>Purges a cave for good, as the bin's purge does: its rules first, then the row.</summary>
    public Task PurgeAsync(Guid caveId) => Kit.DbAsync(db => db.Database.ExecuteSqlRawAsync(
        "DELETE FROM access_entries WHERE scope_feature_id = {0}; DELETE FROM features WHERE id = {0}", caveId));

    /// <summary>Binds a target of the link to another cave.</summary>
    public Task BindAsync(Guid projectId, string targetId, Guid caveId) =>
        Kit.DbAsync(db => PublishingTestData.BindAsync(db, projectId, targetId, caveId, Kit.OwnerId));

    /// <summary>Unbinds a target from the cave it was bound to.</summary>
    public Task UnbindAsync(Guid projectId, string targetId) => Kit.DbAsync(db => db.PipelineProjectTargets
        .Where(t => t.PipelineProjectId == projectId && t.TargetId == targetId)
        .ExecuteDeleteAsync());

    /// <summary>Sets how the link publishes.</summary>
    public Task ModeAsync(Guid projectId, PipelinePublishMode mode) => Kit.DbAsync(db => db.PipelineProjects
        .Where(p => p.Id == projectId)
        .ExecuteUpdateAsync(s => s.SetProperty(p => p.PublishMode, mode)));

    /// <summary>Changes one share row as a test needs it.</summary>
    public Task ShareRowAsync(Guid shareId, Action<PipelineShare> change) => Kit.DbAsync(async db =>
    {
        var share = await db.PipelineShares.SingleAsync(s => s.Id == shareId);
        change(share);
        await db.SaveChangesAsync();
    });

    /// <summary>
    /// Everything an answer says but its <c>Date</c> header and its problem's trace id, which the
    /// house's Problem Details carry on every answer: status, every other header, and the body.
    /// </summary>
    public static async Task<string> FingerprintAsync(HttpResponseMessage response)
    {
        var headers = response.Headers
            .Concat(response.Content.Headers)
            .Where(h => !string.Equals(h.Key, "Date", StringComparison.OrdinalIgnoreCase))
            .Select(h => $"{h.Key.ToLowerInvariant()}: {string.Join(",", h.Value)}")
            .Order(StringComparer.Ordinal);
        var body = await response.Content.ReadAsStringAsync();
        if (body.Length > 0 && JsonNode.Parse(body) is JsonObject problem)
        {
            problem.Remove("traceId");
            body = problem.ToJsonString();
        }

        return $"{(int)response.StatusCode}\n{string.Join("\n", headers)}\n{body}";
    }

    /// <summary>The code of a problem answer.</summary>
    public static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.TryGetProperty("code", out var code)
            ? code.GetString()
            : null;

    /// <summary>A GET with headers of a test's choosing.</summary>
    public static Task<HttpResponseMessage> GetAsync(HttpClient client, string url, Action<HttpRequestHeaders> headers)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        headers(request.Headers);
        return client.SendAsync(request);
    }

    public ValueTask DisposeAsync() => Kit.DisposeAsync();
}
