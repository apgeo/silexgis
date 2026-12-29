// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// A public share of a repository on the installation's own git server answers for every cave that
/// repository is held to: a build is made from the whole of it, so a cave that joined it through
/// another link may be drawn in the shared files as well as one bound to this one.
/// </summary>
/// <remarks>Every account, cave and repository is invented; the git server is a stand-in.</remarks>
public sealed class PipelineShareHostedRepositoryTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private HostedWorld world = null!;

    public async ValueTask InitializeAsync()
    {
        world = await HostedWorld.CreateAsync(
            postgres.ConnectionString, more: services => services.PostConfigure<PipelineOptions>(o => o.PublicSharing = true));
        await world.Rights.AddAsync("publisher", GlobalRoles.Viewer);
    }

    public ValueTask DisposeAsync() => world.DisposeAsync();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cave_that_joins_the_repository_through_another_link_closes_the_share_until_it_is_confirmed_for_it(bool locationProtected)
    {
        var repository = world.Unique("shared");
        var first = await CaveAsync(locationProtected: false);
        var link = await world.HostedLinkAsync(first, repository);
        await world.Rights.GrantOnLinkAsync(link, (world["publisher"].Id, "read, share"));
        await PublishAsync(link, first);
        var made = await world["publisher"].Client.PostAsJsonAsync(Shares(link), Request([first]));
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        var share = await made.Content.ReadFromJsonAsync<JsonElement>();
        var shareId = share.GetProperty("id").GetGuid();
        var address = share.GetProperty("address").GetString()!;
        var page = $"/api/v1/public/builds/{address[(address.LastIndexOf('/') + 1)..]}";
        using var anonymous = world.Rights.Anonymous;
        await OpenAsync(shareId);
        (await anonymous.GetAsync(page)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var other = await CaveAsync(locationProtected);
        await world.HostedLinkAsync(other, repository, existing: true);

        (await anonymous.GetAsync(page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var options = await world["publisher"].Client.GetFromJsonAsync<JsonElement>($"{Shares(link)}/options");
        options.GetProperty("coveredCaves").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ShouldBe([first, other]);
        options.GetProperty("protectedCaves").GetArrayLength().ShouldBe(locationProtected ? 1 : 0);
        var url = $"{Shares(link)}/{shareId}";
        (await PipelineRightsWorld.CodeAsync(await world["publisher"].Client.PutAsJsonAsync(url, Request([first])))).ShouldBe(DataOutCodes.Share.CavesChanged);
        var confirmed = await world["publisher"].Client.PutAsJsonAsync(url, Request([first, other], locationProtected ? [other] : []));
        confirmed.StatusCode.ShouldBe(HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync());
        await OpenAsync(shareId);
        var shown = await anonymous.GetFromJsonAsync<JsonElement>(page);
        shown.GetProperty("caves").GetArrayLength().ShouldBe(1, "a cave of another link is not named to the public");
    }

    private static string Shares(Guid link) => $"/api/v1/pipeline-projects/{link}/shares";

    private async Task OpenAsync(Guid shareId)
    {
        var opened = await ShareOpening.OpenAsync(world["admin"].Client, shareId);
        opened.StatusCode.ShouldBe(HttpStatusCode.OK, await opened.Content.ReadAsStringAsync());
    }

    private async Task<Guid> CaveAsync(bool locationProtected)
    {
        var cave = await world.Rights.CreateCaveAsync(locationProtected: locationProtected);
        await world.Rights.GrantOnCaveAsync(cave, (world["publisher"].Id, "read, share, viewExactLocation", "allow"));
        return cave;
    }

    private async Task PublishAsync(Guid link, Guid cave)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var release = await PublishingTestData.ReleaseAsync(
            db, scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>(), link, [ShareWorld.Plan()], coveredCaves: [cave]);
        await ReleaseBuildTestData.BuildOfAsync(db, release);
        await PublishingTestData.PublicationAsync(db, release, world["owner"].Id);
    }

    private static object Request(Guid[] caves, Guid[]? protectedCaves = null) => new
    {
        title = "Invented share",
        items = new object[] { new { target = "main", output = "plan" } },
        understood = true,
        @checked = true,
        coveredCaves = caves,
        protectedCaves,
    };
}
