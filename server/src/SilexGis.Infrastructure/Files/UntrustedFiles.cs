// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SilexGis.Infrastructure.Files;

/// <summary>
/// Reading and removing what a program the server does not trust has written — a compile of
/// somebody's survey, a pipeline step — once it has stopped: a path that is a link, or lies behind
/// one, is never followed; a FIFO, a socket or a device is never opened for reading; and a folder the
/// program made unreadable is still removed.
/// </summary>
/// <remarks>
/// Every member takes as given that nothing of the program still runs. While something does, an
/// entry can be swapped between a check and the use that follows it, and no check made by path can
/// stand. A compile's callers reach these only once its settling has confirmed that nothing of it
/// runs, and refuse to — they neither read nor delete — when it could not
/// (<c>SurveyCompileUnsettledException</c>). Should that ever be wrong, the one member that destroys,
/// <see cref="DeleteTree"/>, still cannot be led out of the folder it is given: on Linux it works by
/// directory handles. Elsewhere it goes by paths and does not stand against a program that still runs.
/// </remarks>
public static class UntrustedFiles
{
    private const int BufferSize = 81920;

    // Linux refuses a path of 4,096 bytes or more, and a name is at most 255; a folder found deeper
    // than this is moved up before its contents are reached, so nesting cannot outgrow the limit.
    private const int DeepPath = 3000;

    /// <summary>Whether <paramref name="path"/> is a link or a reparse point; anything that cannot be looked at counts as one.</summary>
    public static bool IsLink(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.LinkTarget is not null
                || (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                || (Directory.Exists(path) && new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Whether <paramref name="full"/>, or any folder between <paramref name="root"/> and it, is a link.</summary>
    public static bool LinkOnTheWay(string root, string full)
    {
        var current = full;
        while (current.Length > root.Length)
        {
            if (IsLink(current))
            {
                return true;
            }

            current = Path.GetDirectoryName(current)!;
        }

        return false;
    }

    /// <summary>Whether anything is at <paramref name="path"/>, a dangling link included.</summary>
    public static bool EntryExists(string path) =>
        File.Exists(path) || Directory.Exists(path) || IsLink(path);

    /// <summary>
    /// Opens a file for reading only when it is an ordinary file; null for anything else — a FIFO, a
    /// socket, a device, a folder, a file it may not write — and never blocking on a pipe.
    /// </summary>
    /// <remarks>
    /// Nothing in the base library tells a FIFO from a file without opening it (both report as
    /// ordinary to <see cref="FileInfo"/>), and opening a FIFO to read blocks until something writes
    /// to it — for ever, once the program is gone. Opening it for reading and writing does not block
    /// on Linux, and its handle cannot seek where a file's can, which is the test. A file that cannot
    /// be opened so is refused rather than made writable: a hard link to it is the same file, and
    /// changing its mode would change the other name's. On Windows there are no FIFOs among files, and
    /// a file is opened for reading alone.
    /// </remarks>
    public static FileStream? OpenRegularFile(string path)
    {
        if (Directory.Exists(path))
        {
            return null;
        }

        var access = OperatingSystem.IsWindows() ? FileAccess.Read : FileAccess.ReadWrite;
        SafeFileHandle handle;
        try
        {
            handle = File.OpenHandle(path, FileMode.Open, access, FileShare.Read);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var stream = new FileStream(handle, access, BufferSize, isAsync: false);
        if (!stream.CanSeek)
        {
            stream.Dispose();
            return null;
        }

        return stream;
    }

    /// <summary>
    /// At most <paramref name="maxBytes"/> of a text file under <paramref name="root"/>, read as UTF-8;
    /// null when nothing is there, or when it is outside the root, a link or behind one, or not an
    /// ordinary file.
    /// </summary>
    public static async Task<string?> ReadHeadAsync(string root, string path, int maxBytes, CancellationToken ct)
    {
        var rootFull = Path.GetFullPath(root);
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || !EntryExists(full)
            || LinkOnTheWay(rootFull, full))
        {
            return null;
        }

        await using var stream = OpenRegularFile(full);
        if (stream is null)
        {
            return null;
        }

        var buffer = new byte[(int)Math.Min(stream.Length, maxBytes)];
        var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        return Encoding.UTF8.GetString(buffer, 0, read);
    }

    /// <summary>
    /// Removes <paramref name="path"/> and everything under it; answers whether it is gone. A link is
    /// removed itself, never followed.
    /// </summary>
    /// <remarks>
    /// <see cref="Directory.Delete(string, bool)"/> stops at the first folder it may not read or
    /// write and leaves the rest. A program writing into a folder of its own can make any folder
    /// under it so, or nest folders past the longest path the system accepts. Each folder is given
    /// its owner's read, write and search permission before it is read, and one found deep is first
    /// moved up to the top folder under a name of its own. What still cannot be removed — a folder
    /// another account owns — is left, and the answer says so. On Linux no entry is reached by its
    /// path (<see cref="HandleTree"/>), so that nothing outside is touched even while a program
    /// swaps folders for links under it.
    /// </remarks>
    public static bool DeleteTree(string path)
    {
        var top = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!EntryExists(top))
        {
            return true;
        }

        if (HandleTree.Supported)
        {
            HandleTree.Delete(top);
            return !EntryExists(top);
        }

        var pending = new Stack<(string Path, bool Emptied)>();
        pending.Push((top, false));
        while (pending.TryPop(out var item))
        {
            try
            {
                if (item.Emptied)
                {
                    Directory.Delete(item.Path);
                    continue;
                }

                if (IsLink(item.Path) || !Directory.Exists(item.Path))
                {
                    DeleteEntry(item.Path);
                    continue;
                }

                OpenUp(item.Path);
                pending.Push((item.Path, true));
                foreach (var entry in Directory.EnumerateFileSystemEntries(item.Path))
                {
                    var next = entry;
                    if (entry.Length > DeepPath && !IsLink(entry) && Directory.Exists(entry))
                    {
                        next = Path.Combine(top, ".deep-" + Guid.NewGuid().ToString("N"));
                        Directory.Move(entry, next);
                    }

                    pending.Push((next, false));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Left; the answer below says whether the whole went.
            }
        }

        return !EntryExists(top);
    }

    /// <summary>
    /// Gives <paramref name="root"/> and every folder from it down to <paramref name="path"/> their
    /// owner's read, write and search permission back, where a program of this account took them
    /// away — Landlock does not fence a change of mode, and a compile owns, by its account, the
    /// folders its run lies in. A link on the way is left as it is and not followed, and so is a path
    /// outside <paramref name="root"/>; a folder of another account stays as it is.
    /// </summary>
    public static void RestoreOwnerRights(string root, string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var top = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full != top && !full.StartsWith(top + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            return;
        }

        var current = top;
        OpenUpFolder(current);
        foreach (var part in full[top.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (!OpenUpFolder(current))
            {
                return;
            }
        }
    }

    /// <summary>
    /// Gives an ordinary file its owner's read and write permission back, where a program of this
    /// account took them away; a link, a folder or a missing file is left as it is.
    /// </summary>
    public static void RestoreOwnerFileRights(string file)
    {
        if (OperatingSystem.IsWindows() || IsLink(file) || !File.Exists(file))
        {
            return;
        }

        try
        {
            var mode = File.GetUnixFileMode(file);
            const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            if ((mode & owner) != owner)
            {
                File.SetUnixFileMode(file, mode | owner);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Another account's file: left as it is.
        }
    }

    // Opens up a folder that is one and not a link; false for anything else.
    private static bool OpenUpFolder(string path)
    {
        if (IsLink(path) || !Directory.Exists(path))
        {
            return false;
        }

        OpenUp(path);
        return true;
    }

    private static void DeleteEntry(string path)
    {
        if (OperatingSystem.IsWindows() && !IsLink(path))
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }

        File.Delete(path);
    }

    /// <summary>Gives a folder its owner's rights back where they are missing; the caller knows that it is one, and no link.</summary>
    internal static void OpenUp(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var mode = File.GetUnixFileMode(directory);
            const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            if ((mode & owner) != owner)
            {
                File.SetUnixFileMode(directory, mode | owner);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Another account's folder: reading it below fails, and it is left.
        }
    }
}
