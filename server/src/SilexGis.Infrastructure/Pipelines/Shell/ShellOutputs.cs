// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;

namespace SilexGis.Infrastructure.Pipelines.Shell;

/// <summary>
/// What a repository's commands left in their output folder, looked at once nothing of them runs:
/// ordinary files under plain relative names, or a refusal of the whole.
/// </summary>
/// <remarks>
/// Refused whole rather than thinned out: a folder with one link in it was written by commands that
/// did something they were not asked for, and a file left out in silence would be missed by whoever
/// opens the result.
/// </remarks>
public static class ShellOutputs
{
    /// <summary>The most files one step's commands may leave.</summary>
    public const int MaxFiles = 1000;

    /// <summary>The most entries looked at, folders included.</summary>
    private const int MaxEntries = 4 * MaxFiles;

    /// <summary>The names of the files under <paramref name="root"/>, in order, or why they are refused.</summary>
    public static (IReadOnlyList<string> Files, string? Refusal) List(string root, long maxBytes)
    {
        var files = new List<string>();
        var looked = 0;
        long bytes = 0;
        var pending = new Stack<string>();
        if (UntrustedFiles.IsLink(root) || !Directory.Exists(root))
        {
            return ([], "The output folder is no longer a folder.");
        }

        pending.Push(root);
        try
        {
            while (pending.TryPop(out var folder))
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
                {
                    if (++looked > MaxEntries)
                    {
                        return ([], $"The commands left more than {MaxFiles} files.");
                    }

                    if (UntrustedFiles.IsLink(entry))
                    {
                        return ([], "The commands left a link.");
                    }

                    if (Directory.Exists(entry))
                    {
                        pending.Push(entry);
                        continue;
                    }

                    var name = Path.GetRelativePath(root, entry).Replace(Path.DirectorySeparatorChar, '/');
                    if (PipelineDefinition.RelativePath(name) != name)
                    {
                        return ([], "The commands left a file whose name is not accepted.");
                    }

                    using var file = UntrustedFiles.OpenRegularFile(entry);
                    if (file is null)
                    {
                        return ([], "The commands left something that is not an ordinary file, or that cannot be read.");
                    }

                    if ((bytes += file.Length) > maxBytes)
                    {
                        return ([], $"The commands left more than {maxBytes / (1024 * 1024)} MB.");
                    }

                    files.Add(name);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ([], "The commands left a folder that cannot be read.");
        }

        return files.Count switch
        {
            0 => ([], "The commands left no file in $SILEXGIS_OUT."),
            > MaxFiles => ([], $"The commands left more than {MaxFiles} files."),
            _ when files.Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count =>
                ([], "The commands left two files whose names differ only in case."),
            _ => ([.. files.Order(StringComparer.Ordinal)], null),
        };
    }
}
