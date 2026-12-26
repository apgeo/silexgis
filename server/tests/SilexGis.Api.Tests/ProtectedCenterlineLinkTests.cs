// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Access;
using SilexGis.Domain.Settings;

namespace SilexGis.Api.Tests;

/// <summary>
/// A protected cave's centerline answers its own address with a not-found to whoever may not
/// place it exactly, so no list of links may name it to them either: not the feature's own
/// links, whatever their kind, and not a link chip, whatever the installation reveals about
/// associations. Neither may naming it in a write confirm that it exists, nor a replace from
/// the shortened list sever it.
/// </summary>
public sealed class ProtectedCenterlineLinkTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private GraphTestKit kit = null!;

    public ProtectedCenterlineLinkTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(postgres.ConnectionString);

    public async ValueTask InitializeAsync() => kit = await GraphTestKit.CreateAsync(factory, "pcl");

    [Fact]
    public async Task A_feature_link_that_does_not_locate_never_names_one()
    {
        var m = Guid.NewGuid().ToString("N")[..8];
        var line = await GuardedLineAsync(m);
        var open = await kit.CenterlineAsync(await kit.CaveAsync($"Open cave {m}"), $"open-line-{m}.gpx");
        var spring = await kit.FeatureAsync($"Spring {m}");
        await kit.FeatureLinksAsync(spring, (line, "related"), (open, "related"));

        (await LinkedToAsync(kit.Owner, spring)).ShouldBe([line, open], ignoreOrder: true);

        // An unprotected centerline is an ordinary feature and stays listed.
        (await LinkedToAsync(kit.Viewer, spring)).ShouldBe([open]);
        (await kit.Viewer.GetAsync($"/api/v1/features/{line}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await kit.Viewer.GetAsync($"/api/v1/features/{line}/links")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_replace_keeps_the_hidden_link_and_naming_it_is_a_miss()
    {
        var m = Guid.NewGuid().ToString("N")[..8];
        var line = await GuardedLineAsync(m);
        var spring = await kit.FeatureAsync($"Written spring {m}");
        var other = await kit.FeatureAsync($"Written other {m}");
        await kit.FeatureLinksAsync(spring, (line, "related"));
        await kit.GrantViewerAsync(spring, AccessAction.Read | AccessAction.Write);

        var named = await PutLinksAsync(kit.Viewer, spring, line);
        named.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await named.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()
            .ShouldBe("feature.link_target_not_found");

        var blind = await PutLinksAsync(kit.Viewer, spring, other);
        blind.StatusCode.ShouldBe(HttpStatusCode.OK, await blind.Content.ReadAsStringAsync());
        (await LinkedToAsync(kit.Viewer, spring)).ShouldBe([other]);
        (await LinkedToAsync(kit.Owner, spring)).ShouldBe([line, other], ignoreOrder: true);
    }

    [Fact]
    public async Task A_link_chip_never_names_one_even_where_associations_are_revealed()
    {
        var m = Guid.NewGuid().ToString("N")[..8];
        var line = await GuardedLineAsync(m);
        var title = $"guarded-line-{m}";

        // A sibling without a drawn position the viewer could read: beside one, the reveal
        // setting would withhold the member anyway and this would prove nothing.
        var guardedSibling = await kit.CaveAsync($"Sibling cave {m}", locationProtected: true);
        var link = await kit.ResLinkAsync(guardedSibling, line);

        await SetRevealAsync(true);
        try
        {
            var owners = await GraphTestKit.BodyAsync(kit.Owner, $"/api/v1/reslinks/{link}");
            owners.GetRawText().ShouldContain(title);

            var viewers = await GraphTestKit.BodyAsync(kit.Viewer, $"/api/v1/reslinks/{link}");
            viewers.GetRawText().ShouldNotContain(title);
            var members = viewers.GetProperty("members").EnumerateArray().ToList();

            // The setting is really on: the cave beside it is named.
            members.Single(x => x.GetProperty("targetId").GetGuid() == guardedSibling)
                .GetProperty("display").GetProperty("title").GetString().ShouldBe($"Sibling cave {m}");
            members.Where(x => x.GetProperty("targetId").GetGuid() == line)
                .ShouldAllBe(x => x.GetProperty("display").ValueKind == JsonValueKind.Null);

            // And its own panel is as closed as its own address.
            (await kit.Viewer.GetAsync($"/api/v1/reslinks/for-target?type=feature&id={line}")).StatusCode
                .ShouldBe(HttpStatusCode.NotFound);
        }
        finally
        {
            await SetRevealAsync(false);
        }
    }

    private async Task<Guid> GuardedLineAsync(string marker) =>
        await kit.CenterlineAsync(
            await kit.CaveAsync($"Guarded cave {marker}", locationProtected: true), $"guarded-line-{marker}.gpx");

    private static async Task<List<Guid>> LinkedToAsync(HttpClient client, Guid from) =>
        [.. (await GraphTestKit.BodyAsync(client, $"/api/v1/features/{from}/links")).EnumerateArray()
            .Select(l => l.GetProperty("toId").GetGuid())];

    private static Task<HttpResponseMessage> PutLinksAsync(HttpClient client, Guid from, Guid to) =>
        client.PutAsJsonAsync($"/api/v1/features/{from}/links", new
        {
            links = new[] { new { toId = to, linkKindCode = "related", note = (string?)null } },
        });

    private async Task SetRevealAsync(bool reveal)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IAppSettingsService>().SaveAsync(
            AppSettingSections.Protection, new ProtectionSettings { RevealProtectedAssociations = reveal });
    }

    public async ValueTask DisposeAsync()
    {
        await kit.DisposeAsync();
        Dispose();
    }

    public void Dispose() => factory.Dispose();
}
