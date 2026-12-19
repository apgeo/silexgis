// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Infrastructure.Pipelines.Store;

/// <summary>A blob the store holds: its content's hash and its size.</summary>
public sealed record StoredBlob(string Sha256, long SizeBytes);

/// <summary>Why the store could not do what it was asked, with the code the step fails with.</summary>
public sealed class PipelineStoreException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// The pipeline's files, stored once each under the SHA-256 of their content: what a step wrote,
/// kept beyond the step's own folder so a later step — of this run or, through reuse, of another —
/// can be given it.
/// </summary>
/// <remarks>
/// <para>
/// Layout: <c>sha256/&lt;first two hex&gt;/&lt;next two hex&gt;/&lt;all 64 hex&gt;</c>, and
/// <c>tmp/</c> beside it. A blob is written to <c>tmp/</c>, flushed to the disk, and moved into
/// place without overwriting; when the move finds the blob already there, the existing one wins and
/// is made young again. A blob is never opened for writing after that. Without the flush, a crash
/// could leave a short file under a correct name, which — never written again — would fail every
/// later build with that content.
/// </para>
/// <para>
/// The store trusts no hash it is handed: a put computes the hash as it copies, and a copy out
/// computes it again and compares. A blob found different from its name is deleted, so the next put
/// of that content writes it again rather than every later build failing on it.
/// </para>
/// <para>
/// A put of content already stored, and <see cref="Touch"/>, set the blob's modification time to
/// now. That is what keeps a blob alive between a step's put (or a reuse copying rows that name it)
/// and the commit of the rows that name it: the collector deletes only what is older than its grace,
/// re-read just before each delete.
/// </para>
/// </remarks>
public sealed partial class PipelineArtefactStore
{
    private const string BlobFolder = "sha256";

    private const string TemporaryFolder = "tmp";

    private const int BufferSize = 81920;

    /// <summary>
    /// Held around every move into place, every touch, and the collector's last look at a blob and
    /// its delete, so a put of content the collector is deleting at that instant either finds the
    /// blob made young or finds it gone and writes it again. The store is one per process, and both
    /// the step lane and retention run in it.
    /// </summary>
    private readonly object moves = new();

    public PipelineArtefactStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
    }

    /// <summary>The store's folder.</summary>
    public string Root { get; }

    /// <summary>Copies a file in, hashing and counting as it goes.</summary>
    /// <exception cref="PipelineStoreException">The file is larger than <paramref name="maxBytes"/> (<c>pipeline.output_too_large</c>).</exception>
    public async Task<StoredBlob> PutAsync(string filePath, long maxBytes, CancellationToken ct)
    {
        await using var source = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
        return await PutAsync(source, maxBytes, ct);
    }

    /// <summary>Copies a stream in, from where it stands to its end, hashing and counting as it goes.</summary>
    /// <exception cref="PipelineStoreException">The content is larger than <paramref name="maxBytes"/> (<c>pipeline.output_too_large</c>).</exception>
    public async Task<StoredBlob> PutAsync(Stream content, long maxBytes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        var temporary = Directory.CreateDirectory(Path.Combine(Root, TemporaryFolder)).FullName;
        var path = Path.Combine(temporary, Guid.NewGuid().ToString("N"));
        string hash;
        long size = 0;
        try
        {
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true))
            {
                var buffer = new byte[BufferSize];
                int read;
                while ((read = await content.ReadAsync(buffer, ct)) > 0)
                {
                    size += read;
                    if (size > maxBytes)
                    {
                        throw new PipelineStoreException(
                            PipelineFailureSentences.OutputTooLarge, $"The content is larger than {maxBytes} bytes.");
                    }

                    hasher.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), ct);
                }

                target.Flush(flushToDisk: true);
            }

            hash = Convert.ToHexStringLower(hasher.GetHashAndReset());
        }
        catch
        {
            TryDelete(path);
            throw;
        }

        var blob = BlobPath(hash);
        lock (moves)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(blob)!);
            try
            {
                File.Move(path, blob, overwrite: false);
            }
            catch (IOException) when (File.Exists(blob))
            {
                // The same content is stored already: the stored blob wins, and is made young again
                // — and only once it is seen still there is the new copy let go.
                SetYoung(blob);
                if (File.Exists(blob))
                {
                    TryDelete(path);
                }
                else
                {
                    File.Move(path, blob, overwrite: false);
                }
            }
        }

        return new StoredBlob(hash, size);
    }

    public bool Exists(string sha256) => File.Exists(BlobPath(sha256));

    /// <summary>
    /// Whether <paramref name="sha256"/> is a name a blob can have: 64 lower-case hexadecimal digits.
    /// A row naming anything else names no stored file.
    /// </summary>
    public static bool IsBlobName(string? sha256) => sha256 is not null && BlobName().IsMatch(sha256);

    /// <summary>
    /// Whether the blob a row names is stored whole: the name is a blob's, the file is there, and it
    /// holds as many bytes as the row says. A damaged disk can leave a file short; it is then as good
    /// as gone.
    /// </summary>
    public bool Holds(string sha256, long sizeBytes)
    {
        if (!IsBlobName(sha256))
        {
            return false;
        }

        var file = new FileInfo(BlobPath(sha256));
        return file.Exists && file.Length == sizeBytes;
    }

    public Stream OpenRead(string sha256) =>
        new FileStream(BlobPath(sha256), FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);

    /// <summary>
    /// Copies a blob out to <paramref name="destinationPath"/>, hashing it again on the way.
    /// </summary>
    /// <exception cref="PipelineStoreException">
    /// The blob is not stored (<c>pipeline.input_missing</c>), or it is not what its name and the
    /// row naming it say (<c>pipeline.artefact_mismatch</c>); a blob whose content does not match its
    /// name is deleted before the throw.
    /// </exception>
    public async Task MaterialiseAsync(string sha256, long sizeBytes, string destinationPath, CancellationToken ct)
    {
        var blob = BlobPath(sha256);
        if (!File.Exists(blob))
        {
            throw new PipelineStoreException(PipelineFailureSentences.InputMissing, "The blob is not in the store.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        string hash;
        long size = 0;
        using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            await using var source = new FileStream(blob, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
            await using var target = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);
            var buffer = new byte[BufferSize];
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                size += read;
                hasher.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), ct);
            }

            hash = Convert.ToHexStringLower(hasher.GetHashAndReset());
        }

        if (hash != sha256)
        {
            TryDelete(destinationPath);
            TryDelete(blob);
            throw new PipelineStoreException(PipelineFailureSentences.ArtefactMismatch, "The stored blob was not the content its name says.");
        }

        if (size != sizeBytes)
        {
            TryDelete(destinationPath);
            throw new PipelineStoreException(PipelineFailureSentences.ArtefactMismatch, "The stored blob is not the size its row says.");
        }
    }

    /// <summary>
    /// Sets the blob's modification time to now, and says whether it was there to be touched. A blob
    /// found missing is one the collector took: whoever was about to rely on it must look elsewhere.
    /// </summary>
    public bool Touch(string sha256)
    {
        var blob = BlobPath(sha256);
        lock (moves)
        {
            return SetYoung(blob);
        }
    }

    private static bool SetYoung(string blob)
    {
        try
        {
            File.SetLastWriteTimeUtc(blob, DateTime.UtcNow);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// What the store's blobs take on the disk and how many there are, by a walk of its folder: named
    /// or not, so a figure for the disk rather than for the limits, which count what rows name.
    /// </summary>
    public (long Bytes, int Files) Measure()
    {
        var blobs = Path.Combine(Root, BlobFolder);
        if (!Directory.Exists(blobs))
        {
            return (0, 0);
        }

        long bytes = 0;
        var files = 0;
        var walk = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var file in new DirectoryInfo(blobs).EnumerateFiles("*", walk))
        {
            // The length is the one the walk read, so a blob collected meanwhile is still counted.
            if (BlobName().IsMatch(file.Name))
            {
                bytes += file.Length;
                files++;
            }
        }

        return (bytes, files);
    }

    /// <summary>The free space on the disk the store is on.</summary>
    public long FreeBytes()
    {
        Directory.CreateDirectory(Root);
        return new DriveInfo(Root).AvailableFreeSpace;
    }

    /// <summary>
    /// Deletes the blobs no artefact row names and whose modification time is older than
    /// <paramref name="grace"/>, and the entries of <c>tmp/</c> older than it; answers how many blobs
    /// went.
    /// </summary>
    /// <remarks>
    /// <paramref name="named"/> answers which of a batch of hashes some row names. Between that
    /// answer and a delete a step can put the same content again, or a reuse can copy rows naming it
    /// that are not committed yet; both make the blob young first. So the modification time is read
    /// again immediately before each delete, and a blob that has become young stays.
    /// </remarks>
    /// <param name="grace">How old an unnamed blob, or a leftover in <c>tmp/</c>, must be to go.</param>
    /// <param name="named">Which of the hashes it is given are named by a row.</param>
    /// <param name="ct">Stops the sweep between batches.</param>
    public async Task<int> CollectAsync(
        TimeSpan grace, Func<IReadOnlyCollection<string>, CancellationToken, Task<IReadOnlySet<string>>> named, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(named);
        var cutoff = DateTime.UtcNow - grace;
        SweepTemporary(cutoff);

        var blobs = Path.Combine(Root, BlobFolder);
        if (!Directory.Exists(blobs))
        {
            return 0;
        }

        var deleted = 0;
        foreach (var batch in OldBlobs(blobs, cutoff).Chunk(500))
        {
            ct.ThrowIfCancellationRequested();
            var kept = await named(batch, ct);
            foreach (var hash in batch.Where(h => !kept.Contains(h)))
            {
                lock (moves)
                {
                    var file = new FileInfo(BlobPath(hash));
                    file.Refresh();
                    if (file.Exists && file.LastWriteTimeUtc < cutoff)
                    {
                        TryDelete(file.FullName);
                        deleted++;
                    }
                }
            }
        }

        return deleted;
    }

    private static IEnumerable<string> OldBlobs(string blobs, DateTime cutoff)
    {
        foreach (var file in new DirectoryInfo(blobs).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            if (BlobName().IsMatch(file.Name) && file.LastWriteTimeUtc < cutoff)
            {
                yield return file.Name;
            }
        }
    }

    private void SweepTemporary(DateTime cutoff)
    {
        var temporary = Path.Combine(Root, TemporaryFolder);
        if (!Directory.Exists(temporary))
        {
            return;
        }

        foreach (var entry in new DirectoryInfo(temporary).EnumerateFileSystemInfos())
        {
            if (entry.LastWriteTimeUtc >= cutoff)
            {
                continue;
            }

            try
            {
                if (entry is DirectoryInfo directory && entry.LinkTarget is null)
                {
                    directory.Delete(recursive: true);
                }
                else
                {
                    entry.Delete();
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Where the blob of <paramref name="sha256"/> is; only for a name of 64 lower-case hex.</summary>
    /// <exception cref="ArgumentException">The name is not 64 lower-case hex.</exception>
    public string BlobPath(string sha256)
    {
        if (!IsBlobName(sha256))
        {
            throw new ArgumentException("A blob is named by 64 lower-case hexadecimal digits.", nameof(sha256));
        }

        return Path.Combine(Root, BlobFolder, sha256[..2], sha256[2..4], sha256);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [GeneratedRegex("^[0-9a-f]{64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex BlobName();
}
