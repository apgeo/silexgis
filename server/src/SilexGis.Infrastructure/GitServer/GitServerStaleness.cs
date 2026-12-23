// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Notifications;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>
/// The alarm on the git server's access going stale: the full administrators are told when the last
/// good reconciliation is older than three intervals — once, and again only after a good run in
/// between.
/// </summary>
/// <remarks>
/// <para>
/// The alarm is on age, not on failure: whatever keeps the reconciliation from succeeding — the git
/// server not answering, the run failing, its lane held or not running at all, an update or a backup
/// under way — the last good run grows old the same way.
/// </para>
/// <para>
/// So it is checked by the scheduler's own timer, never by the job it watches: a lane that does not
/// run cannot silence the alarm about itself.
/// </para>
/// </remarks>
public sealed class GitServerStaleness(SilexGisDbContext db, IOptions<GitServerOptions> options, TimeProvider clock)
{
    /// <summary>
    /// Raises the alarm or clears it. <paramref name="watchedSince"/> stands in for the last good run
    /// when there never was one: the moment the scheduler started watching.
    /// </summary>
    /// <returns>Whether the full administrators were told this time.</returns>
    public async Task<bool> CheckAsync(DateTimeOffset watchedSince, CancellationToken ct)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return false;
        }

        var state = await GitServerSql.StateAsync(db, ct);
        var now = clock.GetUtcNow();
        var lastOk = state.LastSyncOkAt ?? watchedSince;
        if (!GitServerBootstrap.IsStale(lastOk, settings.SyncInterval, now))
        {
            if (state.SyncAlertLevel != 0)
            {
                state.SyncAlertLevel = 0;
                await db.SaveChangesAsync(ct);
            }

            return false;
        }

        if (state.SyncAlertLevel != 0)
        {
            return false;
        }

        var since = state.LastSyncOkAt is { } ok
            ? ok.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture)
            : "—";
        foreach (var administrator in await FullAdministrators.LiveMemberIdsAsync(db, ct))
        {
            NotificationQueue.Enqueue(
                db,
                administrator,
                NotificationCategory.SecurityAlerts,
                MessageTemplateCatalog.NotifyGitServerStale,
                new Dictionary<string, string> { ["since"] = since });
        }

        state.SyncAlertLevel = 1;
        await db.SaveChangesAsync(ct);
        return true;
    }
}
