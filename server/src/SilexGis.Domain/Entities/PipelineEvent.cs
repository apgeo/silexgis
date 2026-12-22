// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>
/// Something that happened to a linked repository and may be told to outside addresses: a build
/// that ended, a release that was published, or a check an administrator sent to one address. The
/// outbox of outgoing webhooks, written where the thing happens and deciding nothing there.
/// </summary>
/// <remarks>
/// <para>
/// A row holds ids and plain facts only — never a name, a person, a position or an error's text:
/// what a message says is decided when it is rendered, and who may be told when it is routed. A
/// row is never changed but for <see cref="RoutedAt"/>.
/// </para>
/// <para>
/// A check (<c>ping</c>) has no link and names the one address it is for; every other type has a
/// link and names no address. The database holds both.
/// </para>
/// </remarks>
public class PipelineEvent
{
    /// <summary>Time-ordered; it is the message's own id.</summary>
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>The link it happened to; null only for a check.</summary>
    public Guid? PipelineProjectId { get; set; }

    /// <summary>One of the event types: <c>run.finished</c>, <c>release.published</c>, <c>ping</c>.</summary>
    public required string Type { get; set; }

    /// <summary>The facts as they were when it happened, as JSON: ids, numbers, statuses and codes.</summary>
    public string Facts { get; set; } = "{}";

    /// <summary>For a check only: the address it is for.</summary>
    public Guid? EndpointId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When its deliveries were made; null until then.</summary>
    public DateTimeOffset? RoutedAt { get; set; }
}
