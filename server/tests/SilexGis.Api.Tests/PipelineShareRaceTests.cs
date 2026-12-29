// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Sharing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// Two people act on one public share at the same moment, each having read it before the other wrote:
/// nothing becomes public that no administrator saw, and a withdrawal always holds.
/// </summary>
public sealed class PipelineShareRaceTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PipelineRightsWorld world = null!;
    private Guid caveId;
    private Guid linkId;
    private Guid shareId;
    private string token = null!;

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(
            postgres.ConnectionString, settings: new Dictionary<string, string?> { ["Pipeline:PublicSharing"] = "true" });
        await world.AddAsync("publisher", GlobalRoles.Viewer);
        caveId = await world.CreateCaveAsync();
        linkId = (await world.LinkAsync(caveId, world.Repository().Url)).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId, (world["publisher"].Id, "read, share"));
        await world.GrantOnCaveAsync(caveId, (world["publisher"].Id, "read, share, viewExactLocation", "allow"));
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var release = await PublishingTestData.ReleaseAsync(
            db, scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>(), linkId,
            [ShareWorld.Plan(), new MadeUpOutput("main", "model", "none", "invented model"u8.ToArray(), "cave.3d")], coveredCaves: [caveId]);
        await ReleaseBuildTestData.BuildOfAsync(db, release);
        var publication = await PublishingTestData.PublicationAsync(db, release, world["owner"].Id);
        var (share, itsToken) = await DataOutTestData.ShareAsync(db, publication, world["publisher"].Id, [("main", "plan")], coveredCaves: [caveId]);
        (shareId, token) = (share.Id, itsToken);
    }

    public ValueTask DisposeAsync() => world.DisposeAsync();

    [Fact]
    public async Task An_opening_after_somebody_changed_what_the_administrator_read_is_refused()
    {
        await using var publisher = await SideAsync("publisher");
        await using var admin = await SideAsync("admin");
        var seen = await admin.SeenAsync();

        (await publisher.ChangeAsync("Reworded", "plan")).ShouldBeNull();
        (await admin.OpenAsync(seen)).ShouldBe(DataOutCodes.Share.ChangedSinceSeen);

        await NotPublicAsync();
        var row = await RowAsync();
        row.OpenedAt.ShouldBeNull();
        row.Title.ShouldBe("Reworded");
        (await world.DbAsync(db => db.AuditEntries.CountAsync(a => a.Action == AuditActions.PipelineShareOpened && a.EntityId == shareId.ToString())))
            .ShouldBe(0, "a refused act leaves no trace of having been done");
    }

    [Fact]
    public async Task A_file_added_after_an_administrator_opened_what_the_person_read_is_refused()
    {
        await using var publisher = await SideAsync("publisher");
        await using var admin = await SideAsync("admin");

        (await admin.OpenAsync(await admin.SeenAsync())).ShouldBeNull();
        (await publisher.ChangeAsync("Invented share", "plan", "model")).ShouldBe(DataOutCodes.Share.ChangedSinceSeen);

        using var anonymous = world.Anonymous;
        (await anonymous.GetAsync($"/api/v1/public/builds/{token}/files/main-plan")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await anonymous.GetAsync($"/api/v1/public/builds/{token}/files/main-model")).StatusCode
            .ShouldBe(HttpStatusCode.NotFound, "no administrator saw it");
    }

    [Fact]
    public async Task A_withdrawal_holds_whatever_somebody_else_wrote_meanwhile_and_whatever_they_write_after()
    {
        await using var publisher = await SideAsync("publisher");
        await using var owner = await SideAsync("owner");
        await using var admin = await SideAsync("admin");
        var seen = await admin.SeenAsync();
        (await publisher.ChangeAsync("Reworded", "plan")).ShouldBeNull();

        await owner.WithdrawAsync();
        await using var late = await SideAsync("publisher", asRead: publisher.Share);
        (await late.ChangeAsync("Reworded again", "plan")).ShouldBe(DataOutCodes.Share.ChangedSinceSeen);
        (await admin.OpenAsync(seen)).ShouldBe(DataOutCodes.Share.ChangedSinceSeen);

        await NotPublicAsync();
        var row = await RowAsync();
        row.RevokedBy.ShouldBe(world["owner"].Id);
        row.Title.ShouldBe("Reworded");
    }

    private Task<PipelineShare> RowAsync() => world.DbAsync(db => db.PipelineShares.AsNoTracking().SingleAsync(s => s.Id == shareId));

    private async Task NotPublicAsync()
    {
        using var anonymous = world.Anonymous;
        (await anonymous.GetAsync($"/api/v1/public/builds/{token}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>One person's request with the share read already, as a route reads it before it acts.</summary>
    private async Task<Side> SideAsync(string account, PipelineShare? asRead = null)
    {
        var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        PipelineShare share;
        if (asRead is null)
        {
            share = await db.PipelineShares.SingleAsync(s => s.Id == shareId);
        }
        else
        {
            db.Attach(asRead);
            share = asRead;
        }

        return new Side(scope, db, world[account].Id, linkId, share);
    }

    private sealed class Side(AsyncServiceScope scope, SilexGisDbContext db, Guid accountId, Guid linkId, PipelineShare share) : IAsyncDisposable
    {
        private readonly PipelineShares shares = scope.ServiceProvider.GetRequiredService<PipelineShares>();

        public PipelineShare Share => share;

        public async Task<ShareSeen> SeenAsync()
        {
            var judged = await scope.ServiceProvider.GetRequiredService<PipelineShareGate>().JudgeAsync(share, CancellationToken.None);
            return new ShareSeen(share.UpdatedAt, judged.Items.ToDictionary(i => i.Item.Slug, i => i.Resolved?.File.Sha256));
        }

        public async Task<string?> OpenAsync(ShareSeen seen) => (await shares.OpenAsync(accountId, share, seen, CancellationToken.None))?.Code;

        public async Task<string?> ChangeAsync(string title, params string[] outputs)
        {
            var ctx = await AccessContextResolver.ResolveAsync(db, accountId, CancellationToken.None);
            var project = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == linkId);
            var draft = new ShareDraft(
                title, null, null, [.. outputs.Select(o => new ShareItemDraft("main", o, null, null))], true, true, share.CoveredCaves);
            var result = await shares.ChangeAsync(ctx.ShouldNotBeNull(), project, share, draft, "Invented person", CancellationToken.None);
            return result.Refusal?.Code;
        }

        public Task WithdrawAsync() => shares.WithdrawAsync(accountId, share, CancellationToken.None);

        public ValueTask DisposeAsync() => scope.DisposeAsync();
    }
}
