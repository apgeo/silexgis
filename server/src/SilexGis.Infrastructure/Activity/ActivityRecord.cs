// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Security.Cryptography;
using System.Text;
using SilexGis.Domain.Activity;

namespace SilexGis.Infrastructure.Activity;

/// <summary>
/// Who acted, as far as the request says: the account and the sign-in its token belongs to, an
/// access key, or a visitor's key. All empty is the server acting on its own.
/// </summary>
public sealed record ActivityWho(
    Guid? UserId = null, Guid? SignInSession = null, Guid? AccessKeyId = null, string? VisitorKey = null)
{
    public static readonly ActivityWho Server = new();
}

/// <summary>
/// Where the request came from, holding only what the switches allow to be kept: whatever is not
/// kept is null here, so a context never carries more than the installation chose to keep.
/// </summary>
public sealed record ActivityWhere(
    ActivityClient Client,
    IPAddress? Ip = null,
    string? Browser = null,
    string? BrowserVersion = null,
    string? Os = null,
    ActivityDeviceClass? DeviceClass = null,
    string? ClientVersion = null,
    string? Language = null)
{
    public static readonly ActivityWhere ServerItself = new(ActivityClient.Server);

    /// <summary>
    /// The value a context row is found again by. Sixteen bytes of a SHA-256 over every member:
    /// two contexts differing in any kept detail are two rows, two requests alike in all of them
    /// are one.
    /// </summary>
    public byte[] Hash()
    {
        var text = string.Join('\u001f',
            (short)Client, Ip?.ToString(), Browser, BrowserVersion, Os,
            DeviceClass is { } d ? ((short)d).ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
            ClientVersion, Language);
        return SHA256.HashData(Encoding.UTF8.GetBytes(text))[..16];
    }
}

/// <summary>
/// A browser error as the log keeps it: stored once per fingerprint, each sighting an act that
/// points at it. Everything here is already cleared of credentials by whoever made it.
/// </summary>
public sealed record ActivityErrorFacts(
    string Fingerprint, short Kind, string? Name, string? Message, string? Frame, string? Stack);

/// <summary>One act, as a request or a job hands it to the log. Written later, in a batch.</summary>
public sealed record ActivityRecord(
    DateTimeOffset At, ActivityWho Who, ActivityWhere Where, ActivityKind Kind, string Operation)
{
    public short? Tab { get; init; }

    public string? TargetType { get; init; }

    public Guid? TargetId { get; init; }

    public string? TargetKey { get; init; }

    public short? Status { get; init; }

    public string? ProblemCode { get; init; }

    public int? DurationMs { get; init; }

    public Guid? TraceId { get; init; }

    public Guid? ChangeSetId { get; init; }

    public int? ErrorId { get; init; }

    /// <summary>The error this act is a sighting of, stored by the writer with the act.</summary>
    public ActivityErrorFacts? Error { get; init; }

    /// <summary>A JSON object, already serialised, or null. Never a free text field.</summary>
    public string? Data { get; init; }
}
