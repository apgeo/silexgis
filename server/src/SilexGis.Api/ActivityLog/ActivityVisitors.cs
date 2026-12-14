// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace SilexGis.Api.ActivityLog;

/// <summary>
/// A key that says "the same visitor a minute later" and nothing about who. The browser's own key
/// when it sends one; otherwise a keyed hash of the address and the browser's description under
/// a secret that lives only in this process's memory and changes every day, so yesterday's keys
/// cannot be worked back from today's and no key outlives the day it was made.
/// </summary>
public sealed class ActivityVisitors(TimeProvider time)
{
    /// <summary>The header a browser names its own visitor key in.</summary>
    public const string Header = "X-SilexGis-Visitor";

    private readonly Lock gate = new();
    private DateOnly day;
    private byte[] secret = [];

    public string KeyFor(HttpContext context)
    {
        var sent = context.Request.Headers[Header].ToString();
        if (IsWellFormed(sent))
        {
            return sent;
        }

        var text = $"{context.Connection.RemoteIpAddress ?? IPAddress.None}|{context.Request.Headers.UserAgent}";
        return Convert.ToHexStringLower(HMACSHA256.HashData(SecretOfToday(), Encoding.UTF8.GetBytes(text)))[..16];
    }

    // Letters, digits, '-' and '_', 8 to 32 of them: what a browser makes from random bytes, and
    // nothing that could carry anything else into the log.
    private static bool IsWellFormed(string key) =>
        key.Length is >= 8 and <= 32 && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private byte[] SecretOfToday()
    {
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        lock (gate)
        {
            if (today != day)
            {
                secret = RandomNumberGenerator.GetBytes(32);
                day = today;
            }

            return secret;
        }
    }
}
