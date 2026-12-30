// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Features;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Persistence.Configurations;

namespace SilexGis.Infrastructure.Features;

/// <summary>
/// Brings the stored discovery year of every cave into step with its discovery text: once after the
/// column arrives, for the caves already there, and again whenever the reading itself is changed.
/// </summary>
/// <remarks>
/// Run at start-up rather than written into a migration, because a migration could only hold a
/// second copy of the reading in another language. It is safe to run every time: a year that
/// already agrees is not written, so an ordinary start is one read. The write is a direct column
/// update, so neither the caves' last-changed time nor their history moves — nobody edited them —
/// and it reports a count and never a text.
/// </remarks>
public static class DiscoveryYearBackfill
{
    /// <returns>How many caves were given a different year from the one they had.</returns>
    public static async Task<int> RunAsync(SilexGisDbContext db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        // Per text rather than per cave: the update names the text it was worked out from, so a
        // cave edited in between is not given the year of what it used to say. Deleted caves are
        // included, since one may be brought back.
        var texts = await db.Caves.IgnoreQueryFilters().AsNoTracking()
            .Select(c => new { c.DiscoveryDate, Year = EF.Property<int?>(c, CaveConfiguration.DiscoveryYear) })
            .Where(x => x.DiscoveryDate != null || x.Year != null)
            .Distinct()
            .ToListAsync(ct);

        var updated = 0;
        foreach (var text in texts.Select(x => (x.DiscoveryDate, x.Year, Read: DiscoveryYear.Read(x.DiscoveryDate)))
                     .Where(x => x.Read != x.Year))
        {
            var (date, stored, read) = text;
            updated += await db.Caves.IgnoreQueryFilters()
                .Where(c => c.DiscoveryDate == date
                    && EF.Property<int?>(c, CaveConfiguration.DiscoveryYear) == stored)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(c => EF.Property<int?>(c, CaveConfiguration.DiscoveryYear), read), ct);
        }

        return updated;
    }
}
