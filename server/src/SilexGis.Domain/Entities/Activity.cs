// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using SilexGis.Domain.Activity;

namespace SilexGis.Domain.Entities;

// The activity log: what people (and visitors) did, one narrow row per act, beside the change
// history that says what each act changed. None of these tables holds a foreign key: the log has
// to outlive what it names, and taking rows away by age must never reach anything else.

/// <summary>An operation's name, stored once and named by a small number on every row.</summary>
public class ActivityOperation
{
    public short Id { get; set; }

    /// <summary>The operation's stable name, as the API documents it (for example <c>UpdateCave</c>).</summary>
    public required string Name { get; set; }
}

/// <summary>
/// Where requests came from: one row per distinct combination of the details the switches allow
/// to be kept, so one person on one machine is one row for months.
/// </summary>
public class ActivityContext
{
    public int Id { get; set; }

    /// <summary>A hash over the kept details, which is how a context is found again.</summary>
    public required byte[] Hash { get; set; }

    public IPAddress? Ip { get; set; }

    public string? Browser { get; set; }

    public string? BrowserVersion { get; set; }

    public string? Os { get; set; }

    public ActivityDeviceClass? DeviceClass { get; set; }

    public ActivityClient Client { get; set; }

    public string? ClientVersion { get; set; }

    public string? Language { get; set; }
}

/// <summary>
/// One sitting: a signed-in account's run of requests under one sign-in, or a visitor's, from
/// one context, ending after half an hour with nothing.
/// </summary>
public class ActivitySession
{
    public long Id { get; set; }

    /// <summary>The account, or null for a visitor.</summary>
    public Guid? UserId { get; set; }

    /// <summary>The sign-in the request's token belongs to; every token of one sign-in shares it.</summary>
    public Guid? SignInSession { get; set; }

    public Guid? AccessKeyId { get; set; }

    /// <summary>A visitor's key: says "the same visitor a minute later", never who.</summary>
    public string? VisitorKey { get; set; }

    public int ContextId { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset LastAt { get; set; }

    public int EventCount { get; set; }
}

/// <summary>One act.</summary>
public class ActivityEvent
{
    public long Id { get; set; }

    public DateTimeOffset At { get; set; }

    public long SessionId { get; set; }

    /// <summary>Which browser tab of the session, when the browser says so.</summary>
    public short? Tab { get; set; }

    public ActivityKind Kind { get; set; }

    public short OperationId { get; set; }

    /// <summary>The kind of record acted on, named as the change history names it.</summary>
    public string? TargetType { get; set; }

    public Guid? TargetId { get; set; }

    /// <summary>A record's key that is not a uuid, or a link's short handle — never a token.</summary>
    public string? TargetKey { get; set; }

    public short? Status { get; set; }

    public string? ProblemCode { get; set; }

    public int? DurationMs { get; set; }

    /// <summary>The W3C trace id of the request, which is the reference an error answer gives.</summary>
    public Guid? TraceId { get; set; }

    /// <summary>The change set this act wrote, when it wrote one; joins the change history.</summary>
    public Guid? ChangeSetId { get; set; }

    public int? ErrorId { get; set; }

    /// <summary>Small extra facts on the few rows that have any: counts, search words.</summary>
    public string? Data { get; set; }
}

/// <summary>One distinct browser error, stored once; each occurrence is an event pointing here.</summary>
public class ActivityError
{
    public int Id { get; set; }

    public required string Fingerprint { get; set; }

    public short Kind { get; set; }

    public string? Name { get; set; }

    public string? Message { get; set; }

    public string? Frame { get; set; }

    public string? Stack { get; set; }

    public DateTimeOffset FirstAt { get; set; }

    public DateTimeOffset LastAt { get; set; }

    public int Count { get; set; }
}
