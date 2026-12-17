// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Formats.Tar;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines;

/// <summary>What unpacking a repository's snapshot left on disk.</summary>
/// <param name="Files">The files written, relative to the destination with forward slashes.</param>
/// <param name="LinksSkipped">How many links the snapshot held, none of which was written.</param>
public sealed record RepositorySnapshotReading(IReadOnlyList<string> Files, int LinksSkipped);

/// <summary>
/// Unpacks the tar stream <c>git archive</c> wrote for one commit into a directory the compiler
/// is run in.
/// </summary>
/// <remarks>
/// Ordinary files and directories are written; links are not, because a link in a repository can
/// point anywhere on the machine that unpacks it, and a compiler reading through one would read
/// what the link names. They are counted, so a build can say its project held some. The header
/// git writes first, holding the commit's id, is read past. Anything else — a device, a pipe —
/// refuses the whole snapshot, as do a path outside the destination, the same path twice, and
/// either bound.
/// </remarks>
public static class RepositorySnapshot
{
    public static async Task<RepositorySnapshotReading> ExtractAsync(
        Stream source, string destination, long maxBytes, int maxEntries, CancellationToken ct)
    {
        var root = Path.GetFullPath(destination);
        Directory.CreateDirectory(root);

        var files = new List<string>();
        var links = 0;
        long total = 0;
        var count = 0;

        try
        {
            await using var reader = new TarReader(source, leaveOpen: true);
            while (await reader.GetNextEntryAsync(copyData: false, ct) is { } entry)
            {
                if (++count > maxEntries)
                {
                    throw new SurveyPipelineException(
                        SurveyPipelineFailures.ArchiveTooLarge, $"The repository holds more than {maxEntries} files.");
                }

                switch (entry.EntryType)
                {
                    case TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes:
                        continue;
                    case TarEntryType.SymbolicLink or TarEntryType.HardLink:
                        links++;
                        continue;
                    case TarEntryType.Directory:
                        Directory.CreateDirectory(Inside(root, entry.Name));
                        continue;
                    case TarEntryType.RegularFile or TarEntryType.V7RegularFile:
                        break;
                    default:
                        throw new SurveyPipelineException(
                            SurveyPipelineFailures.ArchiveInvalid, $"'{entry.Name}' in the repository is not an ordinary file.");
                }

                total += entry.Length;
                if (total > maxBytes)
                {
                    throw new SurveyPipelineException(
                        SurveyPipelineFailures.ArchiveTooLarge,
                        $"The repository is larger than this server builds ({maxBytes / (1024 * 1024)} MB).");
                }

                var path = Inside(root, entry.Name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                try
                {
                    await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                    if (entry.DataStream is { } data)
                    {
                        await data.CopyToAsync(target, ct);
                    }
                }
                catch (IOException) when (File.Exists(path) || Directory.Exists(path))
                {
                    throw new SurveyPipelineException(SurveyPipelineFailures.ArchiveInvalid, $"'{entry.Name}' is in the repository twice.");
                }

                files.Add(SurveyProjectTar.SafeName(entry.Name)!);
            }
        }
        catch (InvalidDataException)
        {
            throw new SurveyPipelineException(SurveyPipelineFailures.ArchiveInvalid, "The repository's snapshot could not be read.");
        }

        return new RepositorySnapshotReading(files, links);
    }

    private static string Inside(string root, string entryName)
    {
        var name = SurveyProjectTar.SafeName(entryName)
            ?? throw new SurveyPipelineException(SurveyPipelineFailures.ArchiveInvalid, $"'{entryName}' is not a path inside the repository.");
        var path = Path.GetFullPath(Path.Combine([root, .. name.Split('/')]));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new SurveyPipelineException(SurveyPipelineFailures.ArchiveInvalid, $"'{entryName}' is not a path inside the repository.");
        }

        return path;
    }
}
