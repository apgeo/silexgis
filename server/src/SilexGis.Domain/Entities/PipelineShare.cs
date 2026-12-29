// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>Who may open a share's address.</summary>
public enum PipelineShareAudience : short
{
    /// <summary>Anybody who has the address. The only audience there is.</summary>
    Public = 0,
}

/// <summary>
/// A page with an address of its own that lists published outputs of one linked repository,
/// downloadable by whoever has the address: each following what is published now, or every one fixed
/// to one publication, as chosen when the share was made. One item is a single file's link; several
/// are a package.
/// </summary>
/// <remarks>
/// <para>
/// It records the caves the repository was bound to when it was made or last confirmed, and is open
/// only while the repository is linked to exactly those, each of them still there and publishable — or
/// named, as a cave whose location is protected, by somebody who may see where it is and may share it.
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
    /// The caves the link covered when the share was made or last confirmed — its own cave, every
    /// target's bound cave, and every cave another link holds the same hosted repository to, as
    /// written, unfiltered.
    /// </summary>
    public Guid[] CoveredCaves { get; set; } = [];

    /// <summary>
    /// Caves beyond those that the shared files were made over when it was confirmed: the repository
    /// was bound to them then and is not now. The person who shared was told of each, and a file made
    /// over any other cave is not served.
    /// </summary>
    public Guid[] HeldCaves { get; set; } = [];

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
    /// Who confirmed that the files of the caves in <see cref="ProtectedCaves"/> are shared though
    /// their location is protected; set together with <see cref="ProtectedAcknowledgedAt"/>, and null
    /// again once that account is deleted. The confirmation counts only while this person may see
    /// exactly where each of those caves is and may share each.
    /// </summary>
    public Guid? ProtectedAcknowledgedBy { get; set; }

    public DateTimeOffset? ProtectedAcknowledgedAt { get; set; }

    /// <summary>
    /// The protected caves that confirmation named, less those found unprotected since; empty when
    /// none was given. It stands for these and for no other.
    /// </summary>
    public Guid[] ProtectedCaves { get; set; } = [];

    /// <summary>
    /// When the person who confirmed was first found without one of the two rights. The share stays
    /// closed from then on, even if the right comes back, until somebody confirms it again.
    /// </summary>
    public DateTimeOffset? ProtectedLapsedAt { get; set; }

    public Guid? CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>One file of a share: a target's output, as it is published now or as one publication gave it.</summary>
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
    /// The publication whose file the item serves, whatever is published later; null for one that
    /// follows what is published now. The same on every item of a share.
    /// </summary>
    public Guid? PipelinePublicationId { get; set; }

    /// <summary>
    /// The SHA-256 of the file the item served when a full administrator last looked at the share;
    /// null when it served none then, or the share was not looked at. A file served now whose hash
    /// differs was published after that look, and marks the share.
    /// </summary>
    public string? OpenedSha256 { get; set; }
}
