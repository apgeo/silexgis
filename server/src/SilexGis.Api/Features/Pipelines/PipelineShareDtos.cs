// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Sharing;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>What a link's card shows of its public shares, and who may act on them.</summary>
public sealed partial record PipelineProjectDto
{
    /// <summary>
    /// How many of the link's shares are live, and how many of those wait for a full administrator to
    /// open them; null while this server does not share build files publicly.
    /// </summary>
    public PipelineShareCountsDto? Shares { get; init; }
}

/// <summary>The sharing half of what the caller may do with a link.</summary>
public sealed partial record PipelineProjectRightsDto
{
    /// <summary>Make, change or confirm a public share of the link's published files now.</summary>
    public bool Share { get; init; }

    /// <summary>See the link's shares and withdraw one: Publish or Manage on the link.</summary>
    public bool ManageShares { get; init; }
}

/// <summary>Counts of a link's live shares.</summary>
/// <param name="Live">Not withdrawn and not ended.</param>
/// <param name="Waiting">Of those, the ones no full administrator has opened yet.</param>
public sealed record PipelineShareCountsDto(int Live, int Waiting);

/// <summary>
/// The link's shares: every one of them for somebody who may manage them; for anybody else who sees
/// the link only how many there are.
/// </summary>
public sealed record PipelineSharesDto(int Count, IReadOnlyList<PipelineShareDto>? Shares, string? CannotShare);

/// <summary>What a share of a link may list, and what the dialog asks the person to confirm.</summary>
/// <param name="Outputs">Each target's published files that may be shared publicly now.</param>
/// <param name="CoveredCaves">The caves the link covers now, its own first — the dialog's second box names them and sends their ids back.</param>
/// <param name="MaxLifetimeDays">The longest a share may stay open on this server, in days; null when it sets no limit.</param>
public sealed record PipelineShareOptionsDto(IReadOnlyList<PipelineShareOptionDto> Outputs, IReadOnlyList<PipelineShareCaveDto> CoveredCaves, int? MaxLifetimeDays);

/// <param name="LatestReleaseNumber">The release the file published now comes from.</param>
public sealed record PipelineShareOptionDto(string TargetId, string OutputId, string FileName, int LatestReleaseNumber);

/// <summary>A cave a link covers, by id and name.</summary>
public sealed record PipelineShareCaveDto(Guid Id, string Name);

/// <summary>One public share of a link's published files, for the people who may manage it.</summary>
/// <param name="State">Where it stands, as the public read would decide now: open, waiting for a full administrator, withdrawn, ended, closed for a reason, switched off, or empty.</param>
/// <param name="Address">Its page's address, only for a caller who may share the link now.</param>
/// <param name="ConfirmedCaves">The names of the caves it was confirmed for.</param>
/// <param name="OpenedAt">When a full administrator opened it, or last looked at it again.</param>
/// <param name="UpdatedAt">When it was last changed: an opening sends it back, and is refused when it changed since.</param>
/// <param name="PublishedSinceOpenedAt">For a share that was opened, when the newest file it serves that no full administrator looked at was published; null when there is none. Public already: it marks the share, it does not close it.</param>
/// <param name="ChangedSinceOpenedAt">When its title, text, end date or a file's name on the page changed after it was opened; null when nothing did, or somebody looked again since.</param>
public sealed record PipelineShareDto(
    Guid Id,
    string Title,
    string? Text,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt,
    PipelineOwnerDto? CreatedBy,
    DateTimeOffset? RevokedAt,
    DateTimeOffset? OpenedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? PublishedSinceOpenedAt,
    DateTimeOffset? ChangedSinceOpenedAt,
    string State,
    string? Address,
    IReadOnlyList<string> ConfirmedCaves,
    IReadOnlyList<PipelineShareItemDto> Items);

/// <summary>One file a share lists.</summary>
/// <param name="State">resolves, notPublished, notShareable or changedByHand.</param>
/// <param name="FileName">The name of the file it serves now; null when it serves none.</param>
/// <param name="Sha256">The hash of the file it serves now; null when it serves none. An opening sends it back.</param>
public sealed record PipelineShareItemDto(
    string Slug,
    string? Label,
    string TargetId,
    string OutputId,
    string State,
    string? FileName,
    long? SizeBytes,
    int? ReleaseNumber,
    string? Sha256);

/// <summary>One file as a full administrator was shown it.</summary>
/// <param name="Sha256">The hash of the file it served; null when it served none.</param>
public sealed record PipelineShareSeenItem(string Slug, string? Sha256);

/// <summary>
/// Opens a share, or records a second look at an open one, naming what the administrator was shown:
/// refused when the share or one of its files changed since.
/// </summary>
/// <param name="UpdatedAt">The share's last change, as the page showed it.</param>
/// <param name="Items">Every file the page showed, with its hash.</param>
public sealed record PipelineShareOpenRequest(DateTimeOffset UpdatedAt, IReadOnlyList<PipelineShareSeenItem> Items);

public sealed class PipelineShareOpenRequestValidator : AbstractValidator<PipelineShareOpenRequest>
{
    private const int HashLength = 64;

    public PipelineShareOpenRequestValidator()
    {
        RuleFor(x => x.UpdatedAt).NotEqual(default(DateTimeOffset));
        RuleFor(x => x.Items).NotNull().Must(i => i is { Count: <= PipelineShareRules.MaxItems })
            .WithMessage($"At most {PipelineShareRules.MaxItems} files.");
        RuleForEach(x => x.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.Slug).Must(PipelineShareRules.IsSlug).WithMessage("Lower-case letters, digits and single hyphens.");
            item.RuleFor(i => i.Sha256).Must(h => h is null || (h.Length == HashLength && h.All(Uri.IsHexDigit)))
                .WithMessage("A SHA-256 in hexadecimal.");
        });
        RuleFor(x => x.Items).Must(i => i.Select(x => x.Slug).Distinct(StringComparer.Ordinal).Count() == i.Count)
            .When(x => x.Items is not null).WithMessage("Each slug once.");
    }
}

/// <summary>One file a share is to list.</summary>
/// <param name="Slug">The last part of its file's address; the target and the output joined when none is given.</param>
public sealed record PipelineShareItemRequest(string Target, string Output, string? Label = null, string? Slug = null);

/// <summary>Makes a share, or changes and confirms one.</summary>
/// <param name="Understood">The maker ticked that they read what sharing means.</param>
/// <param name="Checked">The maker ticked that the files show only the caves named, and no other cave whose location is protected.</param>
/// <param name="CoveredCaves">The caves the dialog named in that sentence; they must be the repository's caves now.</param>
public sealed record PipelineShareRequest(
    string Title,
    string? Text,
    DateTimeOffset? ExpiresAt,
    IReadOnlyList<PipelineShareItemRequest> Items,
    bool Understood,
    bool Checked,
    IReadOnlyList<Guid> CoveredCaves);

public sealed class PipelineShareRequestValidator : AbstractValidator<PipelineShareRequest>
{
    public PipelineShareRequestValidator()
    {
        RuleFor(x => x.Title).NotEmpty().Must(t => t is not null && t.Trim().Length > 0).MaximumLength(PipelineShareRules.MaxTitleLength);
        RuleFor(x => x.Text).MaximumLength(PipelineShareRules.MaxTextLength);
        RuleFor(x => x.Items).NotNull().Must(i => i is { Count: > 0 and <= PipelineShareRules.MaxItems })
            .WithMessage($"Give between 1 and {PipelineShareRules.MaxItems} files.");
        RuleForEach(x => x.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.Target).Must(PipelineNames.IsName).WithMessage("Not a target id.");
            item.RuleFor(i => i.Output).Must(PipelineNames.IsOutputId).WithMessage("Not an output id.");
            item.RuleFor(i => i.Label).MaximumLength(PipelineShareRules.MaxLabelLength);
            item.RuleFor(i => i.Slug).Must(s => s is null || PipelineShareRules.IsSlug(s)).WithMessage("Lower-case letters, digits and single hyphens.");
        });
        RuleFor(x => x.Items).Must(DistinctFiles).When(x => x.Items is not null).WithMessage("Each file once.");
        RuleFor(x => x.Items).Must(DistinctSlugs).When(x => x.Items is not null).WithMessage("Each slug once.");
        RuleFor(x => x.CoveredCaves).NotEmpty();
    }

    private static bool DistinctFiles(IReadOnlyList<PipelineShareItemRequest> items) =>
        items.Select(i => (i.Target, i.Output)).Distinct().Count() == items.Count;

    private static bool DistinctSlugs(IReadOnlyList<PipelineShareItemRequest> items) =>
        items.Select(i => string.IsNullOrWhiteSpace(i.Slug) ? PipelineShareRules.DefaultSlug(i.Target, i.Output) : i.Slug)
            .Distinct(StringComparer.Ordinal).Count() == items.Count;
}

/// <summary>
/// A share as the public is shown it: built member by member, with no id of anything, no commit,
/// branch or repository address, no person and nothing about a file that dropped out.
/// </summary>
/// <param name="Caves">The names of the caves the repository is bound to.</param>
public sealed record PublicBuildShareDto(
    string Title,
    string? Text,
    IReadOnlyList<string> Caves,
    IReadOnlyList<PublicBuildShareItemDto> Items,
    DateTimeOffset? ExpiresAt);

/// <summary>One file of a public share.</summary>
/// <param name="Url">The file's stable address: it answers the newest published file, tagged by its hash. It contains the share's token.</param>
public sealed record PublicBuildShareItemDto(
    string Slug,
    string Label,
    string FileName,
    long SizeBytes,
    string Sha256,
    int ReleaseNumber,
    DateTimeOffset PublishedAt,
    string Url);
