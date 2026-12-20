// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Formats.Tar;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines;

/// <summary>What unpacking a repository's snapshot left on disk.</summary>
/// <param name="Files">The files written, relative to the destination with forward slashes.</param>
/// <param name="LinksSkipped">How many links the snapshot held, none of which was written.</param>
/// <param name="ScratchSkipped">
/// How many entries — files, folders and links — were left out because they were under the
/// top-level folder the unpacking was told to leave out.
/// </param>
public sealed record RepositorySnapshotReading(IReadOnlyList<string> Files, int LinksSkipped, int ScratchSkipped = 0);

/// <summary>What became of the one root file a reading of a snapshot's headers looked for.</summary>
public enum SnapshotRootFile
{
    /// <summary>The snapshot has no entry of that name.</summary>
    Absent,

    /// <summary>An ordinary file within the bound, now written out.</summary>
    Written,

    /// <summary>A link or a folder of that name.</summary>
    NotRegular,

    /// <summary>An ordinary file larger than the bound; not written.</summary>
    TooLarge,
}

/// <summary>What the headers of a snapshot say, read without unpacking it.</summary>
/// <param name="Files">How many ordinary files it holds.</param>
/// <param name="Links">How many links it holds.</param>
/// <param name="Bytes">How many bytes its ordinary files hold together.</param>
/// <param name="CommitTime">
/// The time every entry carries — the fetch has <c>git archive</c> stamp each with the commit's
/// time — or null when the entries disagree or there are none.
/// </param>
/// <param name="RootFile">What became of the root file looked for.</param>
public sealed record RepositorySnapshotFacts(int Files, int Links, long Bytes, DateTimeOffset? CommitTime, SnapshotRootFile RootFile);

/// <summary>
/// Unpacks the tar stream <c>git archive</c> wrote for one commit's tree into a directory the
/// compiler is run in, or reads what its headers say.
/// </summary>
/// <remarks>
/// Ordinary files and directories are written; links are not, because a link in a repository can
/// point anywhere on the machine that unpacks it, and a compiler reading through one would read
/// what the link names. They are counted, so a build can say its project held some. Extended
/// headers are read past: an archive of a tree has none naming a commit, and an older snapshot,
/// made of the commit itself, begins with one. Anything else — a device, a pipe —
/// refuses the whole snapshot, as do a path outside the destination, the same path twice, and
/// either bound.
/// </remarks>
public static class RepositorySnapshot
{
    /// <param name="skipTopLevel">
    /// A top-level folder of the snapshot that is not written, with everything under it, compared
    /// ignoring case; null to write everything. The compile passes the folder its sandbox uses as
    /// the compiler's home and temporary folder: a repository that brought its own would hand the
    /// compiler its settings — Therion reads an initialisation file from its home, and that file
    /// names the programs it starts. Ignoring case because on a filesystem that ignores it, a
    /// folder spelled otherwise is the same folder.
    /// </param>
    public static async Task<RepositorySnapshotReading> ExtractAsync(
        Stream source, string destination, long maxBytes, int maxEntries, CancellationToken ct, string? skipTopLevel = null)
    {
        var root = Path.GetFullPath(destination);
        Directory.CreateDirectory(root);

        var files = new List<string>();
        var links = 0;
        var skipped = 0;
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

                if (entry.EntryType is not (TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes)
                    && skipTopLevel is not null && IsUnder(entry.Name, skipTopLevel))
                {
                    skipped++;
                    continue;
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

        return new RepositorySnapshotReading(files, links, skipped);
    }

    /// <summary>Whether a tar entry is the top-level folder <paramref name="topLevel"/> or under it, ignoring case.</summary>
    private static bool IsUnder(string entryName, string topLevel)
    {
        var name = SurveyProjectTar.SafeName(entryName);
        if (name is null)
        {
            return false;
        }

        var slash = name.IndexOf('/', StringComparison.Ordinal);
        return string.Equals(slash < 0 ? name : name[..slash], topLevel, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reads a snapshot's headers once, writing nothing but the one file at its root named
    /// <paramref name="rootFileName"/>, which is copied to <paramref name="rootFileDestination"/>
    /// when it is an ordinary file of at most <paramref name="rootFileMaxBytes"/>.
    /// </summary>
    /// <remarks>
    /// Entries whose names would not be unpacked are not counted; whether the snapshot can be
    /// unpacked at all is the unpacking's to say.
    /// </remarks>
    public static async Task<RepositorySnapshotFacts> InspectAsync(
        Stream source, string rootFileName, string rootFileDestination, long rootFileMaxBytes, CancellationToken ct)
    {
        var files = 0;
        var links = 0;
        long bytes = 0;
        DateTimeOffset? time = null;
        var timesAgree = true;
        var rootFile = SnapshotRootFile.Absent;
        try
        {
            await using var reader = new TarReader(source, leaveOpen: true);
            while (await reader.GetNextEntryAsync(copyData: false, ct) is { } entry)
            {
                if (entry.EntryType is TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes)
                {
                    continue;
                }

                if (time is null)
                {
                    time = entry.ModificationTime;
                }
                else if (time != entry.ModificationTime)
                {
                    timesAgree = false;
                }

                var name = SurveyProjectTar.SafeName(entry.Name);
                var isRootFile = string.Equals(name, rootFileName, StringComparison.Ordinal);
                if (name is not null && name.StartsWith(rootFileName + "/", StringComparison.Ordinal))
                {
                    // Something inside a folder of that name: the name is a folder.
                    rootFile = SnapshotRootFile.NotRegular;
                }

                switch (entry.EntryType)
                {
                    case TarEntryType.SymbolicLink or TarEntryType.HardLink:
                        links++;
                        if (isRootFile)
                        {
                            rootFile = SnapshotRootFile.NotRegular;
                        }

                        break;
                    case TarEntryType.Directory:
                        if (isRootFile)
                        {
                            rootFile = SnapshotRootFile.NotRegular;
                        }

                        break;
                    case TarEntryType.RegularFile or TarEntryType.V7RegularFile:
                        files++;
                        bytes += entry.Length;
                        if (isRootFile && rootFile == SnapshotRootFile.Absent)
                        {
                            if (entry.Length > rootFileMaxBytes)
                            {
                                rootFile = SnapshotRootFile.TooLarge;
                            }
                            else
                            {
                                await using var target = new FileStream(rootFileDestination, FileMode.CreateNew, FileAccess.Write);
                                if (entry.DataStream is { } data)
                                {
                                    await data.CopyToAsync(target, ct);
                                }

                                rootFile = SnapshotRootFile.Written;
                            }
                        }

                        break;
                }
            }
        }
        catch (InvalidDataException)
        {
            throw new SurveyPipelineException(SurveyPipelineFailures.ArchiveInvalid, "The repository's snapshot could not be read.");
        }

        if (rootFile is SnapshotRootFile.NotRegular or SnapshotRootFile.TooLarge && File.Exists(rootFileDestination))
        {
            File.Delete(rootFileDestination);
        }

        return new RepositorySnapshotFacts(files, links, bytes, timesAgree ? time : null, rootFile);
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
