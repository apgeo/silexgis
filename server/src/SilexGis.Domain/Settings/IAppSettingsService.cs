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

    /// <summary>
    /// Replaces a section, its secrets encrypted, and drops the cached copy across the process.
    /// </summary>
    /// <param name="section">One of <see cref="AppSettingSections"/>.</param>
    /// <param name="value">The section as it should be from now on.</param>
    /// <param name="ct">Cancels the save.</param>
    /// <param name="keepUnreadable">
    /// Members, by their stored name, whose stored value is to be left alone if it is one this
    /// installation can no longer read. What is unreadable reads as absent, so a save that merely
    /// was not told a new value would otherwise throw away one that a restored key still opens.
    /// </param>
    Task SaveAsync<T>(
        string section, T value, CancellationToken ct = default, IReadOnlyCollection<string>? keepUnreadable = null)
        where T : class;

    /// <summary>Where a section's values come from, and which of its stored secrets cannot be read.</summary>
    ValueTask<SettingsSectionState> GetStateAsync(string section, CancellationToken ct = default);
}

/// <summary>What stands behind the values of one settings section.</summary>
/// <param name="SavedHere">
/// A stored row is in force, and the deployment's configuration for the section is not used at all.
/// False means the configuration, or the shipped defaults, are what the section resolves to.
/// </param>
/// <param name="UnreadableSecrets">
/// The members, by their stored name, whose encrypted value does not open with the keys this
/// installation holds: the database was restored somewhere else, or the keys were lost. Each reads
/// as absent until it is entered again.
/// </param>
public sealed record SettingsSectionState(bool SavedHere, IReadOnlyList<string> UnreadableSecrets)
{
    /// <summary>
    /// Why nothing may be sent while a stored secret cannot be read, or null when all can. Said
    /// instead of trying: a server asked with half its credentials answers something misleading,
    /// and may shut the account out.
    /// </summary>
    public string? Obstacle => UnreadableSecrets.Count == 0
        ? null
        : "A saved secret can no longer be read, because this installation does not hold the keys it was "
            + $"encrypted with. It has to be entered again on the settings page ({string.Join(", ", UnreadableSecrets)}).";
}
