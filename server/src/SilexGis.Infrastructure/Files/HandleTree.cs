// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Text;

namespace SilexGis.Infrastructure.Files;

/// <summary>
/// Removes a folder by directory handles, on Linux: every step names one entry of a folder that is
/// already open, and opens a folder only when that entry is one itself and not a link to one. So
/// whatever a program does to the tree meanwhile, nothing outside it is reached.
/// </summary>
/// <remarks>
/// A path is looked up anew each time it is used, and between the look that says "this is a folder"
/// and the use that lists or empties it, a program still running can put a link in its place, which
/// the use then follows. A handle is the folder that was opened, wherever its name points since.
/// </remarks>
internal static class HandleTree
{
    // Folders nested deeper than this are first moved up to the top one, so that neither the open
    // handles nor the calls nested here grow with what a program nested.
    private const int MaxDepth = 32;

    // Entries made while a folder is emptied are met by the next pass; a program that never stops
    // making them does not keep this here for ever.
    private const int MaxPasses = 5;
    private const int MaxMoved = 100_000;

    private const int AtRemoveDir = 0x200;
    private const int OpenPathOnly = 0x200000;
    private const int CloseOnExec = 0x80000;
    private const int IsDirectory = 21; // EISDIR
    private const int NoEntry = 2; // ENOENT
    private const int NotPermitted = 1; // EPERM, what POSIX says of a folder

    // Where the C library's 64-bit directory entry has its name.
    private const int EntryName = 19;

    private static readonly int FolderOnly = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x4000 : 0x10000;
    private static readonly int NoFollow = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x8000 : 0x20000;
    private static readonly byte[] Itself = [(byte)'.', 0];

    /// <summary>Whether this machine's calls are the ones written down here.</summary>
    public static bool Supported { get; } =
        OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64;

    /// <summary>Removes the entry <paramref name="path"/>, a full path without a separator at its end, and everything under it, as far as it can be.</summary>
    public static void Delete(string path)
    {
        if (Path.GetDirectoryName(path) is not { } parent)
        {
            return;
        }

        var above = open(Name(parent), OpenPathOnly | FolderOnly | CloseOnExec);
        if (above < 0)
        {
            return;
        }

        try
        {
            var name = Name(Path.GetFileName(path));
            if (unlinkat(above, name, 0) == 0 || OpenFolder(above, name) is not { } top)
            {
                return;
            }

            var moved = new Queue<byte[]>();
            Empty(top, 0, top, moved, last: () =>
            {
                while (moved.TryDequeue(out var deep))
                {
                    Remove(top, deep, 1, top, moved);
                }
            });
            _ = unlinkat(above, name, AtRemoveDir);
        }
        finally
        {
            _ = close(above);
        }
    }

    /// <summary>Removes one entry of an open folder; answers whether it is no longer in it.</summary>
    private static bool Remove(int folder, byte[] name, int depth, int top, Queue<byte[]> moved)
    {
        // A file or a link goes with this, and a folder never does.
        if (unlinkat(folder, name, 0) == 0)
        {
            return true;
        }

        switch (Marshal.GetLastPInvokeError())
        {
            case NoEntry:
                return true;
            case IsDirectory or NotPermitted:
                break;
            default:
                return false;
        }

        if (OpenFolder(folder, name) is not { } inner)
        {
            return false;
        }

        if (depth >= MaxDepth)
        {
            _ = close(inner);
            var up = Name(".deep-" + Guid.NewGuid().ToString("N"));
            if (moved.Count >= MaxMoved || renameat(folder, name, top, up) != 0)
            {
                return false;
            }

            moved.Enqueue(up);
            return true;
        }

        Empty(inner, depth, top, moved);
        return unlinkat(folder, name, AtRemoveDir) == 0;
    }

    /// <summary>Empties an open folder as far as it can be, and closes it.</summary>
    /// <param name="last">Done with the folder still open, once it was emptied.</param>
    private static void Empty(int folder, int depth, int top, Queue<byte[]> moved, Action? last = null)
    {
        var listing = fdopendir(folder);
        if (listing == IntPtr.Zero)
        {
            _ = close(folder);
            return;
        }

        try
        {
            for (var pass = 0; pass < MaxPasses; pass++)
            {
                var gone = 0;
                rewinddir(listing);
                for (var entry = readdir(listing); entry != IntPtr.Zero; entry = readdir(listing))
                {
                    var name = NameOf(entry);
                    if (name is not [(byte)'.', 0] and not [(byte)'.', (byte)'.', 0])
                    {
                        gone += Remove(folder, name, depth + 1, top, moved) ? 1 : 0;
                    }
                }

                if (gone == 0)
                {
                    break;
                }
            }

            last?.Invoke();
        }
        finally
        {
            // Closes the folder's handle too.
            _ = closedir(listing);
        }
    }

    /// <summary>
    /// Opens an entry that is a folder itself, and gives it its owner's rights back where they were
    /// taken away; null for anything else, a link to a folder among it.
    /// </summary>
    private static int? OpenFolder(int parent, byte[] name)
    {
        // First without any right on it, which a folder of mode 000 allows; its mode is then changed
        // through this handle, never through its name.
        var found = openat(parent, name, OpenPathOnly | FolderOnly | NoFollow | CloseOnExec);
        if (found < 0)
        {
            return null;
        }

        try
        {
            UntrustedFiles.OpenUp($"/proc/self/fd/{found.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            var folder = openat(found, Itself, FolderOnly | CloseOnExec);
            return folder < 0 ? null : folder;
        }
        finally
        {
            _ = close(found);
        }
    }

    // A name as the C library takes it. What a program wrote need not be UTF-8, so names read from a
    // folder are never made into text on the way back.
    private static byte[] Name(string text) => [.. Encoding.UTF8.GetBytes(text), 0];

    private static byte[] NameOf(IntPtr entry)
    {
        var length = 0;
        while (Marshal.ReadByte(entry, EntryName + length) != 0)
        {
            length++;
        }

        var name = new byte[length + 1];
        Marshal.Copy(entry + EntryName, name, 0, length);
        return name;
    }

#pragma warning disable SA1300, IDE1006 // the C library's own names
    [DllImport("libc", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int open(byte[] path, int flags);

    [DllImport("libc", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int openat(int folder, byte[] name, int flags);

    [DllImport("libc", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int unlinkat(int folder, byte[] name, int flags);

    [DllImport("libc", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int renameat(int from, byte[] name, int to, byte[] newName);

    [DllImport("libc")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int close(int handle);

    [DllImport("libc")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern IntPtr fdopendir(int folder);

    [DllImport("libc")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern IntPtr readdir(IntPtr listing);

    [DllImport("libc")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern void rewinddir(IntPtr listing);

    [DllImport("libc")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int closedir(IntPtr listing);
#pragma warning restore SA1300, IDE1006
}
