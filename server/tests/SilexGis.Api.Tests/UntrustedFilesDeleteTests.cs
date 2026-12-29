// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Infrastructure.Files;

namespace SilexGis.Api.Tests;

/// <summary>Removing what a program the server does not trust has written: all of it, and nothing else.</summary>
public sealed class UntrustedFilesDeleteTests : IDisposable
{
    private readonly string root = Directory.CreateDirectory(Path.Combine(TestScratch.Root, $"silexgis-test-delete-{Guid.NewGuid():N}")).FullName;

    public void Dispose() => UntrustedFiles.DeleteTree(root);

    private string Folder(params string[] parts) => Directory.CreateDirectory(Path.Combine([root, .. parts])).FullName;

    private string Outside()
    {
        var outside = Folder("outside", "kept");
        for (var i = 0; i < 20; i++)
        {
            File.WriteAllText(Path.Combine(outside, $"blob{i}"), "x");
        }

        return Path.GetDirectoryName(outside)!;
    }

    private static int Left(string outside) =>
        Directory.Exists(Path.Combine(outside, "kept")) ? Directory.GetFiles(Path.Combine(outside, "kept")).Length : -1;

    [Fact]
    public void A_tree_goes_whole_and_what_is_not_there_is_gone()
    {
        var top = Folder("run");
        Directory.CreateDirectory(Path.Combine(top, "a", "b", "c"));
        File.WriteAllText(Path.Combine(top, "a", "b", "file"), "x");
        File.WriteAllText(Path.Combine(root, "single"), "x");

        UntrustedFiles.DeleteTree(top + Path.DirectorySeparatorChar).ShouldBeTrue();
        UntrustedFiles.DeleteTree(Path.Combine(root, "single")).ShouldBeTrue();
        UntrustedFiles.DeleteTree(Path.Combine(root, "never", "there")).ShouldBeTrue();

        Directory.GetFileSystemEntries(root).ShouldBeEmpty();
    }

    [Fact]
    public void A_link_goes_itself_and_what_it_names_stays()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs a privilege there.");
        var outside = Outside();
        var top = Folder("run", "inner");
        Directory.CreateSymbolicLink(Path.Combine(top, "folder"), outside);
        File.CreateSymbolicLink(Path.Combine(top, "file"), Path.Combine(outside, "kept", "blob0"));
        File.CreateSymbolicLink(Path.Combine(top, "nowhere"), "gone");
        Directory.CreateSymbolicLink(Path.Combine(root, "top"), outside);

        UntrustedFiles.DeleteTree(Path.Combine(root, "run")).ShouldBeTrue();
        UntrustedFiles.DeleteTree(Path.Combine(root, "top")).ShouldBeTrue();

        Left(outside).ShouldBe(20);
        Directory.GetFileSystemEntries(root).ShouldBe([outside]);
    }

    [Fact]
    public void Folders_without_any_right_with_names_that_are_no_text_and_nested_past_the_longest_path_go_too()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("None of these can be made there.");
            return;
        }

        var top = Folder("run");
        var closed = Directory.CreateDirectory(Path.Combine(top, "closed", "inner")).FullName;
        File.WriteAllText(Path.Combine(closed, "file"), "x");
        File.SetUnixFileMode(closed, UnixFileMode.None);
        File.SetUnixFileMode(Path.GetDirectoryName(closed)!, UnixFileMode.UserRead);
        // 2,000 folders of 40 letters are 80,000 bytes of path, twenty times what the system accepts.
        Sh(top, "printf x > \"$(printf 'no\\377text')\"; mkdir \"$(printf 'nor\\376this')\"; "
            + "n=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa; i=0; while [ $i -lt 2000 ]; do mkdir $n && cd -P $n || exit 1; i=$((i+1)); done; echo deep > file");

        UntrustedFiles.DeleteTree(top).ShouldBeTrue();

        Directory.Exists(top).ShouldBeFalse();
    }

    [Fact]
    public void Folders_swapped_for_links_meanwhile_lead_nowhere()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Two entries change places in one step only there.");
        var outside = Outside();
        for (var round = 0; round < 12; round++)
        {
            var top = Folder($"run{round}");
            for (var i = 0; i < 100; i++)
            {
                var folder = Directory.CreateDirectory(Path.Combine(top, $"d{i}")).FullName;
                for (var f = 0; f < 4; f++)
                {
                    File.WriteAllText(Path.Combine(folder, $"f{f}"), string.Empty);
                }

                Directory.CreateSymbolicLink(Path.Combine(top, $"l{i}"), outside);
            }

            var pairs = Enumerable.Range(0, 100)
                .Select(i => (Encoding.UTF8.GetBytes(Path.Combine(top, $"d{i}") + "\0"), Encoding.UTF8.GetBytes(Path.Combine(top, $"l{i}") + "\0")))
                .ToList();
            using var ended = new CancellationTokenSource();
            using var swapping = new ManualResetEventSlim();
            var swapper = new Thread(() =>
            {
                while (!ended.IsCancellationRequested)
                {
                    foreach (var (one, other) in pairs)
                    {
                        _ = renameat2(-100, one, -100, other, 2 /* RENAME_EXCHANGE */);
                    }

                    swapping.Set();
                }
            });
            swapper.Start();
            swapping.Wait(TestContext.Current.CancellationToken);

            UntrustedFiles.DeleteTree(top);

            ended.Cancel();
            swapper.Join();
            Left(outside).ShouldBe(20, $"round {round}");
            UntrustedFiles.DeleteTree(top).ShouldBeTrue();
        }
    }

    private static void Sh(string folder, string script)
    {
        using var process = Process.Start(new ProcessStartInfo("/bin/sh") { WorkingDirectory = folder, ArgumentList = { "-c", script } })!;
        process.WaitForExit();
        process.ExitCode.ShouldBe(0);
    }

    [DllImport("libc", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
#pragma warning disable SA1300, IDE1006 // the C library's own name
    private static extern int renameat2(int from, byte[] name, int to, byte[] newName, uint flags);
#pragma warning restore SA1300, IDE1006
}
