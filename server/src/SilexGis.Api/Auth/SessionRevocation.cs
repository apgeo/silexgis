// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Auth;

/// <summary>
/// Ends every session an account holds that could outlive the credential it was obtained with.
/// </summary>
/// <remarks>
/// Changing or resetting a password is the one action available to someone whose device has been
/// lost or whose account has been taken, and until this existed it ended nothing: an access token
/// carries no security stamp to compare against, and the token exchange looks the account up by
/// subject without asking when the credential behind it was last changed. So a credential handed to
/// a device outlived the password it was obtained with for as long as its refresh window ran —
/// weeks, on a client that keeps one across time offline.
/// <para>
/// The rule is deliberately account-wide rather than confined to one client or one device: the
/// person acting cannot see what sessions exist, cannot name the device that was taken, and is
/// acting precisely because they no longer control it. Signing back in on the devices that were
/// never lost is a small cost paid on an action nobody performs casually.
/// </para>
/// <para>
/// Both stores are cleared. Tokens are what a client presents; an authorization is the grant they
/// hang off, and one left valid is a standing permission to be issued more.
/// </para>
/// <para>
/// It takes effect on the next request: an access token already in a client's hands is looked up in
/// the token store every time it is presented, so revoking its row refuses it at once. Nor can a
/// new one be minted, because the refresh tokens are revoked here and the browser session that
/// could authorize a fresh one is refused by the rotated security stamp. What was already handed
/// out under an address of its own, such as a signed download link, is not a sign-in and runs out
/// by itself.
/// </para>
/// <para>
/// Personal access keys are revoked here when the caller asks for it, and are refused as promptly:
/// a key too is looked up on every request, so the stamp written here refuses it on the device's
/// very next call. Whether they go is the account holder's choice on a password change or reset, and
/// off unless chosen: a caver changes a password for many reasons besides a lost phone, and a
/// key quietly withdrawn from a phone that was never lost stops its uploads in the field with
/// nothing on the phone to say why. Someone who has lost a device ticks the box, or withdraws
/// that one key from the keys page. An administrator's reset of an account's second factor keeps
/// revoking them unconditionally — it is the recovery path for an account somebody else may hold.
/// Each key is stamped through a tracked save so that its revocation is in the change history
/// like one made by hand.
/// </para>
/// </remarks>
internal static class SessionRevocation
{
    /// <summary>
    /// Stops the access tokens an account holds while leaving what renews them in place, for an
    /// administrator's lock.
    /// </summary>
    /// <remarks>
    /// A lock suspends an account rather than ending its sign-ins: while it lasts no token can be
    /// renewed, because the exchange refuses a locked account, and when it is lifted the same
    /// refresh token works again, so a phone in the field does not lose its sign-in to a lock that
    /// was a mistake. Only the tokens already issued need stopping here. Not called for the lock
    /// that failed passwords bring about: anybody who knows an address can cause that one, and it
    /// must not let them interrupt the work of the person who is properly signed in.
    /// </remarks>
    public static async Task SuspendSessionsAsync(
        IOpenIddictTokenManager tokens, Guid accountId, CancellationToken ct) =>
        await tokens.RevokeAsync(
            subject: accountId.ToString(),
            client: null,
            status: OpenIddictConstants.Statuses.Valid,
            type: OpenIddictConstants.TokenTypeIdentifiers.AccessToken,
            ct);

    public static async Task EndAllSessionsAsync(
        IOpenIddictTokenManager tokens,
        IOpenIddictAuthorizationManager authorizations,
        SilexGisDbContext db,
        DateTimeOffset now,
        Guid accountId,
        bool revokeAccessKeys,
        CancellationToken ct)
    {
        var subject = accountId.ToString();

        await tokens.RevokeBySubjectAsync(subject, ct);
        await authorizations.RevokeBySubjectAsync(subject, ct);
        if (!revokeAccessKeys)
        {
            return;
        }

        var keys = await db.ApiAccessKeys
            .Where(k => k.UserId == accountId && k.RevokedAt == null)
            .ToListAsync(ct);
        if (keys.Count > 0)
        {
            foreach (var key in keys)
            {
                key.RevokedAt = now;
            }

            await db.SaveChangesAsync(ct);
        }
    }
}
