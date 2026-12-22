// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace SilexGis.Domain.Pipelines.Events;

/// <summary>
/// The signature a message to an outside address carries, so that the receiver can tell it came
/// from this installation and was not changed on the way.
/// </summary>
/// <remarks>
/// <para>
/// <c>v1</c> is HMAC-SHA-256 over <c>"&lt;t&gt;.&lt;body&gt;"</c>, hex in lower case, where <c>t</c> is
/// the attempt's time in Unix seconds. The key is the secret's characters exactly as they were shown
/// to the administrator — its marker included — as UTF-8 bytes, not the random bytes the characters
/// encode: that is the form a receiver has, pasted from the page, and the form the guide's example
/// checks.
/// </para>
/// <para>
/// While a previous secret still signs, the header carries a second <c>v1</c>, so a receiver that
/// has not yet taken the new secret still accepts the message. Whether it still signs is judged
/// against the clock here, whatever the prune has or has not cleared.
/// </para>
/// </remarks>
public static class WebhookSignature
{
    /// <summary>The header that carries it.</summary>
    public const string Header = "X-SilexGIS-Signature";

    /// <summary>The hex HMAC of one body at one time under one secret.</summary>
    public static string Sign(string secret, long unixSeconds, string body)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(body);
        var signed = unixSeconds.ToString(CultureInfo.InvariantCulture) + "." + body;
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(signed));
        return Convert.ToHexStringLower(mac);
    }

    /// <summary>
    /// The header's value: <c>t=&lt;seconds&gt;,v1=&lt;hex&gt;</c>, and a second <c>v1</c> under
    /// <paramref name="previousSecret"/> while <paramref name="previousUntil"/> is after
    /// <paramref name="now"/>.
    /// </summary>
    public static string Value(
        string body, DateTimeOffset now, string secret, string? previousSecret, DateTimeOffset? previousUntil)
    {
        var t = now.ToUnixTimeSeconds();
        var value = new StringBuilder()
            .Append("t=").Append(t.ToString(CultureInfo.InvariantCulture))
            .Append(",v1=").Append(Sign(secret, t, body));
        if (PreviousStillSigns(previousSecret, previousUntil, now))
        {
            value.Append(",v1=").Append(Sign(previousSecret!, t, body));
        }

        return value.ToString();
    }

    /// <summary>Whether the previous secret signs as well at <paramref name="now"/>.</summary>
    public static bool PreviousStillSigns(string? previousSecret, DateTimeOffset? previousUntil, DateTimeOffset now) =>
        !string.IsNullOrEmpty(previousSecret) && previousUntil is { } until && until > now;
}
