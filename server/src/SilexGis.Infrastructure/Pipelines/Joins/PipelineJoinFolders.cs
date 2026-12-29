// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using SilexGis.Infrastructure.Files;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>
/// The folder of the build store where each join keeps its files: the commit it was prepared from,
/// and the changed files it made. One folder a join, named by its id, removed with it.
/// </summary>
public sealed class PipelineJoinFolders(string storeRoot)
{
    /// <summary>The commit's tree as it was read.</summary>
    public const string BaseFile = "base.tar";

    /// <summary>The changed files.</summary>
    public const string ChangeFile = "change.tar";

    private const string FolderName = "joins";

    public string Root { get; } = Path.Combine(Path.GetFullPath(storeRoot), FolderName);

    public string Of(Guid joinId) => Path.Combine(Root, joinId.ToString("N"));

    public string BasePath(Guid joinId) => Path.Combine(Of(joinId), BaseFile);

    public string ChangePath(Guid joinId) => Path.Combine(Of(joinId), ChangeFile);

    /// <summary>
    /// A new, empty folder beside a join's files for the work of one job, which removes it when it is
    /// done. Beside them, so that a file made there is moved into place without being copied; and in
    /// the join's own folder, so that one left by a process that died goes with the join.
    /// </summary>
    public string NewWork(Guid joinId) =>
        Directory.CreateDirectory(Path.Combine(Of(joinId), "work-" + Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>Removes everything a join keeps; nothing to remove is no failure.</summary>
    public bool Remove(Guid joinId) => !Directory.Exists(Of(joinId)) || UntrustedFiles.DeleteTree(Of(joinId));

    /// <summary>The joins that have a folder, by its name.</summary>
    public IReadOnlyList<Guid> Kept() =>
        Directory.Exists(Root)
            ? [.. new DirectoryInfo(Root).EnumerateDirectories()
                .Select(d => Guid.TryParseExact(d.Name, "N", out var id) ? id : (Guid?)null)
                .OfType<Guid>()]
            : [];

    public static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
    }
}
