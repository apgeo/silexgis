// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Features.GitAccess;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// The set of caves a hosted repository is held to: every cave any of its links ever covered. Its
/// history keeps every survey ever pushed whatever its links cover now, so the set only grows, and
/// only a full administrator's typed act — audited — takes a cave out of it.
/// </summary>
/// <remarks>Every account, cave and repository is invented; the git server is a stand-in.</remarks>
public sealed class HostedRepositoryCavesTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private HostedWorld world = null!;

    public async ValueTask InitializeAsync() => world = await HostedWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task A_person_who_does_not_place_a_cave_a_removed_link_covered_is_still_no_reader_and_neither_once_the_cave_is_deleted()
    {
        var reader = await world.Rights.AddAsync("reader", GlobalRoles.Viewer);
        var open = await world.Rights.CreateCaveAsync();
        var guarded = await world.Rights.CreateCaveAsync(locationProtected: true);
        await world.Rights.GrantOnCaveAsync(guarded, (reader.Id, "read", "deny"));
        (await PlacesAsync("reader", open)).ShouldBeTrue("the fixture: the reader places the open cave");
        (await PlacesAsync("reader", guarded)).ShouldBeFalse("the fixture: the reader does not place the guarded cave");
        await world.GitAccountAsync("owner");
        await world.GitAccountAsync("reader");
        var repository = world.Unique("two-caves");
        var first = await world.HostedLinkAsync(open, repository);
        var second = await world.HostedLinkAsync(guarded, repository, existing: true);
        await world.Rights.GrantOnLinkAsync(first, (reader.Id, "read, execute"));
        await world.Rights.GrantOnLinkAsync(second, (reader.Id, "read, execute"));

        await world.SyncAsync();
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.None);
        (await world.LevelAsync(repository, "owner")).ShouldBe(GitCollaboration.Write, "the fixture: whoever places both caves writes");

        // The link of the guarded cave goes; the surveys pushed for it stay in the repository's history.
        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{second}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await world.SyncAsync();
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.None);
        (await HostedRepositoryCavesAsync(repository)).ShouldBe([open, guarded], ignoreOrder: true);

        // In the bin, the cave's surveys are still in the repository's history: who placed it still
        // does, and who did not still does not.
        (await world["owner"].Client.DeleteAsync($"/api/v1/caves/{guarded}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await world.SyncAsync();
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.None);
        (await world.LevelAsync(repository, "owner")).ShouldBe(GitCollaboration.Write);
    }

    [Fact]
    public async Task Attaching_a_link_adds_its_cave_and_binding_a_target_adds_the_bound_cave_and_unbinding_takes_nothing_out()
    {
        var caveA = await world.Rights.CreateCaveAsync();
        var caveB = await world.Rights.CreateCaveAsync();
        var caveC = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("grows");
        var linkId = await world.HostedLinkAsync(caveA, repository, definition: PipelineSeveralCavesTests.TwoTargets());
        (await HostedRepositoryCavesAsync(repository)).ShouldBe([caveA]);

        await world.HostedLinkAsync(caveB, repository, existing: true);
        (await HostedRepositoryCavesAsync(repository)).ShouldBe([caveA, caveB], ignoreOrder: true);

        var bound = await world["owner"].Client.PutAsJsonAsync($"/api/v1/pipeline-projects/{linkId}/targets/second/cave", new { caveId = caveC });
        bound.StatusCode.ShouldBe(HttpStatusCode.OK, await bound.Content.ReadAsStringAsync());
        (await HostedRepositoryCavesAsync(repository)).ShouldBe([caveA, caveB, caveC], ignoreOrder: true);

        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{linkId}/targets/second/cave")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await world.SyncAsync();
        (await HostedRepositoryCavesAsync(repository)).ShouldBe([caveA, caveB, caveC], ignoreOrder: true);
    }

    [Fact]
    public async Task Only_a_full_administrators_typed_act_takes_a_cave_out_and_it_is_audited()
    {
        var reader = await world.Rights.AddAsync("reader", GlobalRoles.Viewer);
        var open = await world.Rights.CreateCaveAsync();
        var guarded = await world.Rights.CreateCaveAsync();
        await world.Rights.GrantOnCaveAsync(guarded, (reader.Id, "read", "deny"));
        await world.GitAccountAsync("reader");
        var repository = world.Unique("narrowed");
        var first = await world.HostedLinkAsync(open, repository);
        var second = await world.HostedLinkAsync(guarded, repository, existing: true);
        await world.Rights.GrantOnLinkAsync(first, (reader.Id, "read, execute"));
        var route = $"/api/v1/admin/git-server/repositories/{repository}/caves/{guarded}/remove";

        // Not while a link covers it, not by anybody else, not without the name typed.
        (await world["owner"].Client.PostAsJsonAsync(route, new { confirm = repository })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await PipelineRightsWorld.CodeAsync(await world["admin"].Client.PostAsJsonAsync(route, new { confirm = repository })))
            .ShouldBe(GitAccessCodes.CaveStillLinked);
        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{second}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await world["admin"].Client.PostAsJsonAsync(route, new { confirm = "another" })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await PipelineRightsWorld.CodeAsync(await world["admin"].Client.PostAsJsonAsync(
            $"/api/v1/admin/git-server/repositories/{repository}/caves/{Guid.NewGuid()}/remove", new { confirm = repository })))
            .ShouldBe(GitAccessCodes.RepositoryNotFound);
        await world.SyncAsync();
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.None);

        (await world["admin"].Client.PostAsJsonAsync(route, new { confirm = repository })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await HostedRepositoryCavesAsync(repository)).ShouldBe([open]);
        var audited = await world.DbAsync(db => db.AuditEntries.Where(a =>
            a.EntityType == GitServerAdminEndpoints.HostedRepositoryAuditType && a.EntityId == repository && a.UserId == world["admin"].Id)
            .Select(a => a.Changes).ToListAsync());
        audited.ShouldHaveSingleItem().ShouldNotBeNull().ShouldContain(guarded.ToString());
        await world.SyncAsync();
        (await world.LevelAsync(repository, "reader")).ShouldBe(GitCollaboration.Read);
    }

    /// <summary>
    /// A layer, a plan or a map sheet published before another link of the repository brought a cave in is
    /// judged by that cave through its link alone; taking the cave out of the repository's set does not open it.
    /// </summary>
    [Theory]
    [InlineData("vector-layer", "geofiles")]
    [InlineData("document", "documents")]
    [InlineData("map-sheet", "georeferenced-maps")]
    public async Task What_was_published_before_goes_on_being_judged_by_the_cave_that_is_taken_out(string kind, string route)
    {
        await world.Rights.AddAsync("reader", GlobalRoles.Viewer);
        var open = await world.Rights.CreateCaveAsync();
        var guarded = await world.Rights.CreateCaveAsync(locationProtected: true, inClub: false);
        var repository = world.Unique("drawn");
        var (first, thing) = await PublishedAsync(open, repository, kind);
        async Task<HttpStatusCode> SeenByAsync(string account) => (await world[account].Client.GetAsync($"/api/v1/{route}/{thing}")).StatusCode;
        (await SeenByAsync("reader")).ShouldBe(HttpStatusCode.OK);

        var second = await world.HostedLinkAsync(guarded, repository, existing: true);
        (await SeenByAsync("reader")).ShouldBe(HttpStatusCode.NotFound);
        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{second}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await SeenByAsync("reader")).ShouldBe(HttpStatusCode.NotFound);

        (await world["admin"].Client.PostAsJsonAsync(
            $"/api/v1/admin/git-server/repositories/{repository}/caves/{guarded}/remove", new { confirm = repository })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await HostedRepositoryCavesAsync(repository)).ShouldBe([open]);
        (await SeenByAsync("reader")).ShouldBe(HttpStatusCode.NotFound);
        (await SeenByAsync("owner")).ShouldBe(HttpStatusCode.OK, "who places both caves");
    }

    /// <summary>
    /// A publication of the repository that writes the sheet while the cave is taken out: taking it out waits
    /// for the publication, and neither loses what the other put on the sheet.
    /// </summary>
    [Fact]
    public async Task Taking_a_cave_out_keeps_what_a_publication_writes_meanwhile()
    {
        var open = await world.Rights.CreateCaveAsync();
        var guarded = await world.Rights.CreateCaveAsync(locationProtected: true, inClub: false);
        var third = await world.Rights.CreateCaveAsync(locationProtected: true, inClub: false);
        var repository = world.Unique("meanwhile");
        var (first, sheet) = await PublishedAsync(open, repository, "map-sheet");
        await OnceHeldAsync(guarded, repository);

        HttpResponseMessage answer;
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await using var publication = await db.Database.BeginTransactionAsync();
            await PipelineStoreSql.LockProjectAsync(db, first, CancellationToken.None);
            Guid[] caves = [open, third];
            await db.GeoreferencedMaps.Where(m => m.Id == sheet).ExecuteUpdateAsync(s => s.SetProperty(m => m.BuildCaves, caves));
            var asked = TakeOutAsync(repository, guarded);
            await LockWaits.UntilParkedAsync(db, 1, asked, "taking the cave out", behindThisSession: true);
            await publication.CommitAsync();
            answer = await asked;
        }

        answer.StatusCode.ShouldBe(HttpStatusCode.NoContent, await answer.Content.ReadAsStringAsync());
        (await world.DbAsync(db => db.GeoreferencedMaps.Where(m => m.Id == sheet).Select(m => m.BuildCaves).SingleAsync()))
            .ShouldNotBeNull().ShouldBe([open, third, guarded], ignoreOrder: true);
    }

    /// <summary>
    /// What a link wrote is deleted while the cave is taken out. Held back by the link's own lock, taking it
    /// out finds the thing gone and goes on; otherwise it says that something changed, and works when asked again.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Something_deleted_while_a_cave_is_taken_out_is_no_failure(bool withTheLinkHeld)
    {
        var open = await world.Rights.CreateCaveAsync();
        var guarded = await world.Rights.CreateCaveAsync(locationProtected: true, inClub: false);
        var repository = world.Unique("deleted");
        var (first, sheet) = await PublishedAsync(open, repository, "map-sheet");
        await OnceHeldAsync(guarded, repository);

        HttpResponseMessage answer;
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            await using var removal = await db.Database.BeginTransactionAsync();
            if (withTheLinkHeld)
            {
                await PipelineStoreSql.LockProjectAsync(db, first, CancellationToken.None);
            }

            (await db.GeoreferencedMaps.Where(m => m.Id == sheet).ExecuteDeleteAsync()).ShouldBe(1);
            var asked = TakeOutAsync(repository, guarded);
            await LockWaits.UntilParkedAsync(db, 1, asked, "taking the cave out", behindThisSession: true);
            await removal.CommitAsync();
            answer = await asked;
        }

        if (!withTheLinkHeld)
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.Conflict, await answer.Content.ReadAsStringAsync());
            (await PipelineRightsWorld.CodeAsync(answer)).ShouldBe(PublishCodes.ChangedMeanwhile);
            (await HostedRepositoryCavesAsync(repository)).ShouldContain(guarded, "nothing of it was done");
            answer = await TakeOutAsync(repository, guarded);
        }

        answer.StatusCode.ShouldBe(HttpStatusCode.NoContent, await answer.Content.ReadAsStringAsync());
        (await HostedRepositoryCavesAsync(repository)).ShouldBe([open]);
    }

    /// <summary>A thing published over the open cave by the repository's first link.</summary>
    private async Task<(Guid Link, Guid Thing)> PublishedAsync(Guid open, string repository, string kind)
    {
        var link = await world.HostedLinkAsync(open, repository);
        await world.Rights.GrantOnLinkAsync(link, (world["owner"].Id, "read, share"));
        var (bytes, name) = kind == "vector-layer" ? ("<kml><Document/></kml>"u8.ToArray(), "outline.kml") : (PdfSheetFixtures.PlainPdf(), "outline.pdf");
        await world.DbAsync(db => PublishingTestData.ReleaseAsync(
            db,
            world.Factory.Services.GetRequiredService<PipelineArtefactStore>(),
            link,
            [new MadeUpOutput("main", "outline", kind, bytes, name)],
            [open]));
        var asked = await world["owner"].Client.PostAsJsonAsync($"/api/v1/pipeline-projects/{link}/publications", new
        {
            release = 1, rollback = false, acknowledge = new[] { PublishPowers.NewVectorLayer, PublishPowers.NewMapSheet },
        });
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
        var job = await world.DbAsync(db => db.PipelinePublications.Where(p => p.PipelineProjectId == link).Select(p => p.JobId).SingleAsync());
        (await PublishJob.RunAsync(world.Factory.Services, job!.Value)).End.ShouldBe(PublishRunEnd.Succeeded);
        return (link, await world.DbAsync(db => db.PipelineSlots.Where(s => s.PipelineProjectId == link)
            .Select(s => (s.GeofileId ?? s.GeoreferencedMapId ?? s.DocumentId)!.Value).SingleAsync()));
    }

    /// <summary>Has the repository held to a cave that no link of it covers any more.</summary>
    private async Task OnceHeldAsync(Guid cave, string repository)
    {
        var link = await world.HostedLinkAsync(cave, repository, existing: true);
        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{link}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    private Task<HttpResponseMessage> TakeOutAsync(string repository, Guid cave) => world["admin"].Client.PostAsJsonAsync(
        $"/api/v1/admin/git-server/repositories/{repository}/caves/{cave}/remove", new { confirm = repository });

    private Task<List<Guid>> HostedRepositoryCavesAsync(string repository) =>
        world.DbAsync(db => db.GitHostedRepositoryCaves.Where(c => c.RepositoryName == repository).Select(c => c.CaveFeatureId).ToListAsync());

    private async Task<bool> PlacesAsync(string account, Guid caveId)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var ctx = await AccessContextResolver.ResolveAsync(db, world[account].Id, CancellationToken.None);
        return await scope.ServiceProvider.GetRequiredService<PipelineLinkRights>().PlacesAsync(ctx, caveId, CancellationToken.None);
    }
}
