// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text.RegularExpressions;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.TherionService.Worker;

/// <summary>
/// The directory one worker process works in, and the clearing of what others left:
/// <c>&lt;work&gt;/p-&lt;32 hex&gt;/</c>, holding a file the process keeps locked for as long as it runs
/// and a folder for each task.
/// </summary>
/// <remarks>
/// <para>
/// Several processes may share a work directory. Whether a directory's process still runs is told by
/// its lock and by nothing else — the system gives a lock back when its holder ends, however it ends —
/// so a process that starts never touches a task its running sibling holds, at any age.
/// </para>
/// <para>
/// A task whose step could not be confirmed ended keeps its folder, marked: something may still work
/// in it. It is cleared once it is older than anything a step started can live, by this process or by
/// whichever starts later.
/// </para>
/// </remarks>
public sealed partial class WorkerTaskFolder : IDisposable
{
    /// <summary>In a process's directory: held open, and locked, while the process runs.</summary>
    public const string LockFile = "lock";

    /// <summary>
    /// Beside a task's folder, after its name: the step could not be confirmed ended, as of this
    /// file's time. Not inside it: what may still run there could put something else in its place.
    /// </summary>
    public const string UnsettledSuffix = ".unsettled";

    // Between making a directory and locking the file in it, it looks like one nobody holds.
    private static readonly TimeSpan Unlocked = TimeSpan.FromMinutes(1);

    private const int MaxRequestBytes = 16 * 1024 * 1024;

    private readonly string work;
    private readonly TimeSpan staleAfter;
    private readonly TimeProvider clock;
    private readonly ILogger<WorkerTaskFolder> logger;
    private readonly FileStream held;

    private WorkerTaskFolder(
        string work, string root, FileStream held, TimeSpan staleAfter, TimeProvider clock, ILogger<WorkerTaskFolder> logger)
    {
        this.work = work;
        Root = root;
        this.held = held;
        this.staleAfter = staleAfter;
        this.clock = clock;
        this.logger = logger;
    }

    /// <summary>This process's own directory.</summary>
    public string Root { get; }

    /// <summary>Makes a directory for this process under <paramref name="workDir"/> and locks it.</summary>
    /// <param name="workDir">The work directory; made when it is missing.</param>
    /// <param name="staleAfter">How old an unsettled task's folder must be before nothing can be working in it.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">Where what could not be removed is said.</param>
    /// <exception cref="IOException">The work directory cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The work directory cannot be written.</exception>
    public static WorkerTaskFolder Open(string workDir, TimeSpan staleAfter, TimeProvider clock, ILogger<WorkerTaskFolder> logger)
    {
        var work = Path.GetFullPath(workDir);
        Directory.CreateDirectory(work);
        for (var tries = 1; ; tries++)
        {
            var root = Path.Combine(work, "p-" + Guid.NewGuid().ToString("N"));
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(root);
            }
            else
            {
                // What it will hold is somebody's survey, and nobody else of the machine's to read.
                Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            try
            {
                return new WorkerTaskFolder(work, root, Lock(root), staleAfter, clock, logger);
            }
            catch (IOException) when (tries < 5)
            {
                // A sibling's sweep looked at the new directory's lock in the moment it was free, and
                // took the directory for one nobody holds: another name.
            }
        }
    }

    /// <summary>The folders of a task, made empty: <c>ctl/</c>, <c>in/</c> and <c>out/</c>.</summary>
    public StepFolderPaths Make(Guid taskId) => StepFolders.Create(Root, taskId);

    /// <summary>Removes a task that ended settled, and everything in it.</summary>
    public void Remove(StepFolderPaths folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        if (!UntrustedFiles.DeleteTree(folders.Root))
        {
            logger.LogWarning("The folder {Folder} of a task that ended could not be removed whole; it is tried again later", folders.Root);
        }
    }

    /// <summary>Leaves a task's folder as it is, marked with the time: what its step started may still work there.</summary>
    public void KeepUnsettled(StepFolderPaths folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        logger.LogWarning(
            "Not everything a step started could be confirmed ended: its folder {Folder} is kept, and removed once nothing of it can still run", folders.Root);
        try
        {
            using var marker = new StreamWriter(new FileStream(
                Path.TrimEndingDirectorySeparator(folders.Root) + UnsettledSuffix, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
            marker.Write(clock.GetUtcNow().ToString("O"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("The folder {Folder} could not be marked: {Reason}", folders.Root, e.Message);
        }
    }

    /// <summary>
    /// Clears what processes that ended left, and what is left in this process's own directory; an
    /// unsettled task only once it is old enough. Called while this process holds no task. Answers
    /// the attempts whose folders were removed with their process gone: what they left elsewhere is
    /// nobody's either.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> SweepAsync(CancellationToken ct)
    {
        var ended = new List<Guid>();
        foreach (var directory in new DirectoryInfo(work).EnumerateDirectories())
        {
            ct.ThrowIfCancellationRequested();
            if (!ProcessDirectory().IsMatch(directory.Name) || UntrustedFiles.IsLink(directory.FullName))
            {
                continue;
            }

            try
            {
                if (directory.FullName == Root)
                {
                    await ClearAsync(directory.FullName, [], ct);
                    continue;
                }

                if (!File.Exists(Path.Combine(directory.FullName, LockFile))
                    && clock.GetUtcNow().UtcDateTime - directory.LastWriteTimeUtc < Unlocked)
                {
                    continue;
                }

                using (var free = TryLock(directory.FullName))
                {
                    if (free is null || !await ClearAsync(directory.FullName, ended, ct))
                    {
                        continue;
                    }
                }

                UntrustedFiles.DeleteTree(directory.FullName);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("The directory {Directory} of a worker that ended could not be cleared: {Reason}", directory.FullName, e.Message);
            }
        }

        return ended;
    }

    /// <summary>Gives the directory up, and removes it unless an unsettled task keeps it.</summary>
    public void Dispose()
    {
        held.Dispose();
        try
        {
            if (Directory.EnumerateDirectories(Root).Any())
            {
                return;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }

        UntrustedFiles.DeleteTree(Root);
    }

    /// <summary>Removes the tasks of one process's directory; answers whether none is left.</summary>
    private async Task<bool> ClearAsync(string root, List<Guid> ended, CancellationToken ct)
    {
        var empty = true;
        foreach (var task in Directory.EnumerateDirectories(root))
        {
            var marker = task + UnsettledSuffix;
            var unsettled = UntrustedFiles.EntryExists(marker);
            if (unsettled && clock.GetUtcNow() - await MarkedAsync(root, marker, ct) < staleAfter)
            {
                empty = false;
                continue;
            }

            var attempt = unsettled ? null : await AttemptOfAsync(task, ct);
            if (!UntrustedFiles.DeleteTree(task))
            {
                empty = false;
                logger.LogWarning("The folder {Folder} of a task that ended could not be removed whole; it is tried again later", task);
            }
            else if (unsettled)
            {
                File.Delete(marker);
            }

            if (attempt is { } id)
            {
                ended.Add(id);
            }
        }

        return empty;
    }

    /// <summary>
    /// When a task was marked, by what this program wrote into the marker: what still runs of it may
    /// set the marker's own date, as that of any file of this account, and not what is in it. The
    /// date is used only for a marker with nothing readable in it.
    /// </summary>
    private static async Task<DateTimeOffset> MarkedAsync(string root, string marker, CancellationToken ct) =>
        DateTimeOffset.TryParseExact(
            await UntrustedFiles.ReadHeadAsync(root, marker, 64, ct), "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? at
            : new DateTimeOffset(File.GetLastWriteTimeUtc(marker), TimeSpan.Zero);

    /// <summary>The attempt a task's folder was made for, from the request this program wrote into it.</summary>
    private static async Task<Guid?> AttemptOfAsync(string task, CancellationToken ct)
    {
        var request = Path.Combine(task, StepContract.ControlFolder, StepContract.RequestFile);
        return await UntrustedFiles.ReadHeadAsync(task, request, MaxRequestBytes, ct) is { } json
            ? StepContract.ParseRequest(json)?.AttemptId
            : null;
    }

    /// <summary>The lock of a process's directory, or null while its process holds it.</summary>
    private static FileStream? TryLock(string root)
    {
        try
        {
            return Lock(root);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static FileStream Lock(string root) =>
        new(Path.Combine(root, LockFile), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    [GeneratedRegex("^p-[0-9a-f]{32}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ProcessDirectory();
}
