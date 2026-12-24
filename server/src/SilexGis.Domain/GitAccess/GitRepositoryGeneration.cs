// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;

namespace SilexGis.Domain.GitAccess;

/// <summary>
/// How SilexGIS tells that its database and its git server's data come from different moments: a
/// number per hosted repository, raised by every change of what the repository covers — a link
/// attached or removed, a cave added to its set or taken out — and written by the same request both
/// to the repository's row and to the repository on the server, where it is the repository's
/// description.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the description.</b> It is a field of the repository itself, so it travels with the git
/// server's data into and out of a backup exactly as the repository's contents do; and changing it
/// needs administration of the repository, which on SilexGIS's own server only the service account
/// holds — collaborators are given read or write, any higher level is taken back by the
/// reconciliation, and the organisation has no other member. A person who can push cannot move the
/// number. The number says nothing about a cave: it is an opaque counter.
/// </para>
/// <para>
/// <b>What a difference means.</b> The server's number ahead of the row's: the database is older
/// than the git data — it was restored from an earlier moment, and the repository may hold surveys of
/// caves the database no longer knows it covered, so the database's rule could open the repository
/// wider than its contents allow. The row's number ahead of the server's: the git data is older, or a
/// write to the server failed; the database then knows at least everything the repository holds, so
/// its rule is never wider than the contents allow, and the server is simply brought up to the row.
/// A description that holds no number (a repository made before numbers were kept, or one changed by
/// hand on the server) is the second case.
/// </para>
/// <para>
/// <b>Numbers start at 1.</b> A database restored from before numbers were kept has zero in every
/// row, so a server that carried zero would look the same as it: a repository made before is given 1
/// on both sides the first time the server is checked, and from then on such a database is older.
/// </para>
/// </remarks>
public static class GitRepositoryGeneration
{
    private const string Prefix = "silexgis-generation:";

    /// <summary>The description that carries <paramref name="generation"/>.</summary>
    public static string Describe(long generation)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(generation);
        return Prefix + generation.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The number a repository's description carries, or null when it carries none.</summary>
    public static long? Read(string? description)
    {
        if (description is null || !description.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var digits = description.AsSpan(Prefix.Length);
        return digits.Length is > 0 and <= 18
            && digits.IndexOfAnyExceptInRange('0', '9') < 0
            && long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;
    }

    /// <summary>
    /// Whether the server's number shows a database older than the git data: it is ahead of the row's.
    /// A server that carries no number shows nothing.
    /// </summary>
    public static bool DatabaseIsOlder(long rowGeneration, long? serverGeneration) =>
        serverGeneration is { } server && server > rowGeneration;

    /// <summary>The number a full administrator's release writes to both sides: past both of them.</summary>
    public static long Released(long rowGeneration, long? serverGeneration) =>
        Math.Max(rowGeneration, serverGeneration ?? 0) + 1;
}
