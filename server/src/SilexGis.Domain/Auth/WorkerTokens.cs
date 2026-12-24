// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace SilexGis.Domain.Auth;

/// <summary>
/// The text of a build machine's token, and of the secret that goes with a task it holds: random
/// bytes in base64url, a token with a fixed marker before them.
/// </summary>
/// <remarks>
/// Stored as its SHA-256 and looked up by it, as a render node's token is. The marker is one of its
/// own, so a render node's token, a personal access key and a build machine's token are never taken
/// for each other: each opens its own routes and no other's.
/// </remarks>
public static class WorkerTokens
{
    /// <summary>The marker every build machine's token starts with.</summary>
    public const string Marker = "sgw_";

    /// <summary>How many characters of a token are kept in clear, shown in the list of machines and written in the record of a download.</summary>
    public const int PrefixLength = 12;

    /// <summary>The longest value worth hashing; a minted token is 47 characters.</summary>
    public const int MaxPlausibleLength = 100;

    /// <summary>The length of a lease's secret: 32 bytes in base64url.</summary>
    public const int LeaseLength = 43;

    /// <summary>A fresh token, the hash that is stored, and the part kept in clear.</summary>
    public static (string Token, byte[] Hash, string Prefix) Mint()
    {
        var token = Marker + Secret();
        return (token, Hash(token), token[..PrefixLength]);
    }

    /// <summary>A fresh secret of one claim of a task, and the hash that is stored. Only the claim's answer ever holds the secret.</summary>
    public static (string Lease, byte[] Hash) MintLease()
    {
        var lease = Secret();
        return (lease, Hash(lease));
    }

    public static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    /// <summary>Whether a bearer value is worth looking up at all; anything else is refused as unknown.</summary>
    public static bool IsPlausible(string? value) =>
        value is not null && value.StartsWith(Marker, StringComparison.Ordinal) && value.Length <= MaxPlausibleLength;

    /// <summary>Whether a value sent as a lease's secret is worth hashing; anything else is not the current one.</summary>
    public static bool IsPlausibleLease(string? value) => value is { Length: LeaseLength };

    private static string Secret() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
}
