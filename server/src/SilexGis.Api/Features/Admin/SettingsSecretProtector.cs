// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using SilexGis.Infrastructure.Settings;

namespace SilexGis.Api.Features.Admin;

/// <summary>The settings' secrets, protected with the application's own data-protection keys under a purpose of their own.</summary>
public sealed class SettingsSecretProtector(IDataProtectionProvider provider) : ISettingsSecretProtector
{
    private readonly IDataProtector protector = provider.CreateProtector("SilexGis.SettingsSecret");

    public string Protect(string secret) => protector.Protect(secret);

    public string? Unprotect(string protectedSecret)
    {
        try
        {
            return protector.Unprotect(protectedSecret);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
