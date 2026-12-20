// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// A git repository a test makes on disk, of invented files, committed by an invented author, and
/// read through a <c>file://</c> address.
/// </summary>
internal sealed class TestGitRepository
{
    private TestGitRepository(string path) => Path = path;

    public string Path { get; }

    public string Url => new Uri(Path + System.IO.Path.DirectorySeparatorChar).AbsoluteUri.TrimEnd('/');

    public static TestGitRepository Create(string root, string branch = "main")
    {
        var path = System.IO.Path.Combine(root, "repo-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(path);
        var repository = new TestGitRepository(path);
        repository.Git("init", "--quiet", "--initial-branch", branch);
        return repository;
    }

    /// <summary>Writes the files and commits them; answers the commit.</summary>
    public string Commit(params (string Path, string Text)[] files)
    {
        foreach (var (relative, text) in files)
        {
            var full = System.IO.Path.Combine([Path, .. relative.Split('/')]);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }

        Git("add", "--all");
        Git("commit", "--quiet", "--allow-empty", "-m", "invented change");
        return Git("rev-parse", "HEAD").Trim();
    }

    public string Git(params string[] arguments) => GitWith(null, arguments);

    /// <summary>Runs git with extra environment variables — a committer's name or date, say.</summary>
    public string GitWith(IReadOnlyDictionary<string, string>? environment, params string[] arguments)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = Path,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("user.name=Test Author");
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("user.email=author@t.local");
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("commit.gpgsign=false");
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            info.Environment[name] = value;
        }

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {error}");
        }

        return output;
    }
}
