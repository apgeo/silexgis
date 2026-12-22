// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.GitAccess;

/// <summary>What a SilexGIS account's standing means for its account on the git server.</summary>
public enum GitAccountStanding
{
    /// <summary>The account is open: it may sign in on the git server.</summary>
    Open,

    /// <summary>
    /// Locked for a time that ends by itself: sign-in is forbidden on the git server for as long as
    /// it lasts and allowed again afterwards. Nothing is deleted.
    /// </summary>
    Suspended,

    /// <summary>Deleted, or locked with no end in sight: sign-in forbidden and every token deleted there.</summary>
    Closed,
}

/// <summary>
/// Tells a lock that ends by itself from a closure, which is the difference between a person's git
/// tokens surviving and being deleted.
/// </summary>
/// <remarks>
/// <para>
/// The account row has one field for both. Failed sign-ins lock an account for a few minutes; an
/// administrator who locks an account writes an end a century away; there is no third kind, and no
/// column says which wrote it. So the length decides: a lock that ends within a day is a
/// suspension, anything longer a closure.
/// </para>
/// <para>
/// Why it matters: if a lockout counted as a closure, anybody who knows a member's sign-in address
/// could destroy that member's tokens for good with a few wrong passwords, and do it again whenever
/// they made new ones.
/// </para>
/// </remarks>
public static class GitAccountStandingRules
{
    /// <summary>The longest lock that is still a suspension.</summary>
    public static readonly TimeSpan LongestSuspension = TimeSpan.FromDays(1);

    public static GitAccountStanding Of(bool exists, DateTimeOffset? lockoutEnd, DateTimeOffset now)
    {
        if (!exists)
        {
            return GitAccountStanding.Closed;
        }

        if (lockoutEnd is not { } end || end <= now)
        {
            return GitAccountStanding.Open;
        }

        return end - now <= LongestSuspension ? GitAccountStanding.Suspended : GitAccountStanding.Closed;
    }
}
