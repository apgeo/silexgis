// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Settings;

/// <summary>
/// Reads and writes the administrator-editable sections.
/// </summary>
/// <remarks>
/// Every section resolves the same way: the deployment's configuration supplies the values, and a
/// saved row replaces them wholesale. Configuration is therefore the installation default rather
/// than a competing source of truth — an operator who prefers environment variables never saves a
/// section, and one who prefers the admin page stops thinking about environment variables.
/// </remarks>
public interface IAppSettingsService
{
    ValueTask<MailSettings> GetMailAsync(CancellationToken ct = default);

    ValueTask<SmsSettings> GetSmsAsync(CancellationToken ct = default);

    ValueTask<SecuritySettings> GetSecurityAsync(CancellationToken ct = default);

    ValueTask<NewAccountSettings> GetNewAccountsAsync(CancellationToken ct = default);

    ValueTask<ProtectionSettings> GetProtectionAsync(CancellationToken ct = default);

    ValueTask<ImportSettings> GetImportAsync(CancellationToken ct = default);

    ValueTask<InterfaceSettings> GetInterfaceAsync(CancellationToken ct = default);

    ValueTask<NotificationSettings> GetNotificationsAsync(CancellationToken ct = default);

    ValueTask<AnnouncementSettings> GetAnnouncementsAsync(CancellationToken ct = default);

    /// <summary>
    /// Which neighbouring photo libraries this installation has stopped using for now.
    /// </summary>
    /// <remarks>
    /// Read before anything is asked of a library, so a suspended one costs no network at all. It
    /// resolves through the same short cache window as every other section, which is what keeps
    /// that read from becoming a database query on every viewport.
    /// </remarks>
    ValueTask<PhotoLibrarySuspensionSettings> GetPhotoLibrarySuspensionAsync(CancellationToken ct = default);

    ValueTask<SyncSettings> GetSyncAsync(CancellationToken ct = default);

    ValueTask<SurveyUploadSettings> GetSurveyUploadsAsync(CancellationToken ct = default);

    ValueTask<RepositoryBuildSettings> GetRepositoryBuildsAsync(CancellationToken ct = default);

    ValueTask<RepositoryBuildLimitSettings> GetRepositoryBuildLimitsAsync(CancellationToken ct = default);

    ValueTask<TestDataSettings> GetTestDataAsync(CancellationToken ct = default);

    ValueTask<KarstAnalysisSettings> GetKarstAnalysesAsync(CancellationToken ct = default);

    /// <summary>The entrance markers, every malformed reference already replaced by its default.</summary>
    ValueTask<MapSymbolSettings> GetMapSymbolsAsync(CancellationToken ct = default);

    ValueTask<SilexGis.Domain.Activity.ActivityLogSettings> GetActivityLogAsync(CancellationToken ct = default);

    /// <summary>
    /// Drops the cached copy of a section, so that the next read in this process comes from the
    /// database. A save made inside a transaction calls it again once the transaction has
    /// committed: a read between the save and the commit would otherwise put the old value back
    /// in the cache for its whole lifetime.
    /// </summary>
    void Forget(string section);

    /// <summary>Replaces a section and drops the cached copy across the process.</summary>
    Task SaveAsync<T>(string section, T value, CancellationToken ct = default)
        where T : class;
}
