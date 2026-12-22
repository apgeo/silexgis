// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>Where one delivery of an event to one outside address stands.</summary>
public enum PipelineWebhookDeliveryStatus : short
{
    /// <summary>Waiting for its next attempt.</summary>
    Pending = 0,

    /// <summary>The address answered that it took it.</summary>
    Delivered = 1,

    /// <summary>Given up: the address refused it for good, or every attempt failed.</summary>
    Dead = 2,

    /// <summary>Not sent, and never will be: by the time it could go it was no longer allowed to.</summary>
    Withheld = 3,
}

/// <summary>
/// One event told to one outside address: its attempts, the message as first rendered — sent byte
/// for byte at every attempt — and how the last attempt went.
/// </summary>
/// <remarks>
/// The message is cleared when the delivery ends, whatever its end. Of an answer only its status
/// is kept, never its body or a header.
/// </remarks>
public class PipelineWebhookDelivery
{
    /// <summary>The message's delivery id, the same at every attempt.</summary>
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PipelineEventId { get; set; }

    public Guid PipelineWebhookEndpointId { get; set; }

    public PipelineWebhookDeliveryStatus Status { get; set; } = PipelineWebhookDeliveryStatus.Pending;

    /// <summary>Attempts made, counted before each is sent.</summary>
    public int Attempts { get; set; }

    /// <summary>When it is due; while an attempt is under way, the end of that attempt's lease.</summary>
    public DateTimeOffset NotBefore { get; set; }

    /// <summary>The message, rendered at the first attempt; null before it and after the end.</summary>
    public string? Body { get; set; }

    /// <summary>The status of the last answer, when there was one.</summary>
    public short? ResponseStatus { get; set; }

    /// <summary>A stable code of the last failure.</summary>
    public string? ErrorCode { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }
}
