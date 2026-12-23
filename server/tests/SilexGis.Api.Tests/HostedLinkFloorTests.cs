// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;

namespace SilexGis.Api.Tests;

/// <summary>
/// A link to a repository on the installation's own git server is held, on every route of the
/// slice, to the caves of the repository as well as its own: the repository's history holds every
/// survey any of its links ever covered, and a build of any link snapshots the whole of it. So a
/// person who may not clone the repository is not shown a build, a log or a file made out of it
/// either — whichever link they read it through, and after the link that brought the cave in is gone.
/// </summary>
/// <remarks>
/// Every account, cave and repository is invented; the git server is a stand-in. Each refusal proves
/// its fixture: the same call answers the same person before the second cave joins the repository,
/// and answers a person who places both caves after.
/// </remarks>
public sealed class HostedLinkFloorTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private HostedWorld world = null!;

    public async ValueTask InitializeAsync() => world = await HostedWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task A_reader_of_one_link_who_does_not_place_the_cave_of_another_link_of_the_repository_is_told_its_builds_are_not_there()
    {
        var reader = await world.Rights.AddAsync("reader", GlobalRoles.Editor);
        var placesBoth = await world.Rights.AddAsync("placesBoth", GlobalRoles.Editor);
        var open = await world.Rights.CreateCaveAsync();
        var other = await world.Rights.CreateCaveAsync();
        var repository = world.Unique("shared");
        var first = await world.HostedLinkAsync(open, repository);
        await world.Rights.GrantOnLinkAsync(first, (reader.Id, "read, execute"), (placesBoth.Id, "read, execute"));
        await world.Rights.GrantOnCaveAsync(other, (reader.Id, "read", "deny"));
        var runId = await world.Rights.BuildAsync(first);
        string[] routes =
        [
            $"/api/v1/pipeline-projects/{first}/runs",
            $"/api/v1/pipeline-runs/{runId}",
            $"/api/v1/pipeline-runs/{runId}/steps/fetch/log",
            $"/api/v1/pipeline-runs/{runId}/artefacts",
        ];

        // The fixture: while the repository holds the open cave alone, the reader reads every one.
        (await VerdictsAsync(reader.Client, routes)).ShouldAllBe(v => v.EndsWith(": ok"));

        // A second link, on a cave the reader does not place, attached to the same repository.
        var second = await world.HostedLinkAsync(other, repository, existing: true);

        (await VerdictsAsync(reader.Client, routes)).ShouldAllBe(v => v.EndsWith(": 404"));
        (await LinkIdsAsync(reader.Client, open)).ShouldNotContain(first);
        (await VerdictsAsync(placesBoth.Client, routes)).ShouldAllBe(v => v.EndsWith(": ok"));

        // The repository keeps the cave in its set when that link goes: so does the floor.
        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{second}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await VerdictsAsync(reader.Client, routes)).ShouldAllBe(v => v.EndsWith(": 404"));
        (await VerdictsAsync(placesBoth.Client, routes)).ShouldAllBe(v => v.EndsWith(": ok"));
    }

    [Fact]
    public async Task A_link_to_a_typed_address_keeps_the_floor_of_its_own_caves()
    {
        var reader = await world.Rights.AddAsync("reader", GlobalRoles.Editor);
        var open = await world.Rights.CreateCaveAsync();
        var other = await world.Rights.CreateCaveAsync();
        await world.Rights.GrantOnCaveAsync(other, (reader.Id, "read", "deny"));
        var hosted = world.Unique("beside");
        await world.HostedLinkAsync(other, hosted);
        var typed = (await world.Rights.LinkAsync(open, world.Rights.Repository().Url)).GetProperty("id").GetGuid();
        await world.Rights.GrantOnLinkAsync(typed, (reader.Id, "read, execute"));
        var runId = await world.Rights.BuildAsync(typed);

        (await VerdictsAsync(reader.Client, [$"/api/v1/pipeline-projects/{typed}/runs", $"/api/v1/pipeline-runs/{runId}"]))
            .ShouldAllBe(v => v.EndsWith(": ok"));
        (await LinkIdsAsync(reader.Client, open)).ShouldContain(typed);
    }

    private static async Task<List<string>> VerdictsAsync(HttpClient client, IEnumerable<string> routes)
    {
        var verdicts = new List<string>();
        foreach (var route in routes)
        {
            verdicts.Add($"{route}: {await PipelineRightsWorld.VerdictAsync(await client.GetAsync(route))}");
        }

        return verdicts;
    }

    private static async Task<List<Guid>> LinkIdsAsync(HttpClient client, Guid caveId)
    {
        var list = await client.GetAsync($"/api/v1/caves/{caveId}/pipeline-projects");
        list.StatusCode.ShouldBe(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());
        return [.. (await list.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().Select(l => l.GetProperty("id").GetGuid())];
    }
}
