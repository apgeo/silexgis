// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>
/// The files of one side of a join by their relative paths, and nothing else: whoever reads through
/// it can reach no other file of the machine, whatever a line of the survey names.
/// </summary>
/// <remarks>
/// Paths are written with <c>/</c> and compared exactly, as git keeps them. A file is read when it is
/// asked for, so that a repository's photographs and drawings are never held in memory.
/// </remarks>
public sealed class JoinTree
{
    private readonly Dictionary<string, Func<byte[]>> files;

    private JoinTree(Dictionary<string, Func<byte[]>> files) => this.files = files;

    public IReadOnlyCollection<string> Paths => files.Keys;

    /// <summary>The files a snapshot was written out as into <paramref name="folder"/>: those it names, and none it does not.</summary>
    public static JoinTree Of(string folder, IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var root = Path.GetFullPath(folder);
        var files = new Dictionary<string, Func<byte[]>>(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var name = path.Replace('\\', '/');
            var full = Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar));
            files[name] = () => File.ReadAllBytes(full);
        }

        return new JoinTree(files);
    }

    public static JoinTree Of(IReadOnlyDictionary<string, byte[]> contents)
    {
        ArgumentNullException.ThrowIfNull(contents);
        return new JoinTree(contents.ToDictionary(c => c.Key, c => new Func<byte[]>(() => c.Value), StringComparer.Ordinal));
    }

    public bool Has(string path) => files.ContainsKey(path);

    /// <summary>The bytes of a file; null when this side has none of that name.</summary>
    public byte[]? Read(string path) => files.TryGetValue(path, out var read) ? read() : null;

    /// <summary>This side with <paramref name="changes"/> in place of, and beside, its own files.</summary>
    public JoinTree With(IReadOnlyDictionary<string, byte[]> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var changed = new Dictionary<string, Func<byte[]>>(files, StringComparer.Ordinal);
        foreach (var (path, bytes) in changes)
        {
            changed[path] = () => bytes;
        }

        return new JoinTree(changed);
    }
}
