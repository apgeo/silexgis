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
/// <remarks>
/// One address is told apart into so many visitors in a while and no more. Everything a visitor is
/// known by is what the request says of itself, so a script naming a new browser every time would
/// otherwise fill the log with visitors who are all it. The ones past the limit are kept as one
/// visitor of that address: a club's meeting on one connection loses who was who, never that
/// somebody opened the page.
/// </remarks>
public sealed class ActivityVisitors(TimeProvider time)
{
    /// <summary>The header a browser names its own visitor key in.</summary>
    public const string Header = "X-SilexGis-Visitor";

    /// <summary>How many visitors one address is told apart into within <see cref="CrowdWindow"/>.</summary>
    public const int VisitorsPerAddress = 20;

    /// <summary>How long an address's visitors are counted for before the count starts again.</summary>
    public static readonly TimeSpan CrowdWindow = TimeSpan.FromMinutes(10);

    private const string CrowdPrefix = "crowd-";
    private const int MaxAddresses = 10_000;

    private readonly Dictionary<string, (DateTimeOffset Since, HashSet<string> Keys)> addresses = [];
    private readonly Lock gate = new();
    private DateOnly day;
    private byte[] secret = [];

    public string KeyFor(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress ?? IPAddress.None;
        var sent = context.Request.Headers[Header].ToString();
        var key = IsWellFormed(sent) && !IsCrowd(sent) ? sent : Hash($"{address}|{context.Request.Headers.UserAgent}");
        var network = NetworkOf(address);
        return HasRoomFor(network, key) ? key : CrowdPrefix + Hash(network);
    }

    /// <summary>Whether a key is the one shared by the visitors of an address that has too many.</summary>
    public bool IsCrowd(string key) => key.StartsWith(CrowdPrefix, StringComparison.Ordinal);

    // One subscriber is handed a whole /64 of IPv6 addresses to pick from at will, so that is what
    // stands for "one address" there.
    private static string NetworkOf(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
            ? Convert.ToHexStringLower(address.GetAddressBytes().AsSpan(0, 8))
            : address.ToString();
    }

    private bool HasRoomFor(string network, string key)
    {
        var now = time.GetUtcNow();
        lock (gate)
        {
            if (!addresses.TryGetValue(network, out var seen) || now - seen.Since > CrowdWindow)
            {
                if (addresses.Count >= MaxAddresses)
                {
                    foreach (var old in addresses.Where(a => now - a.Value.Since > CrowdWindow).Select(a => a.Key).ToList())
                    {
                        addresses.Remove(old);
                    }

                    if (addresses.Count >= MaxAddresses) addresses.Clear();
                }

                addresses[network] = (now, [key]);
                return true;
            }

            if (seen.Keys.Contains(key)) return true;
            if (seen.Keys.Count >= VisitorsPerAddress) return false;
            seen.Keys.Add(key);
            return true;
        }
    }

    private string Hash(string text) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(SecretOfToday(), Encoding.UTF8.GetBytes(text)))[..16];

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
