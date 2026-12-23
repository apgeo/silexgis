// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Infrastructure.Persistence.Configurations;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// Making, changing and confirming, and withdrawing a share through the signed-in routes: who may —
/// the floor and See before anything, then Publish on the link by a rule and Share on every cave —
/// the conditions in their order and each with its code, the two ticks and the caves they were given
/// for, the files and the end date; confirming over other caves closes the share until a full
/// administrator opens it again, and changing a title does not; the address only to somebody who may
/// share now; the audit rows; unlinking the repository ends its shares.
/// </summary>
/// <remarks>
/// The world is the rights world with public sharing switched on: an owner (an editor) who made the
/// cave and the link, a full administrator, and a publisher given read and share on the link by a rule
/// and Share on the cave. Releases and publications are written straight into the tables, their files
/// published as downloads.
/// </remarks>
public sealed class PipelineShareTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private static readonly Dictionary<string, string?> SharingOn = new() { ["Pipeline:PublicSharing"] = "true" };

    private PipelineRightsWorld world = null!;
    private Guid caveId;
    private Guid linkId;

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString, settings: SharingOn);
        await world.AddAsync("publisher", GlobalRoles.Editor);
        await world.AddAsync("viewer", GlobalRoles.Viewer);
        await world.AddAsync("stranger", GlobalRoles.Viewer);
        (caveId, linkId) = await LinkAsync(locationProtected: false);
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task A_publisher_makes_a_share_that_waits_for_a_full_administrator_and_is_told_its_address()
    {
        await PublishPlanAsync(linkId, caveId);

        var made = await world["publisher"].Client.PostAsJsonAsync(Shares(linkId), Request(caveId));

        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        var share = await made.Content.ReadFromJsonAsync<JsonElement>();
        share.GetProperty("state").GetString().ShouldBe("waitingForAdministrator");
        var address = share.GetProperty("address").GetString().ShouldNotBeNull();
        address.ShouldContain("/p/builds/");
        var token = address[(address.LastIndexOf('/') + 1)..];
        token.Length.ShouldBe(43);
        share.GetProperty("items").EnumerateArray().Single().GetProperty("state").GetString().ShouldBe("resolves");
        share.GetProperty("confirmedCaves").GetArrayLength().ShouldBe(1);

        // Closed to the public until opened.
        using var anonymous = world.Anonymous;
        (await anonymous.GetAsync($"/api/v1/public/builds/{token}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // The row keeps the token's hash and a protected copy, never the token.
        var id = share.GetProperty("id").GetGuid();
        var row = await world.DbAsync(db => db.PipelineShares.AsNoTracking().SingleAsync(s => s.Id == id));
        row.TokenHash.ShouldNotBe(token);
        row.TokenProtected.ShouldNotContain(token);
        row.CoveredCaves.ShouldBe([caveId]);
        row.OpenedAt.ShouldBeNull();

        // The list shows it again to the publisher, address and all.
        var list = await world["publisher"].Client.GetFromJsonAsync<JsonElement>(Shares(linkId));
        list.GetProperty("count").GetInt32().ShouldBe(1);
        list.GetProperty("shares").EnumerateArray().Single().GetProperty("address").GetString().ShouldBe(address);

        // The audit row holds the two ticks and the caves they were given for, and no token.
        var audit = await world.DbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.PipelineShareChanged && a.EntityId == id.ToString()).SingleAsync());
        audit.UserId.ShouldBe(world["publisher"].Id);
        var changes = JsonDocument.Parse(audit.Changes.ShouldNotBeNull()).RootElement;
        changes.GetProperty("understood").GetBoolean().ShouldBeTrue();
        changes.GetProperty("checked").GetBoolean().ShouldBeTrue();
        changes.GetProperty("coveredCaves").EnumerateArray().Select(c => c.GetGuid()).ShouldBe([caveId]);
        audit.Changes.ShouldNotContain(token);
        audit.Changes.ShouldNotContain(address);
    }

    [Fact]
    public async Task The_routes_answer_not_found_before_forbidden_and_ask_publish_by_a_rule_and_share_on_the_cave()
    {
        // A cave only those given it read, so that somebody given nothing does not see the link.
        var (caveId, linkId) = await LinkAsync(locationProtected: false, visibility: "private");
        await world.GrantOnCaveAsync(caveId, (world["publisher"].Id, "read, share", "allow"), (world["viewer"].Id, "read", "allow"));
        await PublishPlanAsync(linkId, caveId);
        var shareId = await MakeAsync(linkId, caveId);

        // Someone who may not see the link is told it is not there, whatever the route.
        var stranger = world["stranger"].Client;
        foreach (var answer in new[]
        {
            await stranger.GetAsync(Shares(linkId)),
            await stranger.PostAsJsonAsync(Shares(linkId), Request(caveId)),
            await stranger.PutAsJsonAsync($"{Shares(linkId)}/{shareId}", Request(caveId)),
            await stranger.DeleteAsync($"{Shares(linkId)}/{shareId}"),
        })
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await PipelineRightsWorld.CodeAsync(answer)).ShouldBe("pipeline_project.not_found");
        }

        // A reader of the link is told how many there are and nothing else, and may not withdraw one.
        await world.GrantOnLinkAsync(linkId, (world["publisher"].Id, "read, share"), (world["viewer"].Id, "read"));
        var counted = await world["viewer"].Client.GetFromJsonAsync<JsonElement>(Shares(linkId));
        counted.GetProperty("count").GetInt32().ShouldBe(1);
        counted.GetProperty("shares").ValueKind.ShouldBe(JsonValueKind.Null);
        var refused = await world["viewer"].Client.DeleteAsync($"{Shares(linkId)}/{shareId}");
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // The owner manages the link but holds Publish by no rule: they list and withdraw, never make.
        var owner = world["owner"].Client;
        var byOwner = await owner.PostAsJsonAsync(Shares(linkId), Request(caveId));
        byOwner.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PipelineRightsWorld.CodeAsync(byOwner)).ShouldBe(PublishCodes.PublishRightRequired);
        var ownerList = await owner.GetFromJsonAsync<JsonElement>(Shares(linkId));
        var listed = ownerList.GetProperty("shares").EnumerateArray().Single();
        listed.GetProperty("address").ValueKind.ShouldBe(JsonValueKind.Null, "the address only to somebody who may share now");

        // A full administrator holds no Publish by a rule either.
        var byAdmin = await world["admin"].Client.PostAsJsonAsync(Shares(linkId), Request(caveId));
        (await PipelineRightsWorld.CodeAsync(byAdmin)).ShouldBe(PublishCodes.PublishRightRequired);

        // A publisher refused Share on the cave may not share it — an editor's role gives Share otherwise.
        await world.AddAsync("nocave", GlobalRoles.Editor);
        await world.GrantOnLinkAsync(linkId, (world["publisher"].Id, "read, share"), (world["viewer"].Id, "read"), (world["nocave"].Id, "read, share"));
        await world.GrantOnCaveAsync(caveId, (world["publisher"].Id, "read, share", "allow"), (world["viewer"].Id, "read", "allow"), (world["nocave"].Id, "read", "allow"), (world["nocave"].Id, "share", "deny"));
        var noCave = await world["nocave"].Client.PostAsJsonAsync(Shares(linkId), Request(caveId));
        noCave.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await noCave.Content.ReadAsStringAsync());
        (await PipelineRightsWorld.CodeAsync(noCave)).ShouldBe(DataOutCodes.Share.CaveShareRequired);
        (await LinkDtoAsync(world, "nocave", caveId, linkId))
            .GetProperty("can").GetProperty("share").GetBoolean().ShouldBeFalse();

        // The owner withdraws; again is the same.
        (await owner.DeleteAsync($"{Shares(linkId)}/{shareId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await owner.DeleteAsync($"{Shares(linkId)}/{shareId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await owner.DeleteAsync($"{Shares(linkId)}/{Guid.NewGuid()}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // And nobody signed in is not answered at all.
        using var anonymous = world.Anonymous;
        (await anonymous.GetAsync(Shares(linkId))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_link_says_who_may_share_and_how_many_shares_are_live()
    {
        await PublishPlanAsync(linkId, caveId);
        await MakeAsync(linkId, caveId);

        var asPublisher = await LinkDtoAsync(world, "publisher", caveId, linkId);
        asPublisher.GetProperty("can").GetProperty("share").GetBoolean().ShouldBeTrue();
        asPublisher.GetProperty("can").GetProperty("manageShares").GetBoolean().ShouldBeTrue();
        asPublisher.GetProperty("shares").GetProperty("live").GetInt32().ShouldBe(1);
        asPublisher.GetProperty("shares").GetProperty("waiting").GetInt32().ShouldBe(1);
        var asOwner = await LinkDtoAsync(world, "owner", caveId, linkId);
        asOwner.GetProperty("can").GetProperty("share").GetBoolean().ShouldBeFalse();
        asOwner.GetProperty("can").GetProperty("manageShares").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Each_condition_is_refused_with_its_code()
    {
        await PublishPlanAsync(linkId, caveId, new MadeUpOutput("main", "sql", "none", "invented export"u8.ToArray(), "survey.sql"));
        var publisher = world["publisher"].Client;

        async Task<(HttpStatusCode Status, string? Code)> AskAsync(object body)
        {
            var answer = await publisher.PostAsJsonAsync(Shares(linkId), body);
            return (answer.StatusCode, await PipelineRightsWorld.CodeAsync(answer));
        }

        (await AskAsync(Request(caveId, understood: false))).ShouldBe((HttpStatusCode.UnprocessableEntity, DataOutCodes.Share.AcknowledgementRequired));
        (await AskAsync(Request(caveId, @checked: false))).ShouldBe((HttpStatusCode.UnprocessableEntity, DataOutCodes.Share.AcknowledgementRequired));
        (await AskAsync(Request(Guid.NewGuid()))).ShouldBe((HttpStatusCode.Conflict, DataOutCodes.Share.CavesChanged));
        (await AskAsync(Request(caveId, output: "elevation"))).ShouldBe((HttpStatusCode.UnprocessableEntity, DataOutCodes.Share.ItemNotPublished));
        (await AskAsync(Request(caveId, output: "sql"))).ShouldBe((HttpStatusCode.UnprocessableEntity, DataOutCodes.Share.ItemNotShareable));
        (await AskAsync(Request(caveId, expiresAt: DateTimeOffset.UtcNow.AddDays(-1)))).ShouldBe((HttpStatusCode.UnprocessableEntity, DataOutCodes.Share.ExpiryInvalid));

        var notPublished = await publisher.PostAsJsonAsync(Shares(linkId), new
        {
            title = "Two files",
            items = new object[] { new { target = "main", output = "plan" }, new { target = "main", output = "elevation" } },
            understood = true,
            @checked = true,
            coveredCaves = new[] { caveId },
        });
        (await notPublished.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("index").GetInt32().ShouldBe(1);

        // What the validator refuses before any of it.
        (await publisher.PostAsJsonAsync(Shares(linkId), new { title = "", items = Array.Empty<object>(), understood = true, @checked = true, coveredCaves = Array.Empty<Guid>() }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await publisher.PostAsJsonAsync(Shares(linkId), new
        {
            title = "Twice",
            items = new object[] { new { target = "main", output = "plan" }, new { target = "main", output = "plan" } },
            understood = true,
            @checked = true,
            coveredCaves = new[] { caveId },
        })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // A slug longer than the address's part may be: refused by the validator, never left to the database.
        (await publisher.PostAsJsonAsync(Shares(linkId), new
        {
            title = "Long slug",
            items = new object[] { new { target = "main", output = "plan", slug = new string('a', PipelineShareItemConfiguration.SlugLength + 1) } },
            understood = true,
            @checked = true,
            coveredCaves = new[] { caveId },
        })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var longest = await publisher.PostAsJsonAsync(Shares(linkId), new
        {
            title = "Longest slug",
            items = new object[] { new { target = "main", output = "plan", slug = new string('a', PipelineShareItemConfiguration.SlugLength) } },
            understood = true,
            @checked = true,
            coveredCaves = new[] { caveId },
        });
        longest.StatusCode.ShouldBe(HttpStatusCode.Created, await longest.Content.ReadAsStringAsync());

        // Every build published by itself.
        await world.DbAsync(db => db.PipelineProjects.Where(p => p.Id == linkId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.PublishMode, PipelinePublishMode.EveryBuild)));
        (await AskAsync(Request(caveId))).ShouldBe((HttpStatusCode.Conflict, DataOutCodes.Share.AutomaticPublishing));
        await world.DbAsync(db => db.PipelineProjects.Where(p => p.Id == linkId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.PublishMode, PipelinePublishMode.Manual)));

        // A protected cave, for a publisher who may place it.
        await world.GrantOnCaveAsync(caveId, (world["publisher"].Id, "read, share, viewExactLocation", "allow"));
        await world.DbAsync(db => db.Features.Where(f => f.Id == caveId)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.LocationProtected, true).SetProperty(f => f.IsProtectedEffective, true)));
        (await AskAsync(Request(caveId))).ShouldBe((HttpStatusCode.Conflict, DataOutCodes.Share.CaveProtected));
    }

    [Fact]
    public async Task With_sharing_switched_off_nothing_can_be_made_and_a_withdrawal_still_works()
    {
        await using var off = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString);
        await off.AddAsync("publisher", GlobalRoles.Editor);
        var offCave = await off.CreateCaveAsync();
        var offLink = (await off.LinkAsync(offCave, off.Repository().Url)).GetProperty("id").GetGuid();
        await off.GrantOnLinkAsync(offLink, (off["publisher"].Id, "read, share"));
        await off.GrantOnCaveAsync(offCave, (off["publisher"].Id, "read, share", "allow"));
        await PublishPlanAsync(off, offLink, offCave);
        var publisher = off["publisher"].Client;

        var refused = await publisher.PostAsJsonAsync(Shares(offLink), Request(offCave));
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(refused)).ShouldBe(DataOutCodes.Share.SwitchedOff);
        var link = await LinkDtoAsync(off, "publisher", offCave, offLink);
        link.GetProperty("shares").ValueKind.ShouldBe(JsonValueKind.Null);
        link.GetProperty("can").GetProperty("share").GetBoolean().ShouldBeFalse();
        link.GetProperty("can").GetProperty("manageShares").GetBoolean().ShouldBeTrue();

        // A share made while it was on is listed as switched off, and can still be withdrawn.
        var publication = await off.DbAsync(db => db.PipelinePublications.AsNoTracking().SingleAsync(p => p.PipelineProjectId == offLink));
        var (share, _) = await off.DbAsync(db => DataOutTestData.ShareAsync(db, publication, off["publisher"].Id, [("main", "plan")], coveredCaves: [offCave]));
        var listed = (await publisher.GetFromJsonAsync<JsonElement>(Shares(offLink))).GetProperty("shares")[0];
        listed.GetProperty("state").GetString().ShouldBe("switchedOff");
        listed.GetProperty("address").ValueKind.ShouldBe(JsonValueKind.Null);
        (await publisher.PutAsJsonAsync($"{Shares(offLink)}/{share.Id}", Request(offCave))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await publisher.DeleteAsync($"{Shares(offLink)}/{share.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await off.DbAsync(db => db.PipelineShares.AsNoTracking().SingleAsync(s => s.Id == share.Id))).RevokedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task Confirming_over_other_caves_or_adding_a_file_clears_the_opening_and_changing_a_title_does_not()
    {
        await PublishPlanAsync(linkId, caveId, new MadeUpOutput("main", "model", "none", "invented model"u8.ToArray(), "cave.3d"));
        var shareId = await MakeAsync(linkId, caveId);
        await OpenAsync(shareId);
        var publisher = world["publisher"].Client;
        var url = $"{Shares(linkId)}/{shareId}";

        // A new title and an end date: still open, the same address.
        var before = (await publisher.GetFromJsonAsync<JsonElement>(Shares(linkId))).GetProperty("shares")[0].GetProperty("address").GetString();
        var renamed = await publisher.PutAsJsonAsync(url, Request(caveId, title: "A better title", expiresAt: DateTimeOffset.UtcNow.AddDays(30)));
        renamed.StatusCode.ShouldBe(HttpStatusCode.OK, await renamed.Content.ReadAsStringAsync());
        var body = await renamed.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("state").GetString().ShouldBe("open");
        body.GetProperty("address").GetString().ShouldBe(before);
        (await OpenedAtAsync(shareId)).ShouldNotBeNull();

        // Another file: closed until opened again.
        var added = await publisher.PutAsJsonAsync(url, Request(caveId, extraOutput: "model"));
        added.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString().ShouldBe("waitingForAdministrator");
        (await OpenedAtAsync(shareId)).ShouldBeNull();
        await OpenAsync(shareId);

        // Removing it again clears nothing.
        (await publisher.PutAsJsonAsync(url, Request(caveId))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await OpenedAtAsync(shareId)).ShouldNotBeNull();

        // The repository bound to another cave: closed, and confirming over the stale caves is refused.
        var other = await world.CreateCaveAsync();
        await world.GrantOnCaveAsync(other, (world["publisher"].Id, "read, share", "allow"));
        await world.DbAsync(db => PublishingTestData.BindAsync(db, linkId, "south", other, world["owner"].Id));
        var stale = await publisher.PutAsJsonAsync(url, Request(caveId));
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(stale)).ShouldBe(DataOutCodes.Share.CavesChanged);
        var listed = (await publisher.GetFromJsonAsync<JsonElement>(Shares(linkId))).GetProperty("shares")[0];
        listed.GetProperty("state").GetString().ShouldBe("closedCavesChanged");

        // Confirmed over the caves now: written, and the opening cleared.
        var confirmed = await publisher.PutAsJsonAsync(url, Request([caveId, other]));
        confirmed.StatusCode.ShouldBe(HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync());
        (await confirmed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString().ShouldBe("waitingForAdministrator");
        var row = await world.DbAsync(db => db.PipelineShares.AsNoTracking().SingleAsync(s => s.Id == shareId));
        row.CoveredCaves.Order().ShouldBe(new[] { caveId, other }.Order());
        row.OpenedAt.ShouldBeNull();
        row.OpenedBy.ShouldBeNull();

        // A withdrawn share is not changed: a new one is made.
        (await publisher.DeleteAsync(url)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var closed = await publisher.PutAsJsonAsync(url, Request([caveId, other]));
        closed.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(closed)).ShouldBe(DataOutCodes.Share.Closed);
    }

    [Fact]
    public async Task Making_a_share_or_adding_a_file_tells_the_links_managers_and_the_full_administrators_and_never_its_address()
    {
        await PublishPlanAsync(linkId, caveId, new MadeUpOutput("main", "model", "none", "invented model"u8.ToArray(), "cave.3d"));
        var publisher = world["publisher"].Client;
        var made = await publisher.PostAsJsonAsync(Shares(linkId), Request(caveId));
        made.StatusCode.ShouldBe(HttpStatusCode.Created);
        var share = await made.Content.ReadFromJsonAsync<JsonElement>();
        var address = share.GetProperty("address").GetString().ShouldNotBeNull();
        var token = address[(address.LastIndexOf('/') + 1)..];
        var url = $"{Shares(linkId)}/{share.GetProperty("id").GetGuid()}";

        var told = await NoticesAsync();
        var recipients = told.Select(n => n.RecipientUserId).ToList();
        recipients.ShouldContain(world["owner"].Id);
        recipients.ShouldContain(world["admin"].Id);
        recipients.ShouldNotContain(world["publisher"].Id, "the maker is not told of their own share");
        recipients.ShouldNotContain(world["viewer"].Id);
        recipients.ShouldNotContain(world["stranger"].Id);
        recipients.Distinct().Count().ShouldBe(recipients.Count);
        told.ShouldAllBe(n => n.TargetId == caveId);
        told.ShouldAllBe(n => !n.Placeholders.Contains(token) && !n.Placeholders.Contains("/p/builds/"));

        // A new title tells nobody; another file needs a full administrator again, and tells them again.
        (await publisher.PutAsJsonAsync(url, Request(caveId, title: "Another title"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await NoticesAsync()).Count.ShouldBe(told.Count);
        (await publisher.PutAsJsonAsync(url, Request(caveId, extraOutput: "model"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await NoticesAsync()).Count.ShouldBe(told.Count * 2);
    }

    private Task<List<Notification>> NoticesAsync() => world.DbAsync(db => db.Notifications.AsNoTracking()
        .Where(n => n.TemplateKey == MessageTemplateCatalog.NotifyPipelineShareMade && n.TargetId == caveId)
        .OrderBy(n => n.Id)
        .ToListAsync());

    [Fact]
    public async Task An_end_date_is_held_to_the_installations_longest_life_and_set_to_it_when_none_is_given()
    {
        await using var limited = await PipelineRightsWorld.CreateAsync(
            postgres.ConnectionString, settings: new Dictionary<string, string?>(SharingOn) { ["Pipeline:PublicSharingMaxLifetimeDays"] = "10" });
        await limited.AddAsync("publisher", GlobalRoles.Editor);
        var cave = await limited.CreateCaveAsync();
        var link = (await limited.LinkAsync(cave, limited.Repository().Url)).GetProperty("id").GetGuid();
        await limited.GrantOnLinkAsync(link, (limited["publisher"].Id, "read, share"));
        await limited.GrantOnCaveAsync(cave, (limited["publisher"].Id, "read, share", "allow"));
        await PublishPlanAsync(limited, link, cave);
        var publisher = limited["publisher"].Client;

        var tooLate = await publisher.PostAsJsonAsync(Shares(link), Request(cave, expiresAt: DateTimeOffset.UtcNow.AddDays(11)));
        (await PipelineRightsWorld.CodeAsync(tooLate)).ShouldBe(DataOutCodes.Share.ExpiryInvalid);
        var none = await publisher.PostAsJsonAsync(Shares(link), Request(cave));
        none.StatusCode.ShouldBe(HttpStatusCode.Created);
        var end = (await none.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("expiresAt").GetDateTimeOffset();
        end.ShouldBeInRange(DateTimeOffset.UtcNow.AddDays(10).AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(10).AddMinutes(5));
    }

    [Fact]
    public async Task Unlinking_the_repository_ends_its_shares()
    {
        await PublishPlanAsync(linkId, caveId);
        var shareId = await MakeAsync(linkId, caveId);
        await OpenAsync(shareId);
        (await LinkDtoAsync(world, "owner", caveId, linkId))
            .GetProperty("shares").GetProperty("live").GetInt32().ShouldBe(1, "the count the unlink dialog says stops");

        var unlinked = await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{linkId}");

        unlinked.StatusCode.ShouldBe(HttpStatusCode.NoContent, await unlinked.Content.ReadAsStringAsync());
        (await world.DbAsync(db => db.PipelineShares.CountAsync(s => s.Id == shareId))).ShouldBe(0);
    }

    private async Task<(Guid Cave, Guid Link)> LinkAsync(bool locationProtected, string visibility = "authenticated")
    {
        var cave = await world.CreateCaveAsync(locationProtected: locationProtected, visibility: visibility);
        var link = (await world.LinkAsync(cave, world.Repository().Url)).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(link, (world["publisher"].Id, "read, share"));
        await world.GrantOnCaveAsync(cave, (world["publisher"].Id, "read, share", "allow"));
        return (cave, link);
    }

    private Task PublishPlanAsync(Guid link, Guid cave, params MadeUpOutput[] more) => PublishPlanAsync(world, link, cave, more);

    private static async Task PublishPlanAsync(PipelineRightsWorld on, Guid link, Guid cave, params MadeUpOutput[] more)
    {
        await using var scope = on.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGis.Infrastructure.Persistence.SilexGisDbContext>();
        var release = await PublishingTestData.ReleaseAsync(
            db, scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>(), link, [ShareWorld.Plan(), .. more], coveredCaves: [cave]);
        await ReleaseBuildTestData.BuildOfAsync(db, release);
        await PublishingTestData.PublicationAsync(db, release, on["owner"].Id);
    }

    private async Task<Guid> MakeAsync(Guid link, Guid cave)
    {
        var made = await world["publisher"].Client.PostAsJsonAsync(Shares(link), Request(cave));
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        return (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>Opens a share as a full administrator's opening leaves it.</summary>
    private Task OpenAsync(Guid shareId) => world.DbAsync(db => db.PipelineShares.Where(s => s.Id == shareId)
        .ExecuteUpdateAsync(s => s.SetProperty(x => x.OpenedAt, DateTimeOffset.UtcNow).SetProperty(x => x.OpenedBy, world["admin"].Id)));

    private Task<DateTimeOffset?> OpenedAtAsync(Guid shareId) =>
        world.DbAsync(db => db.PipelineShares.AsNoTracking().Where(s => s.Id == shareId).Select(s => s.OpenedAt).SingleAsync());

    private static string Shares(Guid link) => $"/api/v1/pipeline-projects/{link}/shares";

    /// <summary>The link as the cave's list of repositories answers it to one account.</summary>
    private static async Task<JsonElement> LinkDtoAsync(PipelineRightsWorld on, string account, Guid cave, Guid link)
    {
        var links = await on[account].Client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{cave}/pipeline-projects");
        return links.EnumerateArray().Single(l => l.GetProperty("id").GetGuid() == link);
    }

    private static object Request(
        Guid cave,
        bool understood = true,
        bool @checked = true,
        string output = "plan",
        string? extraOutput = null,
        string title = "Invented share",
        DateTimeOffset? expiresAt = null) => Request([cave], understood, @checked, output, extraOutput, title, expiresAt);

    private static object Request(
        Guid[] caves,
        bool understood = true,
        bool @checked = true,
        string output = "plan",
        string? extraOutput = null,
        string title = "Invented share",
        DateTimeOffset? expiresAt = null) => new
        {
            title,
            text = "Invented text",
            expiresAt,
            items = extraOutput is null
                ? new object[] { new { target = "main", output } }
                : [new { target = "main", output }, new { target = "main", output = extraOutput }],
            understood,
            @checked,
            coveredCaves = caves,
        };
}
