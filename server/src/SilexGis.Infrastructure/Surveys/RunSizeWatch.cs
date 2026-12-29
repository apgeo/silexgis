// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Surveys;

/// <summary>
/// Watches the size of a compile's directory while it runs, and stops the compile once the
/// directory holds more than a run may.
/// </summary>
/// <remarks>
/// <para>
/// The file-size limit bounds one file a compile writes, and nothing bounded how many: on a volume
/// several compiles share, one that writes without end fills the disk and fails every other. This
/// is a brake, not a quota — what a compile writes in the second between two looks, and in the
/// seconds its stop takes, still lands — so the bound is the cap plus that.
/// </para>
/// <para>
/// The walk runs while the compile does, and only adds up sizes: it follows no link and stops as
/// soon as the sum passes the bound, so a tree the compile swaps or links in under it can make the
/// sum wrong, and can never make this read or write a file. A folder the walk may not read, or one
/// nested past the longest path, counts as past the bound: a compile that hides what it writes
/// behind a mode or a depth is stopped as one that wrote too much. A file or a folder removed under
/// the walk is not hidden, only gone, and counts as nothing.
/// </para>
/// <para>
/// What no walk can see — a file the compile deleted and keeps open — is bounded by the free space
/// of the volume instead: below <see cref="FreeSpaceFloor"/> the compile is stopped the same way, so
/// a compile cannot take the last of a disk that other compiles and other programs share.
/// </para>
/// <para>
/// Empty files and folders hold no bytes and take an entry of the file system each, of which it has
/// a fixed number for everything on it; a caller that runs a stranger's own program bounds those too.
/// </para>
/// </remarks>
public static class RunSizeWatch
{
    /// <summary>How often the directory is summed.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(1);

    /// <summary>The free space below which a running compile is stopped: 512 MB.</summary>
    public const long FreeSpaceFloor = 512L * 1024 * 1024;

    /// <summary>
    /// Whether the files under <paramref name="directory"/> hold more than <paramref name="bound"/>
    /// bytes, counting no link and nothing behind one, and stopping at the first entry past it.
    /// </summary>
    /// <param name="directory">The compile's directory.</param>
    /// <param name="bound">The most it may hold.</param>
    /// <param name="looked">How many entries the walk looked at before it answered.</param>
    /// <param name="maxEntries">The most files, folders and links there may be.</param>
    public static bool Exceeds(string directory, long bound, out int looked, int maxEntries = int.MaxValue)
    {
        looked = 0;
        long sum = 0;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(directory));
        while (pending.TryPop(out var folder))
        {
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = folder.EnumerateFileSystemInfos();
            }
            catch (DirectoryNotFoundException)
            {
                // Removed under the walk: nothing is in it.
                continue;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return true;
            }

            try
            {
                foreach (var entry in entries)
                {
                    if (++looked > maxEntries)
                    {
                        return true;
                    }

                    if (entry is DirectoryInfo child)
                    {
                        if (child.LinkTarget is null)
                        {
                            pending.Push(child);
                        }
                    }
                    else if (entry is FileInfo file && (sum += SizeOf(file)) > bound)
                    {
                        return true;
                    }
                }
            }
            catch (DirectoryNotFoundException)
            {
                // Removed under the walk: what it has summed so far stands.
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The size of a file, nothing for a link, and nothing for one removed since it was listed: a
    /// compile makes and removes files of its own all the time, and one that is gone takes no room.
    /// </summary>
    private static long SizeOf(FileInfo file)
    {
        try
        {
            return file.LinkTarget is null ? file.Length : 0;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Sums <paramref name="directory"/> every <see cref="Every"/> until <paramref name="ct"/> is
    /// cancelled, and cancels <paramref name="stop"/> the first time it holds more than
    /// <paramref name="cap"/> or more than <paramref name="maxEntries"/> entries, or its volume has less
    /// than <paramref name="floor"/> free; answers whether it did.
    /// </summary>
    public static async Task<bool> WatchAsync(
        string directory, long cap, CancellationTokenSource stop, CancellationToken ct, long floor = FreeSpaceFloor,
        int maxEntries = int.MaxValue)
    {
        try
        {
            while (true)
            {
                await Task.Delay(Every, ct);
                if (Exceeds(directory, cap, out _, maxEntries) || FreeSpace(directory) < floor)
                {
                    await stop.CancelAsync();
                    return true;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>The free space of the volume <paramref name="directory"/> is on; unbounded when it cannot be read.</summary>
    private static long FreeSpace(string directory)
    {
        try
        {
            return new DriveInfo(directory).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return long.MaxValue;
        }
    }
}
