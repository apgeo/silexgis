// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.GitAccess;

/// <summary>
/// A git token's label, its lifetime and how many a person may hold, and the name it carries on
/// the git server.
/// </summary>
/// <remarks>
/// <para>
/// The git server's tokens carry no end date and no time of last use, so a token's date is
/// SilexGIS's own and its sweep deletes the token on the server when the date comes. A token
/// lives a year at most, as a device key does, and the person chooses from the lifetimes offered.
/// </para>
/// <para>
/// A token is named on the server after its row, <c>silexgis-&lt;row id&gt;</c>: that is how a
/// token found on the server is matched to its row, and every token whose name matches no live
/// row is deleted there.
/// </para>
/// </remarks>
public static class GitTokenRules
{
    public const int LabelMaxLength = 100;

    /// <summary>What every token SilexGIS makes is called on the server, before its row's id.</summary>
    public const string RemoteNamePrefix = "silexgis-";

    /// <summary>The lifetimes a person may choose from, in days, before the installation's ceiling cuts them.</summary>
    public static readonly IReadOnlyList<int> OfferedDays = [30, 90, 365];

    /// <summary>A token row the server never confirmed is removed once it is older than this.</summary>
    public static readonly TimeSpan PendingGrace = TimeSpan.FromMinutes(1);

    /// <summary>Rows of tokens that ended longer ago than this are removed.</summary>
    public static readonly TimeSpan EndedRowsKept = TimeSpan.FromDays(90);

    /// <summary>Whether a label is one a person may give a token: one to a hundred characters, not blank, no control characters.</summary>
    public static bool LabelValid(string? label) =>
        !string.IsNullOrWhiteSpace(label) && label.Length <= LabelMaxLength && !label.Any(char.IsControl);

    /// <summary>The lifetimes offered under the installation's ceiling; the ceiling itself when it is below every one of them.</summary>
    public static IReadOnlyList<int> Offered(int maxDays)
    {
        var ceiling = Math.Max(1, maxDays);
        var offered = OfferedDays.Where(d => d <= ceiling).ToList();
        return offered.Count > 0 ? offered : [ceiling];
    }

    /// <summary>
    /// The lifetime a request gets: the default when it names none, the days it names when they are
    /// one of those offered; <c>null</c> for anything else.
    /// </summary>
    public static int? ResolveDays(int? requested, int defaultDays, int maxDays)
    {
        var offered = Offered(maxDays);
        if (requested is null)
        {
            return Math.Clamp(defaultDays, 1, offered.Max());
        }

        return offered.Contains(requested.Value) ? requested : null;
    }

    /// <summary>Whether a person holding <paramref name="live"/> tokens that are not revoked may make another.</summary>
    public static bool UnderCap(int live, int max) => live < Math.Max(0, max);

    /// <summary>The token's name on the git server.</summary>
    public static string RemoteName(Guid rowId) => RemoteNamePrefix + rowId.ToString("D");

    /// <summary>The row a token found on the server belongs to, from its name; <c>null</c> for a name SilexGIS never gives.</summary>
    public static Guid? RowOf(string? remoteName) =>
        remoteName is not null
        && remoteName.StartsWith(RemoteNamePrefix, StringComparison.Ordinal)
        && Guid.TryParseExact(remoteName[RemoteNamePrefix.Length..], "D", out var id)
            ? id
            : null;
}
