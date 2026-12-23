// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines.Events;

/// <summary>
/// The form an outside address must have, and what of it may be shown to whom.
/// </summary>
/// <remarks>
/// <para>
/// <c>https</c> only, on any port — a club's site is not always on 443 — with no user name or
/// password, which would be a credential in plain sight, and no fragment, which a server never
/// receives. <c>http</c> is admitted only where an installation allows internal addresses, for
/// development and for a local receiver.
/// </para>
/// <para>
/// Many receivers carry their secret in the path or the query, so only the host is shown to every
/// reader, with whether a path and a query are there; the whole address goes to whoever may change it.
/// </para>
/// </remarks>
public static class WebhookAddress
{
    public const int MaxLength = 2000;

    /// <summary>The address, when it has the form an outside address must have; null otherwise.</summary>
    public static Uri? Parse(string? text, bool allowHttp)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength
            || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var address))
        {
            return null;
        }

        var schemeAllowed = address.Scheme == Uri.UriSchemeHttps || (allowHttp && address.Scheme == Uri.UriSchemeHttp);
        return schemeAllowed
            && address.UserInfo.Length == 0
            && address.Fragment.Length == 0
            && !text.Contains('#', StringComparison.Ordinal)
            && address.Host.Length > 0
            ? address
            : null;
    }

    /// <summary>The host of a stored address, as every reader is shown it.</summary>
    public static string Host(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var address) ? address.Host : string.Empty;

    /// <summary>Whether a stored address has a path beyond the root.</summary>
    public static bool HasPath(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var address) && address.AbsolutePath is { Length: > 0 } path && path != "/";

    /// <summary>Whether a stored address has a query.</summary>
    public static bool HasQuery(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var address) && address.Query.Length > 0;

    /// <summary>
    /// Whether moving from one address to another changes the server it goes to — its scheme, its
    /// host or its port: a secret agreed with one server is not carried to another, and another port
    /// of the same host can be another server, run by somebody else.
    /// </summary>
    public static bool ServerChanged(string before, string after)
    {
        if (!Uri.TryCreate(before, UriKind.Absolute, out var from) || !Uri.TryCreate(after, UriKind.Absolute, out var to))
        {
            return true;
        }

        return !string.Equals(from.Scheme, to.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(from.Host, to.Host, StringComparison.OrdinalIgnoreCase)
            || from.Port != to.Port;
    }
}
