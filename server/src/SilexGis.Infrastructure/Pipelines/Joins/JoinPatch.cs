// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>
/// The patch between a commit's files and the same files with a join in them, made by git itself, so
/// that <c>git apply</c> takes it whatever the files' encoding and line ends.
/// </summary>
/// <remarks>
/// Only the changed files are written out, into a folder of the caller's own, and compared outside any
/// repository with no configuration of the machine or the account. The patch has no commit header: it
/// names nobody.
/// </remarks>
public static class JoinPatch
{
    public const long MaxBytes = 256L * 1024 * 1024;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>Writes the patch of <paramref name="files"/> to <paramref name="target"/>, working in the empty folder <paramref name="work"/>.</summary>
    /// <exception cref="PipelineGitException">git cannot be run, or did not finish.</exception>
    public static async Task WriteAsync(IReadOnlyList<JoinChangedFile> files, string work, string target, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(files);
        var root = Path.GetFullPath(work);
        foreach (var side in new[] { "a", "b" })
        {
            Directory.CreateDirectory(Path.Combine(root, side));
        }

        foreach (var file in files)
        {
            if (file.Before is not null)
            {
                await PutAsync(Path.Combine(root, "a"), file.Path, file.Before, ct);
            }

            await PutAsync(Path.Combine(root, "b"), file.Path, file.After, ct);
        }

        var empty = Path.Combine(root, "no-config");
        await File.WriteAllBytesAsync(empty, [], ct);
        var info = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            WorkingDirectory = root,
        };
        foreach (var argument in new[]
                 {
                     "-c", "core.autocrlf=false", "-c", "core.safecrlf=false", "diff", "--no-index", "--no-prefix", "--binary", "--no-renames",
                     "--no-ext-diff", "--no-textconv", "--no-color", "a", "b",
                 })
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment.Clear();
        info.Environment["PATH"] = Environment.GetEnvironmentVariable("PATH") ?? "";
        info.Environment["HOME"] = root;
        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_CONFIG_GLOBAL"] = empty;
        info.Environment["GIT_ATTR_NOSYSTEM"] = "1";

        // The folder may stand inside some repository of the machine; it is not looked for.
        info.Environment["GIT_CEILING_DIRECTORIES"] = Path.GetDirectoryName(root)!;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        Process process;
        try
        {
            process = Process.Start(info) ?? throw Unavailable();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw Unavailable();
        }

        using (process)
        {
            try
            {
                process.StandardInput.Close();
                var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
                await using (var written = new FileStream(target, FileMode.Create, FileAccess.Write))
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = await process.StandardOutput.BaseStream.ReadAsync(buffer, timeout.Token)) > 0)
                    {
                        if (written.Length + read > MaxBytes)
                        {
                            throw new JoinRefusal(Domain.Pipelines.Joins.JoinCodes.TooLarge);
                        }

                        await written.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
                    }
                }

                await errors;
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new PipelineGitException(GitRemote.TimeoutCode, "git did not finish comparing the changed files and was stopped.");
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }

            // One says the two differ, which they do.
            if (process.ExitCode is not (0 or 1))
            {
                throw new PipelineGitException(GitRemote.FailedCode, "git could not compare the changed files.");
            }
        }
    }

    private static async Task PutAsync(string side, string path, byte[] content, CancellationToken ct)
    {
        var full = Path.GetFullPath(Path.Combine(side, path.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(side + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new JoinRefusal(Domain.Pipelines.Joins.JoinCodes.Unexpected);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllBytesAsync(full, content, ct);
    }

    private static PipelineGitException Unavailable() => new(GitRemote.UnavailableCode, "This server cannot run git.");
}
