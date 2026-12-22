// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;

namespace SilexGis.Domain.Pipelines.Events;

/// <summary>
/// The secret an outside address signs its messages' check with: 32 random bytes in base64url,
/// behind a marker so that one found in a log or a paste is recognisable for what it is.
/// </summary>
/// <remarks>
/// The secret is used as the signing key exactly as it was shown — the marker included — so what
/// an administrator copies to the receiving end is what the receiver signs with.
/// </remarks>
public static class WebhookSecrets
{
    /// <summary>The start of every secret.</summary>
    public const string Marker = "sgwh_";

    /// <summary>How long a secret is kept signing beside a new one, so both ends can change without losing a message.</summary>
    public static readonly TimeSpan PreviousSecretKept = TimeSpan.FromHours(24);

    /// <summary>A new secret.</summary>
    public static string New()
    {
        Span<byte> random = stackalloc byte[32];
        RandomNumberGenerator.Fill(random);
        return Marker + Convert.ToBase64String(random).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
