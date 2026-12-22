// SPDX-License-Identifier: AGPL-3.0-or-later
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
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// The full administrators' part of public sharing: the list across the installation, opening a share
/// to the public — only a full administrator, never somebody who may change the settings, and never a
/// share closed for another reason — and withdrawing every share at once; each act audited. And the
/// one member the cave's pages read, whether a thing is also public through a share, answered only to
/// somebody who may see the repository.
/// </summary>
public sealed class PipelineShareAdminTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string AdminShares = "/api/v1/admin/pipelines/shares";
    private static readonly Dictionary<string, string?> SharingOn = new() { ["Pipeline:PublicSharing"] = "true" };

    private PipelineRightsWorld world = null!;
    private Guid caveId;
    private Guid linkId;

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString, settings: SharingOn);
        await world.AddAsync("publisher", GlobalRoles.Editor);
        await world.AddAsync("settings", GlobalRoles.Editor);
        await world.JoinAdministratorsAsync("settings");
        await GrantSettingsAsync("settings");
        caveId = await world.CreateCaveAsync(locationProtected: false);
        linkId = (await world.LinkAsync(caveId, world.Repository().Url)).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId, (world["publisher"].Id, "read, share"));
        await world.GrantOnCaveAsync(caveId, (world["publisher"].Id, "read, share", "allow"));
        await PublishPlanAsync();
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task A_full_administrator_opens_a_waiting_share_and_the_public_reads_it_from_then_on()
    {
        // The class's tests share one database, so the installation's counts are read as a change.
        var admin = world["admin"].Client;
        var waitingBefore = (await admin.GetFromJsonAsync<JsonElement>(AdminShares)).GetProperty("waiting").GetInt32();
        var (shareId, token) = await MakeAsync();
        using var anonymous = world.Anonymous;
        (await anonymous.GetAsync($"/api/v1/public/builds/{token}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var list = await admin.GetFromJsonAsync<JsonElement>(AdminShares);
        list.GetProperty("switchedOn").GetBoolean().ShouldBeTrue();
        list.GetProperty("waiting").GetInt32().ShouldBe(waitingBefore + 1);
        var listed = list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("shareId").GetGuid() == shareId);
        listed.GetProperty("state").GetString().ShouldBe("waitingForAdministrator");
        listed.GetProperty("projectId").GetGuid().ShouldBe(linkId);
        listed.GetProperty("caveId").GetGuid().ShouldBe(caveId);
        var shown = listed.GetProperty("share");
        shown.GetProperty("title").GetString().ShouldBe("Invented share");
        shown.GetProperty("items").EnumerateArray().Single().GetProperty("state").GetString().ShouldBe("resolves");
        shown.GetProperty("address").ValueKind.ShouldBe(JsonValueKind.Null);

        var opened = await admin.PostAsync($"{AdminShares}/{shareId}/open", null);
        opened.StatusCode.ShouldBe(HttpStatusCode.OK, await opened.Content.ReadAsStringAsync());
        (await opened.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("state").GetString().ShouldBe("open");
        (await anonymous.GetAsync($"/api/v1/public/builds/{token}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Opening an open share again changes nothing.
        (await admin.PostAsync($"{AdminShares}/{shareId}/open", null)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var row = await world.DbAsync(db => db.PipelineShares.AsNoTracking().SingleAsync(s => s.Id == shareId));
        row.OpenedBy.ShouldBe(world["admin"].Id);
        var audits = await world.DbAsync(db => db.AuditEntries.AsNoTracking()
            .Where(a => a.Action == AuditActions.PipelineShareOpened && a.EntityId == shareId.ToString()).ToListAsync());
        audits.Count.ShouldBe(1);
        audits[0].UserId.ShouldBe(world["admin"].Id);
        audits[0].Changes.ShouldNotBeNull().ShouldNotContain(token);
    }

    [Fact]
    public async Task Only_a_full_administrator_lists_opens_and_withdraws_all_and_not_somebody_who_may_change_the_settings()
    {
        var (shareId, _) = await MakeAsync();
        // The fixture: "settings" may read and change the installation's settings, and is still not a
        // full administrator.
        (await world["settings"].Client.GetAsync("/api/v1/admin/settings")).StatusCode.ShouldBe(HttpStatusCode.OK);
        foreach (var name in new[] { "settings", "owner", "publisher" })
        {
            var client = world[name].Client;
            (await client.GetAsync(AdminShares)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, name);
            (await client.PostAsync($"{AdminShares}/{shareId}/open", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, name);
            (await client.PostAsync($"{AdminShares}/revoke-all", null)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, name);
        }

        using var anonymous = world.Anonymous;
        (await anonymous.GetAsync(AdminShares)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await world.DbAsync(db => db.PipelineShares.AsNoTracking().SingleAsync(s => s.Id == shareId))).OpenedAt.ShouldBeNull();
    }

    [Fact]
    public async Task A_share_closed_for_another_reason_is_not_opened_and_the_refusal_names_that_reason()
    {
        var admin = world["admin"].Client;
        (await admin.PostAsync($"{AdminShares}/{Guid.NewGuid()}/open", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var (shareId, _) = await MakeAsync();
        await ProtectAsync(on: true);
        var protectedNow = await admin.PostAsync($"{AdminShares}/{shareId}/open", null);
        protectedNow.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await protectedNow.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().ShouldBe(DataOutCodes.Share.NotOpenable);
        problem.GetProperty("state").GetString().ShouldBe("closedProtected");
        (await world.DbAsync(db => db.PipelineShares.AsNoTracking().SingleAsync(s => s.Id == shareId))).OpenedAt.ShouldBeNull();

        await ProtectAsync(on: false);
        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{linkId}/shares/{shareId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var withdrawn = await admin.PostAsync($"{AdminShares}/{shareId}/open", null);
        withdrawn.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(withdrawn)).ShouldBe(DataOutCodes.Share.Closed);
        (await admin.GetFromJsonAsync<JsonElement>(AdminShares)).GetProperty("items").EnumerateArray()
            .Any(i => i.GetProperty("shareId").GetGuid() == shareId).ShouldBeFalse();
    }

    [Fact]
    public async Task Withdrawing_all_ends_every_share_at_once_and_is_audited()
    {
        var (first, firstToken) = await MakeAsync();
        var (second, _) = await MakeAsync();
        var admin = world["admin"].Client;
        (await admin.PostAsync($"{AdminShares}/{first}/open", null)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The class's tests share one database: every share not yet withdrawn is withdrawn, these two among them.
        var notWithdrawn = await world.DbAsync(db => db.PipelineShares.AsNoTracking().CountAsync(s => s.RevokedAt == null));
        notWithdrawn.ShouldBeGreaterThanOrEqualTo(2);
        var auditsBefore = await world.DbAsync(db => db.AuditEntries.AsNoTracking().CountAsync(a => a.Action == AuditActions.PipelineSharesRevoked));
        var revoked = await admin.PostAsync($"{AdminShares}/revoke-all", null);
        revoked.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await revoked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revoked").GetInt32().ShouldBe(notWithdrawn);

        using var anonymous = world.Anonymous;
        (await anonymous.GetAsync($"/api/v1/public/builds/{firstToken}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var rows = await world.DbAsync(db => db.PipelineShares.AsNoTracking().Where(s => s.Id == first || s.Id == second).ToListAsync());
        rows.ShouldAllBe(s => s.RevokedAt != null && s.RevokedBy == world["admin"].Id);
        var list = await admin.GetFromJsonAsync<JsonElement>(AdminShares);
        list.GetProperty("live").GetInt32().ShouldBe(0);
        (await world.DbAsync(db => db.PipelineShares.AsNoTracking().CountAsync(s => s.RevokedAt == null))).ShouldBe(0);
        (await world.DbAsync(db => db.AuditEntries.AsNoTracking().CountAsync(a => a.Action == AuditActions.PipelineSharesRevoked)))
            .ShouldBe(auditsBefore + 1);

        // Nothing is left to withdraw.
        (await (await admin.PostAsync($"{AdminShares}/revoke-all", null)).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("revoked").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task With_sharing_switched_off_the_list_says_so_and_nothing_is_opened()
    {
        var (shareId, _) = await MakeAsync();
        await using var off = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString);
        var admin = off["admin"].Client;
        var list = await admin.GetFromJsonAsync<JsonElement>(AdminShares);
        list.GetProperty("switchedOn").GetBoolean().ShouldBeFalse();
        var opened = await admin.PostAsync($"{AdminShares}/{shareId}/open", null);
        (await PipelineRightsWorld.CodeAsync(opened)).ShouldBe(DataOutCodes.Share.SwitchedOff);
    }

    [Fact]
    public async Task The_thing_a_share_serves_says_it_is_also_public_only_to_somebody_who_may_see_the_repository()
    {
        await using var shares = await ShareWorld.StartAsync(postgres.ConnectionString, "admin-slot");
        var cave = await shares.Kit.CaveAsync(locationProtected: false);
        var project = await shares.Kit.LinkAsync(cave);
        var release = await shares.ReleaseAsync(project, [cave],
            new MadeUpOutput("main", "plan", "document", Encoding.UTF8.GetBytes("the published plan"), "plan.pdf"));
        var pass = await shares.Kit.Harness.RunAsync(
            release, await shares.Kit.OutputAsync(release, "plan"), cave, shares.Kit.OwnerId, null, PublishActionKind.Create);
        var documentId = pass.Slot.ShouldNotBeNull().DocumentId.ShouldNotBeNull();
        var byEntity = $"/api/v1/pipeline-slots/by-entity?kind=document&id={documentId}";

        async Task<bool> SharedAsync() =>
            (await shares.Kit.Owner.GetFromJsonAsync<JsonElement>(byEntity)).GetProperty("slot").GetProperty("sharedPublicly").GetBoolean();

        (await SharedAsync()).ShouldBeFalse();
        var (share, _) = await shares.Kit.DbAsync(db => DataOutTestData.ShareAsync(
            db, pass.Publication, shares.Kit.OwnerId, [("main", "plan")], openedBy: shares.Kit.OwnerId, coveredCaves: [cave]));
        (await SharedAsync()).ShouldBeTrue();

        // Somebody who reads the document but may not see the repository is told of neither: the link
        // reaches its owner alone, the document every signed-in account.
        await shares.Kit.DbAsync(db => db.PipelineProjects.Where(p => p.Id == project)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Visibility, Visibility.Private).SetProperty(p => p.CavingGroupId, (Guid?)null)));
        (await shares.Kit.Viewer.GetAsync($"/api/v1/documents/{documentId}")).StatusCode.ShouldBe(HttpStatusCode.OK, "the viewer reads the document");
        var asViewer = await shares.Kit.Viewer.GetFromJsonAsync<JsonElement>(byEntity);
        asViewer.GetProperty("slot").ValueKind.ShouldBe(JsonValueKind.Null);

        await shares.ShareRowAsync(share.Id, s => s.RevokedAt = DateTimeOffset.UtcNow);
        (await SharedAsync()).ShouldBeFalse();
    }

    /// <summary>A grant over the whole Settings domain: it carries no per-object identity.</summary>
    private async Task GrantSettingsAsync(string name)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.AccessEntries.Add(new AccessEntry
        {
            SubjectKind = AccessSubjectKind.User,
            SubjectId = world[name].Id,
            Effect = AccessEffect.Allow,
            Domain = AccessDomain.Settings,
            Actions = AccessAction.Read | AccessAction.Write,
            ScopeKind = AccessScopeKind.All,
        });
        await db.SaveChangesAsync();
    }

    private async Task PublishPlanAsync()
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var release = await PublishingTestData.ReleaseAsync(
            db, scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>(), linkId, [ShareWorld.Plan()], coveredCaves: [caveId]);
        await ReleaseBuildTestData.BuildOfAsync(db, release);
        await PublishingTestData.PublicationAsync(db, release, world["owner"].Id);
    }

    private async Task<(Guid Id, string Token)> MakeAsync()
    {
        var made = await world["publisher"].Client.PostAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/shares", new
        {
            title = "Invented share",
            text = "Invented text",
            items = new object[] { new { target = "main", output = "plan" } },
            understood = true,
            @checked = true,
            coveredCaves = new[] { caveId },
        });
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        var share = await made.Content.ReadFromJsonAsync<JsonElement>();
        var address = share.GetProperty("address").GetString().ShouldNotBeNull();
        return (share.GetProperty("id").GetGuid(), address[(address.LastIndexOf('/') + 1)..]);
    }

    private Task ProtectAsync(bool on) => world.DbAsync(db => db.Features.Where(f => f.Id == caveId)
        .ExecuteUpdateAsync(s => s.SetProperty(f => f.LocationProtected, on).SetProperty(f => f.IsProtectedEffective, on)));
}
