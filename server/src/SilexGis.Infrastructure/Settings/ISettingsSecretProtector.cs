// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Settings;

/// <summary>
/// Encrypts the secrets of the administrator's settings for storing, and opens them for use.
/// Implemented where the application's data-protection keys are.
/// </summary>
public interface ISettingsSecretProtector
{
    string Protect(string secret);

    /// <summary>The secret, or null when the keys that encrypted it are gone.</summary>
    string? Unprotect(string protectedSecret);
}
