// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging;
using SilexGis.Domain;

namespace SilexGis.Infrastructure.Scans;

/// <summary>
/// Files put into the store ahead of the rows that name them. Disposed before the rows were written,
/// it deletes them: nothing would ever name them again, and a scan's product stored anew after every
/// failure would leave another copy of many gigabytes each time.
/// </summary>
internal sealed class UnnamedFiles(IFileStore store, ILogger logger) : IAsyncDisposable
{
    private readonly List<string> paths = [];

    /// <summary>Notes a file that was just saved.</summary>
    public string Add(string storagePath)
    {
        paths.Add(storagePath);
        return storagePath;
    }

    /// <summary>
    /// The rows are written, in a transaction about to be committed. The files stay from here on,
    /// because a commit that is not answered may have been made.
    /// </summary>
    public void Named() => paths.Clear();

    public async ValueTask DisposeAsync()
    {
        foreach (var path in paths)
        {
            try
            {
                await store.DeleteAsync(path, CancellationToken.None);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(e, "The file {Path}, stored for a product that was not recorded, could not be deleted", path);
            }
        }
    }
}
