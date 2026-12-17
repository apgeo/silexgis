// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using SilexGis.Infrastructure.Pipelines;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>A repository's read token, protected with the application's own data-protection keys.</summary>
public sealed class PipelineTokenProtector(IDataProtectionProvider provider) : IPipelineTokenProtector
{
    private readonly IDataProtector protector = provider.CreateProtector("SilexGis.PipelineToken");

    public string Protect(string token) => protector.Protect(token);

    public string? Unprotect(string protectedToken)
    {
        try
        {
            return protector.Unprotect(protectedToken);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
