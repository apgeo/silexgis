// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>The content-addressed store: one blob per content, named by its hash, checked again on the way out.</summary>
public sealed class PipelineArtefactStoreTests : IDisposable
{
    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-pipestore-{Guid.NewGuid():N}");
    private readonly PipelineArtefactStore store;

    public PipelineArtefactStoreTests()
    {
        store = new PipelineArtefactStore(root);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_blob_is_named_by_its_contents_hash_and_laid_out_by_its_first_digits()
    {
        var blob = await store.PutAsync(new MemoryStream("passage"u8.ToArray()), 100, Ct);

        blob.Sha256.ShouldBe(Convert.ToHexStringLower(SHA256.HashData("passage"u8)));
        blob.SizeBytes.ShouldBe(7);
        store.BlobPath(blob.Sha256).ShouldBe(Path.Combine(root, "sha256", blob.Sha256[..2], blob.Sha256[2..4], blob.Sha256));
        store.Exists(blob.Sha256).ShouldBeTrue();
        Directory.EnumerateFileSystemEntries(Path.Combine(root, "tmp")).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_same_content_put_twice_is_stored_once_and_made_young_again()
    {
        var first = await store.PutAsync(new MemoryStream("same"u8.ToArray()), 100, Ct);
        File.SetLastWriteTimeUtc(store.BlobPath(first.Sha256), DateTime.UtcNow.AddDays(-30));

        var second = await store.PutAsync(new MemoryStream("same"u8.ToArray()), 100, Ct);

        second.ShouldBe(first);
        Directory.GetFiles(Path.Combine(root, "sha256"), "*", SearchOption.AllDirectories).Length.ShouldBe(1);
        File.GetLastWriteTimeUtc(store.BlobPath(first.Sha256)).ShouldBeGreaterThan(DateTime.UtcNow.AddMinutes(-5));
        Directory.EnumerateFileSystemEntries(Path.Combine(root, "tmp")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Content_above_its_bound_is_refused_and_leaves_nothing()
    {
        var e = await Should.ThrowAsync<PipelineStoreException>(() => store.PutAsync(new MemoryStream(new byte[11]), 10, Ct));

        e.Code.ShouldBe(PipelineFailureSentences.OutputTooLarge);
        Directory.EnumerateFileSystemEntries(Path.Combine(root, "tmp")).ShouldBeEmpty();
        Directory.Exists(Path.Combine(root, "sha256")).ShouldBeFalse();
    }

    [Fact]
    public async Task Content_that_never_ends_is_refused_once_past_its_bound_and_no_more_is_read()
    {
        const long bound = 1024 * 1024;
        var endless = new EndlessStream();

        var e = await Should.ThrowAsync<PipelineStoreException>(() => store.PutAsync(endless, bound, Ct));

        e.Code.ShouldBe(PipelineFailureSentences.OutputTooLarge);
        endless.Pulled.ShouldBeGreaterThan(bound);
        endless.Pulled.ShouldBeLessThanOrEqualTo(bound + (128 * 1024));
        Directory.EnumerateFileSystemEntries(Path.Combine(root, "tmp")).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_blob_is_given_out_as_a_copy_with_its_hash_checked_again()
    {
        var blob = await store.PutAsync(new MemoryStream("chamber"u8.ToArray()), 100, Ct);
        var destination = Path.Combine(root, "out", "a", "b.th");

        await store.MaterialiseAsync(blob.Sha256, blob.SizeBytes, destination, Ct);

        (await File.ReadAllTextAsync(destination, Ct)).ShouldBe("chamber");
    }

    [Fact]
    public async Task A_blob_changed_in_the_store_is_a_mismatch_and_is_removed_with_the_copy()
    {
        var blob = await store.PutAsync(new MemoryStream("chamber"u8.ToArray()), 100, Ct);
        await File.WriteAllTextAsync(store.BlobPath(blob.Sha256), "CHAMBER", Ct);
        var destination = Path.Combine(root, "out", "b.th");

        var e = await Should.ThrowAsync<PipelineStoreException>(() => store.MaterialiseAsync(blob.Sha256, blob.SizeBytes, destination, Ct));

        e.Code.ShouldBe(PipelineFailureSentences.ArtefactMismatch);
        File.Exists(destination).ShouldBeFalse();
        store.Exists(blob.Sha256).ShouldBeFalse();
    }

    [Fact]
    public async Task A_blob_not_stored_is_missing_and_a_wrong_size_is_a_mismatch()
    {
        (await Should.ThrowAsync<PipelineStoreException>(() => store.MaterialiseAsync(new string('e', 64), 1, Path.Combine(root, "x"), Ct)))
            .Code.ShouldBe(PipelineFailureSentences.InputMissing);

        var blob = await store.PutAsync(new MemoryStream("chamber"u8.ToArray()), 100, Ct);
        (await Should.ThrowAsync<PipelineStoreException>(() => store.MaterialiseAsync(blob.Sha256, blob.SizeBytes + 1, Path.Combine(root, "y"), Ct)))
            .Code.ShouldBe(PipelineFailureSentences.ArtefactMismatch);
    }

    [Theory]
    [InlineData("../../etc/passwd")]
    [InlineData("ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789")]
    [InlineData("abc")]
    [InlineData("")]
    public void A_name_other_than_64_lower_case_hex_is_refused(string name) =>
        Should.Throw<ArgumentException>(() => store.BlobPath(name));

    private static readonly TimeSpan Grace = TimeSpan.FromHours(24);

    private async Task<StoredBlob> OldBlobAsync(string content)
    {
        var blob = await store.PutAsync(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content)), 1000, Ct);
        File.SetLastWriteTimeUtc(store.BlobPath(blob.Sha256), DateTime.UtcNow.AddDays(-2));
        return blob;
    }

    private static Func<IReadOnlyCollection<string>, CancellationToken, Task<IReadOnlySet<string>>> Naming(params string[] hashes) =>
        (batch, _) => Task.FromResult<IReadOnlySet<string>>(batch.Where(hashes.Contains).ToHashSet());

    [Fact]
    public async Task The_collector_deletes_old_blobs_no_row_names_and_old_leftovers_and_keeps_the_rest()
    {
        var unnamed = await OldBlobAsync("an old passage nobody names");
        var named = await OldBlobAsync("an old passage a row names");
        var young = await store.PutAsync(new MemoryStream("a passage put just now"u8.ToArray()), 1000, Ct);
        var leftover = Path.Combine(root, "tmp", "left-by-a-crash");
        var recent = Path.Combine(root, "tmp", "being-written");
        File.WriteAllText(leftover, "invented");
        File.WriteAllText(recent, "invented");
        File.SetLastWriteTimeUtc(leftover, DateTime.UtcNow.AddDays(-2));

        var deleted = await store.CollectAsync(Grace, Naming(named.Sha256), Ct);

        deleted.ShouldBe(1);
        store.Exists(unnamed.Sha256).ShouldBeFalse();
        store.Exists(named.Sha256).ShouldBeTrue();
        store.Exists(young.Sha256).ShouldBeTrue();
        File.Exists(leftover).ShouldBeFalse();
        File.Exists(recent).ShouldBeTrue();
    }

    [Fact]
    public async Task A_blob_put_again_while_the_collector_runs_survives_it()
    {
        // The collector has read the blob as old and asked which rows name it; none does yet, because
        // the step that just made the same content again has not committed its rows.
        var blob = await OldBlobAsync("a passage made twice");

        var deleted = await store.CollectAsync(
            Grace,
            async (batch, ct) =>
            {
                await store.PutAsync(new MemoryStream("a passage made twice"u8.ToArray()), 1000, ct);
                return new HashSet<string>();
            },
            Ct);

        deleted.ShouldBe(0);
        store.Exists(blob.Sha256).ShouldBeTrue();
    }

    [Fact]
    public async Task A_blob_reused_while_the_collector_runs_survives_it()
    {
        // A reuse copies rows naming the blob and touches it; its rows are not committed when the
        // collector asks, so only the blob's time can save it.
        var blob = await OldBlobAsync("a passage reused");

        var deleted = await store.CollectAsync(
            Grace,
            (batch, _) =>
            {
                store.Touch(blob.Sha256);
                return Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
            },
            Ct);

        deleted.ShouldBe(0);
        store.Exists(blob.Sha256).ShouldBeTrue();
    }

    /// <summary>
    /// A stream of invented bytes with no end, counting what was read of it. Past 64 MiB it stops
    /// with an error instead, so a store that reads to the end before it checks fails this test
    /// rather than filling the disk.
    /// </summary>
    private sealed class EndlessStream : Stream
    {
        private const long GiveUpAfter = 64L * 1024 * 1024;

        public long Pulled { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => Pulled;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Pulled > GiveUpAfter)
            {
                throw new IOException("The reader went on far past any bound it was given.");
            }

            Array.Fill(buffer, (byte)'x', offset, count);
            Pulled += count;
            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
