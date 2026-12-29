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
/// A public share of files of a cave whose location is protected. Refused unless the request names the
/// protected caves, by somebody who may see exactly where each is and may share each; opened, as every
/// share, by a full administrator; and closed to the public — with the one answer an address nobody
/// ever made gets — as soon as anything the confirmation stood on is no longer so: another cave linked,
/// a cave protected that it did not name, the person who gave it losing either right, or their account.
/// </summary>
/// <remarks>
/// The world is the rights world with sharing switched on: the owner made the caves, the publisher holds
/// Publish on the link by a rule, and Share and the exact location on the caves by rules a test takes away.
/// </remarks>
public sealed class PipelineShareProtectedCaveTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string AdminShares = "/api/v1/admin/pipelines/shares";
    private const string Full = "read, share, viewExactLocation";
    private static readonly Dictionary<string, string?> SharingOn = new() { ["Pipeline:PublicSharing"] = "true" };

    private PipelineRightsWorld world = null!;
    private HttpClient anonymous = null!;
    private Guid caveId;
    private Guid linkId;

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString, settings: SharingOn);
        await world.AddAsync("publisher", GlobalRoles.Viewer);
        await world.AddAsync("second", GlobalRoles.Viewer);
        anonymous = world.Anonymous;
        (caveId, linkId) = await LinkAsync(locationProtected: true);
        await PublishAsync(linkId, [caveId], "the published plan");
    }

    public async ValueTask DisposeAsync()
    {
        anonymous.Dispose();
        await world.DisposeAsync();
    }

    [Fact]
    public async Task A_protected_cave_is_refused_unless_the_request_names_it_exactly()
    {
        var publisher = world["publisher"].Client;

        // The request every other share is made with, both ticks and all: refused.
        await RefusedAsync(await publisher.PostAsJsonAsync(Shares(linkId), Request([caveId])), HttpStatusCode.Conflict, DataOutCodes.Share.CaveProtected);
        await RefusedAsync(await publisher.PostAsJsonAsync(Shares(linkId), Request([caveId], [])), HttpStatusCode.Conflict, DataOutCodes.Share.CaveProtected);

        // Naming another cave, or one more than is protected, is not the confirmation asked for.
        await RefusedAsync(await publisher.PostAsJsonAsync(Shares(linkId), Request([caveId], [Guid.NewGuid()])), HttpStatusCode.Conflict, DataOutCodes.Share.ProtectedCavesChanged);
        await RefusedAsync(await publisher.PostAsJsonAsync(Shares(linkId), Request([caveId], [caveId, Guid.NewGuid()])), HttpStatusCode.Conflict, DataOutCodes.Share.ProtectedCavesChanged);

        // Neither stands in for the two ticks every share needs.
        await RefusedAsync(await publisher.PostAsJsonAsync(Shares(linkId), Request([caveId], [caveId], understood: false)), HttpStatusCode.UnprocessableEntity, DataOutCodes.Share.AcknowledgementRequired);
        (await world.DbAsync(db => db.PipelineShares.CountAsync(s => s.PipelineProjectId == linkId))).ShouldBe(0);

        // The dialog is told which caves it has to warn about.
        var options = await publisher.GetFromJsonAsync<JsonElement>($"{Shares(linkId)}/options");
        options.GetProperty("protectedCaves").EnumerateArray().Single().GetProperty("id").GetGuid().ShouldBe(caveId);
        (await LinkDtoAsync("publisher", caveId, linkId)).GetProperty("can").GetProperty("share").GetBoolean().ShouldBeTrue();

        (await publisher.PostAsJsonAsync(Shares(linkId), Request([caveId], [caveId]))).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task An_unprotected_cave_cannot_be_named_as_protected()
    {
        var (open, link) = await LinkAsync(locationProtected: false);
        await PublishAsync(link, [open]);

        await RefusedAsync(
            await world["publisher"].Client.PostAsJsonAsync(Shares(link), Request([open], [open])),
            HttpStatusCode.Conflict, DataOutCodes.Share.ProtectedCavesChanged);
    }

    [Fact]
    public async Task Who_confirmed_it_when_and_for_which_caves_is_kept_and_logged()
    {
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);
        var (shareId, token) = await MakeAsync(linkId, [caveId], [caveId]);

        var row = await RowAsync(shareId);
        row.ProtectedAcknowledgedBy.ShouldBe(world["publisher"].Id);
        row.ProtectedAcknowledgedAt.ShouldNotBeNull().ShouldBeInRange(before, DateTimeOffset.UtcNow.AddSeconds(5));
        row.ProtectedCaves.ShouldBe([caveId]);
        var audit = await world.DbAsync(db => db.AuditEntries.AsNoTracking()
            .SingleAsync(a => a.Action == AuditActions.PipelineShareChanged && a.EntityId == shareId.ToString()));
        audit.UserId.ShouldBe(world["publisher"].Id);
        audit.At.ShouldBeInRange(before, DateTimeOffset.UtcNow.AddSeconds(5));
        var changes = JsonDocument.Parse(audit.Changes.ShouldNotBeNull()).RootElement;
        changes.GetProperty("protectedCaves").EnumerateArray().Select(c => c.GetGuid()).ShouldBe([caveId]);
        audit.Changes.ShouldNotContain(token);
    }

    [Fact]
    public async Task The_public_reads_it_only_after_a_full_administrator_opened_it_and_is_never_told_the_cave_is_protected()
    {
        var (shareId, token) = await MakeAsync(linkId, [caveId], [caveId]);
        await ClosedAsync(token, "no full administrator looked at it yet");

        (await ShareOpening.OpenAsync(world["admin"].Client, shareId)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var page = await anonymous.GetAsync(Page(token));
        page.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await page.Content.ReadAsStringAsync();
        body.ShouldNotContain("protect", Case.Insensitive);
        body.ShouldNotContain(caveId.ToString());
        (await anonymous.GetStringAsync(File(token))).ShouldBe("the published plan");
    }

    [Fact]
    public async Task A_person_who_may_not_place_the_cave_or_may_not_share_it_cannot_confirm_it()
    {
        await GrantCaveAsync("read, share");
        var cannotPlace = await world["publisher"].Client.PostAsJsonAsync(Shares(linkId), Request([caveId], [caveId]));
        cannotPlace.StatusCode.ShouldBeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);

        await GrantCaveAsync("read, viewExactLocation");
        await RefusedAsync(
            await world["publisher"].Client.PostAsJsonAsync(Shares(linkId), Request([caveId], [caveId])),
            HttpStatusCode.Forbidden, DataOutCodes.Share.CaveShareRequired);
        (await world.DbAsync(db => db.PipelineShares.CountAsync(s => s.PipelineProjectId == linkId))).ShouldBe(0);

        // Nobody without a session, whatever they send.
        (await anonymous.PostAsJsonAsync(Shares(linkId), Request([caveId], [caveId]))).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("read, share", "the exact location")]
    [InlineData("read, viewExactLocation", "the right to share the cave")]
    [InlineData("share, viewExactLocation", "the cave itself")]
    public async Task The_person_losing_a_right_closes_the_share_until_it_is_confirmed_again_even_when_the_right_comes_back(string left, string lost)
    {
        var (shareId, token) = await OpenedAsync(linkId, [caveId], [caveId]);
        await world.DbAsync(db => db.Features.Where(f => f.Id == caveId).ExecuteUpdateAsync(s => s.SetProperty(f => f.Visibility, Visibility.Private)));
        await OpenToTheWorldAsync(token);

        await GrantCaveAsync(left);
        await ClosedAsync(token, $"the person who confirmed it lost {lost}");
        (await StateAsync(shareId)).ShouldBe("closedConfirmationLapsed");

        await GrantCaveAsync(Full);
        await ClosedAsync(token, "a right given back does not open to the public what was closed");
        (await StateAsync(shareId)).ShouldBe("closedConfirmationLapsed");
        (await RowAsync(shareId)).ProtectedLapsedAt.ShouldNotBeNull();

        // Saving it without naming the cave does not bring it back; confirming does, by the same address.
        var url = $"{Shares(linkId)}/{shareId}";
        await RefusedAsync(await world["publisher"].Client.PutAsJsonAsync(url, Request([caveId])), HttpStatusCode.Conflict, DataOutCodes.Share.CaveProtected);
        await ClosedAsync(token, "a refused change changes nothing");
        (await world["publisher"].Client.PutAsJsonAsync(url, Request([caveId], [caveId]))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await RowAsync(shareId)).ProtectedLapsedAt.ShouldBeNull();
        await OpenToTheWorldAsync(token);
    }

    [Fact]
    public async Task Another_person_who_holds_both_rights_can_confirm_it_and_answers_for_it_from_then_on()
    {
        var (shareId, token) = await OpenedAsync(linkId, [caveId], [caveId]);
        await world.GrantOnLinkAsync(linkId, (world["publisher"].Id, "read, share"), (world["second"].Id, "read, share"));
        await world.GrantOnCaveAsync(caveId, (world["publisher"].Id, "read, share", "allow"), (world["second"].Id, Full, "allow"));
        await ClosedAsync(token, "the first person may no longer place the cave");

        var confirmed = await world["second"].Client.PutAsJsonAsync($"{Shares(linkId)}/{shareId}", Request([caveId], [caveId]));
        confirmed.StatusCode.ShouldBe(HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync());

        (await RowAsync(shareId)).ProtectedAcknowledgedBy.ShouldBe(world["second"].Id);
        await OpenToTheWorldAsync(token);
        await world.GrantOnCaveAsync(caveId, (world["publisher"].Id, Full, "allow"), (world["second"].Id, "read, share", "allow"));
        await ClosedAsync(token, "it stands on the second person now, not on the first");
    }

    [Fact]
    public async Task A_cave_closed_to_the_person_by_name_closes_the_share()
    {
        var (_, token) = await OpenedAsync(linkId, [caveId], [caveId]);

        await world.GrantOnCaveAsync(caveId, (world["publisher"].Id, Full, "allow"), (world["publisher"].Id, "read", "deny"));

        await ClosedAsync(token, "the cave is closed to the person who confirmed it, by name");
    }

    [Fact]
    public async Task The_persons_account_locked_or_deleted_closes_the_share()
    {
        var (shareId, token) = await OpenedAsync(linkId, [caveId], [caveId]);
        await LockAsync("publisher", DateTimeOffset.UtcNow.AddDays(1));
        await ClosedAsync(token, "a locked account answers for nothing");
        (await RowAsync(shareId)).ProtectedLapsedAt.ShouldBeNull("wrong passwords typed by a stranger lock an account for a while, and end no share for good");
        await LockAsync("publisher", null);
        await OpenToTheWorldAsync(token);

        // What deleting the account leaves: the moment, and nobody.
        await world.DbAsync(db => db.PipelineShares.Where(s => s.Id == shareId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ProtectedAcknowledgedBy, (Guid?)null)));
        await ClosedAsync(token, "nobody answers for it any more");
    }

    [Fact]
    public async Task A_cave_protected_after_the_share_was_made_closes_it_until_it_is_confirmed_for_that_cave_and_opened_again()
    {
        var (open, link) = await LinkAsync(locationProtected: false);
        await PublishAsync(link, [open]);
        var (shareId, token) = await OpenedAsync(link, [open], null);
        await OpenToTheWorldAsync(token);

        await ProtectAsync(open, on: true);
        await ClosedAsync(token, "protected now, and nobody confirmed that");
        (await StateAsync(shareId)).ShouldBe("closedProtected");

        var url = $"{Shares(link)}/{shareId}";
        await RefusedAsync(await world["publisher"].Client.PutAsJsonAsync(url, Request([open])), HttpStatusCode.Conflict, DataOutCodes.Share.CaveProtected);
        (await world["publisher"].Client.PutAsJsonAsync(url, Request([open], [open]))).StatusCode.ShouldBe(HttpStatusCode.OK);
        await ClosedAsync(token, "the administrator who opened it looked at files of an unprotected cave");
        (await StateAsync(shareId)).ShouldBe("waitingForAdministrator");
        (await ShareOpening.OpenAsync(world["admin"].Client, shareId)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await OpenToTheWorldAsync(token);
    }

    [Fact]
    public async Task A_confirmation_covers_the_caves_it_named_and_no_other()
    {
        var (shareId, token) = await OpenedAsync(linkId, [caveId], [caveId]);

        // Another cave linked: closed, whether or not it is protected.
        var other = await CaveAsync(locationProtected: false);
        await world.DbAsync(db => PublishingTestData.BindAsync(db, linkId, "south", other, world["owner"].Id));
        await ClosedAsync(token, "a cave nobody confirmed is linked");
        (await StateAsync(shareId)).ShouldBe("closedCavesChanged");
        (await world["publisher"].Client.PutAsJsonAsync($"{Shares(linkId)}/{shareId}", Request([caveId, other], [caveId]))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ShareOpening.OpenAsync(world["admin"].Client, shareId)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await OpenToTheWorldAsync(token);

        // That one becomes protected: the confirmation named only the first.
        await ProtectAsync(other, on: true);
        await ClosedAsync(token, "the confirmation did not name the second cave");
        (await StateAsync(shareId)).ShouldBe("closedProtected");
        await RefusedAsync(
            await world["publisher"].Client.PutAsJsonAsync($"{Shares(linkId)}/{shareId}", Request([caveId, other], [caveId])),
            HttpStatusCode.Conflict, DataOutCodes.Share.ProtectedCavesChanged);
    }

    [Fact]
    public async Task A_protected_cave_only_the_published_files_were_held_to_is_named_too_or_the_share_is_closed()
    {
        // The release was made while another cave was bound; the link has only its own now.
        var other = await CaveAsync(locationProtected: true);
        var release = await PublishAsync(linkId, [caveId, other]);
        release.ShouldNotBeNull();

        await RefusedAsync(
            await world["publisher"].Client.PostAsJsonAsync(Shares(linkId), Request([caveId], [caveId])),
            HttpStatusCode.Conflict, DataOutCodes.Share.ProtectedCavesChanged);
        var options = await world["publisher"].Client.GetFromJsonAsync<JsonElement>($"{Shares(linkId)}/options");
        options.GetProperty("protectedCaves").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).Order()
            .ShouldBe(new[] { caveId, other }.Order());
        var (_, token) = await OpenedAsync(linkId, [caveId], [caveId, other]);
        await OpenToTheWorldAsync(token);

        // A later publication held to a protected cave nobody named closes it.
        var third = await CaveAsync(locationProtected: true);
        await PublishAsync(linkId, [caveId, third]);
        await ClosedAsync(token, "the newest files were made while a cave nobody named was bound");
    }

    [Fact]
    public async Task A_cave_in_the_bin_closes_it_as_it_closes_every_share()
    {
        var (shareId, token) = await OpenedAsync(linkId, [caveId], [caveId]);

        await world.DbAsync(db => db.Features.Where(f => f.Id == caveId).ExecuteUpdateAsync(s => s.SetProperty(f => f.DeletedAt, DateTimeOffset.UtcNow)));

        await ClosedAsync(token, "a cave in the bin");
        (await RowAsync(shareId)).ProtectedLapsedAt.ShouldBeNull();
    }

    [Fact]
    public async Task Automatic_publishing_never_opens_one_and_closes_an_open_one()
    {
        var (_, token) = await OpenedAsync(linkId, [caveId], [caveId]);
        await ModeAsync(PipelinePublishMode.EveryBuild);
        await ClosedAsync(token, "whatever is pushed would be public with nobody in between");
        await RefusedAsync(
            await world["publisher"].Client.PostAsJsonAsync(Shares(linkId), Request([caveId], [caveId])),
            HttpStatusCode.Conflict, DataOutCodes.Share.AutomaticPublishing);
        await ModeAsync(PipelinePublishMode.Manual);
        await OpenToTheWorldAsync(token);
    }

    [Fact]
    public async Task A_publication_confirms_nothing()
    {
        var (open, link) = await LinkAsync(locationProtected: false);
        await PublishAsync(link, [open]);
        var (shareId, token) = await OpenedAsync(link, [open], null);
        await ProtectAsync(open, on: true);

        await PublishAsync(link, [open], "published after the cave was protected");

        await ClosedAsync(token, "publishing is not confirming");
        var row = await RowAsync(shareId);
        row.ProtectedAcknowledgedAt.ShouldBeNull();
        row.ProtectedCaves.ShouldBeEmpty();
    }

    /// <summary>
    /// A plan drawn into the cave's map sheet is a second way to the cave's place, and the sheet is
    /// withheld from everybody who may not place the cave. The confirmation carries it; a sheet somebody
    /// tied to another protected cave is not covered by it.
    /// </summary>
    [Fact]
    public async Task A_plan_drawn_as_the_caves_map_sheet_is_served_on_the_confirmation_that_named_the_cave_only()
    {
        var sheet = await SheetAsync();
        var (_, token) = await OpenedAsync(linkId, [caveId], [caveId]);
        await OpenToTheWorldAsync(token);

        var other = await CaveAsync(locationProtected: true);
        await world.DbAsync(db => db.GeoreferencedMaps.Where(m => m.Id == sheet).ExecuteUpdateAsync(s => s.SetProperty(m => m.CaveFeatureId, other)));

        (await anonymous.GetAsync(File(token))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await anonymous.GetAsync(Page(token))).StatusCode.ShouldBe(HttpStatusCode.OK, "the model is no sheet");
    }

    [Fact]
    public async Task Every_closed_share_of_a_protected_cave_answers_exactly_as_an_address_nobody_made()
    {
        var unknown = await ShareWorld.FingerprintAsync(await anonymous.GetAsync("/api/v1/public/builds/" + new string('x', 43)));
        unknown.ShouldStartWith("404\n");
        var (shareId, token) = await MakeAsync(linkId, [caveId], [caveId]);

        async Task SameAsync(string why)
        {
            foreach (var url in new[] { Page(token), File(token), Archive(token) })
            {
                (await ShareWorld.FingerprintAsync(await anonymous.GetAsync(url))).ShouldBe(unknown, why);
            }
        }

        await SameAsync("waiting for an administrator");
        await ShareOpening.OpenAsync(world["admin"].Client, shareId);
        await LockAsync("publisher", DateTimeOffset.UtcNow.AddDays(1));
        await SameAsync("the person's account is locked");
        await LockAsync("publisher", null);
        await GrantCaveAsync("read, share");
        await SameAsync("the person may not place the cave");
        await GrantCaveAsync(Full);
        await SameAsync("not confirmed again");
        await world["publisher"].Client.PutAsJsonAsync($"{Shares(linkId)}/{shareId}", Request([caveId], [caveId]));
        await OpenToTheWorldAsync(token);
        await world["owner"].Client.DeleteAsync($"{Shares(linkId)}/{shareId}");
        await SameAsync("withdrawn");
    }

    [Fact]
    public async Task Administrators_and_the_shares_managers_see_it_marked_with_who_confirmed_it_and_for_which_caves()
    {
        var (shareId, _) = await MakeAsync(linkId, [caveId], [caveId]);
        var (open, link) = await LinkAsync(locationProtected: false);
        await PublishAsync(link, [open]);
        var (plainId, _) = await MakeAsync(link, [open], null);

        var items = (await world["admin"].Client.GetFromJsonAsync<JsonElement>(AdminShares)).GetProperty("items").EnumerateArray().ToList();
        var marked = items.Single(i => i.GetProperty("shareId").GetGuid() == shareId);
        marked.GetProperty("protectedCave").GetBoolean().ShouldBeTrue();
        var protection = marked.GetProperty("share").GetProperty("protection");
        protection.GetProperty("caves").GetArrayLength().ShouldBe(1);
        protection.GetProperty("confirmedBy").GetProperty("id").GetGuid().ShouldBe(world["publisher"].Id);
        protection.GetProperty("confirmedAt").ValueKind.ShouldBe(JsonValueKind.String);
        var plain = items.Single(i => i.GetProperty("shareId").GetGuid() == plainId);
        plain.GetProperty("protectedCave").GetBoolean().ShouldBeFalse();
        plain.GetProperty("share").GetProperty("protection").ValueKind.ShouldBe(JsonValueKind.Null);

        var listed = (await world["owner"].Client.GetFromJsonAsync<JsonElement>(Shares(linkId))).GetProperty("shares")[0];
        listed.GetProperty("protection").GetProperty("caves").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task A_share_whose_caves_are_no_longer_protected_forgets_the_confirmation_when_it_is_saved()
    {
        var (shareId, token) = await OpenedAsync(linkId, [caveId], [caveId]);
        await ProtectAsync(caveId, on: false);
        await OpenToTheWorldAsync(token);
        (await world["publisher"].Client.PutAsJsonAsync($"{Shares(linkId)}/{shareId}", Request([caveId]))).StatusCode.ShouldBe(HttpStatusCode.OK);

        var row = await RowAsync(shareId);
        row.ProtectedAcknowledgedAt.ShouldBeNull();
        row.ProtectedAcknowledgedBy.ShouldBeNull();
        row.ProtectedCaves.ShouldBeEmpty();
        await ProtectAsync(caveId, on: true);
        await ClosedAsync(token, "protected again, and the confirmation is gone");
    }

    private static async Task RefusedAsync(HttpResponseMessage answer, HttpStatusCode status, string code)
    {
        answer.StatusCode.ShouldBe(status, await answer.Content.ReadAsStringAsync());
        (await PipelineRightsWorld.CodeAsync(answer)).ShouldBe(code);
    }

    /// <summary>The page, the file and the archive all refuse the anonymous reader.</summary>
    private async Task ClosedAsync(string token, string why)
    {
        foreach (var url in new[] { Page(token), File(token), Archive(token) })
        {
            (await anonymous.GetAsync(url)).StatusCode.ShouldBe(HttpStatusCode.NotFound, $"{why}: {url[..24]}");
        }
    }

    private async Task OpenToTheWorldAsync(string token)
    {
        (await anonymous.GetAsync(Page(token))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await anonymous.GetAsync(File(token))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private async Task<Guid> CaveAsync(bool locationProtected)
    {
        var cave = await world.CreateCaveAsync(locationProtected: locationProtected);
        await world.GrantOnCaveAsync(cave, (world["publisher"].Id, Full, "allow"));
        return cave;
    }

    private async Task<(Guid Cave, Guid Link)> LinkAsync(bool locationProtected)
    {
        var cave = await CaveAsync(locationProtected);
        var link = (await world.LinkAsync(cave, world.Repository().Url)).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(link, (world["publisher"].Id, "read, share"));
        return (cave, link);
    }

    private Task GrantCaveAsync(string actions) => world.GrantOnCaveAsync(caveId, (world["publisher"].Id, actions, "allow"));

    private Task ProtectAsync(Guid cave, bool on) => world.DbAsync(db => db.Features.Where(f => f.Id == cave)
        .ExecuteUpdateAsync(s => s.SetProperty(f => f.LocationProtected, on).SetProperty(f => f.IsProtectedEffective, on)));

    private Task ModeAsync(PipelinePublishMode mode) => world.DbAsync(db => db.PipelineProjects.Where(p => p.Id == linkId)
        .ExecuteUpdateAsync(s => s.SetProperty(p => p.PublishMode, mode)));

    private Task LockAsync(string account, DateTimeOffset? until) => world.DbAsync(db => db.Users.Where(u => u.Id == world[account].Id)
        .ExecuteUpdateAsync(s => s.SetProperty(u => u.LockoutEnd, until)));

    private Task<PipelineShare> RowAsync(Guid shareId) => world.DbAsync(db => db.PipelineShares.AsNoTracking().SingleAsync(s => s.Id == shareId));

    /// <summary>The share's state as its managers read it.</summary>
    private async Task<string?> StateAsync(Guid shareId)
    {
        var project = (await RowAsync(shareId)).PipelineProjectId;
        var list = await world["owner"].Client.GetFromJsonAsync<JsonElement>(Shares(project));
        return list.GetProperty("shares").EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == shareId).GetProperty("state").GetString();
    }

    /// <summary>The cave's sheet as the publication of the link's plan left it, and the slot that wrote it.</summary>
    private Task<Guid> SheetAsync() => world.DbAsync(async db =>
    {
        var sha = await db.PipelineReleaseOutputs.Where(o => o.OutputId == "plan").Select(o => o.Sha256).SingleAsync();
        var document = new Document { Title = "Invented sheet", OwnerUserId = world["owner"].Id, Visibility = Visibility.Private };
        var version = new DocumentVersion { DocumentId = document.Id, VersionNumber = 1, IsCurrent = true, UploadedBy = world["owner"].Id };
        var file = new StoredFile
        {
            DocumentVersionId = version.Id,
            StoragePath = Guid.NewGuid().ToString("N"),
            OriginalName = "plan.pdf",
            MimeType = "application/pdf",
            SizeBytes = 1,
            Sha256 = sha,
        };
        var map = new GeoreferencedMap
        {
            Name = "Invented sheet",
            MapKind = MapKind.CaveMap,
            FileId = file.Id,
            SourceFileId = file.Id,
            Status = RasterStatus.Ready,
            CaveFeatureId = caveId,
            OwnerUserId = world["owner"].Id,
            Visibility = Visibility.Authenticated,
        };
        db.AddRange(document, version, file, map, new PipelineSlot
        {
            PipelineProjectId = linkId,
            TargetId = "main",
            OutputId = "plan",
            Role = PipelineSlotRole.MapSheet,
            CaveFeatureId = caveId,
            GeoreferencedMapId = map.Id,
            LastSha256 = sha,
        });
        await db.SaveChangesAsync();
        return map.Id;
    });

    private async Task<PipelinePublication> PublishAsync(Guid link, Guid[] caves, string words = "invented plan")
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var release = await PublishingTestData.ReleaseAsync(
            db, scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>(), link,
            [ShareWorld.Plan(words), new MadeUpOutput("main", "model", "none", "invented model"u8.ToArray(), "cave.3d")], coveredCaves: caves);
        await ReleaseBuildTestData.BuildOfAsync(db, release);
        return await PublishingTestData.PublicationAsync(db, release, world["owner"].Id);
    }

    private async Task<(Guid ShareId, string Token)> MakeAsync(Guid link, Guid[] caves, Guid[]? protectedCaves)
    {
        var made = await world["publisher"].Client.PostAsJsonAsync(Shares(link), Request(caves, protectedCaves));
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        var share = await made.Content.ReadFromJsonAsync<JsonElement>();
        var address = share.GetProperty("address").GetString().ShouldNotBeNull();
        return (share.GetProperty("id").GetGuid(), address[(address.LastIndexOf('/') + 1)..]);
    }

    private async Task<(Guid ShareId, string Token)> OpenedAsync(Guid link, Guid[] caves, Guid[]? protectedCaves)
    {
        var made = await MakeAsync(link, caves, protectedCaves);
        var opened = await ShareOpening.OpenAsync(world["admin"].Client, made.ShareId);
        opened.StatusCode.ShouldBe(HttpStatusCode.OK, await opened.Content.ReadAsStringAsync());
        return made;
    }

    private async Task<JsonElement> LinkDtoAsync(string account, Guid cave, Guid link)
    {
        var links = await world[account].Client.GetFromJsonAsync<JsonElement>($"/api/v1/caves/{cave}/pipeline-projects");
        return links.EnumerateArray().Single(l => l.GetProperty("id").GetGuid() == link);
    }

    private static string Shares(Guid link) => $"/api/v1/pipeline-projects/{link}/shares";

    private static string Page(string token) => $"/api/v1/public/builds/{token}";

    private static string File(string token) => $"{Page(token)}/files/main-plan";

    private static string Archive(string token) => $"{Page(token)}/archive";

    /// <summary>The request a dialog sends; without <paramref name="protectedCaves"/> the member is not in it at all.</summary>
    private static Dictionary<string, object?> Request(Guid[] caves, Guid[]? protectedCaves = null, bool understood = true)
    {
        var body = new Dictionary<string, object?>
        {
            ["title"] = "Invented share",
            ["items"] = new object[] { new { target = "main", output = "plan" }, new { target = "main", output = "model" } },
            ["understood"] = understood,
            ["checked"] = true,
            ["coveredCaves"] = caves,
        };
        if (protectedCaves is not null)
        {
            body["protectedCaves"] = protectedCaves;
        }

        return body;
    }
}
