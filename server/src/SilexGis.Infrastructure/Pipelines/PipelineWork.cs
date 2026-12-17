// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Pipelines;

/// <summary>
/// The directory under the file store where git works and snapshots wait for their upload. Each
/// call cleans up after itself; what a stopped server left there is swept here.
/// </summary>
public static class PipelineWork
{
    /// <summary>
    /// The work directory, made if missing, with whatever is older than any build could take
    /// removed: a fetch is bounded by the git timeout, so something twice that old and an hour more
    /// belongs to no build still running.
    /// </summary>
    public static string Prepare(string filesRoot, TimeSpan gitTimeout, DateTimeOffset now)
    {
        var root = Path.Combine(Path.GetFullPath(filesRoot, AppContext.BaseDirectory), "pipeline-work");
        Directory.CreateDirectory(root);
        var stale = now.UtcDateTime - (gitTimeout * 2) - TimeSpan.FromHours(1);
        foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos())
        {
            try
            {
                if (entry.LastWriteTimeUtc < stale)
                {
                    if (entry is DirectoryInfo directory)
                    {
                        directory.Delete(recursive: true);
                    }
                    else
                    {
                        entry.Delete();
                    }
                }
            }
            catch (IOException)
            {
                // Something still holds it; the next sweep tries again.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return root;
    }
}
