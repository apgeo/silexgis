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
using SilexGis.Domain.Pipelines.Publishing;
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

        // Somebody who may not see that cave is offered nothing of the version, and is refused for the
        // right they lack before anything is said of the cave: not that it is protected.
        await world.GrantOnCaveAsync(other, (world["publisher"].Id, "read", "deny"));
        await RefusedAsync(
            await world["publisher"].Client.GetAsync($"{Shares}/options?publication={older.Number}"),
            HttpStatusCode.Conflict, DataOutCodes.Share.VersionNotAvailable);
        await RefusedAsync(await PostAsync(Request(older.Number)), HttpStatusCode.Forbidden, PublishCodes.PublisherUnfit);
        await RefusedAsync(
            await PostAsync(With(Request(older.Number), [other], [other])), HttpStatusCode.Forbidden, PublishCodes.PublisherUnfit);
    }

    [Theory]
    [InlineData("read, share, viewExactLocation", "read", PublishCodes.PublisherUnfit)]
    [InlineData("read, viewExactLocation", null, DataOutCodes.Share.CaveShareRequired)]
    public async Task A_version_made_over_a_cave_the_person_could_not_share_is_neither_offered_nor_accepted(string given, string? denied, string code)
    {
        // The repository was bound to that cave, whose place nobody protects, when the version was made.
        var other = await world.CreateCaveAsync(visibility: "private");
        var publisher = world["publisher"];
        await world.GrantOnCaveAsync(other, denied is null
            ? [(publisher.Id, given, "allow")]
            : [(publisher.Id, given, "allow"), (publisher.Id, denied, "deny")]);
        var older = await PublishAsync("the first plan", caves: [caveId, other]);
        var newer = await PublishAsync("the second plan");

        var options = await publisher.Client.GetFromJsonAsync<JsonElement>($"{Shares}/options");
        options.GetProperty("versions").EnumerateArray().Select(v => v.GetProperty("publication").GetInt32()).ShouldBe([newer.Number]);
        options.GetProperty("heldCaves").GetArrayLength().ShouldBe(0);
        await RefusedAsync(
            await publisher.Client.GetAsync($"{Shares}/options?publication={older.Number}"), HttpStatusCode.Conflict, DataOutCodes.Share.VersionNotAvailable);
        await RefusedAsync(await PostAsync(Request(older.Number)), HttpStatusCode.Forbidden, code);
        await RefusedAsync(await PostAsync(With(Request(older.Number), [other])), HttpStatusCode.Forbidden, code);
        (await world.DbAsync(db => db.PipelineShares.CountAsync(s => s.PipelineProjectId == linkId))).ShouldBe(0);

        // The same for a share that follows the newest, while the newest was made over that cave.
        await PublishAsync("the third plan", caves: [caveId, other]);
        Outputs(await publisher.Client.GetFromJsonAsync<JsonElement>($"{Shares}/options")).ShouldBeEmpty();
        await RefusedAsync(await PostAsync(Request(null)), HttpStatusCode.Forbidden, code);
        (await PostAsync(Request(newer.Number))).StatusCode.ShouldBe(HttpStatusCode.Created, "the version between them has nothing of it");
    }

    [Fact]
    public async Task A_cave_the_repository_was_unbound_from_is_named_to_whoever_shares_a_version_made_over_it_and_to_whoever_opens_it()
    {
        var other = await world.CreateCaveAsync();
        await world.GrantOnCaveAsync(other, (world["publisher"].Id, "read, share, viewExactLocation", "allow"));
        var name = await world.DbAsync(db => db.Features.Where(f => f.Id == other).Select(f => f.Name).SingleAsync());
        var older = await PublishAsync("the first plan", caves: [caveId, other]);
        await PublishAsync("the second plan");
        var options = await world["publisher"].Client.GetFromJsonAsync<JsonElement>($"{Shares}/options?publication={older.Number}");
        options.GetProperty("heldCaves").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(other);

        await RefusedAsync(await PostAsync(Request(older.Number)), HttpStatusCode.Conflict, DataOutCodes.Share.CavesChanged);
        var (shareId, token) = await OpenedAsync(older.Number, other);

        (await anonymous.GetStringAsync(File(token))).ShouldBe("the first plan");
        (await PageAsync(token)).GetRawText().ShouldNotContain(name!, Case.Insensitive, "the public is told the caves the repository is of");
        var admin = (await world["admin"].Client.GetFromJsonAsync<JsonElement>(ShareOpening.AdminShares)).GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("shareId").GetGuid() == shareId).GetProperty("share");
        admin.GetProperty("heldCaves").EnumerateArray().Select(c => c.GetString()).ShouldBe([name]);
        admin.GetProperty("caveWithheld").GetBoolean().ShouldBeFalse();
        var audit = await world.DbAsync(db => db.AuditEntries.AsNoTracking()
            .SingleAsync(a => a.Action == AuditActions.PipelineShareChanged && a.EntityId == shareId.ToString()));
        JsonDocument.Parse(audit.Changes!).RootElement.GetProperty("heldCaves").EnumerateArray().Single().GetGuid().ShouldBe(other);

        // Closed to the person later, it closes nothing: the rule of a linked cave nobody protects.
        await world.GrantOnCaveAsync(other, (world["publisher"].Id, "read", "deny"));
        (await anonymous.GetStringAsync(File(token))).ShouldBe("the first plan");
        await RefusedAsync(await PutAsync(shareId, With(Request(older.Number), [other])), HttpStatusCode.Forbidden, PublishCodes.PublisherUnfit);
    }

    [Fact]
    public async Task A_share_that_follows_the_newest_closes_when_that_was_made_over_a_cave_nobody_named()
    {
        await PublishAsync("the first plan");
        var (shareId, token) = await OpenedAsync(null);
        var other = await world.CreateCaveAsync();
        await PublishAsync("the second plan", caves: [caveId, other]);
        await ClosedAsync(token, "made over a cave the repository is not bound to, and nobody said so");

        // Named, it waits for an administrator again: they never looked at files of that cave.
        await world.GrantOnCaveAsync(other, (world["publisher"].Id, "read, share, viewExactLocation", "allow"));
        (await PutAsync(shareId, With(Request(null), [other]))).StatusCode.ShouldBe(HttpStatusCode.OK);
        await ClosedAsync(token, "nobody looked at it since");
        (await ShareOpening.OpenAsync(world["admin"].Client, shareId)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await anonymous.GetStringAsync(File(token))).ShouldBe("the second plan");
    }

    /// <summary>
    /// A person who manages the link and may not see a cave one of its shares was made over is told that
    /// there is one, and nothing from which they could tell that it is protected.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Somebody_who_may_not_see_a_cave_of_the_share_learns_nothing_of_it(bool locationProtected)
    {
        var other = await world.CreateCaveAsync(locationProtected: locationProtected);
        var manager = await world.AddAsync("manager", GlobalRoles.Viewer);
        await world.GrantOnLinkAsync(linkId, (world["publisher"].Id, "read, share"), (manager.Id, "read, share"));
        await world.GrantOnCaveAsync(caveId,
            (world["publisher"].Id, "read, share, viewExactLocation", "allow"), (manager.Id, "read, share, viewExactLocation", "allow"));
        await world.GrantOnCaveAsync(other,
            (world["publisher"].Id, "read, share, viewExactLocation", "allow"), (manager.Id, "read", "deny"));
        var older = await PublishAsync("the first plan", caves: [caveId, other]);
        var (shareId, _) = await OpenedAsync(older.Number, other, locationProtected);
        var name = await world.DbAsync(db => db.Features.Where(f => f.Id == other).Select(f => f.Name).SingleAsync());

        async Task<JsonElement> SeenAsync() => (await manager.Client.GetFromJsonAsync<JsonElement>(Shares)).GetProperty("shares")
            .EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == shareId);
        var seen = await SeenAsync();
        seen.GetProperty("caveWithheld").GetBoolean().ShouldBeTrue();
        seen.GetProperty("heldCaves").GetArrayLength().ShouldBe(0);
        seen.GetProperty("protection").ValueKind.ShouldBe(JsonValueKind.Null);
        seen.GetProperty("state").GetString().ShouldBe("open");
        seen.GetRawText().ShouldNotContain(name!);

        // Whatever about its caves closes it, they are told the same.
        await world.DbAsync(db => locationProtected
            ? db.PipelineShares.Where(s => s.Id == shareId).ExecuteUpdateAsync(s => s.SetProperty(x => x.ProtectedLapsedAt, DateTimeOffset.UtcNow))
            : db.PipelineShares.Where(s => s.Id == shareId).ExecuteUpdateAsync(s => s.SetProperty(x => x.HeldCaves, Array.Empty<Guid>())));
        seen = await SeenAsync();
        seen.GetProperty("state").GetString().ShouldBe("closed");
        seen.GetProperty("protection").ValueKind.ShouldBe(JsonValueKind.Null);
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

    /// <param name="held">A cave the version was made over and the repository is not bound to.</param>
    /// <param name="heldProtected">Whether that cave's location is protected, so that it is confirmed as well.</param>
    private async Task<(Guid ShareId, string Token)> OpenedAsync(int? publication, Guid? held = null, bool heldProtected = false)
    {
        var body = held is { } other ? With(Request(publication), [other], heldProtected ? [other] : null) : Request(publication);
        var made = await PostAsync(body);
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        var share = await made.Content.ReadFromJsonAsync<JsonElement>();
        var address = share.GetProperty("address").GetString().ShouldNotBeNull();
        var id = share.GetProperty("id").GetGuid();
        (await ShareOpening.OpenAsync(world["admin"].Client, id)).StatusCode.ShouldBe(HttpStatusCode.OK);
        return (id, address[(address.LastIndexOf('/') + 1)..]);
    }

    /// <summary>The request naming the caves its files were made over beyond the linked ones, and the protected ones.</summary>
    private static Dictionary<string, object?> With(Dictionary<string, object?> body, Guid[] held, Guid[]? protectedCaves = null)
    {
        body["heldCaves"] = held;
        if (protectedCaves is not null)
        {
            body["protectedCaves"] = protectedCaves;
        }

        return body;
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
