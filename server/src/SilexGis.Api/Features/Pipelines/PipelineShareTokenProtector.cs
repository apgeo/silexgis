// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using SilexGis.Infrastructure.Pipelines.Sharing;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>A share's token, protected with the application's own data-protection keys under a purpose of its own.</summary>
public sealed class PipelineShareTokenProtector(IDataProtectionProvider provider) : IPipelineShareTokenProtector
{
    private readonly IDataProtector protector = provider.CreateProtector("SilexGis.PipelineShare");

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
