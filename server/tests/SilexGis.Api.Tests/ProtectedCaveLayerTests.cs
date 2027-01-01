// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Features.Filters;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Filters;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Filters;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// A vector layer a linked repository publishes while it covers a cave whose location is protected: made
/// like any other, and shown only to people who may see exactly where every cave it may draw is. For
/// everybody else it does not exist, on any path that could tell of it, whatever its audience — a member
/// of the club, an editor who reads every document, an account the layer is open to, a visitor.
/// </summary>
/// <remarks>
/// The layer here is tied to an open cave and drawn from a repository that covers a protected one as well,
/// which is the harder case: nothing about the cave it is tied to withholds it. Beside it stands a layer
/// of a repository of the open cave alone, so that each path is seen to answer. Releases are written into
/// the tables; publications go through the route and their job, with the real writers. Every account, cave
/// and file is invented.
/// </remarks>
public sealed class ProtectedCaveLayerTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private const string Places = "read, write, share, viewExactLocation";
    private const string WorldBbox = "-180,-90,180,90";

    /// <summary>A longitude only the withheld layer's file holds.</summary>
    private const string DrawnAt = "25.641237";

    private static readonly string[] ShutOut = ["member", "editor", "outsider"];
    private static readonly string[] LetIn = ["publisher", "owner", "placer"];

    private readonly string tag = Guid.NewGuid().ToString("N")[..8];
    private PipelineRightsWorld world = null!;
    private Guid openCave;
    private Guid hiddenCave;
    private Guid linkId;
    private Guid otherLink;

    /// <summary>The withheld layer's name, which is its output's too, and the contrast's.</summary>
    private string Hidden => $"hidden{tag}";

    private string Open => $"plain{tag}";

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(
            postgres.ConnectionString,
            configure: services => services.PostConfigure<PipelineOptions>(o => o.PublishEveryBuildOffered = true),
            settings: new Dictionary<string, string?> { ["Pipeline:PublicSharing"] = "true" });
        await world.AddAsync("publisher", GlobalRoles.Editor);
        await world.AddAsync("placer", GlobalRoles.Viewer);
        await world.AddAsync("member", GlobalRoles.Viewer);
        await world.EnrolAsync("member");
        await world.AddAsync("editor", GlobalRoles.Editor);
        await world.AddAsync("outsider", GlobalRoles.Viewer);
        openCave = await world.CreateCaveAsync();
        hiddenCave = await ProtectedCaveAsync();
        await LetInAsync(hiddenCave);
        linkId = await LinkAsync(openCave);
        otherLink = await LinkAsync(openCave);
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    // ---- every way a layer is made or given a file ------------------------------------------------

    [Fact]
    public async Task Published_by_hand_it_is_tied_and_marked_as_it_is_made_and_the_person_is_told_who_will_see_it()
    {
        await BindAsync();
        await ReleaseAsync(linkId, Hidden, [openCave, hiddenCave]);
        var preview = await world["publisher"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{linkId}/releases/1/publish-preview");
        var offered = preview.GetProperty("actions").EnumerateArray().Single();
        offered.GetProperty("outcome").GetString().ShouldBe("create");
        offered.GetProperty("onlyForPlacers").GetBoolean().ShouldBeTrue();

        var number = await AskAsync(linkId, 1);
        await RunPublicationAsync(linkId, number);

        // Before the import has read a row of the file, the layer is already nobody's but theirs.
        var layer = await LayerAsync(linkId);
        layer.ImportStatus.ShouldNotBe(GeofileImportStatus.Imported);
        layer.CaveFeatureId.ShouldBe(openCave);
        layer.BuildCaves.ShouldNotBeNull().ShouldBe([openCave, hiddenCave], ignoreOrder: true);
        layer.Visibility.ShouldBe(Visibility.Authenticated);
        await ShownToThemAloneAsync(layer.Id);

        await ImportAsync();
        await ShownToThemAloneAsync(layer.Id);
        var result = await world["publisher"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{linkId}/publications/{number}");
        var done = result.GetProperty("actions").EnumerateArray().Single();
        done.GetProperty("entityId").GetGuid().ShouldBe(layer.Id);
        done.GetProperty("onlyForPlacers").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Published_automatically_it_is_shown_to_nobody_else_either()
    {
        await BindAsync();
        await world.DbAsync(db => db.PipelineProjects.Where(p => p.Id == linkId).ExecuteUpdateAsync(s => s.SetProperty(p => p.LastSeenCommit, Commit)));
        var mode = await world["publisher"].Client.PutAsJsonAsync(
            $"/api/v1/pipeline-projects/{linkId}/publish-mode", new { mode = "everyBuild", acknowledge = new[] { PublishPowers.NewVectorLayer } });
        mode.StatusCode.ShouldBe(HttpStatusCode.OK, await mode.Content.ReadAsStringAsync());

        foreach (var number in new[] { 1, 2 })
        {
            var release = await ReleaseAsync(linkId, Hidden, [openCave, hiddenCave], longitude: number == 1 ? DrawnAt : "25.651237");
            await using (var scope = world.Factory.Services.CreateAsyncScope())
            {
                (await scope.ServiceProvider.GetServices<IProcessingJobHandler>().OfType<ReleaseFollowUpHandler>().Single()
                    .FollowUpAsync(release.Id, CancellationToken.None)).ShouldBe(ReleaseFollowUpOutcome.Published);
            }

            await RunPublicationAsync(linkId, number);
            await ShownToThemAloneAsync((await LayerAsync(linkId)).Id);
            await ImportAsync();
            await ShownToThemAloneAsync((await LayerAsync(linkId)).Id);
        }
    }

    /// <summary>
    /// A layer is data of every cave in it, so one that may draw a cave fewer people read is shown to those
    /// few. Whoever publishes it is told, before and after — and not of a cave as many people read, nor, where
    /// a protected cave says it already, twice.
    /// </summary>
    [Fact]
    public async Task Whoever_publishes_a_layer_is_told_that_a_cave_beside_it_is_read_by_fewer_people()
    {
        async Task<(bool ByFewer, bool ForPlacers)> ToldAsync(string of)
        {
            var action = (await world["publisher"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-projects/{linkId}/{of}"))
                .GetProperty("actions").EnumerateArray().Single();
            return (action.GetProperty("readByFewer").GetBoolean(), action.GetProperty("onlyForPlacers").GetBoolean());
        }

        const string preview = "releases/1/publish-preview?rollback=true";
        await ProtectAsync(hiddenCave, false);
        await BindAsync();
        await ReleaseAsync(linkId, Hidden, [openCave, hiddenCave]);
        (await ToldAsync(preview)).ShouldBe((false, false), "as many people read either cave");

        await world.DbAsync(db => db.Features.Where(f => f.Id == hiddenCave).ExecuteUpdateAsync(s => s.SetProperty(f => f.Visibility, Visibility.Private)));
        (await ToldAsync(preview)).ShouldBe((true, false));
        var number = await AskAsync(linkId, 1);
        await RunPublicationAsync(linkId, number);
        await ImportAsync();
        (await ToldAsync($"publications/{number}")).ShouldBe((true, false));

        // And it is so.
        var layer = (await LayerAsync(linkId)).Id;
        (await StatusAsync("outsider", layer)).ShouldBe(HttpStatusCode.NotFound);
        (await StatusAsync("placer", layer)).ShouldBe(HttpStatusCode.OK);

        await ProtectAsync(hiddenCave, true);
        (await ToldAsync($"publications/{number}")).ShouldBe((false, true));
    }

    /// <summary>
    /// The first file of the layer drew the open cave alone, and everybody read it. From the publication
    /// that covers the protected one it is withheld, and going back to the first does not open it: the
    /// earlier files of a layer stay with it.
    /// </summary>
    [Fact]
    public async Task Going_back_to_an_earlier_version_does_not_open_it()
    {
        await ReleaseAsync(linkId, Hidden, [openCave], longitude: "25.661237");
        await PublishAsync(linkId, 1);
        var layer = (await LayerAsync(linkId)).Id;
        (await StatusAsync("outsider", layer)).ShouldBe(HttpStatusCode.OK);

        await BindAsync();
        await ShownToThemAloneAsync(layer);
        await ReleaseAsync(linkId, Hidden, [openCave, hiddenCave]);
        await PublishAsync(linkId, 2);
        await ShownToThemAloneAsync(layer);
        await UnbindAsync();
        await ShownToThemAloneAsync(layer);

        await PublishAsync(linkId, 1, rollback: true);
        (await LayerAsync(linkId)).BuildCaves.ShouldNotBeNull().ShouldContain(hiddenCave);
        await ShownToThemAloneAsync(layer);
    }

    /// <summary>A publication that has nothing to write still puts back what the layer is judged by.</summary>
    [Fact]
    public async Task A_layer_that_lost_its_tie_and_its_caves_is_given_them_by_the_next_publication()
    {
        await BindAsync();
        await ReleaseAsync(linkId, Hidden, [openCave, hiddenCave]);
        await PublishAsync(linkId, 1);
        var layer = (await LayerAsync(linkId)).Id;
        await world.DbAsync(db => db.Geofiles.Where(g => g.Id == layer).ExecuteUpdateAsync(s => s
            .SetProperty(g => g.CaveFeatureId, (Guid?)null).SetProperty(g => g.BuildCaves, (Guid[]?)null)));

        await PublishAsync(linkId, 1);

        var row = await LayerAsync(linkId);
        row.CaveFeatureId.ShouldBe(openCave);
        row.BuildCaves.ShouldNotBeNull().ShouldBe([openCave, hiddenCave], ignoreOrder: true);
        await ShownToThemAloneAsync(layer);
    }

    // ---- which caves decide -------------------------------------------------------------------------

    /// <summary>Placing one of two protected caves is not placing both, whichever the layer is tied to.</summary>
    [Fact]
    public async Task Every_cave_it_may_draw_is_asked_and_none_opens_it_for_another()
    {
        await BindAsync();
        var second = await ProtectedCaveAsync();
        await LetInAsync(second, "publisher");
        await world.DbAsync(db => PublishingTestData.BindAsync(db, linkId, "north", second, world["owner"].Id));
        await ReleaseAsync(linkId, Hidden, [openCave, hiddenCave, second]);
        await PublishAsync(linkId, 1);
        var layer = (await LayerAsync(linkId)).Id;

        (await StatusAsync("publisher", layer)).ShouldBe(HttpStatusCode.OK);
        (await StatusAsync("placer", layer)).ShouldBe(HttpStatusCode.NotFound);

        // Tied to a protected cave they place, they are still asked about the other one.
        await world.DbAsync(db => db.Geofiles.Where(g => g.Id == layer).ExecuteUpdateAsync(s => s.SetProperty(g => g.CaveFeatureId, hiddenCave)));
        (await StatusAsync("placer", layer)).ShouldBe(HttpStatusCode.NotFound);

        await LetInAsync(second);
        (await StatusAsync("placer", layer)).ShouldBe(HttpStatusCode.OK);
        await ShownToThemAloneAsync(layer);
    }

    /// <summary>The layer's own audience, opened as wide as it goes by the one who published it, admits nobody past the caves.</summary>
    [Fact]
    public async Task No_audience_opens_it_to_somebody_who_may_not_place_every_cave()
    {
        var layer = await HiddenLayerAsync();
        await world.EnrolAsync("publisher");
        foreach (var audience in new[] { Visibility.CavingGroup, Visibility.Authenticated, Visibility.Public })
        {
            var saved = await world["publisher"].Client.PutAsJsonAsync($"/api/v1/geofiles/{layer}", new
            {
                name = Hidden,
                description = (string?)null,
                style = (object?)null,
                cavingGroupId = audience == Visibility.CavingGroup ? world.ClubId : (Guid?)null,
                visibility = JsonNamingPolicy.CamelCase.ConvertName(audience.ToString()),
            });
            saved.StatusCode.ShouldBe(HttpStatusCode.OK, $"{audience}: {await saved.Content.ReadAsStringAsync()}");
            (await LayerAsync(linkId)).Visibility.ShouldBe(audience);
            await ShutOutAsync(layer);
        }

        // Nor does a rule written on the layer for one person.
        (await world.GrantAsync("publisher", "geofile", layer, [.. ShutOut.Select(a => (world[a].Id, "read", "allow"))]))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        await ShutOutAsync(layer);
    }

    // ---- what changes afterwards --------------------------------------------------------------------

    [Fact]
    public async Task Protecting_the_cave_later_withholds_it_at_once_and_lifting_the_protection_shows_it_again()
    {
        await ProtectAsync(hiddenCave, false);
        var layer = await HiddenLayerAsync();
        var before = await LayerAsync(linkId);
        (await StatusAsync("outsider", layer)).ShouldBe(HttpStatusCode.OK);

        await ProtectAsync(hiddenCave, true);
        await ShownToThemAloneAsync(layer);

        await ProtectAsync(hiddenCave, false);
        foreach (var account in ShutOut)
        {
            (await StatusAsync(account, layer)).ShouldBe(HttpStatusCode.OK, account);
        }

        // Asked at each read: nothing on the layer was narrowed, so nothing has to be put back.
        (await LayerAsync(linkId)).Visibility.ShouldBe(before.Visibility);
    }

    [Fact]
    public async Task A_protected_cave_added_to_the_link_counts_from_that_moment_for_good()
    {
        linkId = (await world.LinkAsync(openCave, world.Repository().Url, definition: PipelineSeveralCavesTests.TwoTargets())).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(linkId, (world["publisher"].Id, "read, share"));
        await ReleaseAsync(linkId, Hidden, [openCave]);
        await PublishAsync(linkId, 1);
        var layer = (await LayerAsync(linkId)).Id;
        (await StatusAsync("outsider", layer)).ShouldBe(HttpStatusCode.OK);

        // Linked by a person, who says so that the repository holds the cave: the file published before may draw it.
        var target = $"/api/v1/pipeline-projects/{linkId}/targets/second/cave";
        var bound = await world["owner"].Client.PutAsJsonAsync(target, new { caveId = hiddenCave });
        bound.StatusCode.ShouldBe(HttpStatusCode.OK, await bound.Content.ReadAsStringAsync());
        await ShownToThemAloneAsync(layer);

        // Taken back before anything else was published, it still counts.
        (await world["owner"].Client.DeleteAsync(target)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await world.DbAsync(db => db.PipelineProjectTargets.CountAsync(t => t.PipelineProjectId == linkId))).ShouldBe(0);
        await ShownToThemAloneAsync(layer);
    }

    /// <summary>
    /// A cave the layer is judged by through its link alone — another link of the same hosted repository
    /// brought it in since the last publication — is kept on the layer when the link is unlinked.
    /// </summary>
    [Fact]
    public async Task What_the_link_said_of_the_layer_is_kept_when_it_is_unlinked()
    {
        await ReleaseAsync(linkId, Hidden, [openCave]);
        await PublishAsync(linkId, 1);
        var layer = await LayerAsync(linkId);
        layer.BuildCaves.ShouldBe([openCave]);
        await BindAsync();
        await ShownToThemAloneAsync(layer.Id);

        (await world["owner"].Client.DeleteAsync($"/api/v1/pipeline-projects/{linkId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await ShownToThemAloneAsync(layer.Id);
    }

    [Fact]
    public async Task A_cave_in_the_bin_or_gone_for_good_still_withholds_it()
    {
        var layer = await HiddenLayerAsync();
        await world.DbAsync(db => db.Features.Where(f => f.Id == hiddenCave).ExecuteUpdateAsync(s => s.SetProperty(f => f.DeletedAt, DateTimeOffset.UtcNow)));
        await ShutOutAsync(layer);
        await world.DbAsync(db => db.Features.IgnoreQueryFilters().Where(f => f.Id == hiddenCave).ExecuteUpdateAsync(s => s.SetProperty(f => f.DeletedAt, (DateTimeOffset?)null)));

        await PurgeAsync(hiddenCave);

        // Nobody can say any more who may know where it was; a full administrator still can.
        await ShutOutAsync(layer);
        (await StatusAsync("placer", layer)).ShouldBe(HttpStatusCode.NotFound);
        (await StatusAsync("admin", layer)).ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>A layer of the purged cave itself goes with it, and so does the document of its files.</summary>
    [Fact]
    public async Task The_document_of_a_layer_goes_with_the_cave_it_is_tied_to()
    {
        var (link, layer) = await LayerOfTheProtectedCaveAsync();
        var (document, file) = await KeptInAsync(layer);

        (await PurgeAsync(hiddenCave)).ShouldContain(file);

        (await world.DbAsync(db => db.Geofiles.AnyAsync(g => g.Id == layer))).ShouldBeFalse();
        (await world.DbAsync(db => db.Documents.IgnoreQueryFilters().AnyAsync(d => d.Id == document))).ShouldBeFalse();
        (await world.DbAsync(db => db.StoredFiles.IgnoreQueryFilters().AnyAsync(f => f.Id == file))).ShouldBeFalse();
        link.ShouldNotBe(Guid.Empty);
    }

    /// <summary>
    /// Somebody hung an earlier revision on something of their own, so the document outlives the layer: it
    /// stays withheld as the layer was, whether the layer was deleted or went with its cave.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_document_kept_after_its_layer_is_still_withheld(bool purged)
    {
        var (link, layer) = await LayerOfTheProtectedCaveAsync();
        var (document, first) = await KeptInAsync(layer);
        await ReleaseAsync(link, Hidden, [hiddenCave], longitude: "25.661237");
        await PublishAsync(link, 2);
        await world.DbAsync(async db =>
        {
            db.Attachments.Add(new Attachment { FileId = first, FeatureId = openCave, Role = AttachmentRole.Other, AddedBy = world["publisher"].Id });
            await db.SaveChangesAsync();
        });

        if (purged)
        {
            await PurgeAsync(hiddenCave);
        }
        else
        {
            (await world["publisher"].Client.DeleteAsync($"/api/v1/geofiles/{layer}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        (await world.DbAsync(db => db.Geofiles.AnyAsync(g => g.Id == layer))).ShouldBeFalse();
        (await world.DbAsync(db => db.Documents.AnyAsync(d => d.Id == document))).ShouldBeTrue();
        foreach (var account in ShutOut)
        {
            (await AskedAsync(account, $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.NotFound, account);
            (await AskedAsync(account, $"/api/v1/files/{first}")).ShouldBe(HttpStatusCode.NotFound, account);
        }

        // Whoever could place the cave keeps it; a cave that is gone is placed by nobody.
        (await AskedAsync("publisher", $"/api/v1/documents/{document}")).ShouldBe(purged ? HttpStatusCode.NotFound : HttpStatusCode.OK);
        (await AskedAsync("admin", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_publisher_shut_out_since_is_told_only_that_a_layer_of_theirs_is_there()
    {
        var layer = await HiddenLayerAsync();
        await world.GrantOnCaveAsync(hiddenCave, (world["placer"].Id, Places, "allow"));

        (await StatusAsync("publisher", layer)).ShouldBe(HttpStatusCode.NotFound);
        var lines = await world["publisher"].Client.GetFromJsonAsync<JsonElement>("/api/v1/me/withheld-layers");
        lines.EnumerateArray().ShouldHaveSingleItem().GetProperty("id").GetGuid().ShouldBe(layer);
        lines.ToString().ShouldNotContain(Hidden);
        (await world["member"].Client.GetFromJsonAsync<JsonElement>("/api/v1/me/withheld-layers")).GetArrayLength().ShouldBe(0);
    }

    // ---- every path that could tell of it -----------------------------------------------------------

    [Fact]
    public async Task No_path_that_names_a_layer_tells_anybody_else_of_it()
    {
        var (layer, plain) = await BothLayersAsync();
        var notices = new Dictionary<(string, Guid), long>();
        foreach (var account in ShutOut.Concat(LetIn))
        {
            foreach (var id in new[] { layer, plain })
            {
                notices[(account, id)] = await NoticeAsync(account, id);
            }
        }

        var reslink = await ReslinkAsync(layer, plain);
        var view = await ViewAsync(layer, plain);
        var (preview, commit) = await StagedAsync(plain);

        // Each path asked of the layer itself. What answers "not found" to those shut out has to answer
        // them otherwise about the other layer, or it says nothing.
        var paths = new Dictionary<string, Func<HttpClient, Guid, Task<HttpResponseMessage>>>
        {
            ["the layer"] = (c, id) => c.GetAsync($"/api/v1/geofiles/{id}"),
            ["its status"] = (c, id) => c.GetAsync($"/api/v1/geofiles/{id}/status"),
            ["its columns"] = (c, id) => c.GetAsync($"/api/v1/geofiles/{id}/columns"),
            ["its features on the map"] = (c, id) => c.GetAsync($"/api/v1/map/geofiles/{id}/features?bbox={WorldBbox}"),
            ["its rules"] = (c, id) => c.GetAsync($"/api/v1/objects/geofile/{id}/access"),
            ["what is attached to it"] = (c, id) => c.GetAsync($"/api/v1/attachments?entityType=geofile&entityId={id}"),
            ["its staged import"] = (c, id) => c.GetAsync($"/api/v1/geofiles/{id}/import/session"),
            ["its import preview"] = (c, id) => c.PostAsJsonAsync($"/api/v1/geofiles/{id}/import/preview", preview),
            ["a change of it"] = (c, id) => c.PutAsJsonAsync($"/api/v1/geofiles/{id}", new { name = "Renamed", visibility = "authenticated" }),
            ["reading it again"] = (c, id) => c.PostAsJsonAsync($"/api/v1/geofiles/{id}/reimport", new { sourceOptions = (object?)null }),
            ["committing its staged import"] = (c, id) => c.PostAsJsonAsync($"/api/v1/geofiles/{id}/import/commit", commit),
            ["another file for it"] = (c, id) => c.PostAsync($"/api/v1/geofiles/{id}/file", new MultipartFormDataContent
            {
                { new ByteArrayContent(Kml("25.681237")), "file", "invented.kml" },
            }),
            ["deleting it"] = (c, id) => c.DeleteAsync($"/api/v1/geofiles/{id}"),
        };
        foreach (var format in new[] { "geojson", "gpx", "kml", "csv", "shapefile" })
        {
            paths[$"its export as {format}"] = (c, id) => c.GetAsync($"/api/v1/geofiles/{id}/export?format={format}");
        }

        string[] changing = ["a change of it", "reading it again", "committing its staged import", "another file for it", "deleting it"];
        List<string> wrong = [];
        foreach (var account in ShutOut)
        {
            foreach (var (path, ask) in paths)
            {
                using var withheld = await ask(world[account].Client, layer);
                var body = await withheld.Content.ReadAsStringAsync();
                if (withheld.StatusCode != HttpStatusCode.NotFound || Tells(body))
                {
                    wrong.Add($"{account}, {path}: {(int)withheld.StatusCode}");
                }

                // The same words as for a layer nobody made.
                using var invented = await ask(world[account].Client, Guid.NewGuid());
                if (invented.StatusCode != withheld.StatusCode || CodeOf(await invented.Content.ReadAsStringAsync()) != CodeOf(body))
                {
                    wrong.Add($"{account}, {path}: said otherwise than of a layer that never was");
                }

                // An editor may change the other layer, which the lists below still have to find.
                if (account == "editor" && changing.Contains(path))
                {
                    continue;
                }

                using var other = await ask(world[account].Client, plain);
                if (other.StatusCode == HttpStatusCode.NotFound)
                {
                    wrong.Add($"{account}, {path}: the layer they are shown is not found either");
                }
            }
        }

        wrong.ShouldBeEmpty(string.Join('\n', wrong));

        // Each path that names layers among other things.
        var lists = new Dictionary<string, Func<HttpClient, Task<HttpResponseMessage>>>
        {
            ["the list"] = c => c.GetAsync($"/api/v1/geofiles?search={tag}&pageSize=100"),
            ["the filter's hits"] = c => c.PostAsJsonAsync("/api/v1/filters/query", Filter()),
            ["the search for a link's target"] = c => c.GetAsync($"/api/v1/graph/search?q={tag}"),
            ["the export of the list"] = c => c.GetAsync($"/api/v1/geofiles/export?format=geojson&search={tag}"),
            ["the export of the list as KML"] = c => c.GetAsync($"/api/v1/geofiles/export?format=kml&search={tag}"),
            ["a link between things"] = c => c.GetAsync($"/api/v1/reslinks/{reslink}"),
        };
        foreach (var (path, ask) in lists)
        {
            foreach (var account in ShutOut)
            {
                using var answer = await ask(world[account].Client);
                var body = await answer.Content.ReadAsStringAsync();
                answer.StatusCode.ShouldBe(HttpStatusCode.OK, $"{account}, {path}: {body}");
                body.ShouldContain(Open, customMessage: $"{account}, {path}");
                Tells(body).ShouldBeFalse($"{account}, {path}");
            }

            foreach (var account in LetIn)
            {
                using var answer = await ask(world[account].Client);
                (await answer.Content.ReadAsStringAsync()).ShouldContain(Hidden, customMessage: $"{account}, {path}");
            }
        }

        foreach (var account in ShutOut)
        {
            var client = world[account].Client;
            (await TotalAsync(client)).ShouldBe(1, $"{account}: the count beside the list");
            var shut = await client.GetFromJsonAsync<JsonElement>($"/api/v1/notifications/{notices[(account, layer)]}");
            shut.GetProperty("targetWithheld").GetBoolean().ShouldBeTrue(account);
            shut.GetProperty("url").ValueKind.ShouldBe(JsonValueKind.Null, account);
            (await client.GetFromJsonAsync<JsonElement>($"/api/v1/notifications/{notices[(account, plain)]}"))
                .GetProperty("targetWithheld").GetBoolean().ShouldBeFalse(account);
        }

        foreach (var account in LetIn)
        {
            (await TotalAsync(world[account].Client)).ShouldBe(2, account);
            (await world[account].Client.GetFromJsonAsync<JsonElement>($"/api/v1/notifications/{notices[(account, layer)]}"))
                .GetProperty("targetWithheld").GetBoolean().ShouldBeFalse(account);
        }

        // The dashboard's number goes up by one for those shut out when the protection ends, and by none for the rest.
        var before = new Dictionary<string, int>();
        foreach (var account in ShutOut.Concat(LetIn))
        {
            before[account] = await CountedAsync(world[account].Client);
        }

        await ProtectAsync(hiddenCave, false);
        foreach (var account in ShutOut.Concat(LetIn))
        {
            (await CountedAsync(world[account].Client)).ShouldBe(before[account] + (ShutOut.Contains(account) ? 1 : 0), account);
        }

        await ProtectAsync(hiddenCave, true);

        // A view of the map somebody shared holds what its author switched on; the layer behind it is not drawn for its visitor.
        using var anonymous = world.Anonymous;
        var shared = await anonymous.GetStringAsync($"/api/v1/shared/views/{view}");
        Tells(shared).ShouldBeFalse("a shared view");
        shared.ShouldNotContain(layer.ToString());
    }

    /// <summary>
    /// The layer's file is kept as a document private to who published it, and an editor reads every
    /// document: the outline must not be had from there.
    /// </summary>
    [Fact]
    public async Task The_document_its_file_is_kept_in_is_withheld_with_it()
    {
        var (layer, plain) = await BothLayersAsync();
        var (document, file) = await KeptInAsync(layer);
        var (openDocument, openFile) = await KeptInAsync(plain);

        (await AskedAsync("editor", $"/api/v1/documents/{openDocument}")).ShouldBe(HttpStatusCode.OK, "an editor reads every other document");
        (await AskedAsync("editor", $"/api/v1/files/{openFile}")).ShouldBe(HttpStatusCode.OK);
        foreach (var account in ShutOut)
        {
            (await AskedAsync(account, $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.NotFound, account);
            (await AskedAsync(account, $"/api/v1/files/{file}")).ShouldBe(HttpStatusCode.NotFound, account);
        }

        var listed = await world["editor"].Client.GetStringAsync($"/api/v1/documents/unfiled?pageSize=100");
        listed.ShouldContain(openDocument.ToString());
        listed.ShouldNotContain(document.ToString());
        (await AskedAsync("publisher", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.OK, "they are shown the layer");

        // Hung on the open cave, it is still not handed to everybody who reads that cave.
        var hung = await world["publisher"].Client.PostAsJsonAsync("/api/v1/attachments", new
        {
            fileId = file, entityType = "feature", entityId = openCave, role = "document", caption = (string?)null, sortOrder = 0,
        });
        hung.StatusCode.ShouldBe(HttpStatusCode.Created, await hung.Content.ReadAsStringAsync());
        var hangs = $"/api/v1/attachments?entityType=feature&entityId={openCave}";
        (await world["placer"].Client.GetStringAsync(hangs)).ShouldContain(file.ToString());
        foreach (var account in ShutOut)
        {
            (await AskedAsync(account, $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.NotFound, account);
            var seen = await world[account].Client.GetStringAsync(hangs);
            Tells(seen).ShouldBeFalse(account);
            seen.ShouldNotContain(file.ToString(), customMessage: account);
        }

        await ProtectAsync(hiddenCave, false);
        (await AskedAsync("editor", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.OK, "nothing withholds it any more");
    }

    /// <summary>
    /// The document belongs to whoever published first; others publish into it since, over caves the first
    /// may not place. Owning it hands them nothing of that: not the document, not a revision, their own first
    /// one neither, nor a rule written on it for them.
    /// </summary>
    [Fact]
    public async Task Whoever_published_first_does_not_keep_what_others_published_since()
    {
        await world.AddAsync("second", GlobalRoles.Editor);
        await world.GrantOnLinkAsync(linkId, (world["publisher"].Id, "read, share"), (world["second"].Id, "read, share"));
        await ReleaseAsync(linkId, Hidden, [openCave], longitude: "25.661237");
        await PublishAsync(linkId, 1);
        var layer = (await LayerAsync(linkId)).Id;
        var (document, first) = await KeptInAsync(layer);
        (await AskedAsync("publisher", $"/api/v1/documents/{document}")).ShouldBe(HttpStatusCode.OK);
        (await AskedAsync("publisher", $"/api/v1/files/{first}")).ShouldBe(HttpStatusCode.OK);
        (await world["publisher"].Client.GetStringAsync("/api/v1/documents/unfiled?pageSize=100")).ShouldContain(document.ToString());
        var theirs = await DeliveryTokenAsync("publisher", first);

        await world.GrantOnCaveAsync(hiddenCave, (world["placer"].Id, Places, "allow"), (world["second"].Id, Places, "allow"));
        await BindAsync();
        await ReleaseAsync(linkId, Hidden, [openCave, hiddenCave]);
        await RunPublicationAsync(linkId, await AskAsync(linkId, 2, by: "second"));
        await ImportAsync("second");
        var (still, drawn) = await KeptInAsync(layer);
        still.ShouldBe(document);
        drawn.ShouldNotBe(first);
        var word = $"read{tag}";
        await world.DbAsync(async db =>
        {
            db.DocumentPages.Add(new DocumentPage { FileId = drawn, PageNumber = 1, Text = $"Invented page, {word}", Extractor = "invented", ExtractorVersion = 1 });
            await db.SaveChangesAsync();
        });
        (await world.DbAsync(db => db.Documents.Where(d => d.Id == document).Select(d => d.OwnerUserId).SingleAsync())).ShouldBe(world["publisher"].Id);

        // Nor does a rule on the document itself that lets the first publisher read it, change it and share it.
        await world.DbAsync(async db =>
        {
            db.AccessEntries.Add(new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User,
                SubjectId = world["publisher"].Id,
                Effect = AccessEffect.Allow,
                Domain = AccessDomain.Documents,
                Actions = AccessAction.Read | AccessAction.Write | AccessAction.Share,
                ScopeKind = AccessScopeKind.Object,
                ScopeId = document,
                GrantedBy = world["owner"].Id,
            });
            await db.SaveChangesAsync();
        });

        string[] asked =
        [
            $"/api/v1/documents/{document}", $"/api/v1/files/{first}", $"/api/v1/files/{drawn}",
            $"/api/v1/files/{first}/versions", $"/api/v1/files/{drawn}/versions",
        ];
        foreach (var address in asked)
        {
            (await AskedAsync("publisher", address)).ShouldBe(HttpStatusCode.NotFound, address);
            (await AskedAsync("second", address)).ShouldBe(HttpStatusCode.OK, address);
        }

        // Nor its picture, a page of it or a word of it: the address needs a token that names this very file,
        // given with an answer they no longer get, and the one they were given for their own file is no key to it.
        foreach (var part in new[] { "content", "thumbnail", "pages/1/render", "pages/1/text" })
        {
            foreach (var token in new[] { string.Empty, $"?token={theirs}" })
            {
                (await AskedAsync("publisher", $"/api/v1/files/{drawn}/{part}{token}")).ShouldBe(HttpStatusCode.NotFound, $"{part}{token.Length}");
            }
        }

        (await world["second"].Client.GetStringAsync($"/api/v1/files/{drawn}/pages/1/text?token={await DeliveryTokenAsync("second", drawn)}"))
            .ShouldContain(word, customMessage: "the contrast");

        foreach (var list in new[]
                 {
                     "/api/v1/documents/unfiled?pageSize=100", $"/api/v1/graph/search?q={tag}", $"/api/v1/search?q={tag}", $"/api/v1/search?q={word}",
                 })
        {
            var body = await world["publisher"].Client.GetStringAsync(list);
            body.ShouldNotContain(document.ToString(), customMessage: list);
            body.ShouldNotContain(drawn.ToString(), customMessage: list);
        }

        // Nor by writing: a revision of theirs would answer with the document.
        (await world["publisher"].Client.PutAsJsonAsync($"/api/v1/documents/{document}", new { title = "Renamed" }))
            .StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.PreconditionRequired);
        (await world["publisher"].Client.DeleteAsync($"/api/v1/documents/{document}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // The copy of their own data says only that a file of theirs is there.
        var export = await ExportAsync("publisher");
        export.ShouldNotContain(first.ToString());
        export.ShouldNotContain(drawn.ToString());
        Tells(export).ShouldBeFalse();
    }

    /// <summary>
    /// A person a cave is denied to does not get at what hangs on a layer that draws it, whichever cave the
    /// layer is tied to.
    /// </summary>
    [Fact]
    public async Task What_hangs_on_the_layer_is_kept_from_whom_a_cave_it_draws_is_denied_to()
    {
        var layer = await HiddenLayerAsync();
        var notes = await HungOnAsync(layer);
        (await AskedAsync("editor", $"/api/v1/files/{notes}")).ShouldBe(HttpStatusCode.OK, "an editor reads every document");

        await world.GrantOnCaveAsync(hiddenCave,
            (world["publisher"].Id, Places, "allow"), (world["placer"].Id, Places, "allow"), (world["editor"].Id, "read", "deny"));

        (await AskedAsync("editor", $"/api/v1/files/{notes}")).ShouldBe(HttpStatusCode.NotFound);
        (await AskedAsync("placer", $"/api/v1/files/{notes}")).ShouldBe(HttpStatusCode.OK, "through the layer");
    }

    /// <summary>Its caves denied for different things: what any of them is denied for is refused, and nothing else.</summary>
    [Fact]
    public async Task What_hangs_on_the_layer_is_refused_what_any_cave_it_draws_is_denied_for()
    {
        var notes = await HungOnAsync(await HiddenLayerAsync());
        await world.GrantOnCaveAsync(openCave, (world["editor"].Id, "write", "deny"));
        await world.GrantOnCaveAsync(hiddenCave,
            (world["publisher"].Id, Places, "allow"), (world["placer"].Id, Places, "allow"), (world["editor"].Id, "share", "deny"));
        var editor = world["editor"].Id;
        var may = await world.DbAsync(async db =>
        {
            var version = await db.StoredFiles.Where(f => f.Id == notes).Select(f => f.DocumentVersionId).SingleAsync();
            var id = await db.DocumentVersions.Where(v => v.Id == version).Select(v => v.DocumentId).SingleAsync();
            var document = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == id);
            var caller = await AccessContextResolver.ResolveAsync(db, editor);
            var access = new AccessService(db);
            var allowed = AccessAction.None;
            foreach (var action in new[] { AccessAction.Read, AccessAction.Write, AccessAction.Share })
            {
                allowed |= (await access.DecideAsync(caller, action, document)).Allowed ? action : AccessAction.None;
            }

            return allowed;
        });
        may.ShouldBe(AccessAction.Read);
    }

    /// <summary>
    /// The release of a repository that is open again, asked before publishing by a person the layer is not
    /// shown to: told word for word what they would be told had the repository made no layer — of one changed
    /// by hand, after automatic publishing, where they may not create layers, and of an output not made.
    /// </summary>
    [Theory]
    [InlineData("changed", "publisher", "update", "create", null)]
    [InlineData("automatic", "publisher", "update", "create", null)]
    [InlineData("forbidden", "placer", "update", "withheld", PublishCodes.CreateForbidden)]
    [InlineData("missing", "publisher", "withheld", null, null)]
    public async Task The_page_before_publishing_tells_a_person_shut_out_what_it_would_of_no_layer(
        string of, string account, string shownIt, string? toldNow, string? code)
    {
        var layer = await HiddenLayerAsync();
        await UnbindAsync();
        await world.GrantOnLinkAsync(linkId, (world["publisher"].Id, "read, share"), (world["placer"].Id, "read, share"));
        await world.GrantOnCaveAsync(openCave, (world["placer"].Id, Places, "allow"));
        if (of == "missing")
        {
            await world.DbAsync(db => PublishingTestData.ReleaseAsync(
                db, world.Factory.Services.GetRequiredService<PipelineArtefactStore>(), linkId,
                [new MadeUpOutput("main", "notes", "none", "invented notes"u8.ToArray(), "notes.pdf")], [openCave], missing: [("main", Hidden)]));
        }
        else
        {
            await ReleaseAsync(linkId, Hidden, [openCave], longitude: "25.661237");
            await world.DbAsync(db => db.PipelineSlots.Where(s => s.GeofileId == layer).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSha256, new string('e', 64))));
        }

        if (of == "automatic")
        {
            await world.DbAsync(db => db.PipelineProjects.Where(p => p.Id == linkId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.AutoPublishSince, DateTimeOffset.UtcNow.AddDays(-1))));
            await world.DbAsync(db => db.PipelinePublications.Where(p => p.PipelineProjectId == linkId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Mode, PipelinePublicationMode.Automatic)));
        }

        async Task<(string Body, JsonElement? Row)> PreviewAsync()
        {
            var asked = await world[account].Client.GetAsync($"/api/v1/pipeline-projects/{linkId}/releases/2/publish-preview");
            var body = await asked.Content.ReadAsStringAsync();
            asked.StatusCode.ShouldBe(HttpStatusCode.OK, body);
            var rows = JsonDocument.Parse(body).RootElement.GetProperty("actions").EnumerateArray().Where(a => a.GetProperty("outputId").GetString() == Hidden).ToList();
            return (body, rows.Count == 0 ? null : rows.Single());
        }

        var told = (await PreviewAsync()).Row.ShouldNotBeNull("the fixture: they are shown the layer");
        told.GetProperty("outcome").GetString().ShouldBe(shownIt);
        told.GetProperty("entityId").GetGuid().ShouldBe(layer);

        await LetInAsync(hiddenCave, account == "placer" ? "publisher" : "placer");
        (await StatusAsync(account, layer)).ShouldBe(HttpStatusCode.NotFound);
        var (shut, row) = await PreviewAsync();
        row?.GetProperty("outcome").GetString().ShouldBe(toldNow);
        (row is { } shutRow && shutRow.TryGetProperty("code", out var why) ? why.GetString() : null).ShouldBe(code);
        (row is null).ShouldBe(toldNow is null);

        // The same repository as if the layer had never been made.
        await world.DbAsync(db => db.PipelineSlots.Where(s => s.GeofileId == layer).ExecuteDeleteAsync());
        await world.DbAsync(db => db.Geofiles.Where(g => g.Id == layer).ExecuteDeleteAsync());
        shut.ShouldBe((await PreviewAsync()).Body);
    }

    /// <summary>
    /// The protected cave is linked no more, so the repository, its slots and its later publications are
    /// open to people who may not place that cave — and the layer, whose earlier files draw it, is not.
    /// </summary>
    [Fact]
    public async Task A_repository_whose_later_publications_are_open_does_not_name_the_layer()
    {
        var layer = await HiddenLayerAsync();
        await UnbindAsync();
        await ReleaseAsync(linkId, Hidden, [openCave], longitude: "25.661237");
        await PublishAsync(linkId, 2);
        await world.GrantOnLinkAsync(linkId, (world["publisher"].Id, "read, share"), (world["editor"].Id, "read"), (world["placer"].Id, "read"));

        async Task<JsonElement> GetAsync(string account, string rest)
        {
            var response = await world[account].Client.GetAsync($"/api/v1/pipeline-projects/{linkId}/{rest}");
            response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{account}, {rest}: {await response.Content.ReadAsStringAsync()}");
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        (await world["editor"].Client.GetAsync($"/api/v1/pipeline-projects/{linkId}/publications/1")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        string[] naming =
        [
            .. (await GetAsync("editor", "publications/2")).GetProperty("actions").EnumerateArray().Select(_ => "the publication"),
            .. (await GetAsync("editor", "slots")).EnumerateArray().Select(_ => "the slots"),
        ];
        naming.ShouldBeEmpty();
        (await GetAsync("editor", "publications")).ToString().ShouldNotContain(layer.ToString());
        var second = (await GetAsync("placer", "publications/2")).GetProperty("actions").EnumerateArray().Single();
        second.GetProperty("entityId").GetGuid().ShouldBe(layer);
        second.GetProperty("onlyForPlacers").GetBoolean().ShouldBeTrue("its earlier file draws the protected cave");
        (await GetAsync("placer", "slots")).EnumerateArray().Single().GetProperty("entityId").GetGuid().ShouldBe(layer);

        // Nor which repository writes it, asked by the layer's id.
        async Task<JsonValueKind> WrittenByAsync(string account) =>
            (await world[account].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-slots/by-entity?kind=vector-layer&id={layer}"))
                .GetProperty("slot").ValueKind;
        (await WrittenByAsync("editor")).ShouldBe(JsonValueKind.Null);
        (await WrittenByAsync("placer")).ShouldBe(JsonValueKind.Object);
    }

    /// <summary>
    /// Every address of the application that is only read, asked with the layer's id wherever an id goes
    /// and with its name wherever something is looked for: none answers a person shut out with the layer's
    /// name, its document, its file or a place it draws. An address added later is asked too.
    /// </summary>
    [Fact]
    public async Task No_address_that_is_read_tells_a_person_shut_out_of_the_layer()
    {
        var (layer, _) = await BothLayersAsync();
        var (document, file) = await KeptInAsync(layer);
        string[] traces = [Hidden, document.ToString(), file.ToString(), DrawnAt];
        var addresses = Addresses(layer, document, file);
        addresses.Count.ShouldBeGreaterThan(200, "the routes were not read from the application");

        async Task<List<string>> TellingAsync(string account)
        {
            List<string> telling = [];
            foreach (var address in addresses)
            {
                // The layer's own id says nothing where the question named it.
                string[] looked = address.Contains(layer.ToString(), StringComparison.Ordinal) ? traces : [.. traces, layer.ToString()];
                looked = [.. looked.Where(t => !address.Contains(t, StringComparison.Ordinal))];
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                try
                {
                    using var response = await world[account].Client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, stop.Token);
                    var body = await response.Content.ReadAsStringAsync(stop.Token);
                    if (looked.Any(t => body.Contains(t, StringComparison.OrdinalIgnoreCase)))
                    {
                        telling.Add(address);
                    }
                }
                catch (OperationCanceledException)
                {
                    // An answer that never ends — a stream of changes — is no list of layers.
                }
            }

            return telling;
        }

        // Read by somebody who is shown the layer, the same addresses do tell of it.
        var told = await TellingAsync("placer");
        told.Count.ShouldBeGreaterThan(5, string.Join('\n', told));
        foreach (var account in ShutOut)
        {
            (await TellingAsync(account)).ShouldBeEmpty(account);
        }
    }

    // ---- a visitor with a share ---------------------------------------------------------------------

    /// <summary>
    /// The one way out to the public is the share of a protected cave that its confirmation names, opened
    /// by a full administrator; and it carries the layer's file only while every protected cave the layer
    /// may draw is one that confirmation names.
    /// </summary>
    [Fact]
    public async Task A_visitor_is_given_its_file_only_by_a_share_that_names_every_protected_cave_it_may_draw()
    {
        await BindAsync();
        var release = await ReleaseAsync(linkId, Hidden, [openCave, hiddenCave],
            also: new MadeUpOutput("main", "notes", "none", "invented notes"u8.ToArray(), "notes.pdf"));
        await world.DbAsync(db => ReleaseBuildTestData.BuildOfAsync(db, release));
        await PublishAsync(linkId, 1);
        var layer = (await LayerAsync(linkId)).Id;
        using var visitor = world.Anonymous;
        (await visitor.GetAsync($"/api/v1/geofiles/{layer}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await visitor.GetAsync($"/api/v1/map/geofiles/{layer}/features?bbox={WorldBbox}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        Dictionary<string, object?> Request(Guid[]? named) => new()
        {
            ["title"] = "Invented share",
            ["items"] = new object[] { new { target = "main", output = Hidden }, new { target = "main", output = "notes" } },
            ["understood"] = true,
            ["checked"] = true,
            ["coveredCaves"] = new[] { openCave, hiddenCave },
            ["protectedCaves"] = named,
        };
        var shares = $"/api/v1/pipeline-projects/{linkId}/shares";
        (await world["publisher"].Client.PostAsJsonAsync(shares, Request(null))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var made = await world["publisher"].Client.PostAsJsonAsync(shares, Request([hiddenCave]));
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        var share = await made.Content.ReadFromJsonAsync<JsonElement>();
        var address = share.GetProperty("address").GetString().ShouldNotBeNull();
        var page = $"/api/v1/public/builds/{address[(address.LastIndexOf('/') + 1)..]}";
        (await visitor.GetAsync(page)).StatusCode.ShouldBe(HttpStatusCode.NotFound, "no administrator opened it");
        (await ShareOpening.OpenAsync(world["admin"].Client, share.GetProperty("id").GetGuid())).StatusCode.ShouldBe(HttpStatusCode.OK);

        var served = await visitor.GetAsync($"{page}/files/main-{Hidden}");
        served.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await served.Content.ReadAsStringAsync()).ShouldContain(DrawnAt);
        (await visitor.GetStringAsync(page)).ShouldNotContain(layer.ToString());

        // The layer came to draw a protected cave nobody confirmed: its file goes, the rest of the share stays.
        var other = await ProtectedCaveAsync();
        await LetInAsync(other);
        await world.DbAsync(db => db.Geofiles.Where(g => g.Id == layer)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.BuildCaves, new[] { openCave, hiddenCave, other })));
        (await visitor.GetAsync($"{page}/files/main-{Hidden}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await visitor.GetAsync($"{page}/files/main-notes")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---- set-up and reading -------------------------------------------------------------------------

    /// <summary>A protected cave of no club: the members of a cave's own club may place it.</summary>
    private Task<Guid> ProtectedCaveAsync() => world.CreateCaveAsync(locationProtected: true, inClub: false);

    /// <summary>The rules of a protected cave: who may place it, beside its owner.</summary>
    private Task LetInAsync(Guid cave, params string[] accounts) => world.GrantOnCaveAsync(
        cave, [.. (accounts.Length == 0 ? ["publisher", "placer"] : accounts).Select(a => (world[a].Id, Places, "allow"))]);

    private async Task<Guid> LinkAsync(Guid cave)
    {
        var link = (await world.LinkAsync(cave, world.Repository().Url)).GetProperty("id").GetGuid();
        await world.GrantOnLinkAsync(link, (world["publisher"].Id, "read, share"));
        return link;
    }

    private Task BindAsync() => world.DbAsync(db => PublishingTestData.BindAsync(db, linkId, "south", hiddenCave, world["owner"].Id));

    private Task UnbindAsync() => world.DbAsync(db => db.PipelineProjectTargets.Where(t => t.PipelineProjectId == linkId).ExecuteDeleteAsync());

    private Task ProtectAsync(Guid cave, bool on) => world.DbAsync(db => db.Features.Where(f => f.Id == cave)
        .ExecuteUpdateAsync(s => s.SetProperty(f => f.LocationProtected, on).SetProperty(f => f.IsProtectedEffective, on)));

    private static byte[] Kml(string longitude) => Encoding.UTF8.GetBytes($"""
        <?xml version="1.0" encoding="UTF-8"?>
        <kml xmlns="http://www.opengis.net/kml/2.2"><Document>
          <Placemark><name>Invented entrance</name><Point><coordinates>{longitude},45.818765,0</coordinates></Point></Placemark>
        </Document></kml>
        """);

    private Task<PipelineRelease> ReleaseAsync(
        Guid link, string output, Guid[] covered, string longitude = DrawnAt, MadeUpOutput? also = null) =>
        world.DbAsync(db => PublishingTestData.ReleaseAsync(
            db,
            world.Factory.Services.GetRequiredService<PipelineArtefactStore>(),
            link,
            [new MadeUpOutput("main", output, "vector-layer", Kml(longitude), $"{output}.kml"), .. also is null ? Array.Empty<MadeUpOutput>() : [also]],
            covered));

    private async Task<int> AskAsync(Guid link, int release, bool rollback = false, string by = "publisher")
    {
        var asked = await world[by].Client.PostAsJsonAsync(
            $"/api/v1/pipeline-projects/{link}/publications", new { release, rollback, acknowledge = new[] { PublishPowers.NewVectorLayer } });
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync());
        return (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("number").GetInt32();
    }

    private async Task RunPublicationAsync(Guid link, int number)
    {
        var jobId = await world.DbAsync(db => db.PipelinePublications.AsNoTracking()
            .Where(p => p.PipelineProjectId == link && p.Number == number).Select(p => p.JobId).SingleAsync());
        var (end, failure) = await PublishJob.RunAsync(world.Factory.Services, jobId!.Value);
        end.ShouldBe(PublishRunEnd.Succeeded, failure?.ToString());
    }

    private async Task PublishAsync(Guid link, int release, bool rollback = false)
    {
        await RunPublicationAsync(link, await AskAsync(link, release, rollback));
        await ImportAsync();
    }

    /// <summary>Puts the published files' rows into their layers, as the queue would: this test's, whose files are here.</summary>
    private async Task ImportAsync(string by = "publisher")
    {
        var publisher = world[by].Id;
        foreach (var jobId in await world.DbAsync(db => db.ProcessingJobs.AsNoTracking()
                     .Where(j => j.Kind == ProcessingJobKinds.GeofileImport && j.Status == ProcessingJobStatus.Queued && j.RequestedBy == publisher)
                     .OrderBy(j => j.Id).Select(j => j.Id).ToListAsync()))
        {
            (await QueuedJob.RunAsync(world.Factory.Services, jobId)).Status.ShouldBe(ProcessingJobStatus.Succeeded);
        }
    }

    private Task<Geofile> LayerAsync(Guid link) => world.DbAsync(async db =>
    {
        var id = await db.PipelineSlots.Where(s => s.PipelineProjectId == link && s.GeofileId != null).Select(s => s.GeofileId!.Value).SingleAsync();
        return await db.Geofiles.AsNoTracking().SingleAsync(g => g.Id == id);
    });

    private async Task<Guid> HiddenLayerAsync()
    {
        await BindAsync();
        await ReleaseAsync(linkId, Hidden, [openCave, hiddenCave]);
        await PublishAsync(linkId, 1);
        return (await LayerAsync(linkId)).Id;
    }

    private async Task<(Guid Hidden, Guid Plain)> BothLayersAsync()
    {
        var layer = await HiddenLayerAsync();
        await ReleaseAsync(otherLink, Open, [openCave], longitude: "25.671237");
        await PublishAsync(otherLink, 1);
        return (layer, (await LayerAsync(otherLink)).Id);
    }

    private Task<(Guid Document, Guid File)> KeptInAsync(Guid layer) => world.DbAsync(async db =>
    {
        var file = await db.Geofiles.Where(g => g.Id == layer).Select(g => g.FileId).SingleAsync();
        var version = await db.StoredFiles.Where(f => f.Id == file).Select(f => f.DocumentVersionId).SingleAsync();
        return (await db.DocumentVersions.Where(v => v.Id == version).Select(v => v.DocumentId).SingleAsync(), file);
    });

    private async Task<HttpStatusCode> AskedAsync(string account, string address) =>
        (await world[account].Client.GetAsync(address)).StatusCode;

    /// <summary>A file of the publisher's own attached to a layer; answers the file.</summary>
    private async Task<Guid> HungOnAsync(Guid layer)
    {
        var client = world["publisher"].Client;
        using var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes($"invented notes {tag}")), "file", "notes.pdf" } };
        var uploaded = await client.PostAsync("/api/v1/files", form);
        uploaded.StatusCode.ShouldBe(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());
        var notes = (await uploaded.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var hung = await client.PostAsJsonAsync("/api/v1/attachments", new
        {
            fileId = notes, entityType = "geofile", entityId = layer, role = "document", caption = (string?)null, sortOrder = 0,
        });
        hung.StatusCode.ShouldBe(HttpStatusCode.Created, await hung.Content.ReadAsStringAsync());
        return notes;
    }

    /// <summary>The token in the address an account is given for a file's bytes.</summary>
    private async Task<string> DeliveryTokenAsync(string account, Guid file)
    {
        var body = await world[account].Client.GetStringAsync($"/api/v1/files/{file}");
        var token = Regex.Match(body, "token=([^\"&]+)").Groups[1].Value;
        token.ShouldNotBeEmpty();
        return token;
    }

    /// <summary>A layer of a repository of the protected cave itself, published once.</summary>
    private async Task<(Guid Link, Guid Layer)> LayerOfTheProtectedCaveAsync()
    {
        var link = await LinkAsync(hiddenCave);
        await ReleaseAsync(link, Hidden, [hiddenCave]);
        await PublishAsync(link, 1);
        return (link, (await LayerAsync(link)).Id);
    }

    /// <summary>Removes a cave for good, and answers the stored files that went with it.</summary>
    private async Task<IReadOnlyList<Guid>> PurgeAsync(Guid cave)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var gone = await scope.ServiceProvider.GetRequiredService<FeatureWriteService>().PurgeAsync(cave);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return [.. gone.Select(f => f.Id)];
    }

    /// <summary>The copy of an account's own data, as text.</summary>
    private async Task<string> ExportAsync(string account)
    {
        var client = world[account].Client;
        var asked = await client.PostAsync("/api/v1/me/data-export/", null);
        asked.IsSuccessStatusCode.ShouldBeTrue(await asked.Content.ReadAsStringAsync());
        var export = (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var userId = world[account].Id;
        var jobId = await world.DbAsync(db => db.ProcessingJobs
            .Where(j => j.Kind == ProcessingJobKinds.AccountDataExport && j.RequestedBy == userId).MaxAsync(j => j.Id));
        (await QueuedJob.RunAsync(world.Factory.Services, jobId)).Status.ShouldBe(ProcessingJobStatus.Succeeded);
        using var archive = new ZipArchive(await client.GetStreamAsync($"/api/v1/me/data-export/{export}/download"));
        var text = new StringBuilder();
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            text.Append(await reader.ReadToEndAsync());
        }

        return text.ToString();
    }

    private async Task<HttpStatusCode> StatusAsync(string account, Guid layer) =>
        (await world[account].Client.GetAsync($"/api/v1/geofiles/{layer}")).StatusCode;

    private async Task ShutOutAsync(Guid layer)
    {
        foreach (var account in ShutOut)
        {
            (await StatusAsync(account, layer)).ShouldBe(HttpStatusCode.NotFound, account);
            var list = await world[account].Client.GetStringAsync("/api/v1/geofiles?pageSize=100");
            list.ShouldNotContain(layer.ToString(), customMessage: account);
        }
    }

    private async Task ShownToThemAloneAsync(Guid layer)
    {
        await ShutOutAsync(layer);
        foreach (var account in LetIn)
        {
            (await StatusAsync(account, layer)).ShouldBe(HttpStatusCode.OK, account);
        }
    }

    private bool Tells(string body) =>
        body.Contains(Hidden, StringComparison.OrdinalIgnoreCase) || body.Contains(DrawnAt, StringComparison.Ordinal);

    private static string? CodeOf(string body)
    {
        try
        {
            var root = JsonDocument.Parse(body).RootElement;
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("code", out var code) ? code.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private FilterQueryRequest Filter() => new(
        new FilterDocument
        {
            Scope = [new WorldScope(GeofileFilterWorld.Key, new ConditionNode(CommonFilterFields.Name, FilterOp.Contains, [new TextValue(tag)]))],
        },
        PageSize: 100);

    private async Task<int> TotalAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/v1/geofiles?search={tag}&pageSize=1")).GetProperty("totalItems").GetInt32();

    private static async Task<int> CountedAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/v1/dashboard/summary")).GetProperty("counts").GetProperty("geofiles").GetInt32();

    private Task<long> NoticeAsync(string account, Guid layer) => world.DbAsync(async db =>
    {
        var recipient = world[account].Id;
        NotificationQueue.Enqueue(
            db, recipient, NotificationCategory.JobCompleted, MessageTemplateCatalog.NotifyJobCompleted,
            new Dictionary<string, string>(), NotificationTargetKind.Geofile, layer);
        await db.SaveChangesAsync();
        return await db.Notifications.Where(n => n.RecipientUserId == recipient && n.TargetId == layer).Select(n => n.Id).SingleAsync();
    });

    private async Task<Guid> ReslinkAsync(params Guid[] layers)
    {
        var made = await world["publisher"].Client.PostAsJsonAsync("/api/v1/reslinks", new
        {
            relationTypeId = (long?)null,
            description = (string?)null,
            members = layers.Select((id, i) => new
            {
                targetType = "geofile", targetId = id, isMain = false, sortOrder = i, note = (string?)null,
                anchorKind = "whole", anchor = (object?)null, anchorFileId = (Guid?)null,
            }),
        });
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        return (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    /// <summary>A view of the map with both layers switched on, shared by a link; answers its token.</summary>
    private async Task<string> ViewAsync(params Guid[] layers)
    {
        var made = await world["publisher"].Client.PostAsJsonAsync("/api/v1/map-views", new
        {
            name = $"Invented view {tag}",
            config = new { geofileIds = layers },
            visibility = "private",
        });
        made.StatusCode.ShouldBe(HttpStatusCode.Created, await made.Content.ReadAsStringAsync());
        var id = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var shared = await world["publisher"].Client.PostAsJsonAsync($"/api/v1/map-views/{id}/share", new { });
        shared.StatusCode.ShouldBe(HttpStatusCode.OK, await shared.Content.ReadAsStringAsync());
        return (await shared.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("shareToken").GetString().ShouldNotBeNull();
    }

    /// <summary>A well-formed request of the staged import, with the options the review itself starts from.</summary>
    private async Task<(object Preview, object Commit)> StagedAsync(Guid layer)
    {
        var session = await world["publisher"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/geofiles/{layer}/import/session");
        var options = session.GetProperty("options");
        return (
            new { options, page = 1, pageSize = 10 },
            new { options, selection = new[] { 0 }, decisions = new { }, withoutReview = false });
    }

    /// <summary>Every address of the application read with GET, its parameters filled with the layer and what belongs to it.</summary>
    private List<string> Addresses(Guid layer, Guid document, Guid file)
    {
        var query = $"?bbox={WorldBbox}&search={tag}&q={tag}&query={tag}&name={tag}&format=geojson&pageSize=100&limit=100"
            + $"&kind=vector-layer&id={layer}&entityType=geofile&entityId={layer}&targetType=geofile&targetId={layer}&type=geofile&caveId={openCave}&zoom=12";
        return
        [
            .. world.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
                .Where(e => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") ?? false)
                .Select(e => "/" + (e.RoutePattern.RawText ?? string.Empty).Trim('/'))
                .Where(p => p.StartsWith("/api/v1/", StringComparison.Ordinal))
                .Distinct()
                .Order(StringComparer.Ordinal)
                .Select(p =>
                {
                    var segments = p.Split('/');
                    return string.Join('/', segments.Select((s, i) => s.Contains('{') ? Value(segments[i - 1], s) : s)) + query;
                }),
        ];

        string Value(string before, string parameter) => (before, parameter) switch
        {
            ("documents" or "photos" or "annotated-texts", _) => document.ToString(),
            ("files", _) => file.ToString(),
            ("caves" or "features", _) => openCave.ToString(),
            ("pipeline-projects", _) => linkId.ToString(),
            ("objects", _) => "geofile",
            ("latest" or "outputs", _) => Hidden,
            (_, _) when parameter.Contains(":int", StringComparison.Ordinal) || parameter.Contains(":long", StringComparison.Ordinal) => "1",
            _ => layer.ToString(),
        };
    }
}
