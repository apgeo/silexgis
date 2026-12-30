// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SilexGis.Domain;
using SilexGis.Domain.Activity;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Settings;

/// <summary>
/// Resolves a settings section as "the deployment's configuration, replaced wholesale by the saved
/// row if there is one", and caches the answer.
/// </summary>
/// <remarks>
/// <para>
/// Sections are read on nearly every sign-in, so they are cached in memory. The cache is process
/// local and expires on a short window as well as on write; a two-node installation therefore
/// picks up an administrator's change within that window rather than instantly. That is the right
/// trade for settings which change a few times in an installation's life, and it avoids a
/// distributed cache the project does not otherwise need.
/// </para>
/// <para>
/// Secrets are the one place where "replaced wholesale" is softened: saving a section with its
/// secret left blank keeps the stored one, because the admin API never sends a secret to the
/// browser and so can never send it back.
/// </para>
/// <para>
/// Secrets are encrypted in the stored row and opened here, so everything that asks for a section
/// is handed usable values and nothing else has to know. One that does not open — the keys are not
/// in a backup, so a database restored elsewhere holds such values — reads as absent, and
/// <see cref="GetStateAsync"/> names it.
/// </para>
/// </remarks>
public sealed class AppSettingsService(
    SilexGisDbContext db,
    IConfiguration configuration,
    IMemoryCache cache,
    ICurrentUser currentUser,
    SettingsSecrets secrets,
    ILogger<AppSettingsService> logger) : IAppSettingsService
{
    /// <summary>Bounds how long a second node keeps serving settings an administrator has changed.</summary>
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public ValueTask<MailSettings> GetMailAsync(CancellationToken ct = default) =>
        GetAsync<MailSettings>(AppSettingSections.Mail, "Mail", ct);

    public ValueTask<SmsSettings> GetSmsAsync(CancellationToken ct = default) =>
        GetAsync<SmsSettings>(AppSettingSections.Sms, "Sms", ct);

    public ValueTask<SecuritySettings> GetSecurityAsync(CancellationToken ct = default) =>
        GetAsync<SecuritySettings>(AppSettingSections.Security, "Security", ct);

    // The same configuration section as the deployment's sign-in options (AuthOptions), which does
    // not bind this member itself, so the list has this one home. A stored list that cannot be read
    // resolves to no groups rather than to the configured ones: the list hands out rights, and an
    // administrator may have saved it precisely to take a configured group off it.
    public ValueTask<NewAccountSettings> GetNewAccountsAsync(CancellationToken ct = default) =>
        GetAsync(AppSettingSections.NewAccounts, "Auth", () => new NewAccountSettings(), ct);

    public ValueTask<ProtectionSettings> GetProtectionAsync(CancellationToken ct = default) =>
        GetAsync<ProtectionSettings>(AppSettingSections.Protection, "Protection", ct);

    public ValueTask<ImportSettings> GetImportAsync(CancellationToken ct = default) =>
        GetAsync<ImportSettings>(AppSettingSections.Import, "Import", ct);

    public ValueTask<InterfaceSettings> GetInterfaceAsync(CancellationToken ct = default) =>
        GetAsync<InterfaceSettings>(AppSettingSections.Interface, "Interface", ct);

    public ValueTask<NotificationSettings> GetNotificationsAsync(CancellationToken ct = default) =>
        GetAsync<NotificationSettings>(AppSettingSections.Notifications, "Notifications", ct);

    public ValueTask<AnnouncementSettings> GetAnnouncementsAsync(CancellationToken ct = default) =>
        GetAsync<AnnouncementSettings>(AppSettingSections.Announcements, "Announcements", ct);

    // The configuration section is the one the mobile contract's deployment limits are bound from
    // as well. The two records share no member name, so an operator configures both under one
    // prefix and neither reads the other's keys.
    public ValueTask<SyncSettings> GetSyncAsync(CancellationToken ct = default) =>
        GetAsync<SyncSettings>(AppSettingSections.Sync, "Sync", ct);

    // The same configuration section as the deployment limits of a survey upload; the two records
    // share no member name, so neither reads the other's keys.
    public ValueTask<SurveyUploadSettings> GetSurveyUploadsAsync(CancellationToken ct = default) =>
        GetAsync<SurveyUploadSettings>(AppSettingSections.SurveyUploads, "SurveyUploads", ct);

    public ValueTask<RepositoryBuildSettings> GetRepositoryBuildsAsync(CancellationToken ct = default) =>
        GetAsync<RepositoryBuildSettings>(AppSettingSections.RepositoryBuilds, "RepositoryBuilds", ct);

    // The same configuration section as the deployment's other build settings (PipelineOptions),
    // on purpose: the members are named as the deployment names them, so the values an operator set
    // there before this page existed are what the page starts from. PipelineOptions does not bind
    // these members itself, so they have this one home.
    public ValueTask<RepositoryBuildLimitSettings> GetRepositoryBuildLimitsAsync(CancellationToken ct = default) =>
        GetAsync<RepositoryBuildLimitSettings>(AppSettingSections.RepositoryBuildLimits, "Pipeline", ct);

    // The same configuration section as the deployment's permission (TestDataOptions.Allowed);
    // the two share no member name, so neither reads the other's key.
    public ValueTask<TestDataSettings> GetTestDataAsync(CancellationToken ct = default) =>
        GetAsync<TestDataSettings>(AppSettingSections.TestData, "TestData", ct);

    // The same configuration section as the worker's own switch and limits (KarstnetOptions); the two
    // share no member name, so neither reads the other's keys.
    public ValueTask<KarstAnalysisSettings> GetKarstAnalysesAsync(CancellationToken ct = default) =>
        GetAsync<KarstAnalysisSettings>(AppSettingSections.KarstAnalyses, "Karstnet", ct);

    // The same configuration section as the deployment's queue and writer limits
    // (ActivityLogOptions); the two share no member name, so neither reads the other's keys.
    public ValueTask<ActivityLogSettings> GetActivityLogAsync(CancellationToken ct = default) =>
        GetAsync<ActivityLogSettings>(AppSettingSections.ActivityLog, "ActivityLog", ct);

    public async ValueTask<MapSymbolSettings> GetMapSymbolsAsync(CancellationToken ct = default) =>
        (await GetAsync<MapSymbolSettings>(AppSettingSections.MapSymbols, "MapSymbols", ct)).Sanitised();

    /// <summary>
    /// The brakes on the neighbouring photo libraries.
    /// </summary>
    /// <remarks>
    /// The configuration section it falls back to is deliberately not the one holding each
    /// library's address and credential: that one contains an object per product, and binding a
    /// pair of switches onto it would either fail or silently read nothing. Keeping them apart also
    /// keeps the two kinds of value apart — what the deployment <em>is</em>, and what an operator
    /// has decided about it while it is running.
    /// </remarks>
    public ValueTask<PhotoLibrarySuspensionSettings> GetPhotoLibrarySuspensionAsync(CancellationToken ct = default) =>
        GetAsync(
            AppSettingSections.PhotoLibrarySuspension,
            "PhotoLibrarySuspension",
            // The one section whose unreadable row does not fall back to configuration. Every other
            // section here describes how the installation would like to work, and the configured
            // values are a working answer for it; this one is a brake somebody pulled during an
            // incident, and resolving "the decision cannot be read" as "carry on" would resume
            // talking to a library an operator stopped and leave only a log line behind. So an
            // unreadable or drifted row means everything stopped, and saving the section again is
            // what recovers it.
            () => PhotoLibrarySuspensionSettings.EverythingStopped,
            ct);

    public void Forget(string section)
    {
        cache.Remove(CacheKey(section));
        cache.Remove(StateKey(section));
    }

    public async ValueTask<SettingsSectionState> GetStateAsync(string section, CancellationToken ct = default)
    {
        if (cache.TryGetValue(StateKey(section), out SettingsSectionState? cached) && cached is not null)
        {
            return cached;
        }

        var stored = await StoredAsync(section, ct);
        var state = new SettingsSectionState(stored is not null, stored is null ? [] : UnreadableIn(section, stored));
        cache.Set(StateKey(section), state, CacheLifetime);
        return state;
    }

    private IReadOnlyList<string> UnreadableIn(string section, string stored)
    {
        try
        {
            return secrets.Open(section, stored).Unreadable;
        }
        catch (JsonException)
        {
            // Reading the section says this and falls back; there is no secret in it to name.
            return [];
        }
    }

    public async Task SaveAsync<T>(
        string section, T value, CancellationToken ct = default, IReadOnlyCollection<string>? keepUnreadable = null)
        where T : class
    {
        var json = JsonSerializer.Serialize(value, SerializerOptions);
        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == section, ct);
        var before = row?.Value;
        if (keepUnreadable is { Count: > 0 })
        {
            json = secrets.KeepUnreadable(section, before, json, keepUnreadable);
        }

        var stored = secrets.Protect(section, json);
        if (row is null)
        {
            db.AppSettings.Add(new AppSetting { Key = section, Value = stored });
        }
        else
        {
            row.Value = stored;
        }

        // Written in the same save as the section, so a change the history does not name cannot
        // happen. The row itself is not audited: it is one document replaced whole, credentials
        // included, and the history wants the members that differ, without the credentials. Compared
        // in the clear, because encrypting one value twice gives two different texts.
        if (AppSettingChanges.Diff(section, InTheClear(section, before), json) is { } changes)
        {
            db.AuditEntries.Add(new AuditEntry
            {
                UserId = currentUser.UserId,
                Action = before is null ? AuditActions.Created : AuditActions.Updated,
                EntityType = AuditEntityTypes.AppSetting,
                EntityId = section,
                Changes = JsonSerializer.Serialize(changes),
            });
        }

        await db.SaveChangesAsync(ct);
        Forget(section);
    }

    /// <summary>
    /// A stored section with what can be opened in the clear and what cannot still in its wrapping,
    /// so that a secret nobody can read any more still counts as one that was set.
    /// </summary>
    private string? InTheClear(string section, string? stored)
    {
        if (stored is null)
        {
            return null;
        }

        try
        {
            var opened = secrets.Open(section, stored);
            return opened.Unreadable.Count == 0
                ? opened.Json
                : secrets.KeepUnreadable(section, stored, opened.Json, opened.Unreadable);
        }
        catch (JsonException)
        {
            return stored;
        }
    }

    private Task<string?> StoredAsync(string section, CancellationToken ct) =>
        db.AppSettings
            .AsNoTracking()
            .Where(s => s.Key == section)
            .Select(s => s.Value)
            .FirstOrDefaultAsync(ct);

    /// <param name="unreadable">
    /// What a stored row that cannot be deserialised resolves to, when that is not the configured
    /// default. Null for every section whose configuration is a safe answer; supplied by the one
    /// section where "the stored decision is unreadable" has a safer reading of its own.
    /// </param>
    private async ValueTask<T> GetAsync<T>(
        string section, string configurationSection, Func<T>? unreadable, CancellationToken ct)
        where T : class, new()
    {
        if (cache.TryGetValue(CacheKey(section), out T? cached) && cached is not null)
        {
            return cached;
        }

        var resolved = await ResolveAsync(section, configurationSection, unreadable, ct);
        cache.Set(CacheKey(section), resolved, CacheLifetime);
        return resolved;
    }

    private ValueTask<T> GetAsync<T>(string section, string configurationSection, CancellationToken ct)
        where T : class, new() =>
        GetAsync<T>(section, configurationSection, unreadable: null, ct);

    private async Task<T> ResolveAsync<T>(
        string section, string configurationSection, Func<T>? unreadable, CancellationToken ct)
        where T : class, new()
    {
        // Configuration first: it is the installation's stated default and the only source before
        // anyone opens the admin page.
        var fromConfiguration = configuration.GetSection(configurationSection).Get<T>() ?? new T();

        var stored = await StoredAsync(section, ct);
        if (stored is null)
        {
            return fromConfiguration;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(secrets.Open(section, stored).Json, SerializerOptions) ?? Unreadable();
        }
        catch (JsonException ex)
        {
            // A row that cannot be read must not take the installation down with it. Which answer
            // is the safe one is the section's own business and not this method's: for most of them
            // the configured values are a working answer, and for a section that stores a decision
            // to stop doing something the safe answer is to go on not doing it.
            logger.LogError(
                ex,
                "Stored settings for section {Section} could not be read; using the section's fallback",
                section);
            return Unreadable();
        }

        T Unreadable() => unreadable is null ? fromConfiguration : unreadable();
    }

    private static string CacheKey(string section) => $"app-settings:{section}";

    private static string StateKey(string section) => $"app-settings-state:{section}";
}
