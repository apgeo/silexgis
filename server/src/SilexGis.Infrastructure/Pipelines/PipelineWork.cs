// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines;

/// <summary>
/// The directory where git works and each attempt of a pipeline step has its folders. Each user of
/// it cleans up after itself; what a stopped server left there is swept here.
/// </summary>
public static class PipelineWork
{
    /// <summary>
    /// How old something in the work directory must be before it can belong to nothing still
    /// running: the longest a step may run, the compile's as this installation configures it
    /// included, and an hour more.
    /// </summary>
    public static TimeSpan StaleAfter(int compilerTimeoutSeconds)
    {
        var longest = PipelineSteps.All.Max(t => t.DefaultTimeout);
        var compile = TimeSpan.FromSeconds(compilerTimeoutSeconds) + PipelinePlanner.CompileAllowance;
        return (compile > longest ? compile : longest) + TimeSpan.FromHours(1);
    }

    /// <summary>
    /// The work directory, made if missing, with what is older than <paramref name="staleAfter"/>
    /// removed — but for the folders of attempts still running, which are kept however old: a step
    /// is ended by its own timeout, never by this sweep.
    /// </summary>
    public static async Task<string> PrepareAsync(
        SilexGisDbContext db, string workRoot, TimeSpan staleAfter, DateTimeOffset now, CancellationToken ct, ILogger? logger = null)
    {
        var running = await db.PipelineStepAttempts.AsNoTracking()
            .Where(a => a.Status == PipelineAttemptStatus.Running)
            .Select(a => a.Id)
            .ToListAsync(ct);
        return Prepare(workRoot, running.Select(id => id.ToString("N")).ToHashSet(StringComparer.Ordinal), staleAfter, now, logger);
    }

    /// <summary>
    /// The work directory, made if missing, with what is older than <paramref name="staleAfter"/>
    /// removed, except the entries named in <paramref name="keep"/>. A link is removed itself, never
    /// followed; a folder a step made unreadable is opened up and removed; what still cannot be
    /// removed is said in the log, and tried again by the next sweep.
    /// </summary>
    public static string Prepare(string workRoot, IReadOnlySet<string> keep, TimeSpan staleAfter, DateTimeOffset now, ILogger? logger = null)
    {
        var root = Path.GetFullPath(workRoot);
        Directory.CreateDirectory(root);
        var stale = now.UtcDateTime - staleAfter;
        foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos())
        {
            try
            {
                if (entry.LastWriteTimeUtc >= stale || keep.Contains(entry.Name))
                {
                    continue;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (!UntrustedFiles.DeleteTree(entry.FullName))
            {
                logger?.LogWarning("A stale entry {Entry} of the pipeline's work folder could not be removed whole", entry.FullName);
            }
        }

        return root;
    }
}
