// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// A cave, a repository linked to it and an account given Publish on it, over the stand-in writers:
/// releases are written into the tables, publications asked for through the route and applied by
/// running their job as the queue would.
/// </summary>
/// <remarks>Every account, cave, repository and file is invented.</remarks>
internal sealed class PublishingWorld : IAsyncDisposable
{
    private PublishingWorld(PipelineRightsWorld world, FakePublishing fakes, Guid caveId, Guid linkId)
    {
        World = world;
        Fakes = fakes;
        CaveId = caveId;
        LinkId = linkId;
    }

    public PipelineRightsWorld World { get; }

    public FakePublishing Fakes { get; }

    public Guid CaveId { get; }

    public Guid LinkId { get; }

    public IServiceProvider Services => World.Factory.Services;

    public HttpClient Publisher => World["publisher"].Client;

    public Guid PublisherId => World["publisher"].Id;

    public CountingFileStore FileStore => Services.GetRequiredService<CountingFileStore>();

    /// <summary>The files the file store holds, by their paths under its root.</summary>
    public IReadOnlyList<string> StoredFiles => FakePublishing.StoredFiles(World.FilesRoot);

    public static async Task<PublishingWorld> CreateAsync(string connectionString, Action<IServiceCollection>? configure = null)
    {
        var fakes = new FakePublishing();
        var world = await PipelineRightsWorld.CreateAsync(connectionString, configure: services =>
        {
            fakes.Register(services);
            configure?.Invoke(services);
        });
        await world.AddAsync("publisher", GlobalRoles.Editor);
        var caveId = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(caveId, world.Repository().Url)).GetProperty("id").GetGuid();
        (await world.GrantAsync("owner", "pipelineProject", linkId, (world["publisher"].Id, "read, share", "allow")))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        return new PublishingWorld(world, fakes, caveId, linkId);
    }

    /// <summary>A file's bytes, made up and different for each <paramref name="label"/>.</summary>
    public static byte[] Bytes(string label) => Encoding.UTF8.GetBytes($"invented file {label}");

    /// <summary>A release of the link with these outputs, its files in the build store.</summary>
    public Task<PipelineRelease> ReleaseAsync(params MadeUpOutput[] outputs) =>
        World.DbAsync(db => PublishingTestData.ReleaseAsync(db, Services.GetRequiredService<PipelineArtefactStore>(), LinkId, outputs, [CaveId]));

    /// <summary>Asks the route for a publication.</summary>
    public Task<HttpResponseMessage> AskAsync(
        int release, string[]? targets = null, bool rollback = false, string[]? acknowledge = null, HttpClient? client = null) =>
        (client ?? Publisher).PostAsJsonAsync(
            $"/api/v1/pipeline-projects/{LinkId}/publications",
            new { release, targets, rollback, acknowledge });

    /// <summary>Asks for a publication, expects it accepted, and answers its number.</summary>
    public async Task<int> AskAcceptedAsync(int release, string[]? targets = null, bool rollback = false, string[]? acknowledge = null)
    {
        var response = await AskAsync(release, targets, rollback, acknowledge);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("number").GetInt32();
    }

    /// <summary>Runs the job of publication <paramref name="number"/> once.</summary>
    public async Task<(PublishRunEnd End, Exception? Failure)> RunAsync(int number, CancellationToken ct = default) =>
        await PublishJob.RunAsync(Services, (await PublicationAsync(number)).JobId!.Value, ct);

    /// <summary>Asks for a publication and runs its job, expecting it to succeed; answers the publication as the route reads it.</summary>
    public async Task<JsonElement> PublishAsync(int release, string[]? targets = null, bool rollback = false, string[]? acknowledge = null)
    {
        var number = await AskAcceptedAsync(release, targets, rollback, acknowledge);
        var (end, failure) = await RunAsync(number);
        end.ShouldBe(PublishRunEnd.Succeeded, failure?.ToString());
        return await DetailAsync(number);
    }

    public async Task<JsonElement> DetailAsync(int number)
    {
        var response = await Publisher.GetAsync($"/api/v1/pipeline-projects/{LinkId}/publications/{number}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    public Task<PipelinePublication> PublicationAsync(int number) =>
        World.DbAsync(db => db.PipelinePublications.AsNoTracking().SingleAsync(p => p.PipelineProjectId == LinkId && p.Number == number));

    /// <summary>Per target, the number of the release Live holds.</summary>
    public async Task<IReadOnlyDictionary<string, int>> LiveAsync()
    {
        var live = await World.DbAsync(db => PipelinePublications.LiveAsync(db, LinkId, CancellationToken.None));
        return live.OrderBy(l => l.Key, StringComparer.Ordinal).ToDictionary(l => l.Key, l => l.Value.ReleaseNumber);
    }

    public Task<List<PipelineSlot>> SlotsAsync() =>
        World.DbAsync(db => db.PipelineSlots.AsNoTracking().Where(s => s.PipelineProjectId == LinkId)
            .OrderBy(s => s.TargetId).ThenBy(s => s.OutputId).ToListAsync());

    /// <summary>The actions of a publication's result, as (output, outcome, code).</summary>
    public static IReadOnlyList<(string Target, string Output, string Outcome, string? Code)> Actions(JsonElement publication) =>
        [.. publication.GetProperty("actions").EnumerateArray().Select(a => (
            a.GetProperty("targetId").GetString()!,
            a.GetProperty("outputId").GetString()!,
            a.GetProperty("outcome").GetString()!,
            a.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String ? code.GetString() : null))];

    /// <summary>Asks the mode route to set how the link's releases reach its cave.</summary>
    public Task<HttpResponseMessage> SetModeAsync(string mode, string[]? acknowledge = null, HttpClient? client = null) =>
        (client ?? Publisher).PutAsJsonAsync($"/api/v1/pipeline-projects/{LinkId}/publish-mode", new { mode, acknowledge });

    /// <summary>Sets the mode through the route, expecting it set.</summary>
    public async Task SetModeOkAsync(string mode, params string[] acknowledge)
    {
        var response = await SetModeAsync(mode, acknowledge);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    public Task<PipelineProject> LinkRowAsync() =>
        World.DbAsync(db => db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == LinkId));

    /// <summary>Changes the link's row as something outside the routes would: a poll, an account's removal.</summary>
    public Task UpdateLinkAsync(Action<PipelineProject> change) => World.DbAsync(async db =>
    {
        var project = await db.PipelineProjects.SingleAsync(p => p.Id == LinkId);
        change(project);
        await db.SaveChangesAsync();
    });

    /// <summary>Runs the follow-up of <paramref name="release"/> as its job would, and answers what it decided.</summary>
    public async Task<ReleaseFollowUpOutcome> FollowUpAsync(PipelineRelease release)
    {
        await using var scope = Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetServices<IProcessingJobHandler>().OfType<ReleaseFollowUpHandler>().Single();
        return await handler.FollowUpAsync(release.Id, CancellationToken.None);
    }

    /// <summary>The follow-up jobs queued for <paramref name="release"/> and not yet run.</summary>
    public Task<List<ProcessingJob>> QueuedFollowUpsAsync(PipelineRelease release) =>
        World.DbAsync(async db => (await db.ProcessingJobs.AsNoTracking()
                .Where(j => j.Kind == ProcessingJobKinds.PipelineReleaseFollowUp && j.Status == ProcessingJobStatus.Queued)
                .ToListAsync())
            .Where(j => JsonSerializer.Deserialize<ReleaseFollowUpPayload>(j.Payload, JsonSerializerOptions.Web)!.ReleaseId == release.Id)
            .ToList());

    /// <summary>The automatic publications of the link, oldest first.</summary>
    public Task<List<PipelinePublication>> AutomaticPublicationsAsync() =>
        World.DbAsync(db => db.PipelinePublications.AsNoTracking()
            .Where(p => p.PipelineProjectId == LinkId && p.Mode == PipelinePublicationMode.Automatic)
            .OrderBy(p => p.Number).ToListAsync());

    /// <summary>The notices of one template about this world's cave queued so far, oldest first.</summary>
    public Task<List<Notification>> NoticesAsync(string templateKey) =>
        World.DbAsync(db => db.Notifications.AsNoTracking()
            .Where(n => n.TemplateKey == templateKey && n.TargetId == CaveId).OrderBy(n => n.Id).ToListAsync());

    /// <summary>Who has been sent notices of one template, each as often as sent.</summary>
    public async Task<List<Guid>> ToldAsync(string templateKey) =>
        [.. (await NoticesAsync(templateKey)).Select(n => n.RecipientUserId).Order()];

    /// <summary>A rule giving <paramref name="actions"/> to the account on this link alone, written as a person would through the rules page.</summary>
    public Task AllowOnLinkAsync(Guid userId, AccessAction actions) => AllowAsync(userId, actions, AccessScopeKind.Object, LinkId);

    /// <summary>
    /// A rule giving <paramref name="actions"/> to the account on every link of the installation;
    /// removed when the world is, so it reaches no other test's link through the class's database.
    /// </summary>
    public Task AllowOnEveryLinkAsync(Guid userId, AccessAction actions) => AllowAsync(userId, actions, AccessScopeKind.All, null);

    private readonly List<long> everyLinkRules = [];

    private Task AllowAsync(Guid userId, AccessAction actions, AccessScopeKind scope, Guid? scopeId) => World.DbAsync(async db =>
    {
        var entry = new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User,
            SubjectId = userId,
            Effect = AccessEffect.Allow,
            Domain = AccessDomain.PipelineProjects,
            Actions = actions,
            ScopeKind = scope,
            ScopeId = scopeId,
            GrantedBy = World["owner"].Id,
        };
        db.AccessEntries.Add(entry);
        await db.SaveChangesAsync();
        if (scope == AccessScopeKind.All)
        {
            everyLinkRules.Add(entry.Id);
        }
    });

    public async ValueTask DisposeAsync()
    {
        if (everyLinkRules.Count > 0)
        {
            await World.DbAsync(db => db.AccessEntries.Where(e => everyLinkRules.Contains(e.Id)).ExecuteDeleteAsync());
        }

        await World.DisposeAsync();
    }
}
