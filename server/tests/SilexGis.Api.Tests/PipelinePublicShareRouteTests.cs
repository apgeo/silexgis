// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Features.Pipelines;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Sharing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// The two public routes of a share as a visitor, a script or a club's site meets them: the page's
/// envelope, which names no id of anything; a file with its headers, its tag, its ranges; an item that
/// follows the newest publication and drops out silently when its output is renamed, is not shareable,
/// or its files are gone; a file written into a document of the cave served only while the cave's
/// document still holds it; the page and the files limited apart, and downloads at once.
/// </summary>
/// <remarks>
/// Shares are written straight into the tables. The document a publication writes is written by the
/// real document writer, through the harness that calls it as a publication does.
/// </remarks>
public sealed class PipelinePublicShareRouteTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private ShareWorld world = null!;
    private HttpClient anonymous = null!;

    public async ValueTask InitializeAsync()
    {
        world = await ShareWorld.StartAsync(postgres.ConnectionString, "pipe-shareroute");
        anonymous = world.Public();
    }

    public async ValueTask DisposeAsync()
    {
        anonymous.Dispose();
        await world.DisposeAsync();
    }

    [Fact]
    public void The_public_envelope_holds_no_id_of_anything()
    {
        foreach (var type in new[] { typeof(PublicBuildShareDto), typeof(PublicBuildShareItemDto), typeof(PublicBuildShareVersionDto), typeof(PublicBuildShareArchiveDto) })
        {
            type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.PropertyType == typeof(Guid) || p.PropertyType == typeof(Guid?))
                .Select(p => p.Name)
                .ShouldBeEmpty(type.Name);
        }
    }

    [Fact]
    public async Task The_page_answers_exactly_its_members_and_points_at_each_file()
    {
        var made = await world.ShareAsync(outputs: [ShareWorld.Plan(), new MadeUpOutput("main", "model", "none", "invented model"u8.ToArray(), "cave.3d")]);
        await world.Kit.DbAsync(db => db.PipelineShareItems
            .Where(i => i.PipelineShareId == made.Share.Id && i.OutputId == "model")
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Label, "The 3D model")));

        var answer = await anonymous.GetAsync(made.Page);

        answer.StatusCode.ShouldBe(HttpStatusCode.OK, await answer.Content.ReadAsStringAsync());
        answer.Headers.CacheControl!.NoStore.ShouldBeTrue();
        answer.Headers.GetValues("X-Robots-Tag").ShouldBe(["noindex, nofollow"]);
        var page = await answer.Content.ReadFromJsonAsync<JsonElement>();
        page.EnumerateObject().Select(p => p.Name).Order().ShouldBe(["archive", "caves", "expiresAt", "fixed", "items", "text", "title"]);
        page.GetProperty("archive").EnumerateObject().Select(p => p.Name).Order().ShouldBe(["sizeBytes", "url"]);
        page.GetProperty("caves").GetArrayLength().ShouldBe(1);
        var items = page.GetProperty("items").EnumerateArray().ToList();
        items.Count.ShouldBe(2);
        items[0].EnumerateObject().Select(p => p.Name).Order()
            .ShouldBe(["fileName", "label", "publishedAt", "releaseNumber", "sha256", "sizeBytes", "slug", "url"]);
        items[0].GetProperty("label").GetString().ShouldBe("plan.pdf", "an item without a label shows its file's name");
        items[1].GetProperty("label").GetString().ShouldBe("The 3D model");
        items[0].GetProperty("releaseNumber").GetInt32().ShouldBe(made.Release.Number);
        var url = new Uri(items[0].GetProperty("url").GetString()!);
        url.AbsolutePath.ShouldBe(made.File("main-plan"));

        // Nothing of the share's rows, the link, the cave or the release is in it by id.
        var text = await answer.Content.ReadAsStringAsync();
        foreach (var id in new[] { made.Share.Id, made.ProjectId, made.CaveId, made.Release.Id, made.Publication.Id })
        {
            text.ShouldNotContain(id.ToString());
        }

        text.ShouldNotContain(ShareWorld.Sha, Case.Insensitive, "no commit");
    }

    [Fact]
    public async Task A_file_is_bytes_to_save_tagged_by_its_hash_with_numbers_and_no_commit_and_ranges_are_honoured()
    {
        var made = await world.ShareAsync();
        var sha = await world.Kit.DbAsync(db => db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == made.Release.Id).Select(o => o.Sha256).SingleAsync());

        var file = await anonymous.GetAsync(made.File("main-plan"));

        file.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await file.Content.ReadAsStringAsync()).ShouldBe("invented plan");
        file.Content.Headers.ContentType!.MediaType.ShouldBe("application/octet-stream");
        file.Content.Headers.ContentDisposition!.DispositionType.ShouldBe("attachment");
        file.Content.Headers.ContentDisposition.FileName.ShouldNotBeNull().Trim('"').ShouldBe("plan.pdf");
        file.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
        file.Headers.CacheControl!.NoStore.ShouldBeTrue();
        file.Headers.CacheControl.Private.ShouldBeFalse();
        file.Headers.GetValues("X-Robots-Tag").ShouldBe(["noindex, nofollow"]);
        file.Headers.ETag!.Tag.ShouldBe($"\"{sha}\"");
        file.Headers.GetValues("X-SilexGIS-Release").ShouldBe([made.Release.Number.ToString(CultureInfo.InvariantCulture)]);
        file.Headers.GetValues("X-SilexGIS-Publication").ShouldBe([made.Publication.Number.ToString(CultureInfo.InvariantCulture)]);
        file.Headers.Contains("X-SilexGIS-Commit").ShouldBeFalse();

        var unchanged = await ShareWorld.GetAsync(anonymous, made.File("main-plan"), h => h.IfNoneMatch.Add(new EntityTagHeaderValue($"\"{sha}\"")));
        unchanged.StatusCode.ShouldBe(HttpStatusCode.NotModified);

        var part = await ShareWorld.GetAsync(anonymous, made.File("main-plan"), h => h.Range = new RangeHeaderValue(0, 7));
        part.StatusCode.ShouldBe(HttpStatusCode.PartialContent);
        (await part.Content.ReadAsStringAsync()).ShouldBe("invented");

        // Each range request passes the gate: a withdrawn share's file stops at the next one.
        await world.ShareRowAsync(made.Share.Id, s => s.RevokedAt = DateTimeOffset.UtcNow);
        var after = await ShareWorld.GetAsync(anonymous, made.File("main-plan"), h => h.Range = new RangeHeaderValue(8, 12));
        after.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_item_follows_the_newest_publication()
    {
        var made = await world.ShareAsync();
        var newer = await world.ReleaseAsync(made.ProjectId, [made.CaveId], ShareWorld.Plan("the newer plan"));
        var published = await world.PublishAsync(newer);

        var file = await anonymous.GetAsync(made.File("main-plan"));

        (await file.Content.ReadAsStringAsync()).ShouldBe("the newer plan");
        file.Headers.GetValues("X-SilexGIS-Release").ShouldBe([newer.Number.ToString(CultureInfo.InvariantCulture)]);
        file.Headers.GetValues("X-SilexGIS-Publication").ShouldBe([published.Number.ToString(CultureInfo.InvariantCulture)]);
    }

    [Fact]
    public async Task An_item_whose_output_is_renamed_drops_out_and_the_last_one_gone_is_not_found()
    {
        var made = await world.ShareAsync(outputs: [ShareWorld.Plan(), new MadeUpOutput("main", "model", "none", "invented model"u8.ToArray(), "cave.3d")]);
        var renamed = await world.ReleaseAsync(made.ProjectId, [made.CaveId],
            new MadeUpOutput("main", "plan-a3", "none", "renamed plan"u8.ToArray(), "plan.pdf"),
            new MadeUpOutput("main", "model", "none", "newer model"u8.ToArray(), "cave.3d"));
        await world.PublishAsync(renamed);

        var page = await anonymous.GetFromJsonAsync<JsonElement>(made.Page);
        page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("slug").GetString()).ShouldBe(["main-model"]);
        (await anonymous.GetAsync(made.File("main-plan"))).StatusCode.ShouldBe(HttpStatusCode.NotFound,
            "the older publication's download is not what the target publishes any more");

        var neither = await world.ReleaseAsync(made.ProjectId, [made.CaveId],
            new MadeUpOutput("main", "plan-a3", "none", "renamed plan"u8.ToArray(), "plan.pdf"));
        await world.PublishAsync(neither);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_item_of_a_kind_that_cannot_be_shared_is_dropped_at_read_whatever_the_row_says()
    {
        var made = await world.ShareAsync(outputs:
        [
            ShareWorld.Plan(),
            new MadeUpOutput("main", "sql", "none", "invented export"u8.ToArray(), "survey.sql"),
            new MadeUpOutput("main", "notes", "none", "<p>invented</p>"u8.ToArray(), "notes.pdf.html"),
        ]);

        var page = await anonymous.GetFromJsonAsync<JsonElement>(made.Page);

        page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("slug").GetString()).ShouldBe(["main-plan"]);
        (await anonymous.GetAsync(made.File("main-sql"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await anonymous.GetAsync(made.File("main-notes"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_item_whose_files_are_gone_drops_out()
    {
        var made = await world.ShareAsync();
        var sha = await world.Kit.DbAsync(db => db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == made.Release.Id).Select(o => o.Sha256).SingleAsync());
        var store = world.Kit.Factory.Services.GetRequiredService<PipelineArtefactStore>();

        File.Delete(store.BlobPath(sha));

        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await anonymous.GetAsync(made.File("main-plan"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_document_replaced_by_hand_is_not_served_and_is_served_again_after_the_next_publication_writes_it()
    {
        var (made, slot) = await DocumentShareAsync();
        (await (await anonymous.GetAsync(made.File("main-plan"))).Content.ReadAsStringAsync()).ShouldBe("the published plan");

        var documentId = slot.DocumentId.ShouldNotBeNull();
        await world.Kit.HandRevisionAsync(documentId, "plan.pdf", Encoding.UTF8.GetBytes("a correction made by hand"));

        (await anonymous.GetAsync(made.File("main-plan"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await anonymous.GetAsync(made.Page)).StatusCode.ShouldBe(HttpStatusCode.NotFound, "it was the only item");

        var next = await world.ReleaseAsync(made.ProjectId, [made.CaveId], DocumentPlan("the next published plan"));
        await world.Kit.Harness.RunAsync(next, await world.Kit.OutputAsync(next, "plan"), made.CaveId, world.Kit.OwnerId, slot, PublishActionKind.Update);
        (await (await anonymous.GetAsync(made.File("main-plan"))).Content.ReadAsStringAsync()).ShouldBe("the next published plan");
    }

    [Fact]
    public async Task A_document_put_in_the_bin_is_not_served_and_is_served_again_after_the_next_publication_writes_it()
    {
        var (made, slot) = await DocumentShareAsync();
        var documentId = slot.DocumentId.ShouldNotBeNull();

        (await world.Kit.Owner.DeleteAsync($"/api/v1/documents/{documentId}")).IsSuccessStatusCode.ShouldBeTrue();

        (await anonymous.GetAsync(made.File("main-plan"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var next = await world.ReleaseAsync(made.ProjectId, [made.CaveId], DocumentPlan("made again"));
        var tracked = await world.Kit.DbAsync(db => db.PipelineSlots.AsNoTracking().SingleAsync(s => s.Id == slot.Id));
        await world.Kit.Harness.RunAsync(next, await world.Kit.OutputAsync(next, "plan"), made.CaveId, world.Kit.OwnerId, tracked, PublishActionKind.Create);
        (await (await anonymous.GetAsync(made.File("main-plan"))).Content.ReadAsStringAsync()).ShouldBe("made again");
    }

    [Fact]
    public async Task Downloads_beyond_the_installations_limit_at_once_are_told_to_come_back()
    {
        var made = await world.ShareAsync();
        var downloads = world.Kit.Factory.Services.GetRequiredService<PublicShareDownloads>();
        var held = new List<IDisposable>();
        while (downloads.TryEnter(Address(held.Count)) is { } place)
        {
            held.Add(place);
        }

        held.Count.ShouldBe(8, "the default number of files written at once, from addresses of their own");
        var refused = await anonymous.GetAsync(made.File("main-plan"));
        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        refused.Headers.RetryAfter.ShouldNotBeNull();

        held[0].Dispose();
        held[0].Dispose();
        (await anonymous.GetAsync(made.File("main-plan"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await anonymous.GetAsync(made.File("main-plan"))).StatusCode.ShouldBe(HttpStatusCode.OK, "each answer gives its place back");
        var last = downloads.TryEnter(Address(99)).ShouldNotBeNull();
        downloads.TryEnter(Address(98)).ShouldBeNull("a place given back twice is given back once");
        last.Dispose();
        foreach (var place in held.Skip(1))
        {
            place.Dispose();
        }
    }

    [Fact]
    public async Task One_address_sends_two_files_at_once_and_a_third_is_told_to_come_back()
    {
        // Larger than what the test server buffers, so an answer whose body is not read stays open.
        var made = await world.ShareAsync(outputs: [Large()]);
        var open = new List<HttpResponseMessage>();
        for (var i = 0; i < 2; i++)
        {
            open.Add(await anonymous.GetAsync(made.File("main-plan"), HttpCompletionOption.ResponseHeadersRead));
            open[^1].StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var third = await anonymous.GetAsync(made.File("main-plan"), HttpCompletionOption.ResponseHeadersRead);
        third.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests, "two files at once from one address, of the installation's eight");
        third.Headers.RetryAfter.ShouldNotBeNull();

        foreach (var response in open)
        {
            (await response.Content.ReadAsByteArrayAsync()).Length.ShouldBe(LargeSize);
            response.Dispose();
        }

        (await anonymous.GetAsync(made.File("main-plan"))).StatusCode.ShouldBe(HttpStatusCode.OK, "a finished answer gives its place back");
    }

    [Fact]
    public async Task A_reader_slower_than_the_time_limit_is_cut_off_and_its_place_given_back()
    {
        await using var limited = await ShareWorld.StartAsync(postgres.ConnectionString, "pipe-sharetime", new Dictionary<string, string?>
        {
            ["Pipeline:PublicSharingMaxDownloadSeconds"] = "1",
        });
        var made = await limited.ShareAsync(outputs: [Large()]);
        using var client = limited.Public();

        using var slow = await client.GetAsync(made.File("main-plan"), HttpCompletionOption.ResponseHeadersRead);
        slow.StatusCode.ShouldBe(HttpStatusCode.OK);
        await Task.Delay(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        await Should.ThrowAsync<Exception>(async () => await slow.Content.ReadAsByteArrayAsync());

        var downloads = limited.Kit.Factory.Services.GetRequiredService<PublicShareDownloads>();
        var held = new List<IDisposable>();
        while (held.Count < 9 && downloads.TryEnter(Address(held.Count)) is { } place)
        {
            held.Add(place);
        }

        held.Count.ShouldBe(8, "the cut-off answer gave its place back");
        held.ForEach(p => p.Dispose());
    }

    [Fact]
    public void One_address_holds_two_places_and_gives_them_back_and_another_address_is_not_held_by_it()
    {
        var downloads = world.Kit.Factory.Services.GetRequiredService<PublicShareDownloads>();
        var first = downloads.TryEnter(Address(1)).ShouldNotBeNull();
        var second = downloads.TryEnter(Address(1)).ShouldNotBeNull();
        downloads.TryEnter(Address(1)).ShouldBeNull();
        var other = downloads.TryEnter(Address(2)).ShouldNotBeNull("another address has places of its own");
        downloads.TryEnter(null).ShouldNotBeNull("requests with no address are one address").Dispose();

        first.Dispose();
        first.Dispose();
        var again = downloads.TryEnter(Address(1)).ShouldNotBeNull("a place given back is free again");
        downloads.TryEnter(Address(1)).ShouldBeNull("given back twice, given back once");
        foreach (var place in new[] { second, other, again })
        {
            place.Dispose();
        }
    }

    private static IPAddress Address(int n) => IPAddress.Parse($"203.0.113.{n + 1}");

    private const int LargeSize = 4 * 1024 * 1024;

    private static MadeUpOutput Large() => new("main", "plan", "none", new byte[LargeSize], "plan.pdf");

    [Fact]
    public async Task The_page_and_the_files_are_limited_apart()
    {
        await using var limited = await ShareWorld.StartAsync(postgres.ConnectionString, "pipe-sharelimit", new Dictionary<string, string?>
        {
            ["Pipeline:PublicSharingRateLimitPerMinute"] = "2",
            ["Pipeline:PublicSharingFileRateLimitPerMinute"] = "4",
        });
        var made = await limited.ShareAsync();
        using var client = limited.Public();

        var pages = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            pages.Add((await client.GetAsync(made.Page)).StatusCode);
        }

        pages.ShouldBe([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests]);

        // The page's window is spent; the files' is not.
        var files = new List<HttpResponseMessage>();
        for (var i = 0; i < 5; i++)
        {
            files.Add(await client.GetAsync(made.File("main-plan")));
        }

        files.Select(f => f.StatusCode).ShouldBe(
            [HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests]);
        files[^1].Headers.RetryAfter.ShouldNotBeNull();
        files[^1].Headers.GetValues("X-Robots-Tag").ShouldBe(["noindex, nofollow"]);
    }

    /// <summary>
    /// A share of one plan that a publication wrote into a document of the cave by the real writer, the
    /// slot left as the publication leaves it.
    /// </summary>
    private async Task<(MadeShare Made, PipelineSlot Slot)> DocumentShareAsync()
    {
        var caveId = await world.Kit.CaveAsync(locationProtected: false);
        var projectId = await world.Kit.LinkAsync(caveId);
        var release = await world.ReleaseAsync(projectId, [caveId], DocumentPlan("the published plan"));
        var pass = await world.Kit.Harness.RunAsync(
            release, await world.Kit.OutputAsync(release, "plan"), caveId, world.Kit.OwnerId, null, PublishActionKind.Create);
        var slot = pass.Slot.ShouldNotBeNull();
        var (share, token) = await world.Kit.DbAsync(db => DataOutTestData.ShareAsync(
            db, pass.Publication, world.Kit.OwnerId, [("main", "plan")], openedBy: world.Kit.OwnerId, coveredCaves: [caveId]));
        return (new MadeShare(caveId, projectId, release, pass.Publication, share, token), slot);
    }

    private static MadeUpOutput DocumentPlan(string words) => new("main", "plan", "document", Encoding.UTF8.GetBytes(words), "plan.pdf");
}
