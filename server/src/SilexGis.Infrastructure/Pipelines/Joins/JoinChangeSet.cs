// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text.Json;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>One file of a change set.</summary>
/// <param name="Path">Its path in the repository.</param>
/// <param name="New">Whether the commit does not have it.</param>
/// <param name="Before">The hash of the commit's file; null for a new one.</param>
/// <param name="After">The hash of the file with the join in it.</param>
/// <param name="SizeBytes">Its size with the join in it.</param>
public sealed record JoinChangedPath(string Path, bool New, string? Before, string After, long SizeBytes);

/// <summary>
/// The changed files of a join, as they are kept: the commit they were made on, each file whole with
/// the hash it had there and the one it has now, and the patch between the two.
/// </summary>
/// <remarks>
/// One tar: <c>change.json</c>, <c>join.patch</c>, then the files under numbers, so that no name in it
/// is a path. The same files on the same commit make the same bytes. A trial build applies it, the
/// download hands it over, and whatever else is ever done with a checked join reads the same.
/// </remarks>
/// <param name="Base">The commit, full hexadecimal.</param>
public sealed record JoinChangeSet(string Base, IReadOnlyList<JoinChangedPath> Files)
{
    private const string Manifest = "change.json";

    private const string Patch = "join.patch";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Writes the set to <paramref name="path"/>, with the patch read from <paramref name="patch"/>.</summary>
    public static async Task WriteAsync(string path, string commit, IReadOnlyList<JoinChangedFile> files, string patch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(files);
        var set = new JoinChangeSet(commit, [.. files.Select(f => new JoinChangedPath(
            f.Path, f.Before is null, f.Before is null ? null : Hash(f.Before), Hash(f.After), f.After.Length))]);
        await using var target = new FileStream(path, FileMode.Create, FileAccess.Write);
        await using var tar = new TarWriter(target, TarEntryFormat.Ustar);
        await EntryAsync(tar, Manifest, new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(set, Json)), ct);
        await using (var diff = File.OpenRead(patch))
        {
            await EntryAsync(tar, Patch, diff, ct);
        }

        for (var i = 0; i < files.Count; i++)
        {
            await EntryAsync(tar, i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture), new MemoryStream(files[i].After), ct);
        }
    }

    /// <summary>
    /// The set at <paramref name="path"/> when it is the one of <paramref name="sha256"/>; null when it is
    /// gone or another. The stream answered is the file that was hashed, whatever replaces it meanwhile.
    /// </summary>
    public static async Task<Stream?> OpenAsync(string path, string? sha256, CancellationToken ct)
    {
        if (sha256 is null || !File.Exists(path))
        {
            return null;
        }

        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }
        catch (IOException)
        {
            return null;
        }

        if (Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct)) != sha256)
        {
            await stream.DisposeAsync();
            return null;
        }

        stream.Position = 0;
        return stream;
    }

    /// <summary>Reads a set, giving the patch and each file to whoever asks for them, in that order.</summary>
    /// <exception cref="PipelineStoreException">It is not one.</exception>
    public static async Task<JoinChangeSet> ReadAsync(
        Stream source, Func<Stream, Task>? patch, Func<JoinChangedPath, Stream, Task>? file, CancellationToken ct)
    {
        JoinChangeSet? set = null;
        var next = 0;
        await using var tar = new TarReader(source, leaveOpen: true);
        while (await tar.GetNextEntryAsync(copyData: false, ct) is { } entry)
        {
            var data = entry.DataStream ?? Stream.Null;
            if (entry.Name == Manifest)
            {
                set = await JsonSerializer.DeserializeAsync<JoinChangeSet>(data, Json, ct);
            }
            else if (entry.Name == Patch)
            {
                await (patch?.Invoke(data) ?? Task.CompletedTask);
            }
            else if (set is not null && next < set.Files.Count)
            {
                await (file?.Invoke(set.Files[next++], data) ?? Task.CompletedTask);
            }

            if (file is null && set is not null && entry.Name == Patch)
            {
                return set;
            }
        }

        return set is not null && next == set.Files.Count
            ? set
            : throw new PipelineStoreException(PipelineFailureSentences.ArtefactMismatch, "A set of changed files could not be read.");
    }

    public static string Hash(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static Task EntryAsync(TarWriter tar, string name, Stream content, CancellationToken ct) =>
        tar.WriteEntryAsync(
            new UstarTarEntry(TarEntryType.RegularFile, name) { DataStream = content, ModificationTime = DateTimeOffset.UnixEpoch }, ct);
}
