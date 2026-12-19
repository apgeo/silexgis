// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// The compile launcher built from its C source for this test run, so that a test can start a
/// compile through the program an installation runs rather than through a stand-in. Null where no
/// C compiler is found or the source does not build (a test then skips), and on anything but Linux.
/// </summary>
internal static class NativeLauncher
{
    private static readonly Lazy<string?> Built = new(Build);

    /// <summary>The launcher's path, built once per test process; null when it cannot be built here.</summary>
    public static string? Path => Built.Value;

    private static string? Build()
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        var compiler = new[] { "/usr/bin/cc", "/usr/bin/gcc" }.FirstOrDefault(File.Exists);
        var source = Source();
        if (compiler is null || source is null)
        {
            return null;
        }

        var output = System.IO.Path.Combine(
            Directory.CreateDirectory(System.IO.Path.Combine(TestScratch.Root, "launcher-" + Guid.NewGuid().ToString("N")[..8])).FullName,
            "silexgis-compile-launch");
        var start = new ProcessStartInfo(compiler)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var argument in new[] { "-std=c17", "-O2", "-Wall", "-Wextra", "-Werror", "-o", output, source })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start);
        if (process is null)
        {
            return null;
        }

        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        return process.WaitForExit(120_000) && process.ExitCode == 0 && File.Exists(output) ? output : null;
    }

    private static string? Source()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = System.IO.Path.Combine(directory.FullName, "server", "native", "compile-launch", "compile-launch.c");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
