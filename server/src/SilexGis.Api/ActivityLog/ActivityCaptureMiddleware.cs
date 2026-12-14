// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing.Patterns;
using OpenIddict.Abstractions;
using SilexGis.Api.Auth;
using SilexGis.Api.Common;
using SilexGis.Api.Diagnostics;
using SilexGis.Domain;
using SilexGis.Domain.Activity;
using SilexGis.Infrastructure.Activity;
using static OpenIddict.Abstractions.OpenIddictConstants;
using ActivityKind = SilexGis.Domain.Activity.ActivityKind;

namespace SilexGis.Api.ActivityLog;

/// <summary>Keys of <see cref="HttpContext.Items"/> the activity log reads, and the marks a handler leaves there.</summary>
public static class ActivityItems
{
    /// <summary>The stable code of the problem the request was answered with.</summary>
    public const string ProblemCode = "SilexGis.Activity.ProblemCode";

    private const string Kind = "SilexGis.Activity.Kind";
    private const string Account = "SilexGis.Activity.Account";
    private const string SignInSession = "SilexGis.Activity.SignInSession";
    private const string ClientId = "SilexGis.Activity.ClientId";
    private const string Operation = "SilexGis.Activity.Operation";

    /// <summary>
    /// Says what a request was when its route and its answer cannot: a sign-in is a token
    /// exchange that worked, a failed one is a redirect. The account and the sign-in are given
    /// where the request's own principal does not hold them yet, or no longer does.
    /// </summary>
    public static void Mark(
        HttpContext context, ActivityKind kind, Guid? account = null, string? signInSession = null,
        string? problemCode = null, string? clientId = null, string? operation = null)
    {
        context.Items[Kind] = kind;
        if (account is not null) context.Items[Account] = account;
        if (Guid.TryParse(signInSession, out var session)) context.Items[SignInSession] = session;
        if (problemCode is not null) context.Items[ProblemCode] = problemCode;
        if (clientId is not null) context.Items[ClientId] = clientId;
        if (operation is not null) context.Items[Operation] = operation;
    }

    /// <summary>Names the account a request acted for before it is signed in, without marking what it was.</summary>
    public static void ForAccount(HttpContext context, Guid account) => context.Items[Account] = account;

    internal static ActivityKind? KindOf(HttpContext context) => context.Items[Kind] as ActivityKind?;

    internal static Guid? AccountOf(HttpContext context) => context.Items[Account] as Guid?;

    internal static Guid? SignInSessionOf(HttpContext context) => context.Items[SignInSession] as Guid?;

    internal static string? ClientIdOf(HttpContext context) => context.Items[ClientId] as string;

    internal static string? OperationOf(HttpContext context) => context.Items[Operation] as string;
}

/// <summary>
/// Keeps one row per act a request was: what was done, to which record, by whom, from where, how
/// it ended and which change set it wrote. Reads what the request already holds when it is over;
/// costs one field read when the log is off and never touches the database on the request's path.
/// </summary>
/// <remarks>
/// Placed outside the exception handler and the status pages so the answer it sees is the one
/// the caller got, a failure's 500 included. Nothing it does may fail the request: what goes
/// wrong here is logged and the act is not kept.
/// </remarks>
public sealed partial class ActivityCaptureMiddleware(
    RequestDelegate next,
    ActivitySwitches switches,
    ActivityQueue queue,
    ActivityVisitors visitors,
    TimeProvider time,
    ILogger<ActivityCaptureMiddleware> logger)
{
    /// <summary>The header a client names its own version in.</summary>
    public const string ClientVersionHeader = "X-SilexGis-Client-Version";

    /// <summary>The header the browser names its tab in, so two tabs of one sitting can be told apart.</summary>
    public const string TabHeader = "X-SilexGis-Tab";

    // A visit is kept once per visitor and link within this long; a calendar asks for its feed
    // every hour or so, and one row a day says all there is to say about that.
    private static readonly TimeSpan VisitWindow = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan FeedWindow = TimeSpan.FromDays(1);

    private readonly ConcurrentDictionary<Endpoint, RouteFacts?> routes = new();
    private readonly ConcurrentDictionary<(ActivityWho Who, string Operation, Guid? Id, string? Key), DateTimeOffset> visits = new();

    public async Task InvokeAsync(HttpContext context)
    {
        var set = switches.Current;
        if (!set.Any)
        {
            await next(context);
            return;
        }

        var at = time.GetUtcNow();
        var started = Stopwatch.GetTimestamp();
        try
        {
            await next(context);
        }
        finally
        {
            try
            {
                Capture(context, set, at, Stopwatch.GetElapsedTime(started));
            }
            catch (Exception e)
            {
                LogCaptureFailed(logger, e);
            }
        }
    }

    private void Capture(HttpContext context, ActivitySwitchSet set, DateTimeOffset at, TimeSpan elapsed)
    {
        var marked = ActivityItems.KindOf(context);
        var route = context.GetEndpoint() is { } endpoint ? routes.GetOrAdd(endpoint, RouteFacts.Of) : null;

        // A request outside the API is kept only when something marked it: the sign-out the token
        // server answers on its own, without a route of the application's.
        if (route is null && marked is null) return;

        var method = context.Request.Method;
        var operation = ActivityItems.OperationOf(context) ?? route?.OperationFor(method) ?? context.Request.Path.Value ?? "/";
        var status = context.Response.StatusCode;
        var (targetId, targetKey) = route?.TargetOf(context, status) ?? (null, null);

        // A read of one record that was given a protected place exactly. Lists and map tiles name
        // no record in their address and are left out: panning a map is not reading a cave.
        var routeClass = ActivityRoutes.ClassOf(operation, method);
        if (routeClass == ActivityRouteClass.Read && targetId is not null
            && context.RequestServices.GetService<ProtectedExactReads>() is { Count: > 0 })
        {
            routeClass = ActivityRouteClass.Sensitive;
        }

        if (Decide(routeClass, status, set, marked) is not { } kind)
        {
            return;
        }

        var who = Who(context);
        if (kind == ActivityKind.Visit && SeenLately(who, operation, targetId, targetKey, at))
        {
            return;
        }

        queue.Enqueue(new ActivityRecord(at, who, Where(context, set), kind, operation)
        {
            Tab = short.TryParse(context.Request.Headers[TabHeader], out var tab) ? tab : null,
            TargetType = route?.TargetType,
            TargetId = targetId,
            TargetKey = targetKey,
            Status = (short)status,
            ProblemCode = context.Items[ActivityItems.ProblemCode] as string,
            DurationMs = (int)Math.Min(elapsed.TotalMilliseconds, int.MaxValue),
            TraceId = TraceIdOf(context),
            ChangeSetId = context.RequestServices.GetService<IChangeContext>()?.WrittenChangeSetId,
        });
    }

    /// <summary>
    /// The operation names the activity log gives an endpoint's acts, one per method; empty for
    /// an endpoint outside the API. A name starting with '/' is the address standing in for a
    /// handler with no name of its own.
    /// </summary>
    public static IEnumerable<string> OperationNamesOf(Endpoint endpoint) =>
        RouteFacts.Of(endpoint) is not { } route ? []
        : (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Select(route.OperationFor);

    /// <summary>Whether an act is kept, and as what, from its route's class, its answer and the switches.</summary>
    public static ActivityKind? Decide(
        ActivityRouteClass routeClass, int status, ActivitySwitchSet set, ActivityKind? marked = null)
    {
        // A handler's mark is its word for what the request was; the switches still decide.
        if (marked is { } kind) return Allowed(kind, set) ? kind : null;

        if (routeClass is ActivityRouteClass.Noise or ActivityRouteClass.SignIn) return null;
        if (routeClass is ActivityRouteClass.SignInAttempt && status is >= 400 and < 500)
        {
            return set.SignIns ? ActivityKind.SignInFailed : null;
        }

        // A failure of the installation is kept whatever the route: it is rare, and it is exactly
        // what the reference on an error page is for.
        if (status >= 500) return ActivityKind.Failed;

        // Refused for want of permission or for going too fast; not for want of a sign-in, which
        // is every expired session's first request, nor for a record that is not there.
        if (status is StatusCodes.Status403Forbidden or StatusCodes.Status429TooManyRequests)
        {
            return set.RefusedAttempts ? ActivityKind.Refused : null;
        }

        if (status == StatusCodes.Status401Unauthorized) return null;

        return routeClass switch
        {
            ActivityRouteClass.Changing when set.ChangingActions =>
                status < 400 ? ActivityKind.Action : ActivityKind.Failed,
            ActivityRouteClass.Export when set.Exports && status < 400 => ActivityKind.Export,
            ActivityRouteClass.Sensitive when set.SensitiveReads && status < 400 => ActivityKind.SensitiveRead,
            ActivityRouteClass.Visit when set.AnonymousVisits && status < 400 => ActivityKind.Visit,
            _ => null,
        };
    }

    private static bool Allowed(ActivityKind kind, ActivitySwitchSet set) => kind switch
    {
        ActivityKind.SignedIn or ActivityKind.SignInFailed or ActivityKind.SignedOut => set.SignIns,
        ActivityKind.Action => set.ChangingActions,
        ActivityKind.Export => set.Exports,
        ActivityKind.Refused => set.RefusedAttempts,
        ActivityKind.SensitiveRead => set.SensitiveReads,
        ActivityKind.Visit => set.AnonymousVisits,
        ActivityKind.Search => set.SearchWords,
        _ => set.Any,
    };

    private bool SeenLately(ActivityWho who, string operation, Guid? id, string? key, DateTimeOffset at)
    {
        var window = operation == "calendarFeedGet" ? FeedWindow : VisitWindow;
        var seen = (who, operation, id, key);
        if (visits.TryGetValue(seen, out var last) && at - last < window) return true;
        visits[seen] = at;

        // Kept small: what is older than the longest window can no longer hold a visit back.
        if (visits.Count > 20_000)
        {
            foreach (var old in visits.Where(v => at - v.Value > FeedWindow).Select(v => v.Key).ToList())
            {
                visits.TryRemove(old, out _);
            }
        }

        return false;
    }

    private ActivityWho Who(HttpContext context)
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

    private static ActivityWhere Where(HttpContext context, ActivitySwitchSet set)
    {
        var request = context.Request;
        var ip = set.NetworkAddress ? context.Connection.RemoteIpAddress : null;
        if (ip is { IsIPv4MappedToIPv6: true }) ip = ip.MapToIPv4();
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

    private static Guid? TraceIdOf(HttpContext context) =>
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Activity log: an act could not be read from its request")]
    private static partial void LogCaptureFailed(ILogger logger, Exception e);

    /// <summary>What a route says about the acts made through it, worked out once per route.</summary>
    private sealed class RouteFacts
    {
        private readonly string operation;
        private readonly bool namedPerMethod;
        private readonly string[] parameters;

        private RouteFacts(string operation, bool namedPerMethod, string? targetType, string[] parameters)
        {
            this.operation = operation;
            this.namedPerMethod = namedPerMethod;
            this.parameters = parameters;
            TargetType = targetType;
        }

        /// <summary>The first word of the address after the version: <c>caves</c>, <c>trip-logs</c>.</summary>
        public string? TargetType { get; }

        /// <summary>The facts of an API route, or null for anything else the host serves.</summary>
        public static RouteFacts? Of(Endpoint endpoint)
        {
            if (endpoint is not RouteEndpoint { RoutePattern: var pattern }) return null;
            var raw = pattern.RawText ?? string.Empty;
            var underApi = raw.StartsWith("/api/v1/", StringComparison.Ordinal);
            if (!underApi && !raw.StartsWith("/connect/", StringComparison.Ordinal)) return null;

            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
            var name = endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName;
            var named = name ?? (endpoint.Metadata.GetMetadata<MethodInfo>() is { } handler
                ? OperationNameTransformer.NameOf(handler) : null);
            var targetType = underApi && pattern.PathSegments.Count > 2
                && pattern.PathSegments[2].Parts is [RoutePatternLiteralPart literal]
                ? literal.Content : null;
            return new RouteFacts(
                named ?? raw,
                name is null && named is not null && methods is { Count: > 1 },
                targetType,
                pattern.Parameters.Select(p => p.Name).ToArray());
        }

        /// <summary>The operation's name as the API description gives it, the method added where it does.</summary>
        public string OperationFor(string method) =>
            namedPerMethod ? operation + char.ToUpperInvariant(method[0]) + method[1..].ToLowerInvariant() : operation;

        /// <summary>
        /// The record acted on: the first id in the address, or for a creation the one the answer
        /// points at; a key that is not an id is kept as it is, and a credential only as its handle.
        /// </summary>
        public (Guid? Id, string? Key) TargetOf(HttpContext context, int status)
        {
            Guid? id = null;
            string? key = null;
            foreach (var parameter in parameters)
            {
                if (context.Request.RouteValues[parameter] is not string value) continue;
                if (id is null && Guid.TryParse(value, out var parsed))
                {
                    id = parsed;
                }
                else if (key is null)
                {
                    key = parameter.Contains("token", StringComparison.OrdinalIgnoreCase)
                        || parameter.Equals("code", StringComparison.OrdinalIgnoreCase)
                        ? CredentialUrlScrubber.HandleOf(value)
                        : value;
                }
            }

            if (id is null && status == StatusCodes.Status201Created
                && context.Response.Headers.Location.ToString() is { Length: > 0 } location
                && Guid.TryParse(location.TrimEnd('/').Split('/')[^1], out var created))
            {
                id = created;
            }

            return (id, key);
        }
    }
}
