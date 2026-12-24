// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines.Events;

/// <summary>How an attempt to send a message failed when no answer's status says it.</summary>
public enum WebhookFailure
{
    /// <summary>An answer came; its status says how it went.</summary>
    None = 0,

    /// <summary>No whole answer within the time-out.</summary>
    Timeout,

    /// <summary>The connection was refused or reset.</summary>
    Connect,

    /// <summary>The name did not resolve.</summary>
    Dns,

    /// <summary>The name resolved to an address inside the server's own network.</summary>
    AddressInternal,

    /// <summary>The secure connection could not be made.</summary>
    Tls,
}

/// <summary>Where a delivery goes after one attempt.</summary>
public enum WebhookAttemptEnd
{
    /// <summary>The address took it.</summary>
    Delivered,

    /// <summary>Waiting again for its next turn on the ladder.</summary>
    Again,

    /// <summary>Given up.</summary>
    Dead,
}

/// <summary>What one attempt makes of a delivery.</summary>
/// <param name="End">Where the delivery goes.</param>
/// <param name="ErrorCode">The failure's stable code; null when it was delivered.</param>
/// <param name="Delay">How long until the next attempt, when there is one.</param>
/// <param name="PausesEndpoint">Whether the address pauses itself because of this answer alone.</param>
public sealed record WebhookAttemptOutcome(WebhookAttemptEnd End, string? ErrorCode, TimeSpan? Delay, bool PausesEndpoint);

/// <summary>
/// The ladder a failed delivery climbs, and what each answer or failure makes of it.
/// </summary>
/// <remarks>
/// <para>
/// Seven attempts, the waits between them one minute, five, thirty, two hours, six and twelve — a
/// little under a day in all, because the receiving end is often a club's site that can be down
/// overnight. The ladder is the only clock: a <c>Retry-After</c> header is not honoured, so a
/// receiver cannot hold a delivery back longer than the ladder does, nor bring it forward.
/// </para>
/// <para>
/// A failure the receiver may recover from — it was slow, busy, unreachable, or its name did not
/// resolve — waits its turn. An answer that says the message is wrong, a redirect (never followed),
/// an address inside the server's network and a secure connection that fails are final at once:
/// sending the same bytes again cannot make them right. A 410 says the address is gone and pauses it.
/// </para>
/// </remarks>
public static class WebhookRetry
{
    /// <summary>Attempts made before a delivery is given up.</summary>
    public const int MaxAttempts = 7;

    /// <summary>Deliveries given up in a row after which an address pauses itself.</summary>
    public const int PauseAfterFailures = 20;

    private static readonly TimeSpan[] Delays =
    [
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(2),
        TimeSpan.FromHours(6),
        TimeSpan.FromHours(12),
    ];

    /// <summary>The wait after the attempt numbered <paramref name="attempts"/> (one for the first).</summary>
    public static TimeSpan DelayAfter(int attempts) => Delays[Math.Clamp(attempts - 1, 0, Delays.Length - 1)];

    /// <summary>
    /// What an attempt makes of a delivery: by its answer's <paramref name="status"/> when there was
    /// one, else by <paramref name="failure"/>; <paramref name="attempts"/> counts the attempt just made.
    /// </summary>
    public static WebhookAttemptOutcome Judge(int? status, WebhookFailure failure, int attempts)
    {
        if (status is { } s)
        {
            return s switch
            {
                >= 200 and < 300 => new(WebhookAttemptEnd.Delivered, null, null, false),
                >= 300 and < 400 => Final(DataOutCodes.Webhook.Redirect),
                410 => new(WebhookAttemptEnd.Dead, DataOutCodes.Webhook.Http(410), null, true),
                408 or 425 or 429 or (>= 500 and < 600) => Again(DataOutCodes.Webhook.Http(s), attempts),
                _ => Final(DataOutCodes.Webhook.Http(s)),
            };
        }

        return failure switch
        {
            WebhookFailure.Timeout => Again(DataOutCodes.Webhook.Timeout, attempts),
            WebhookFailure.Connect => Again(DataOutCodes.Webhook.Connect, attempts),
            WebhookFailure.Dns => Again(DataOutCodes.Webhook.Dns, attempts),
            WebhookFailure.AddressInternal => Final(DataOutCodes.Webhook.AddressInternal),
            WebhookFailure.Tls => Final(DataOutCodes.Webhook.Tls),
            _ => Again(DataOutCodes.Webhook.Connect, attempts),
        };
    }

    private static WebhookAttemptOutcome Final(string code) => new(WebhookAttemptEnd.Dead, code, null, false);

    private static WebhookAttemptOutcome Again(string code, int attempts) =>
        attempts >= MaxAttempts
            ? new(WebhookAttemptEnd.Dead, code, null, false)
            : new(WebhookAttemptEnd.Again, code, DelayAfter(attempts), false);
}
