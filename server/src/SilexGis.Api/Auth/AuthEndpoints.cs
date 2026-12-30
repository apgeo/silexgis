// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Auth;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Settings;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Identity;

namespace SilexGis.Api.Auth;

/// <summary>
/// Session and account endpoints. All anonymous by design (documented allow-list):
/// they establish the session the OIDC authorize flow relies on.
/// </summary>
public static class AuthEndpoints
{
    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").WithTags("Auth").AllowAnonymous().RequireRateLimiting("auth");

        auth.MapPost("/login", LoginAsync)
            .WithValidation<LoginRequest>()
            .WithSummary("Signs in with email + password, establishing the cookie session used by the OIDC authorize flow.");
        auth.MapPost("/logout", LogoutAsync)
            .WithSummary("Ends the cookie session.");
        auth.MapPost("/register", RegisterAsync)
            .WithValidation<RegisterRequest>()
            .WithSummary("Creates an account (enabled per installation via Auth:OpenRegistration). Returns 202 alike whether or not the address already has an account; its holder is mailed instead.");
        auth.MapPost("/password/forgot", ForgotPasswordAsync)
            .WithValidation<ForgotPasswordRequest>()
            .WithSummary("Requests a password-reset link by email. Returns 202 whether or not the address has an account.");
        auth.MapPost("/password/reset", ResetPasswordAsync)
            .WithValidation<ResetPasswordRequest>()
            .WithSummary("Resets the password using a reset token.");
        auth.MapPost("/email/confirm", ConfirmEmailAsync)
            .WithValidation<ConfirmEmailRequest>()
            .WithSummary("Confirms an account's address from the emailed link, without a session.");
        auth.MapPost("/email/resend", ResendConfirmationAsync)
            .WithValidation<ForgotPasswordRequest>()
            .WithSummary("Sends the address-confirmation message again. Returns 202 whether or not the address has an account.");

        return api;
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest request,
        HttpContext context,
        SignInManager<SilexGisUser> signInManager,
        UserManager<SilexGisUser> userManager,
        IAppSettingsService settings,
        IEmailDelivery emailDelivery,
        ISmsDelivery smsDelivery,
        CancellationToken ct)
    {
        var user = string.IsNullOrWhiteSpace(request.Email) ? null : await userManager.FindByEmailAsync(request.Email);
        if (user is null)
        {
            SpendAPasswordCheck(userManager, request.Password);
            return AuthProblem(StatusCodes.Status401Unauthorized, "auth.invalid_credentials", "Invalid email or password.");
        }

        // A failure from here on is a failed sign-in to this account, and the log says whose. An
        // address with no account behind it is never kept: it may be a mistyped stranger's.
        SilexGis.Api.ActivityLog.ActivityItems.ForAccount(context, user.Id);

        if (!await userManager.HasPasswordAsync(user))
        {
            // Identity answers an account without a password (external sign-in only, or an
            // invitation not yet taken up) without hashing anything — as fast as an unknown address
            // used to be, and now distinguishable from one.
            SpendAPasswordCheck(userManager, request.Password);
        }

        var result = await signInManager.PasswordSignInAsync(user, request.Password, isPersistent: true, lockoutOnFailure: true);
        if (result.IsLockedOut)
        {
            return AuthProblem(StatusCodes.Status401Unauthorized, "auth.locked_out", "Account temporarily locked after repeated failures.");
        }

        var policy = await settings.GetSecurityAsync(ct);
        var mailConfigured = await emailDelivery.IsConfiguredAsync(ct);

        // Only once the password has been accepted — either outright or by being held at the
        // second factor — so an unconfirmed address is never disclosed to someone guessing. And
        // only while mail can actually be sent: enforcing it with no mail server would lock out
        // every account that has no way to become confirmed.
        if ((result.Succeeded || result.RequiresTwoFactor)
            && policy.RequireConfirmedEmail && !user.EmailConfirmed && mailConfigured)
        {
            // PasswordSignInAsync has already established something — the session cookie, or the
            // partial one that carries the second-factor step. Neither may survive a refusal.
            await signInManager.SignOutAsync();
            return AuthProblem(
                StatusCodes.Status401Unauthorized,
                "auth.email_not_confirmed",
                "Confirm your email address before signing in.");
        }

        if (result.RequiresTwoFactor)
        {
            // The password was right and a second factor is due: this request either learns which
            // methods the account can use, or carries the code that finishes the sign-in.
            return await TwoFactorSignIn.AnswerAsync(
                signInManager, user, request.TwoFactorCode, request.TwoFactorMethod, policy, mailConfigured, smsDelivery, ct);
        }

        if (!result.Succeeded)
        {
            return AuthProblem(StatusCodes.Status401Unauthorized, "auth.invalid_credentials", "Invalid email or password.");
        }

        return TypedResults.Ok(new SessionDto(user.Id, user.Email!, user.DisplayName));
    }

    private static async Task<IResult> LogoutAsync(SignInManager<SilexGisUser> signInManager)
    {
        await signInManager.SignOutAsync();
        return TypedResults.NoContent();
    }

    private static async Task<IResult> RegisterAsync(
        RegisterRequest request,
        UserManager<SilexGisUser> userManager,
        IOptions<AuthOptions> options,
        IAppSettingsService settings,
        IMessageDispatcher dispatcher,
        IConfiguration configuration,
        SilexGisDbContext db,
        CancellationToken ct)
    {
        if (!options.Value.OpenRegistration)
        {
            return AuthProblem(StatusCodes.Status403Forbidden, "auth.registration_disabled", "Self-registration is disabled on this installation.");
        }

        var policy = await settings.GetSecurityAsync(ct);

        // Registration never says whether an address already has an account: that would let anyone
        // read the member list one address at a time. A taken address gets the same answer as a new
        // one, after the same password checks and the same slow hash, and its holder is mailed a way
        // back in instead of a second account being opened over theirs.
        if (await userManager.FindByEmailAsync(request.Email) is { } holder)
        {
            return await AnswerTakenAddressAsync(holder, request, userManager, policy, dispatcher, configuration, ct);
        }

        var user = new SilexGisUser
        {
            UserName = request.Email,
            Email = request.Email,
            DisplayName = request.DisplayName,
        };

        // The account, its default memberships and its roster entry commit together. Identity
        // saves the account on its own, so without one transaction a failure in the second save
        // left an account with no roster entry, and the retry was refused as a duplicate address.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        var result = await userManager.CreateAsync(user, request.Password);
        if (!result.Succeeded)
        {
            var refusals = result.Errors.Where(e => !IsDuplicate(e)).ToArray();
            if (refusals.Length > 0)
            {
                return IdentityProblem(refusals);
            }

            // Only the store's own duplicate check refused: a second registration of the address
            // that raced this one, or an address that is another account's sign-in name. Answered
            // like the lookup above; the password has already been checked and hashed by now.
            await transaction.RollbackAsync(ct);
            MessageResult? hint = null;
            if (policy.SendConfirmationOnRegistration
                && await userManager.FindByEmailAsync(request.Email) is { } raced)
            {
                var resetToken = await userManager.GeneratePasswordResetTokenAsync(raced);
                hint = await AccountMessages.SendAlreadyRegisteredAsync(dispatcher, configuration, raced, resetToken, ct);
            }

            return RegistrationAccepted(request.Email, policy, hint);
        }

        // Capabilities live in permission groups; a new account joins the installation's
        // default list (none by default — the implicit All Users membership and the
        // built-ins are a complete starting point). No global role is assigned: roles
        // survive only as the seed-time mapping for pre-existing accounts.
        await PermissionGroupSeeder.EnsureMembershipsAsync(
            db, user.Id, (await settings.GetNewAccountsAsync(ct)).GroupSlugs(), ct);

        CaverDirectory.CreateForNewAccount(db, user.Id, user.DisplayName, user.UserName, user.Email);
        AccountHistory.Stage(db, user.Id, user.Id, AuditActions.AccountRegistered, ("Email", null, user.Email));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        MessageResult? sent = null;
        if (policy.SendConfirmationOnRegistration)
        {
            var token = await userManager.GenerateEmailConfirmationTokenAsync(user);
            sent = await AccountMessages.SendEmailConfirmationAsync(dispatcher, configuration, user, token, ct);
        }

        return RegistrationAccepted(request.Email, policy, sent);
    }

    /// <summary>
    /// What registering an address that already has an account answers: exactly what a new address
    /// would. A password the policy refuses is refused in the same words; an accepted one is hashed
    /// and thrown away, so the answer takes the time a new account's hash takes; and the holder is
    /// mailed when a new address would have been mailed, so the answer's own report of a message
    /// sent does not differ either.
    /// </summary>
    private static async Task<IResult> AnswerTakenAddressAsync(
        SilexGisUser holder,
        RegisterRequest request,
        UserManager<SilexGisUser> userManager,
        SecuritySettings policy,
        IMessageDispatcher dispatcher,
        IConfiguration configuration,
        CancellationToken ct)
    {
        var probe = new SilexGisUser { UserName = request.Email, Email = request.Email, DisplayName = request.DisplayName };
        var refusals = new List<IdentityError>();
        foreach (var validator in userManager.PasswordValidators)
        {
            var checkedPassword = await validator.ValidateAsync(userManager, probe, request.Password);
            refusals.AddRange(checkedPassword.Errors);
        }

        if (refusals.Count > 0)
        {
            return IdentityProblem(refusals);
        }

        _ = userManager.PasswordHasher.HashPassword(probe, request.Password);

        MessageResult? sent = null;
        if (policy.SendConfirmationOnRegistration)
        {
            var token = await userManager.GeneratePasswordResetTokenAsync(holder);
            sent = await AccountMessages.SendAlreadyRegisteredAsync(dispatcher, configuration, holder, token, ct);
        }

        return RegistrationAccepted(request.Email, policy, sent);
    }

    private static IResult RegistrationAccepted(string email, SecuritySettings policy, MessageResult? sent) =>
        TypedResults.Accepted(
            (string?)null,
            new RegistrationDto(email, sent is { Sent: true, ChannelConfigured: true }, policy.RequireConfirmedEmail));

    private static bool IsDuplicate(IdentityError error) =>
        error.Code is nameof(IdentityErrorDescriber.DuplicateEmail) or nameof(IdentityErrorDescriber.DuplicateUserName);

    /// <summary>A hash made once, of a password nobody has, for <see cref="SpendAPasswordCheck"/> to verify against.</summary>
    private static string? unmatchedHash;

    /// <summary>
    /// Verifies the offered password against a hash no account holds, and throws the verdict away.
    /// A sign-in that finds no password to check would otherwise answer at once, while one that
    /// does spends the deliberately slow hash first — the words of the two refusals are the same,
    /// and the time they take would still say which addresses have accounts.
    /// </summary>
    private static void SpendAPasswordCheck(UserManager<SilexGisUser> userManager, string? password)
    {
        var probe = new SilexGisUser();
        var hash = unmatchedHash ??= userManager.PasswordHasher.HashPassword(probe, Guid.NewGuid().ToString("N"));
        _ = userManager.PasswordHasher.VerifyHashedPassword(probe, hash, password ?? string.Empty);
    }

    private static async Task<IResult> ForgotPasswordAsync(
        ForgotPasswordRequest request,
        UserManager<SilexGisUser> userManager,
        IMessageDispatcher dispatcher,
        IConfiguration configuration,
        CancellationToken ct)
    {
        // Always 202 — never reveal whether an account exists.
        if (!string.IsNullOrWhiteSpace(request.Email)
            && await userManager.FindByEmailAsync(request.Email) is { } user)
        {
            var token = await userManager.GeneratePasswordResetTokenAsync(user);
            await AccountMessages.SendPasswordResetAsync(dispatcher, configuration, user, token, ct);
        }

        return TypedResults.Accepted((string?)null);
    }

    private static async Task<IResult> ResetPasswordAsync(
        ResetPasswordRequest request,
        UserManager<SilexGisUser> userManager,
        IOpenIddictTokenManager issuedTokens,
        IOpenIddictAuthorizationManager grants,
        SilexGisDbContext db,
        TimeProvider clock,
        CancellationToken ct)
    {
        var user = string.IsNullOrWhiteSpace(request.Email) ? null : await userManager.FindByEmailAsync(request.Email);
        if (user is null)
        {
            return AuthProblem(StatusCodes.Status400BadRequest, "auth.reset_invalid", "The reset token is invalid or expired.");
        }

        // The reset path is the one an attacker holding a stolen mailbox would use, so it warns
        // exactly as the signed-in change does — and, like that one, queues the warning before the
        // change so the Identity store's own save commits both or neither. A rejected token never
        // reaches that save, so the tracked row is discarded with the request.
        // An account with no way in at all — no password and no linked provider — is an invitation
        // being taken up: choosing the first password is the holder's own act and there is nothing
        // to warn them about. An account that signs in through a provider still gets the warning,
        // because a password added to it through a stolen mailbox is a second way in.
        var takingUpInvitation = !await userManager.HasPasswordAsync(user)
            && (await userManager.GetLoginsAsync(user)).Count == 0;
        if (!takingUpInvitation)
        {
            NotificationQueue.Enqueue(
                db, user.Id, NotificationCategory.SecurityAlerts,
                MessageTemplateCatalog.NotifySecurityPasswordChanged,
                new Dictionary<string, string>());
        }

        AccountHistory.Stage(
            db, user.Id, user.Id, takingUpInvitation ? AuditActions.InvitationAccepted : AuditActions.PasswordReset);

        // The link reached this address and came back, which is the same proof a confirmation link
        // gives. Without it an invited member who has just chosen a password is refused at the first
        // sign-in where confirmed addresses are required, by a confirmation nobody ever sent them.
        // Set before the reset so the reset's own save carries it; a refused reset never saves.
        user.EmailConfirmed = true;

        var result = await userManager.ResetPasswordAsync(user, request.Token, request.NewPassword);
        if (!result.Succeeded)
        {
            // Identity checks the token before the new password, so a password error means the link
            // is still good: saying it had expired would send the person off for another one.
            var passwordErrors = result.Errors
                .Where(e => e.Code != nameof(IdentityErrorDescriber.InvalidToken))
                .Select(e => e.Description)
                .ToArray();
            return passwordErrors.Length > 0
                ? Results.Problem(
                    detail: "The new password was rejected.",
                    statusCode: StatusCodes.Status400BadRequest,
                    extensions: new Dictionary<string, object?>
                    {
                        ["code"] = "validation.failed",
                        ["errors"] = new Dictionary<string, string[]>
                        {
                            [nameof(ResetPasswordRequest.NewPassword)] = passwordErrors,
                        },
                    })
                : AuthProblem(StatusCodes.Status400BadRequest, "auth.reset_invalid", "The reset token is invalid or expired.");
        }

        // This is the path taken by somebody who has lost the device the sessions live on, so it is
        // the path where ending them matters most: whoever completes a reset is not going to be
        // able to sign the lost device out afterwards, and cannot list what it holds.
        await SessionRevocation.EndAllSessionsAsync(issuedTokens, grants, db, clock.GetUtcNow(), user.Id, request.RevokeAccessKeys, ct);

        return TypedResults.NoContent();
    }

    /// <summary>
    /// Confirms an address from the emailed link. Anonymous on purpose: the link is often opened on
    /// a device that has never signed in, and the token is the proof — requiring a session as well
    /// would only mean fewer confirmed addresses.
    /// </summary>
    private static async Task<IResult> ConfirmEmailAsync(
        ConfirmEmailRequest request, UserManager<SilexGisUser> userManager)
    {
        var user = await userManager.FindByIdAsync(request.UserId.ToString());
        if (user is null)
        {
            return AuthProblem(StatusCodes.Status400BadRequest, "auth.confirm_invalid", "The link is invalid or has expired.");
        }

        if (user.EmailConfirmed)
        {
            // Mail clients prefetch links and people click twice; a second confirmation is a
            // success, not an error to puzzle over.
            return TypedResults.NoContent();
        }

        var result = await userManager.ConfirmEmailAsync(user, request.Token);
        return result.Succeeded
            ? TypedResults.NoContent()
            : AuthProblem(StatusCodes.Status400BadRequest, "auth.confirm_invalid", "The link is invalid or has expired.");
    }

    private static async Task<IResult> ResendConfirmationAsync(
        ForgotPasswordRequest request,
        UserManager<SilexGisUser> userManager,
        IMessageDispatcher dispatcher,
        IConfiguration configuration,
        CancellationToken ct)
    {
        // Always 202, for the same reason the forgotten-password endpoint is: the response must
        // not say whether an address has an account, nor whether it has been confirmed.
        if (!string.IsNullOrWhiteSpace(request.Email)
            && await userManager.FindByEmailAsync(request.Email) is { EmailConfirmed: false } user)
        {
            var token = await userManager.GenerateEmailConfirmationTokenAsync(user);
            await AccountMessages.SendEmailConfirmationAsync(dispatcher, configuration, user, token, ct);
        }

        return TypedResults.Accepted((string?)null);
    }

    internal static IResult AuthProblem(
        int status, string code, string detail, Dictionary<string, object?>? extensions = null)
    {
        var payload = extensions ?? [];
        payload["code"] = code;
        return Results.Problem(detail: detail, statusCode: status, extensions: payload);
    }

    private static IResult IdentityProblem(IReadOnlyCollection<IdentityError> errors) =>
        Results.Problem(
            detail: string.Join(" ", errors.Select(e => e.Description)),
            statusCode: StatusCodes.Status400BadRequest,
            extensions: new Dictionary<string, object?>
            {
                ["code"] = "auth.registration_invalid",
                ["errors"] = errors.GroupBy(e => e.Code).ToDictionary(g => g.Key, g => g.First().Description),
            });
}

public sealed record LoginRequest(
    string Email, string Password, string? TwoFactorCode = null, TwoFactorMethod? TwoFactorMethod = null);

public sealed record RegisterRequest(string Email, string Password, string? DisplayName);

public sealed record ForgotPasswordRequest(string Email);

/// <param name="RevokeAccessKeys">Also revoke every personal access key of the account. Off unless
/// asked for: sessions end either way, and a key lives on a device the holder may still have.</param>
public sealed record ResetPasswordRequest(string Email, string Token, string NewPassword, bool RevokeAccessKeys = false);

public sealed record ConfirmEmailRequest(Guid UserId, string Token);

/// <summary>
/// Bounds shared by the anonymous account requests. JSON binding leaves an omitted member null even
/// where the record declares it required, and Identity's password hasher throws on a null password:
/// without these a known address with no password answered 500 while an unknown one answered 401,
/// which told an anonymous caller which addresses have accounts. The rules are presence and length
/// only — what makes a password or an address acceptable stays Identity's, so registration keeps
/// answering with Identity's own error codes.
/// </summary>
internal static class AuthRequestBounds
{
    /// <summary>The length of the address column Identity stores.</summary>
    public const int Email = 256;

    /// <summary>Far above any password a person types; a bound so the hasher is never fed megabytes.</summary>
    public const int Password = 1_024;

    /// <summary>Far above the data-protection tokens Identity mails.</summary>
    public const int Token = 4_096;

    /// <summary>A six-digit code or a prefixed recovery code, with room for spaces.</summary>
    public const int Code = 100;

    /// <summary>The length of the display-name column, the same bound the profile edit keeps.</summary>
    public const int DisplayName = 100;
}

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(AuthRequestBounds.Email);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(AuthRequestBounds.Password);
        RuleFor(x => x.TwoFactorCode).MaximumLength(AuthRequestBounds.Code);
    }
}

public sealed class RegisterRequestValidator : AbstractValidator<RegisterRequest>
{
    public RegisterRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(AuthRequestBounds.Email);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(AuthRequestBounds.Password);
        RuleFor(x => x.DisplayName).MaximumLength(AuthRequestBounds.DisplayName);
    }
}

public sealed class ForgotPasswordRequestValidator : AbstractValidator<ForgotPasswordRequest>
{
    // No presence rule: an empty address is answered like any address without an account.
    public ForgotPasswordRequestValidator() => RuleFor(x => x.Email).MaximumLength(AuthRequestBounds.Email);
}

public sealed class ResetPasswordRequestValidator : AbstractValidator<ResetPasswordRequest>
{
    public ResetPasswordRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(AuthRequestBounds.Email);
        RuleFor(x => x.Token).NotEmpty().MaximumLength(AuthRequestBounds.Token);
        RuleFor(x => x.NewPassword).NotEmpty().MaximumLength(AuthRequestBounds.Password);
    }
}

public sealed class ConfirmEmailRequestValidator : AbstractValidator<ConfirmEmailRequest>
{
    public ConfirmEmailRequestValidator()
    {
        RuleFor(x => x.UserId).NotEmpty();
        RuleFor(x => x.Token).NotEmpty().MaximumLength(AuthRequestBounds.Token);
    }
}

public sealed record SessionDto(Guid UserId, string Email, string? DisplayName);

/// <summary>
/// What registering answers, alike for a new address and one that already has an account: the
/// address as given, whether a message actually went to it (a confirmation for a new account, a
/// way back in for an existing holder), and whether signing in will require a confirmed address.
/// It names no account, because naming one would say which of the two it was.
/// </summary>
public sealed record RegistrationDto(string Email, bool MailSent, bool ConfirmationRequired);
