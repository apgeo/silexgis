// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Features.Pipelines;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines.Sharing;
using SilexGis.Infrastructure.Pipelines.Sharing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// Every file of a public share as one zip: the files as the share serves them, under safe names no two
/// alike; a file shared no longer left out and named without a reason, also when it closes while the
/// zip is being sent; offered only within the size the server allows, counted and limited as one
/// download, and refused with the one answer every closed share gives.
/// </summary>
public sealed class PipelineShareArchiveTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private ShareWorld world = null!;
    private HttpClient anonymous = null!;

    public async ValueTask InitializeAsync()
    {
        world = await ShareWorld.StartAsync(postgres.ConnectionString, "pipe-sharezip");
        anonymous = world.Public();
    }

    public async ValueTask DisposeAsync()
    {
        anonymous.Dispose();
        await world.DisposeAsync();
    }

    [Fact]
    public async Task It_holds_every_file_under_a_safe_name_of_its_own()
    {
        var made = await world.ShareAsync(outputs:
        [
            ShareWorld.Plan("the plan"),
            new MadeUpOutput("main", "plan-a3", "none", "the large plan"u8.ToArray(), "large/PLAN.pdf"),
            new MadeUpOutput("main", "model", "none", "the model"u8.ToArray(), "cave.3d"),
        ]);
        await world.ShareRowAsync(made.Share.Id, s => s.Title = "Plans: north/south");

        var page = await anonymous.GetFromJsonAsync<JsonElement>(made.Page);
        var offered = page.GetProperty("archive");
        offered.GetProperty("sizeBytes").GetInt64().ShouldBe("the plan".Length + "the large plan".Length + "the model".Length);
        new Uri(offered.GetProperty("url").GetString()!).AbsolutePath.ShouldBe(Archive(made));

        var answer = await anonymous.GetAsync(Archive(made));

        answer.StatusCode.ShouldBe(HttpStatusCode.OK);
        answer.Content.Headers.ContentType!.MediaType.ShouldBe("application/zip");
        answer.Content.Headers.ContentDisposition!.DispositionType.ShouldBe("attachment");
        answer.Content.Headers.ContentDisposition.FileNameStar.ShouldBe("Plans north south.zip");
        answer.Headers.CacheControl!.NoStore.ShouldBeTrue();
        answer.Headers.GetValues("X-Robots-Tag").ShouldBe(["noindex, nofollow"]);
        answer.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
        (await EntriesAsync(await answer.Content.ReadAsByteArrayAsync())).ShouldBe(new Dictionary<string, string>
        {
            ["plan.pdf"] = "the plan",
            ["PLAN (2).pdf"] = "the large plan",
            ["cave.3d"] = "the model",
        });
    }

    [Fact]
    public async Task A_file_shared_no_longer_is_left_out_and_named_and_nothing_says_why()
    {
        var made = await ThreeAsync();
        await world.Kit.DbAsync(db => db.PipelineShareItems
            .Where(i => i.PipelineShareId == made.Share.Id && i.OutputId == "model")
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Label, "The 3D model")));
        var newer = await world.ReleaseAsync(made.ProjectId, [made.CaveId], ShareWorld.Plan("the plan"), Atlas());
        await world.PublishAsync(newer);

        var entries = await EntriesAsync(await anonymous.GetByteArrayAsync(Archive(made)));

        entries.Keys.Order(StringComparer.Ordinal).ShouldBe([ShareArchiveNames.NotIncluded, "atlas.pdf", "plan.pdf"]);
        entries[ShareArchiveNames.NotIncluded].ShouldContain("- The 3D model\r\n");
        entries[ShareArchiveNames.NotIncluded].ShouldNotContain("atlas");
    }

    [Fact]
    public async Task A_share_that_closes_while_the_zip_is_being_sent_sends_no_further_file()
    {
        var made = await ThreeAsync();
        await using var scope = world.Kit.Factory.Services.CreateAsyncScope();
        var gate = scope.ServiceProvider.GetRequiredService<PipelineShareGate>();
        var (_, open) = await gate.ResolveAsync(made.Token, CancellationToken.None);
        using var body = new MemoryStream();

        // The share closes as soon as the first file's bytes have gone out.
        await using var watched = new ActingStream(
            body, "the plan"u8.ToArray(), () => world.ShareRowAsync(made.Share.Id, s => s.RevokedAt = DateTimeOffset.UtcNow));
        await new PublicShareArchive(gate, scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>())
            .WriteAsync(made.Token, open.ShouldNotBeNull(), long.MaxValue, watched, CancellationToken.None);

        var entries = await EntriesAsync(body.ToArray());
        entries.Keys.Order(StringComparer.Ordinal).ShouldBe([ShareArchiveNames.NotIncluded, "plan.pdf"]);
        entries[ShareArchiveNames.NotIncluded].ShouldContain("- main-model\r\n- main-atlas\r\n");
    }

    [Fact]
    public async Task One_file_or_more_bytes_than_the_server_allows_offer_no_zip_and_the_address_is_not_found()
    {
        var unknown = await ShareWorld.FingerprintAsync(await anonymous.GetAsync($"/api/v1/public/builds/{new string('x', 43)}/archive"));
        unknown.ShouldStartWith("404\n");
        var single = await world.ShareAsync();
        (await anonymous.GetFromJsonAsync<JsonElement>(single.Page)).GetProperty("archive").ValueKind.ShouldBe(JsonValueKind.Null);
        (await ShareWorld.FingerprintAsync(await anonymous.GetAsync(Archive(single)))).ShouldBe(unknown);

        await using var small = await ShareWorld.StartAsync(
            postgres.ConnectionString, "pipe-sharezipsize", new Dictionary<string, string?> { ["Pipeline:PublicSharingMaxArchiveMegabytes"] = "1" });
        using var client = small.Public();
        var over = await small.ShareAsync(outputs: [ShareWorld.Plan(), new MadeUpOutput("main", "model", "none", new byte[1024 * 1024], "cave.3d")]);
        (await client.GetFromJsonAsync<JsonElement>(over.Page)).GetProperty("archive").ValueKind.ShouldBe(JsonValueKind.Null);
        (await client.GetAsync(Archive(over))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.GetAsync(over.File("main-model"))).StatusCode.ShouldBe(HttpStatusCode.OK, "each file is still there by itself");
    }

    [Fact]
    public async Task It_is_counted_and_limited_as_one_download()
    {
        var made = await ThreeAsync();
        var downloads = world.Kit.Factory.Services.GetRequiredService<PublicShareDownloads>();
        var held = new List<IDisposable>();
        while (downloads.TryEnter(IPAddress.Parse($"203.0.113.{held.Count + 1}")) is { } place)
        {
            held.Add(place);
        }

        var refused = await anonymous.GetAsync(Archive(made));
        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        refused.Headers.RetryAfter.ShouldNotBeNull();
        held[0].Dispose();
        for (var i = 0; i < 2; i++)
        {
            (await anonymous.GetAsync(Archive(made))).StatusCode.ShouldBe(HttpStatusCode.OK, "each answer gives its place back");
        }

        held.ForEach(p => p.Dispose());

        // A minute's requests are the files' own.
        await using var limited = await ShareWorld.StartAsync(
            postgres.ConnectionString, "pipe-shareziprate", new Dictionary<string, string?> { ["Pipeline:PublicSharingFileRateLimitPerMinute"] = "2" });
        using var client = limited.Public();
        var share = await limited.ShareAsync(outputs: [ShareWorld.Plan(), Atlas()]);
        (await client.GetAsync(share.File("main-plan"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync(Archive(share))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync(Archive(share))).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    private static string Archive(MadeShare made) => $"{made.Page}/archive";

    private static MadeUpOutput Atlas() => new("main", "atlas", "none", "the atlas"u8.ToArray(), "atlas.pdf");

    private Task<MadeShare> ThreeAsync() => world.ShareAsync(outputs:
        [ShareWorld.Plan("the plan"), new MadeUpOutput("main", "model", "none", "the model"u8.ToArray(), "cave.3d"), Atlas()]);

    private static async Task<Dictionary<string, string>> EntriesAsync(byte[] zip)
    {
        await using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        var entries = new Dictionary<string, string>();
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(await entry.OpenAsync(), Encoding.UTF8);
            entries.Add(entry.FullName, await reader.ReadToEndAsync());
        }

        return entries;
    }

    /// <summary>A body that runs an act once, after the bytes it waits for were written to it.</summary>
    private sealed class ActingStream(Stream inner, byte[] after, Func<Task> act) : Stream
    {
        private bool acted;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await inner.WriteAsync(buffer, cancellationToken);
            if (!acted && buffer.Span.IndexOf(after) >= 0)
            {
                acted = true;
                await act();
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
