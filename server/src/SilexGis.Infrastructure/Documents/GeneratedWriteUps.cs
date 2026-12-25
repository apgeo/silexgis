// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Documents;

/// <summary>
/// What a write-up the application generated says about itself: which trip or camp it is of.
/// </summary>
public static class GeneratedWriteUps
{
    /// <summary>
    /// Writes on the documents behind <paramref name="fileIds"/> that they are write-ups of
    /// <paramref name="recordId"/>. Nothing is saved here: a caller that is taking an earlier
    /// write-up off its trip or camp marks it in the same save, so there is no moment at which the
    /// document hangs on nothing and says nothing.
    /// </summary>
    /// <remarks>
    /// Asked both of the write-up just filed and of the ones it replaces: a write-up filed before
    /// documents carried this says so from the moment it is replaced.
    /// </remarks>
    public static async Task MarkAsync(
        SilexGisDbContext db, Guid recordId, IReadOnlyCollection<Guid> fileIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(fileIds);

        // Past the filter: a write-up somebody deleted is still attached until its bytes go, and
        // can be put back.
        var documents = await (
            from file in db.StoredFiles
            join version in db.DocumentVersions on file.DocumentVersionId equals version.Id
            join document in db.Documents.IgnoreQueryFilters() on version.DocumentId equals document.Id
            where fileIds.Contains(file.Id) && document.WriteUpOfId == null
            select document)
            .Distinct()
            .ToListAsync(ct);
        foreach (var document in documents)
        {
            document.WriteUpOfId = recordId;
        }
    }
}
