// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Infrastructure.Pipelines;

namespace SilexGis.Api.Tests;

/// <summary>
/// What a person may do on the git server is asked of the link's rights for that person, not the
/// caller's — and must be what the API would answer that person in the same minute: for a matrix of
/// accounts and entries, the standing <see cref="PipelineLinkRights"/> gives equals the link's
/// answer to that account, whether it is shown and what its <c>can</c> says.
/// </summary>
/// <remarks>Every account, cave and repository is invented.</remarks>
public sealed class PipelineLinkRightsParityTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PipelineRightsWorld world = null!;

    public async ValueTask InitializeAsync() => world = await PipelineRightsWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task The_standing_of_every_account_is_what_the_link_answers_that_account()
    {
        var cave = await world.CreateCaveAsync();
        var linkId = (await world.LinkAsync(cave, world.Repository().Url)).GetProperty("id").GetGuid();
        var nothing = await world.AddAsync("nothing", GlobalRoles.Viewer);
        var reads = await world.AddAsync("reads", GlobalRoles.Viewer);
        var logs = await world.AddAsync("logs", GlobalRoles.Viewer);
        var all = await world.AddAsync("all", GlobalRoles.Editor);
        var noCaveWrite = await world.AddAsync("noCaveWrite", GlobalRoles.Editor);
        var member = await world.AddAsync("member", GlobalRoles.Editor);
        var cannotPlace = await world.AddAsync("cannotPlace", GlobalRoles.Editor);
        await world.AddAsync("delegate", GlobalRoles.Editor);
        await world.EnrolAsync("member");
        await world.EnrolAsync("noCaveWrite");
        await world.JoinAdministratorsAsync("delegate");
        await world.GrantOnLinkAsync(linkId,
            (reads.Id, "read"),
            (logs.Id, "read, execute"),
            (all.Id, PipelineRightsWorld.AllLinkActions),
            (noCaveWrite.Id, PipelineRightsWorld.AllLinkActions),
            (cannotPlace.Id, PipelineRightsWorld.AllLinkActions));
        await world.GrantOnCaveAsync(cave, (noCaveWrite.Id, "write", "deny"), (cannotPlace.Id, "read", "deny"));
        _ = nothing;
        _ = member;

        var compared = 0;
        foreach (var account in world.Accounts)
        {
            await using var scope = world.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SilexGis.Infrastructure.Persistence.SilexGisDbContext>();
            var rights = scope.ServiceProvider.GetRequiredService<PipelineLinkRights>();
            var project = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == linkId);
            var standing = (await rights.OfAsync(account.Id, project, CancellationToken.None)).ShouldNotBeNull(account.Name);
            var places = await rights.PlacesAllAsync(account.Id, [cave], CancellationToken.None);

            // The link as the cave's list answers it to that account: shown or not, and what it may do.
            var list = await account.Client.GetAsync($"/api/v1/caves/{cave}/pipeline-projects");
            var shown = list.StatusCode == HttpStatusCode.OK
                ? (await list.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().Where(l => l.GetProperty("id").GetGuid() == linkId).ToList()
                : [];
            (standing.See && places).ShouldBe(shown.Count == 1, $"{account.Name}: shown ({(int)list.StatusCode})");
            if (shown.Count == 1)
            {
                var can = shown[0].GetProperty("can");
                standing.Logs.ShouldBe(can.GetProperty("logs").GetBoolean(), $"{account.Name}: logs");
                standing.EditSource.ShouldBe(can.GetProperty("editSource").GetBoolean(), $"{account.Name}: edit source");
                compared++;
            }

            standing.Draft.ShouldBeFalse();
        }

        compared.ShouldBeGreaterThanOrEqualTo(5, "the fixture: most of the matrix is shown the link");
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            var rights = scope.ServiceProvider.GetRequiredService<PipelineLinkRights>();
            var project = await scope.ServiceProvider.GetRequiredService<SilexGis.Infrastructure.Persistence.SilexGisDbContext>()
                .PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == linkId);
            (await rights.OfAsync(Guid.NewGuid(), project, CancellationToken.None)).ShouldBeNull("an account that is not there has no standing");
            (await rights.OfAsync(cannotPlace.Id, project, CancellationToken.None))!.See.ShouldBeTrue(
                "the fixture: the floor is not asked here, so one who cannot place the cave still holds the rule");
        }
    }
}
