// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>Who may open a share's address.</summary>
public enum PipelineShareAudience : short
{
    /// <summary>Anybody who has the address. The only audience there is.</summary>
    Public = 0,
}

/// <summary>
/// A page with an address of its own that lists published outputs of one linked repository, each
/// following what is published now, downloadable by whoever has the address. One item is a single
/// file's link; several are a package.
/// </summary>
/// <remarks>
/// <para>
/// It records the caves the repository was bound to when it was made or last confirmed, and is open
/// only while the repository is bound to exactly those, each of them still there and publishable.
/// A full administrator opens it before anybody can read it, and again after every confirmation or
/// added item.
/// </para>
/// <para>
/// The token is stored as its hash, and protected at rest so that its address can be shown again
/// to people who may. Kept out of the change history: its changes are audit rows written by hand,
/// without the protected token. It belongs to the repository, not to the person who made it.
/// </para>
/// </remarks>
public class PipelineShare : ITimestamped
{
    /// <summary>Never in an address and never in a public answer.</summary>
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PipelineProjectId { get; set; }

    /// <summary>The token's SHA-256, in hexadecimal; unique.</summary>
    public required string TokenHash { get; set; }

    /// <summary>The token, protected at rest, so that its address can be shown again.</summary>
    public required string TokenProtected { get; set; }

    /// <summary>Shown on the page.</summary>
    public required string Title { get; set; }

    /// <summary>Plain text, shown as text.</summary>
    public string? Text { get; set; }

    public PipelineShareAudience Audience { get; set; } = PipelineShareAudience.Public;

    /// <summary>
    /// The caves the link covered when the share was made or last confirmed — its own cave and
    /// every target's bound cave, as written, unfiltered.
    /// </summary>
    public Guid[] CoveredCaves { get; set; } = [];

    /// <summary>The full administrator who opened it.</summary>
    public Guid? OpenedBy { get; set; }

    /// <summary>When it was opened, or last looked at again; null while it has never been, or has to be again.</summary>
    public DateTimeOffset? OpenedAt { get; set; }

    /// <summary>
    /// When its title, text, end date or a file's name on the page was last changed after it was
    /// opened; cleared when a full administrator looks again. It marks the share, and never closes it.
    /// </summary>
    public DateTimeOffset? ChangedSinceOpenedAt { get; set; }

    /// <summary>Its end date; null for none.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>When it was withdrawn; set once.</summary>
    public DateTimeOffset? RevokedAt { get; set; }

    public Guid? RevokedBy { get; set; }

    /// <summary>
    /// Who acknowledged that a protected cave's files would be shared; set together with
    /// <see cref="ProtectedAcknowledgedAt"/>, or neither. Nothing sets them.
    /// </summary>
    public Guid? ProtectedAcknowledgedBy { get; set; }

    public DateTimeOffset? ProtectedAcknowledgedAt { get; set; }

    public Guid? CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>One file of a share: a target's output, following what is published of it now.</summary>
public class PipelineShareItem
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PipelineShareId { get; set; }

    /// <summary>The item's name in its file's address; unique in the share. By default the output's id.</summary>
    public required string Slug { get; set; }

    /// <summary>Its place on the page.</summary>
    public short Position { get; set; }

    /// <summary>Shown instead of the file's name.</summary>
    public string? Label { get; set; }

    public required string TargetId { get; set; }

    public required string OutputId { get; set; }

    /// <summary>
    /// A publication the item would be pinned to; null for one that follows what is published
    /// now. Nothing sets it, and an item that has it is not served.
    /// </summary>
    public Guid? PipelinePublicationId { get; set; }

    /// <summary>
    /// The SHA-256 of the file the item served when a full administrator last looked at the share;
    /// null when it served none then, or the share was not looked at. A file served now whose hash
    /// differs was published after that look, and marks the share.
    /// </summary>
    public string? OpenedSha256 { get; set; }
}
