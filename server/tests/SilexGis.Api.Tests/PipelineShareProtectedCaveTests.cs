// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Features.Pipelines;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Sharing;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Sharing;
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

    /// <summary>
    /// A right taken away and given back between two reads. The look that goes over every confirmed share
    /// finds it, and so does a read or a manager's list while something else keeps the share closed.
    /// </summary>
    [Theory]
    [InlineData("the periodic look")]
    [InlineData("a read while every build is published")]
    public async Task A_right_lost_and_given_back_with_nobody_reading_closes_the_share_all_the_same(string found)
    {
        var (shareId, token) = await OpenedAsync(linkId, [caveId], [caveId]);
        await GrantCaveAsync("read, share");
        if (found == "a read while every build is published")
        {
            await ModeAsync(PipelinePublishMode.EveryBuild);
            await ClosedAsync(token, "publishing every build");
        }
        else
        {
            await ReviewAsync();
        }

        await GrantCaveAsync(Full);
        await ModeAsync(PipelinePublishMode.Manual);

        await ClosedAsync(token, $"found by {found}");
        (await RowAsync(shareId)).ProtectedLapsedAt.ShouldNotBeNull();
    }

    /// <summary>
    /// What closes the share for a while and by itself does not hide a right lost in the meantime: the
    /// look asks it all the same, and the share stays closed when the other cause has passed.
    /// </summary>
    [Theory]
    [InlineData("the account locked")]
    [InlineData("the cave in the bin")]
    [InlineData("the longest life of a share")]
    public async Task A_right_lost_and_given_back_while_something_that_passes_keeps_the_share_closed_is_found(string cause)
    {
        var (shareId, token) = await OpenedAsync(linkId, [caveId], [caveId]);
        await world.DbAsync(db => db.PipelineShares.Where(s => s.Id == shareId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, DateTimeOffset.UtcNow.AddDays(-10))));
        Task CauseAsync(bool on) => cause switch
        {
            "the account locked" => LockAsync("publisher", on ? DateTimeOffset.UtcNow.AddDays(1) : null),
            "the cave in the bin" => BinAsync(caveId, on ? DateTimeOffset.UtcNow : null),
            _ => LongestLifeAsync(on ? 5 : 0),
        };

        await CauseAsync(true);
        await ReviewAsync();
        await ClosedAsync(token, cause);
        (await RowAsync(shareId)).ProtectedLapsedAt.ShouldBeNull($"{cause} alone ends no confirmation");
        await CauseAsync(false);
        await OpenToTheWorldAsync(token);

        await CauseAsync(true);
        await RuleAsync(AccessAction.Read | AccessAction.Share);
        await ReviewAsync();
        await RuleAsync(AccessAction.Read | AccessAction.Share | AccessAction.ViewExactLocation);
        await CauseAsync(false);

        await ClosedAsync(token, $"the exact location was withheld for a while, with {cause}");
        (await RowAsync(shareId)).ProtectedLapsedAt.ShouldNotBeNull();
    }

    /// <summary>
    /// An area put in the bin takes its caves with it, and a cave there has no audience from the area:
    /// that says nothing about the person who reads the cave by it. The other rights are asked.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cave_in_the_bin_with_its_area_is_judged_by_the_rights_that_can_be_judged(bool shareLost)
    {
        var area = await world.CreateCaveAsync();
        await world.DbAsync(db => db.Features.Where(f => f.Id == caveId).ExecuteUpdateAsync(s => s
            .SetProperty(f => f.AncestorIds, new[] { caveId, area }).SetProperty(f => f.Visibility, Visibility.Private)));
        const AccessAction WithoutRead = AccessAction.Share | AccessAction.ViewExactLocation;
        await RuleAsync(WithoutRead);
        var (shareId, token) = await OpenedAsync(linkId, [caveId], [caveId]);
        await OpenToTheWorldAsync(token);

        var at = DateTimeOffset.UtcNow;
        await BinAsync(caveId, at);
        await BinAsync(area, at);
        await RuleAsync(shareLost ? AccessAction.ViewExactLocation : WithoutRead);
        await ReviewAsync();
        await RuleAsync(WithoutRead);
        await BinAsync(area, null);
        await BinAsync(caveId, null);

        if (shareLost)
        {
            await ClosedAsync(token, "the right to share was gone for a while");
        }
        else
        {
            (await RowAsync(shareId)).ProtectedLapsedAt.ShouldBeNull();
            await OpenToTheWorldAsync(token);
        }
    }

    [Fact]
    public async Task The_periodic_look_leaves_a_confirmation_that_stands_one_whose_cave_is_in_the_bin_and_an_ended_share()
    {
        var (shareId, token) = await OpenedAsync(linkId, [caveId], [caveId]);
        await ReviewAsync();
        await OpenToTheWorldAsync(token);

        await BinAsync(caveId, DateTimeOffset.UtcNow);
        await ReviewAsync();
        await BinAsync(caveId, null);
        await OpenToTheWorldAsync(token);
        (await RowAsync(shareId)).ProtectedCaves.ShouldBe([caveId]);

        // An ended share is nobody's word any more: the look passes it by.
        await world.DbAsync(db => db.PipelineShares.Where(s => s.Id == shareId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        await GrantCaveAsync("read, share");
        await ReviewAsync();
        (await RowAsync(shareId)).ProtectedLapsedAt.ShouldBeNull();
    }

    /// <summary>The rights reached through a club: leaving it takes them, as a rule on the person would.</summary>
    [Fact]
    public async Task A_right_the_person_held_through_a_club_goes_with_the_club()
    {
        await world.EnrolAsync("publisher");
        (await world["owner"].Client.PutAsJsonAsync($"/api/v1/objects/feature/{caveId}/access", new
        {
            entries = new[] { new { subjectKind = "cavingGroup", subjectId = world.ClubId, effect = "allow", actions = Full, scopeKind = "object" } },
        })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var (_, token) = await OpenedAsync(linkId, [caveId], [caveId]);
        await OpenToTheWorldAsync(token);

        var caver = await RosterHelper.CaverIdForAsync(world.Factory, world["publisher"].Id);
        (await world["admin"].Client.DeleteAsync($"/api/v1/caving-groups/{world.ClubId}/members/{caver}")).IsSuccessStatusCode.ShouldBeTrue();

        await ClosedAsync(token, "the club's rule reaches them no more");
        await world.EnrolAsync("publisher");
        await ClosedAsync(token, "back in the club, and not confirmed again");
    }

    [Fact]
    public async Task A_right_the_person_held_through_a_permission_group_goes_with_the_group()
    {
        var admin = world["admin"].Client;
        await world.GrantOnCaveAsync(caveId, (world["publisher"].Id, "read, share", "allow"));
        var made = await admin.PostAsJsonAsync("/api/v1/permission-groups/", new { name = $"Invented group {Guid.NewGuid():N}" });
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        var group = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        (await admin.PutAsJsonAsync($"/api/v1/permission-groups/{group}/entries", new
        {
            entries = new[] { new { effect = "allow", domain = "features", actions = "viewExactLocation", scopeKind = "all" } },
        })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.PostAsJsonAsync($"/api/v1/permission-groups/{group}/members", new { memberKind = "user", memberId = world["publisher"].Id }))
            .IsSuccessStatusCode.ShouldBeTrue();
        var (_, token) = await OpenedAsync(linkId, [caveId], [caveId]);
        await OpenToTheWorldAsync(token);

        (await admin.DeleteAsync($"/api/v1/permission-groups/{group}/members/user/{world["publisher"].Id}")).IsSuccessStatusCode.ShouldBeTrue();

        await ClosedAsync(token, "the group's rule reaches them no more");
    }

    [Fact]
    public async Task A_right_lost_while_the_zip_is_being_sent_sends_no_further_file()
    {
        var (_, token) = await OpenedAsync(linkId, [caveId], [caveId]);
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var gate = scope.ServiceProvider.GetRequiredService<PipelineShareGate>();
        var (_, open) = await gate.ResolveAsync(token, CancellationToken.None);
        using var body = new MemoryStream();
        await using var watched = new ActingStream(body, "the published plan"u8.ToArray(), () => GrantCaveAsync("read, share"));

        await new PublicShareArchive(gate, scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>())
            .WriteAsync(token, open.ShouldNotBeNull(), long.MaxValue, watched, CancellationToken.None);

        await using var zip = new ZipArchive(new MemoryStream(body.ToArray()), ZipArchiveMode.Read);
        zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal).ShouldBe([ShareArchiveNames.NotIncluded, "plan.pdf"]);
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

        (await world["admin"].Client.DeleteAsync($"/api/v1/users/{world["publisher"].Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ClosedAsync(token, "nobody answers for it any more");
        var row = await RowAsync(shareId);
        row.ProtectedAcknowledgedBy.ShouldBeNull();
        row.ProtectedAcknowledgedAt.ShouldNotBeNull("the moment stays, and the log says who");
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

    /// <summary>
    /// The confirmation was given for a protected cave. Once the cave is found not to be one, it stands
    /// for nothing; the share is an ordinary share, and protecting the cave again asks for a new one.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cave_unprotected_and_protected_again_has_to_be_confirmed_again(bool readInBetween)
    {
        var (shareId, token) = await OpenedAsync(linkId, [caveId], [caveId]);

        await ProtectAsync(caveId, on: false);
        if (readInBetween)
        {
            await OpenToTheWorldAsync(token);
        }
        else
        {
            await ReviewAsync();
        }

        var row = await RowAsync(shareId);
        row.ProtectedCaves.ShouldBeEmpty();
        row.ProtectedAcknowledgedBy.ShouldBeNull();
        row.ProtectedAcknowledgedAt.ShouldBeNull();
        await OpenToTheWorldAsync(token);

        await ProtectAsync(caveId, on: true);
        await ClosedAsync(token, "protected again, and nobody confirmed that");
        (await StateAsync(shareId)).ShouldBe("closedProtected");
    }

    [Fact]
    public async Task One_of_two_caves_unprotected_leaves_the_confirmation_of_the_other()
    {
        var other = await CaveAsync(locationProtected: true);
        await world.DbAsync(db => PublishingTestData.BindAsync(db, linkId, "south", other, world["owner"].Id));
        var (shareId, token) = await OpenedAsync(linkId, [caveId, other], [caveId, other]);

        await ProtectAsync(other, on: false);
        await OpenToTheWorldAsync(token);
        var row = await RowAsync(shareId);
        row.ProtectedCaves.ShouldBe([caveId]);
        row.ProtectedAcknowledgedBy.ShouldBe(world["publisher"].Id);

        await ProtectAsync(other, on: true);
        await ClosedAsync(token, "the confirmation stands for the first cave only");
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
        await RefusedAsync(
            await world["publisher"].Client.PostAsJsonAsync(Shares(linkId), Request([caveId], [caveId, other])),
            HttpStatusCode.Conflict, DataOutCodes.Share.CavesChanged);
        var (_, token) = await OpenedAsync(linkId, [caveId], [caveId, other], held: [other]);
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

    /// <summary>
    /// A plan published as the cave's document and as its map sheet is shown by the cave twice, and is
    /// shared only while both are as they were published.
    /// </summary>
    [Theory]
    [InlineData("the document replaced by hand", false)]
    [InlineData("the sheet tied to another protected cave", false)]
    [InlineData("the document replaced by hand", true)]
    [InlineData("the sheet tied to another protected cave", true)]
    public async Task A_plan_the_cave_shows_in_two_places_goes_when_either_changes(string change, bool fixedToIt)
    {
        var sheet = await SheetAsync(withDocument: true);
        var publication = await world.DbAsync(db => db.PipelinePublications.Where(p => p.PipelineProjectId == linkId).Select(p => (int?)p.Number).SingleAsync());
        var (_, token) = await OpenedAsync(linkId, [caveId], [caveId], publication: fixedToIt ? publication : null);
        await OpenToTheWorldAsync(token);

        if (change == "the document replaced by hand")
        {
            await world.DbAsync(async db =>
            {
                var document = await db.PipelineSlots.Where(s => s.PipelineProjectId == linkId && s.DocumentId != null).Select(s => s.DocumentId!.Value).SingleAsync();
                await db.DocumentVersions.Where(v => v.DocumentId == document).ExecuteUpdateAsync(s => s.SetProperty(v => v.IsCurrent, false));
                var version = new DocumentVersion { DocumentId = document, VersionNumber = 2, IsCurrent = true, UploadedBy = world["owner"].Id };
                db.AddRange(version, SheetFile(version.Id, new string('b', 64)));
                await db.SaveChangesAsync();
            });
        }
        else
        {
            var other = await CaveAsync(locationProtected: true);
            await world.DbAsync(db => db.GeoreferencedMaps.Where(m => m.Id == sheet).ExecuteUpdateAsync(s => s.SetProperty(m => m.CaveFeatureId, other)));
        }

        (await anonymous.GetAsync(File(token))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await anonymous.GetAsync(Page(token))).StatusCode.ShouldBe(HttpStatusCode.OK, "the model is still as it was published");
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

    /// <summary>What the publisher's rule on the cave gives, written in the table: nobody edits the rules of a cave in the bin.</summary>
    private async Task RuleAsync(AccessAction actions) =>
        (await world.DbAsync(db => db.AccessEntries.Where(e => e.ScopeFeatureId == caveId && e.SubjectId == world["publisher"].Id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Actions, actions)))).ShouldBe(1);

    /// <summary>The installation's longest life of a share, in days; zero for none.</summary>
    private Task LongestLifeAsync(int days)
    {
        world.Factory.Services.GetRequiredService<IOptionsMonitor<PipelineOptions>>().CurrentValue.PublicSharingMaxLifetimeDays = days;
        return Task.CompletedTask;
    }

    /// <summary>One look over every confirmed share, as the schedule makes it.</summary>
    private async Task ReviewAsync()
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PipelineShareGate>().ReviewAllAsync(CancellationToken.None);
    }

    private Task BinAsync(Guid cave, DateTimeOffset? at) => world.DbAsync(db => db.Features.IgnoreQueryFilters().Where(f => f.Id == cave)
        .ExecuteUpdateAsync(s => s.SetProperty(f => f.DeletedAt, at)));

    /// <summary>
    /// The cave's sheet as the publication of the link's plan left it, and the slot that wrote it; with
    /// <paramref name="withDocument"/> the plan is the cave's document as well.
    /// </summary>
    private Task<Guid> SheetAsync(bool withDocument = false) => world.DbAsync(async db =>
    {
        var sha = await db.PipelineReleaseOutputs
            .Where(o => o.OutputId == "plan" && db.PipelineReleases.Any(r => r.Id == o.PipelineReleaseId && r.PipelineProjectId == linkId))
            .Select(o => o.Sha256).SingleAsync();
        var publication = await db.PipelinePublications.AsNoTracking().SingleAsync(p => p.PipelineProjectId == linkId);
        var document = new Document { Title = "Invented sheet", OwnerUserId = world["owner"].Id, Visibility = Visibility.Private };
        var version = new DocumentVersion { DocumentId = document.Id, VersionNumber = 1, IsCurrent = true, UploadedBy = world["owner"].Id };
        var file = SheetFile(version.Id, sha);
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
        PipelineSlot Slot(PipelineSlotRole role) => new()
        {
            PipelineProjectId = linkId,
            TargetId = "main",
            OutputId = "plan",
            Role = role,
            CaveFeatureId = caveId,
            GeoreferencedMapId = role == PipelineSlotRole.MapSheet ? map.Id : null,
            DocumentId = role == PipelineSlotRole.Document ? document.Id : null,
            LastSha256 = sha,
            LastReleaseId = publication.PipelineReleaseId,
            LastPublicationId = publication.Id,
        };
        PipelineSlot[] slots = withDocument ? [Slot(PipelineSlotRole.MapSheet), Slot(PipelineSlotRole.Document)] : [Slot(PipelineSlotRole.MapSheet)];
        db.AddRange(document, version, file, map);
        db.AddRange(slots);

        // What the publication says it did, as the apply writes it.
        db.PipelinePublicationOutputs.RemoveRange(
            await db.PipelinePublicationOutputs.Where(o => o.PipelinePublicationId == publication.Id && o.OutputId == "plan").ToListAsync());
        await db.SaveChangesAsync();
        db.AddRange(slots.Select(s => new PipelinePublicationOutput
        {
            PipelinePublicationId = publication.Id,
            TargetId = "main",
            OutputId = "plan",
            Role = s.Role,
            Outcome = PipelinePublishOutcome.Created,
            Sha256 = sha,
            PipelineSlotId = s.Id,
        }));
        await PublishingTestData.ResultAsync(db, publication.Id, slots);
        return map.Id;
    });

    private static StoredFile SheetFile(Guid versionId, string sha) => new()
    {
        DocumentVersionId = versionId,
        StoragePath = Guid.NewGuid().ToString("N"),
        OriginalName = "plan.pdf",
        MimeType = "application/pdf",
        SizeBytes = 1,
        Sha256 = sha,
    };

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

    private async Task<(Guid ShareId, string Token)> MakeAsync(
        Guid link, Guid[] caves, Guid[]? protectedCaves, Guid[]? held = null, int? publication = null)
    {
        var body = Request(caves, protectedCaves);
        body["heldCaves"] = held;
        body["publication"] = publication;
        var made = await world["publisher"].Client.PostAsJsonAsync(Shares(link), body);
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        var share = await made.Content.ReadFromJsonAsync<JsonElement>();
        var address = share.GetProperty("address").GetString().ShouldNotBeNull();
        return (share.GetProperty("id").GetGuid(), address[(address.LastIndexOf('/') + 1)..]);
    }

    private async Task<(Guid ShareId, string Token)> OpenedAsync(
        Guid link, Guid[] caves, Guid[]? protectedCaves, Guid[]? held = null, int? publication = null)
    {
        var made = await MakeAsync(link, caves, protectedCaves, held, publication);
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
