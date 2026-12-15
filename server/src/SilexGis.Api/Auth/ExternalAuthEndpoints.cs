// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Activity;
using SilexGis.Infrastructure.Identity;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Auth;

/// <summary>
/// External-login federation surface. The redirect flow mirrors password login: the
/// provider callback establishes the Identity cookie session, then the browser resumes the
/// OIDC authorize URL it came from (returnUrl) so the SPA still receives locally-issued
/// tokens. Linking/unlinking manage a signed-in account's external identities.
/// </summary>
public static class ExternalAuthEndpoints
{
    public static RouteGroupBuilder MapExternalAuthEndpoints(this RouteGroupBuilder api)
    {
        var pub = api.MapGroup("/auth").WithTags("Auth").AllowAnonymous();

        pub.MapGet("/config", Config)
            .WithSummary("Public sign-in configuration: open registration, external-only flag, provider buttons.");
        pub.MapGet("/external/{provider}", StartAsync)
            .RequireRateLimiting("auth")
            .WithSummary("Begins an external sign-in (or account link with ?mode=link); redirects to the provider.");
        pub.MapGet("/external/{provider}/callback", CallbackAsync)
            .WithSummary("Provider return: federates the identity into a local account, then resumes the sign-in flow.");

        var me = api.MapGroup("/me/external-logins").WithTags("Me");
        me.MapGet("/", ListLoginsAsync).WithSummary("External providers linked to the caller's account.");
        me.MapDelete("/{provider}", UnlinkAsync).WithSummary("Removes a linked external provider.");

        return api;
    }

    private static Ok<AuthConfigDto> Config(
        IOptions<AuthOptions> options, IOptions<TestLoginOptions> testLogins, ActivitySwitches activity)
    {
        var value = options.Value;
        var providers = value.ExternalProviders
            .Where(p => !string.IsNullOrWhiteSpace(p.Name))
            .Select(p => new ExternalProviderInfo(
                p.Name, string.IsNullOrWhiteSpace(p.DisplayName) ? p.Name : p.DisplayName))
            .ToArray();

        // ExternalOnly hides the password form only when a provider actually exists, so an
        // installation can never lock itself out by flipping the flag with no provider set.
        var externalOnly = value.ExternalOnly && providers.Length > 0;

        // A test installation announces its demo accounts to whoever reaches the sign-in page.
        // The disclosure is deliberate — the switch guarding it defaults off, and enabling it
        // hands the administrator login to the whole internet, which is what a throwaway test
        // instance wants and nothing else does.
        var demo = testLogins.Value.Enabled
            ? TestLoginSeeder.Accounts
                .Select(a => new TestLoginInfo(a.Email, testLogins.Value.Password, a.Kind))
                .ToArray()
            : null;
        // People are told before they sign in when the installation keeps more about them than the
        // Basic profile does — what, and for how long.
        var switches = activity.Current;
        var kept = switches.KeptBeyondBasic();
        var notice = kept.Count > 0 ? new ActivityNoticeDto(kept, switches.LongestKeptDays()) : null;
        return TypedResults.Ok(new AuthConfigDto(value.OpenRegistration, externalOnly, providers, demo, notice));
    }

    private static async Task<IResult> StartAsync(
        string provider,
        HttpContext http,
        string? returnUrl,
        string? mode,
        IOptions<AuthOptions> options,
        UserManager<SilexGisUser> userManager,
        SignInManager<SilexGisUser> signInManager)
    {
        if (Find(options.Value, provider) is null)
        {
            return ApiProblems.BadRequest("auth.external_provider_unknown", "Unknown external provider.");
        }

        var safeReturn = SafeLocalPath(returnUrl);
        var callback = $"/api/v1/auth/external/{provider}/callback";

        AuthenticationProperties properties;
        if (string.Equals(mode, "link", StringComparison.OrdinalIgnoreCase))
        {
            // Linking binds a provider to the signed-in account — require the cookie session
            // and pin the link to that user id (verified again on callback).
            var session = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
            var userId = session.Succeeded ? userManager.GetUserId(session.Principal!) : null;
            if (userId is null)
            {
                return TypedResults.Unauthorized();
            }

            properties = signInManager.ConfigureExternalAuthenticationProperties(provider, callback, userId);
        }
        else
        {
            properties = signInManager.ConfigureExternalAuthenticationProperties(provider, callback);
        }

        properties.Items["returnUrl"] = safeReturn;
        return Results.Challenge(properties, [provider]);
    }

    private static async Task<IResult> CallbackAsync(
        string provider,
        HttpContext http,
        IOptions<AuthOptions> options,
        UserManager<SilexGisUser> userManager,
        SignInManager<SilexGisUser> signInManager,
        ExternalAuthService externalAuth)
    {
        var config = Find(options.Value, provider);
        if (config is null)
        {
            return Failed(http, "auth.external_provider_unknown");
        }

        var info = await signInManager.GetExternalLoginInfoAsync();
        if (info is null)
        {
            return Failed(http, "auth.external_failed");
        }

        var items = info.AuthenticationProperties?.Items ?? new Dictionary<string, string?>();
        var returnUrl = SafeLocalPath(items.TryGetValue("returnUrl", out var stored) ? stored : null);
        var linkUserId = items.TryGetValue("XsrfId", out var xsrf) ? xsrf : null;

        // The transient external cookie has done its job; drop it regardless of outcome.
        await http.SignOutAsync(IdentityConstants.ExternalScheme);

        if (linkUserId is not null)
        {
            return await LinkAsync(http, userManager, info, config, linkUserId, returnUrl);
        }

        var federation = await externalAuth.FederateAsync(info.LoginProvider, info.ProviderKey, info.Principal, config);
        if (federation.User is null)
        {
            SilexGis.Api.ActivityLog.ActivityItems.Mark(
                http, SilexGis.Domain.Activity.ActivityKind.SignInFailed, problemCode: federation.ErrorCode);
            return Results.Redirect($"/login?error={federation.ErrorCode}");
        }

        // Signed in through the login just matched rather than straight into the account, so that
        // Identity applies the rules it applies after a password: an account with a second factor
        // is held at the half-finished sign-in instead of being let in, and a locked-out account
        // is refused. The provider proves who the person is at the provider; it says nothing about
        // the second factor this installation asks of the account.
        var signIn = await signInManager.ExternalLoginSignInAsync(
            info.LoginProvider, info.ProviderKey, isPersistent: true, bypassTwoFactor: false);
        if (signIn.Succeeded)
        {
            return Results.Redirect(returnUrl);
        }

        if (signIn.RequiresTwoFactor)
        {
            // The sign-in page asks for the code and then resumes the same flow a password sign-in
            // would have resumed.
            return Results.Redirect(Append("/login?mfa=required", "returnUrl", returnUrl));
        }

        var refusal = signIn.IsLockedOut ? "auth.locked_out" : "auth.external_not_allowed";
        SilexGis.Api.ActivityLog.ActivityItems.Mark(
            http, SilexGis.Domain.Activity.ActivityKind.SignInFailed, federation.User.Id, problemCode: refusal);
        return Results.Redirect($"/login?error={refusal}");
    }

    // A sign-in through a provider that ends on the sign-in page with an error is a failed one;
    // the redirect alone does not say so.
    private static IResult Failed(HttpContext http, string code)
    {
        SilexGis.Api.ActivityLog.ActivityItems.Mark(http, SilexGis.Domain.Activity.ActivityKind.SignInFailed, problemCode: code);
        return Results.Redirect($"/login?error={code}");
    }

    private static async Task<IResult> LinkAsync(
        HttpContext http,
        UserManager<SilexGisUser> userManager,
        ExternalLoginInfo info,
        ExternalProviderOptions config,
        string linkUserId,
        string returnUrl)
    {
        // Re-verify the current session owns the link so a forged callback cannot bind an
        // attacker's provider account to a victim's session.
        var session = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        var currentId = session.Succeeded ? userManager.GetUserId(session.Principal!) : null;
        if (currentId is null || !string.Equals(currentId, linkUserId, StringComparison.Ordinal))
        {
            return Results.Redirect(Append(returnUrl, "linkError", "auth.external_link_denied"));
        }

        var user = await userManager.FindByIdAsync(linkUserId);
        if (user is null)
        {
            return Results.Redirect(Append(returnUrl, "linkError", "auth.external_link_denied"));
        }

        // The request's own context, the one the user store saves through, so the link's save
        // carries the row.
        var db = http.RequestServices.GetRequiredService<SilexGisDbContext>();
        AccountHistory.Stage(db, user.Id, user.Id, AuditActions.ExternalLoginLinked, ("Provider", null, config.Name));
        var result = await userManager.AddLoginAsync(
            user, new UserLoginInfo(info.LoginProvider, info.ProviderKey, config.DisplayName));
        return result.Succeeded
            ? Results.Redirect(Append(returnUrl, "linked", config.Name))
            : Results.Redirect(Append(returnUrl, "linkError", "auth.external_already_linked"));
    }

    private static async Task<Results<Ok<ExternalLoginsDto>, UnauthorizedHttpResult>> ListLoginsAsync(
        ClaimsPrincipal principal, UserManager<SilexGisUser> userManager)
    {
        var user = await userManager.GetUserAsync(principal);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        var logins = await userManager.GetLoginsAsync(user);
        var hasPassword = await userManager.HasPasswordAsync(user);
        return TypedResults.Ok(new ExternalLoginsDto(
            [.. logins.Select(l => new ExternalLoginDto(l.LoginProvider, l.ProviderDisplayName ?? l.LoginProvider))],
            hasPassword));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> UnlinkAsync(
        string provider, ClaimsPrincipal principal, UserManager<SilexGisUser> userManager, SilexGisDbContext db)
    {
        var user = await userManager.GetUserAsync(principal);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        var logins = await userManager.GetLoginsAsync(user);
        var target = logins.FirstOrDefault(l => l.LoginProvider == provider);
        if (target is null)
        {
            return ApiProblems.NotFound("auth.external_not_linked");
        }

        // Never strip the last sign-in method from a passwordless account.
        if (!await userManager.HasPasswordAsync(user) && logins.Count <= 1)
        {
            return ApiProblems.BadRequest(
                "auth.external_last_login", "Set a password before removing your only sign-in method.");
        }

        AccountHistory.Stage(db, user.Id, user.Id, AuditActions.ExternalLoginUnlinked, ("Provider", target.LoginProvider, null));
        var result = await userManager.RemoveLoginAsync(user, target.LoginProvider, target.ProviderKey);
        return result.Succeeded
            ? TypedResults.NoContent()
            : ApiProblems.BadRequest("auth.external_unlink_failed");
    }

    private static ExternalProviderOptions? Find(AuthOptions options, string provider) =>
        options.ExternalProviders.FirstOrDefault(
            p => string.Equals(p.Name, provider, StringComparison.Ordinal));

    /// <summary>Accepts only same-site absolute paths; anything else falls back to the app root.</summary>
    /// <remarks>
    /// The value goes into a Location header unchanged, so what matters is how a browser reads it,
    /// not how .NET would: a browser deletes tabs and line breaks anywhere in an address and reads
    /// a backslash as a slash, which turns "/&lt;tab&gt;/evil.example" or "/\evil.example" into the
    /// other-site address "//evil.example". So no control character and no backslash anywhere (a
    /// path this application builds has neither), and no second slash straight after the first.
    /// </remarks>
    private static string SafeLocalPath(string? url)
    {
        if (string.IsNullOrEmpty(url) || url[0] != '/'
            || url.StartsWith("//", StringComparison.Ordinal)
            || url.Any(c => char.IsControl(c) || c == '\\'))
        {
            return "/";
        }

        return url;
    }

    private static string Append(string url, string key, string value)
    {
        var separator = url.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        return $"{url}{separator}{Uri.EscapeDataString(key)}={Uri.EscapeDataString(value)}";
    }
}

public sealed record AuthConfigDto(
    bool OpenRegistration,
    bool ExternalOnly,
    IReadOnlyList<ExternalProviderInfo> Providers,
    IReadOnlyList<TestLoginInfo>? TestLogins = null,
    ActivityNoticeDto? ActivityNotice = null);

/// <summary>
/// What the activity log keeps about people beyond its Basic profile (switch names), and the longest
/// it keeps anything about a person: said on the sign-in page. Absent when nothing beyond Basic is kept.
/// </summary>
public sealed record ActivityNoticeDto(IReadOnlyList<string> Kept, int KeepDays);

public sealed record ExternalProviderInfo(string Name, string DisplayName);

/// <summary>A demo account a test installation shows on its sign-in page — credentials included,
/// because handing them out is the point. Role is a stable lowercase kind
/// (administrator/editor/viewer) the client translates and explains.</summary>
public sealed record TestLoginInfo(string Email, string Password, string Role);

public sealed record ExternalLoginsDto(IReadOnlyList<ExternalLoginDto> Logins, bool HasPassword);

public sealed record ExternalLoginDto(string Provider, string DisplayName);
