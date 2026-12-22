// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines.Events;

/// <summary>
/// The kinds of thing a linked repository tells outside addresses about. A type is three things
/// together: a constant here, a facts record that is all its row keeps, and the members its message
/// may carry. A later kind is added by adding all three; none is ever renamed.
/// </summary>
public static class PipelineEventTypes
{
    /// <summary>A build of the link's own branch ended — succeeded, failed or stopped.</summary>
    public const string RunFinished = "run.finished";

    /// <summary>A publication of a release ended applied, by hand or automatically, a rollback included.</summary>
    public const string ReleasePublished = "release.published";

    /// <summary>A check an administrator sent to one address; it belongs to no repository.</summary>
    public const string Ping = "ping";

    /// <summary>Every type, in the order they were added.</summary>
    public static readonly IReadOnlyList<string> All = [RunFinished, ReleasePublished, Ping];

    /// <summary>The types an address can be set to take: every one but the check, which is sent to it regardless.</summary>
    public static readonly IReadOnlyList<string> Subscribable = [RunFinished, ReleasePublished];
}
