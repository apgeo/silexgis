// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using OpenIddict.Abstractions;
using SilexGis.Api.Auth;
using SilexGis.Domain.Activity;
using SilexGis.Infrastructure.Activity;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace SilexGis.Api.ActivityLog;

/// <summary>
/// How a request becomes an act in the activity log: who made it, from where as far as the
/// switches allow, and the hand-over to the writer. The capture of every request uses it, and so
/// do the few routes that report acts of their own — a page the browser opened, an error it saw.
/// </summary>
public sealed class ActivityRecorder(ActivitySwitches switches, ActivityQueue queue, ActivityVisitors visitors)
{
    /// <summary>The header a client names its own version in.</summary>
    public const string ClientVersionHeader = "X-SilexGis-Client-Version";

    /// <summary>The header the browser names its tab in, so two tabs of one sitting can be told apart.</summary>
    public const string TabHeader = "X-SilexGis-Tab";

    /// <summary>The tab a request names, when it names one.</summary>
    public static short? TabOf(HttpContext context) =>
        short.TryParse(context.Request.Headers[TabHeader], out var tab) ? tab : null;

    /// <summary>The switches in force on this node.</summary>
    public ActivitySwitchSet Switches => switches.Current;

    /// <summary>Hands an act to the writer; false when it was dropped.</summary>
    public bool Record(ActivityRecord record) => queue.Enqueue(record);

    public ActivityWho Who(HttpContext context)
    {
        if (ActivityItems.AccountOf(context) is { } account)
        {
            return new ActivityWho(UserId: account, SignInSession: ActivityItems.SignInSessionOf(context));
        }

        var user = context.User;
        if (user.Identity?.IsAuthenticated != true)
        {
            return new ActivityWho(VisitorKey: visitors.KeyFor(context));
        }

        return new ActivityWho(
            UserId: GuidOf(user.FindFirstValue(Claims.Subject) ?? user.FindFirstValue(ClaimTypes.NameIdentifier)),
            SignInSession: GuidOf(user.GetAuthorizationId()),
            AccessKeyId: GuidOf(user.FindFirstValue(AccessKeySchemes.KeyIdClaim)));
    }

    public ActivityWhere Where(HttpContext context, ActivitySwitchSet set)
    {
        var request = context.Request;
        var ip = set.NetworkAddress ? context.Connection.RemoteIpAddress : null;
        if (ip is { IsIPv4MappedToIPv6: true }) ip = ip.MapToIPv4();

        // The shared visitor of a crowded address is one sitting; what each request says about its
        // browser would otherwise make it as many as whoever is asking cares to invent.
        if (context.User.Identity?.IsAuthenticated != true && visitors.IsCrowd(visitors.KeyFor(context)))
        {
            return new ActivityWhere(ActivityClient.Web, ip);
        }

        var agent = set.BrowserDetails ? UserAgentReader.Read(request.Headers.UserAgent) : null;
        return new ActivityWhere(
            ClientOf(context.User, ActivityItems.ClientIdOf(context)),
            ip,
            agent?.Browser,
            agent?.BrowserVersion,
            agent?.Os,
            agent?.DeviceClass,
            set.AppVersion ? NullIfEmpty(request.Headers[ClientVersionHeader].ToString()) : null,
            set.BrowserDetails ? FirstLanguage(request.Headers.AcceptLanguage.ToString()) : null);
    }

    private static ActivityClient ClientOf(ClaimsPrincipal user, string? marked)
    {
        if (user.HasClaim(c => c.Type == AccessKeySchemes.KeyIdClaim)) return ActivityClient.AccessKey;
        var client = marked ?? user.FindFirstValue(Claims.ClientId) ?? user.FindFirstValue(Claims.Private.Presenter);
        return client switch
        {
            null or IdentitySeeder.SpaClientId => ActivityClient.Web,
            IdentitySeeder.SpeleoLocClientId => ActivityClient.SpeleoLoc,
            _ => ActivityClient.Other,
        };
    }

    public static Guid? TraceIdOf(HttpContext context) =>
        context.Features.Get<IHttpActivityFeature>()?.Activity is { } activity
        && activity.TraceId != default
        && Guid.TryParseExact(activity.TraceId.ToHexString(), "N", out var id) ? id : null;

    private static Guid? GuidOf(string? text) => Guid.TryParse(text, out var id) ? id : null;

    private static string? NullIfEmpty(string text) => text.Length == 0 ? null : text;

    private static string? FirstLanguage(string header)
    {
        var first = header.Split(',', 2)[0].Split(';', 2)[0].Trim();
        return first.Length == 0 ? null : first;
    }
}
