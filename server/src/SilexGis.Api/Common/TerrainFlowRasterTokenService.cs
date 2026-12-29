// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace SilexGis.Api.Common;

/// <summary>
/// Short-lived permission to fetch the pictures of one water-flow run, carried in their address.
/// </summary>
/// <remarks>
/// A tile reader in a browser fetches ranges of a raster with no way to put a credential on the
/// request, so who may read the pictures is decided when the address is handed to a reader who has
/// just passed the run's reading rule, and is written into it. A signature of its own: a run is
/// opened by a narrower rule than the computed terrain pictures, since it shows an area's outline.
/// </remarks>
public interface ITerrainFlowRasterTokenService
{
    /// <summary>Mints permission to fetch the pictures of one run.</summary>
    string CreateToken(Guid resultId);

    /// <summary>Whether this token opens that run's pictures.</summary>
    bool Validate(string? token, Guid resultId);
}

public sealed class TerrainFlowRasterTokenService : ITerrainFlowRasterTokenService
{
    /// <summary>Long enough for a map session between two listings, short enough to limit a copied address.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private readonly ITimeLimitedDataProtector protector;

    private readonly TimeProvider clock;

    public TerrainFlowRasterTokenService(IDataProtectionProvider provider, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(clock);
        protector = provider.CreateProtector("SilexGis.TerrainFlowRaster").ToTimeLimitedDataProtector();
        this.clock = clock;
    }

    public string CreateToken(Guid resultId) =>
        protector.Protect(resultId.ToString("N"), clock.GetUtcNow().Add(Lifetime));

    public bool Validate(string? token, Guid resultId)
    {
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        try
        {
            return protector.Unprotect(token) == resultId.ToString("N");
        }
        catch (CryptographicException)
        {
            return false; // tampered or expired
        }
    }
}
