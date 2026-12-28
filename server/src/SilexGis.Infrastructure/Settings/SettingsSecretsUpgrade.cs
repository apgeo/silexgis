// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Settings;

/// <summary>
/// Encrypts the secrets an installation saved before secrets were encrypted. Runs at every start,
/// and finds nothing to do on all but the first.
/// </summary>
/// <remarks>
/// Not a migration, because a migration has the database and not the keys. Nor left to the next
/// save, which for a mail password may be years away. A row this never reaches is read as it is,
/// so nothing depends on it having run.
/// </remarks>
public sealed class SettingsSecretsUpgrade(
    SilexGisDbContext db, SettingsSecrets secrets, ILogger<SettingsSecretsUpgrade> logger)
{
    /// <summary>How many sections were rewritten.</summary>
    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        var rewritten = 0;
        foreach (var section in AppSettingSections.SecretMembers.Keys)
        {
            try
            {
                var stored = await db.AppSettings.AsNoTracking()
                    .Where(s => s.Key == section).Select(s => s.Value).FirstOrDefaultAsync(ct);
                if (stored is null || !secrets.Open(section, stored).HoldsPlain)
                {
                    continue;
                }

                // Only over the row that was read: a section saved in between was saved encrypted.
                var sealedSection = secrets.Protect(section, stored);
                rewritten += await db.AppSettings
                    .Where(s => s.Key == section && s.Value == stored)
                    .ExecuteUpdateAsync(row => row.SetProperty(s => s.Value, sealedSection), ct);
                logger.LogInformation("The secrets saved in the settings section {Section} are now encrypted", section);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // The section works as it is; an installation that cannot rewrite it still starts.
                logger.LogWarning(e, "The secrets saved in the settings section {Section} could not be encrypted", section);
            }
        }

        return rewritten;
    }
}
