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
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// A public share fixed to one published version: chosen when it is made and never changed, it keeps
/// serving that version's files whatever is published later, says that a newer version exists without
/// pointing at it, and closes on everything that closes a share that follows the newest.
/// </summary>
public sealed class PipelineShareFixedVersionTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PipelineRightsWorld world = null!;
    private HttpClient anonymous = null!;
    private Guid caveId;
    private Guid linkId;

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(
            postgres.ConnectionString, settings: new Dictionary<string, string?> { ["Pipeline:PublicSharing"] = "true" });
        await world.AddAsync("publisher", GlobalRoles.Viewer);
        anonymous = world.Anonymous;
        caveId = await world.CreateCaveAsync();
        linkId = (await world.LinkAsync(caveId, world.Repository().Url)).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId, (world["publisher"].Id, "read, share"));
        await world.GrantOnCaveAsync(caveId, (world["publisher"].Id, "read, share, viewExactLocation", "allow"));
    }

    public async ValueTask DisposeAsync()
    {
        anonymous.Dispose();
        await world.DisposeAsync();
    }

    [Fact]
    public async Task It_keeps_serving_its_version_and_says_that_a_newer_one_exists_without_pointing_at_it()
    {
        var first = await PublishAsync("the first plan");
        var (_, token) = await OpenedAsync(first.Number);
        var (_, following) = await OpenedAsync(null);
        var page = await PageAsync(token);
        page.GetProperty("fixed").GetProperty("newerExists").GetBoolean().ShouldBeFalse();
        page.GetProperty("fixed").GetProperty("releaseNumber").GetInt32().ShouldBe(1);
        page.GetProperty("fixed").EnumerateObject().Select(p => p.Name).Order().ShouldBe(["newerExists", "publishedAt", "releaseNumber"]);
        (await PageAsync(following)).GetProperty("fixed").ValueKind.ShouldBe(JsonValueKind.Null);

        await PublishAsync("the second plan");
        var sha = await world.DbAsync(db => db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.OutputId == "plan").OrderByDescending(o => o.Id).Select(o => o.Sha256).FirstAsync());

        (await anonymous.GetStringAsync(File(token))).ShouldBe("the first plan");
        (await anonymous.GetStringAsync(File(following))).ShouldBe("the second plan");
        page = await PageAsync(token);
        page.GetProperty("fixed").GetProperty("newerExists").GetBoolean().ShouldBeTrue();
        page.GetProperty("items")[0].GetProperty("releaseNumber").GetInt32().ShouldBe(1);
        page.GetRawText().ShouldNotContain(sha, Case.Insensitive, "nothing of the newer version is on the page");
    }

    [Fact]
    public async Task Going_back_to_the_older_release_is_a_later_publication_and_no_newer_version()
    {
        var first = await PublishAsync("the first plan");
        await PublishAsync("the second plan");
        var (_, token) = await OpenedAsync(first.Number);
        (await PageAsync(token)).GetProperty("fixed").GetProperty("newerExists").GetBoolean().ShouldBeTrue();

        await world.DbAsync(async db => await PublishingTestData.PublicationAsync(
            db, await db.PipelineReleases.SingleAsync(r => r.Id == first.PipelineReleaseId), world["owner"].Id));

        (await PageAsync(token)).GetProperty("fixed").GetProperty("newerExists").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task The_dialog_offers_the_versions_and_the_files_of_the_one_asked_for()
    {
        var first = await PublishAsync("the first plan");
        var second = await PublishAsync("the second plan", withModel: false);
        var publisher = world["publisher"].Client;

        var newest = await publisher.GetFromJsonAsync<JsonElement>($"{Shares}/options");
        newest.GetProperty("versions").EnumerateArray().Select(v => v.GetProperty("publication").GetInt32()).ShouldBe([second.Number, first.Number]);
        newest.GetProperty("versions")[0].EnumerateObject().Select(p => p.Name).Order().ShouldBe(["publication", "publishedAt", "releaseNumber"]);
        Outputs(newest).ShouldBe(["plan"]);
        var older = await publisher.GetFromJsonAsync<JsonElement>($"{Shares}/options?publication={first.Number}");
        Outputs(older).ShouldBe(["model", "plan"]);
        older.GetProperty("outputs")[0].GetProperty("latestReleaseNumber").GetInt32().ShouldBe(1);

        (await PipelineRightsWorld.CodeAsync(await publisher.GetAsync($"{Shares}/options?publication=99"))).ShouldBe(DataOutCodes.Share.VersionNotAvailable);
    }

    [Fact]
    public async Task A_version_that_was_not_applied_or_whose_files_are_gone_is_not_offered_and_not_accepted()
    {
        var gone = await PublishAsync("the first plan", withModel: false);
        var failed = await PublishAsync("never applied", status: PipelinePublicationStatus.Failed);
        await PublishAsync("the newest plan");
        await world.DbAsync(db => db.PipelineRuns.Where(r => r.ReleaseId == gone.PipelineReleaseId).ExecuteDeleteAsync());

        var versions = (await world["publisher"].Client.GetFromJsonAsync<JsonElement>($"{Shares}/options"))
            .GetProperty("versions").EnumerateArray().Select(v => v.GetProperty("publication").GetInt32()).ToList();
        versions.ShouldNotContain(gone.Number);
        versions.ShouldNotContain(failed.Number);
        foreach (var number in new[] { gone.Number, failed.Number, 99 })
        {
            await RefusedAsync(await PostAsync(Request(number)), HttpStatusCode.Conflict, DataOutCodes.Share.VersionNotAvailable);
        }

        (await PostAsync(Request(0))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_file_the_version_did_not_publish_cannot_be_listed()
    {
        var older = await PublishAsync("the first plan", withModel: false);
        var newer = await PublishAsync("the second plan");
        await RefusedAsync(await PostAsync(Request(older.Number, "model")), HttpStatusCode.UnprocessableEntity, DataOutCodes.Share.ItemNotPublished);

        // Withheld from the cave by that publication: in its release, never published.
        await world.DbAsync(db => db.PipelinePublicationOutputs
            .Where(o => o.PipelinePublicationId == newer.Id && o.OutputId == "model")
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Outcome, PipelinePublishOutcome.Withheld)));
        await RefusedAsync(await PostAsync(Request(newer.Number, "model")), HttpStatusCode.UnprocessableEntity, DataOutCodes.Share.ItemNotPublished);
    }

    [Fact]
    public async Task The_choice_is_made_once_and_a_change_that_sends_another_is_refused()
    {
        var first = await PublishAsync("the first plan");
        var second = await PublishAsync("the second plan");
        var (fixedId, token) = await OpenedAsync(first.Number);
        var (followingId, _) = await OpenedAsync(null);

        foreach (var (share, version) in new (Guid, int?)[] { (fixedId, second.Number), (fixedId, null), (followingId, first.Number) })
        {
            await RefusedAsync(await PutAsync(share, Request(version)), HttpStatusCode.Conflict, DataOutCodes.Share.VersionFixed);
        }

        (await PutAsync(fixedId, Request(first.Number))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await anonymous.GetStringAsync(File(token))).ShouldBe("the first plan");
    }

    [Fact]
    public async Task Its_managers_and_the_administrators_see_which_version_it_is_and_the_link_counts_it()
    {
        var first = await PublishAsync("the first plan");
        var (shareId, _) = await OpenedAsync(first.Number);
        await OpenedAsync(null);
        await PublishAsync("the second plan");

        var listed = (await world["publisher"].Client.GetFromJsonAsync<JsonElement>(Shares)).GetProperty("shares").EnumerateArray().ToList();
        var version = listed.Single(s => s.GetProperty("id").GetGuid() == shareId).GetProperty("version");
        version.GetProperty("publication").GetInt32().ShouldBe(first.Number);
        version.GetProperty("newerExists").GetBoolean().ShouldBeTrue();
        listed.Single(s => s.GetProperty("id").GetGuid() != shareId).GetProperty("version").ValueKind.ShouldBe(JsonValueKind.Null);
        var admin = (await world["admin"].Client.GetFromJsonAsync<JsonElement>(ShareOpening.AdminShares)).GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("shareId").GetGuid() == shareId);
        admin.GetProperty("share").GetProperty("version").GetProperty("releaseNumber").GetInt32().ShouldBe(1);

        var link = (await world["publisher"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{caveId}/pipeline-projects")).EnumerateArray().Single();
        link.GetProperty("shares").GetProperty("live").GetInt32().ShouldBe(2);
        link.GetProperty("shares").GetProperty("fixed").GetInt32().ShouldBe(1);
        var audit = await world.DbAsync(db => db.AuditEntries.AsNoTracking()
            .SingleAsync(a => a.Action == AuditActions.PipelineShareChanged && a.EntityId == shareId.ToString()));
        JsonDocument.Parse(audit.Changes!).RootElement.GetProperty("publication").GetInt32().ShouldBe(first.Number);
    }

    [Fact]
    public async Task Everything_that_closes_a_share_closes_it()
    {
        var first = await PublishAsync("the first plan");
        await PublishAsync("the second plan");
        var (shareId, token) = await OpenedAsync(first.Number);

        await ProtectAsync(true);
        await ClosedAsync(token, "a cave protected since");
        await ProtectAsync(false);
        await ModeAsync(PipelinePublishMode.EveryBuild);
        await ClosedAsync(token, "publishing every build");
        await ModeAsync(PipelinePublishMode.Manual);
        var other = await world.CreateCaveAsync();
        await world.DbAsync(db => PublishingTestData.BindAsync(db, linkId, "south", other, world["owner"].Id));
        await ClosedAsync(token, "another cave linked");
        await world.DbAsync(db => db.PipelineProjectTargets.Where(t => t.PipelineProjectId == linkId && t.TargetId == "south").ExecuteDeleteAsync());
        (await anonymous.GetStringAsync(File(token))).ShouldBe("the first plan", "each of those undone, it is open again");
        await world.DbAsync(db => db.PipelineShares.Where(s => s.Id == shareId).ExecuteUpdateAsync(s => s.SetProperty(x => x.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1))));
        await ClosedAsync(token, "its end date passed");
        await world.DbAsync(db => db.PipelineShares.Where(s => s.Id == shareId).ExecuteUpdateAsync(s => s.SetProperty(x => x.ExpiresAt, (DateTimeOffset?)null)));
        await world["owner"].Client.DeleteAsync($"{Shares}/{shareId}");
        await ClosedAsync(token, "withdrawn");
    }

    [Fact]
    public async Task A_protected_cave_its_version_was_published_over_has_to_be_named_though_the_newest_has_nothing_of_it()
    {
        var other = await world.CreateCaveAsync(locationProtected: true);
        await world.GrantOnCaveAsync(other, (world["publisher"].Id, "read, share, viewExactLocation", "allow"));
        var older = await PublishAsync("the first plan", caves: [caveId, other]);
        await PublishAsync("the second plan");

        (await PostAsync(Request(null))).StatusCode.ShouldBe(HttpStatusCode.Created);
        await RefusedAsync(await PostAsync(Request(older.Number)), HttpStatusCode.Conflict, DataOutCodes.Share.CaveProtected);
        var options = await world["publisher"].Client.GetFromJsonAsync<JsonElement>($"{Shares}/options?publication={older.Number}");
        options.GetProperty("protectedCaves").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(other);

        // Somebody who may not see that cave is not told its name, and cannot confirm it.
        await world.GrantOnCaveAsync(other, (world["publisher"].Id, "read", "deny"));
        options = await world["publisher"].Client.GetFromJsonAsync<JsonElement>($"{Shares}/options?publication={older.Number}");
        options.GetProperty("protectedCaves").GetArrayLength().ShouldBe(0);
        var body = Request(older.Number);
        body["protectedCaves"] = new[] { other };
        (await PostAsync(body)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    private string Shares => $"/api/v1/pipeline-projects/{linkId}/shares";

    private static string File(string token) => $"/api/v1/public/builds/{token}/files/main-plan";

    private static string[] Outputs(JsonElement options) =>
        [.. options.GetProperty("outputs").EnumerateArray().Select(o => o.GetProperty("outputId").GetString()!).Order(StringComparer.Ordinal)];

    private Task<HttpResponseMessage> PostAsync(object body) => world["publisher"].Client.PostAsJsonAsync(Shares, body);

    private Task<HttpResponseMessage> PutAsync(Guid shareId, object body) => world["publisher"].Client.PutAsJsonAsync($"{Shares}/{shareId}", body);

    private Task<JsonElement> PageAsync(string token) => anonymous.GetFromJsonAsync<JsonElement>($"/api/v1/public/builds/{token}");

    private async Task ClosedAsync(string token, string why)
    {
        (await anonymous.GetAsync($"/api/v1/public/builds/{token}")).StatusCode.ShouldBe(HttpStatusCode.NotFound, why);
        (await anonymous.GetAsync(File(token))).StatusCode.ShouldBe(HttpStatusCode.NotFound, why);
    }

    private static async Task RefusedAsync(HttpResponseMessage answer, HttpStatusCode status, string code)
    {
        answer.StatusCode.ShouldBe(status, await answer.Content.ReadAsStringAsync());
        (await PipelineRightsWorld.CodeAsync(answer)).ShouldBe(code);
    }

    private Task ProtectAsync(bool on) => world.DbAsync(db => db.Features.Where(f => f.Id == caveId)
        .ExecuteUpdateAsync(s => s.SetProperty(f => f.LocationProtected, on).SetProperty(f => f.IsProtectedEffective, on)));

    private Task ModeAsync(PipelinePublishMode mode) => world.DbAsync(db => db.PipelineProjects.Where(p => p.Id == linkId)
        .ExecuteUpdateAsync(s => s.SetProperty(p => p.PublishMode, mode)));

    private async Task<PipelinePublication> PublishAsync(
        string words, bool withModel = true, PipelinePublicationStatus status = PipelinePublicationStatus.Applied, Guid[]? caves = null)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        MadeUpOutput[] outputs = withModel
            ? [ShareWorld.Plan(words), new MadeUpOutput("main", "model", "none", "invented model"u8.ToArray(), "cave.3d")]
            : [ShareWorld.Plan(words)];
        var release = await PublishingTestData.ReleaseAsync(
            db, scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>(), linkId, outputs, coveredCaves: caves ?? [caveId]);
        await ReleaseBuildTestData.BuildOfAsync(db, release);
        return await PublishingTestData.PublicationAsync(db, release, world["owner"].Id, status: status);
    }

    private async Task<(Guid ShareId, string Token)> OpenedAsync(int? publication)
    {
        var made = await PostAsync(Request(publication));
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        var share = await made.Content.ReadFromJsonAsync<JsonElement>();
        var address = share.GetProperty("address").GetString().ShouldNotBeNull();
        var id = share.GetProperty("id").GetGuid();
        (await ShareOpening.OpenAsync(world["admin"].Client, id)).StatusCode.ShouldBe(HttpStatusCode.OK);
        return (id, address[(address.LastIndexOf('/') + 1)..]);
    }

    /// <summary>The request a dialog sends; a share that follows the newest leaves the version out.</summary>
    private Dictionary<string, object?> Request(int? publication, string output = "plan")
    {
        var body = new Dictionary<string, object?>
        {
            ["title"] = "Invented share",
            ["items"] = new object[] { new { target = "main", output } },
            ["understood"] = true,
            ["checked"] = true,
            ["coveredCaves"] = new[] { caveId },
        };
        if (publication is not null)
        {
            body["publication"] = publication;
        }

        return body;
    }
}
