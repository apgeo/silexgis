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
/// <param name="Fixed">Of the live ones, those fixed to one version, which publishing does not change.</param>
public sealed record PipelineShareCountsDto(int Live, int Waiting, int Fixed);

/// <summary>
/// The link's shares: every one of them for somebody who may manage them; for anybody else who sees
/// the link only how many there are.
/// </summary>
public sealed record PipelineSharesDto(int Count, IReadOnlyList<PipelineShareDto>? Shares, string? CannotShare);

/// <summary>What a share of a link may list, and what the dialog asks the person to confirm.</summary>
/// <param name="Outputs">Each target's published files that may be shared publicly now.</param>
/// <param name="CoveredCaves">The caves the link covers now, its own first — the dialog's second box names them and sends their ids back.</param>
/// <param name="MaxLifetimeDays">The longest a share may stay open on this server, in days; null when it sets no limit.</param>
/// <param name="ProtectedCaves">The caves whose location is protected that the files belong to; not empty, the dialog's warning names them and sends their ids back.</param>
/// <param name="HeldCaves">The caves some of the files were made over that the link does not cover now; not empty, the dialog names them and sends their ids back.</param>
/// <param name="Versions">The published versions a share can be fixed to instead of following the newest, newest first.</param>
public sealed record PipelineShareOptionsDto(
    IReadOnlyList<PipelineShareOptionDto> Outputs,
    IReadOnlyList<PipelineShareCaveDto> CoveredCaves,
    int? MaxLifetimeDays,
    IReadOnlyList<PipelineShareCaveDto> ProtectedCaves,
    IReadOnlyList<PipelineShareCaveDto> HeldCaves,
    IReadOnlyList<PipelineShareVersionOptionDto> Versions);

/// <summary>One published version a share can be fixed to.</summary>
/// <param name="Publication">The publication's number, sent back as the request's version.</param>
public sealed record PipelineShareVersionOptionDto(int Publication, int ReleaseNumber, DateTimeOffset PublishedAt);

/// <param name="LatestReleaseNumber">The release the file comes from: the one published now, or the version's asked for.</param>
public sealed record PipelineShareOptionDto(string TargetId, string OutputId, string FileName, int LatestReleaseNumber);

/// <summary>A cave a link covers, by id and name.</summary>
public sealed record PipelineShareCaveDto(Guid Id, string Name);

/// <summary>One public share of a link's published files, for the people who may manage it.</summary>
/// <param name="State">Where it stands, as the public read would decide now: open, waiting for a full administrator, withdrawn, ended, closed for a reason, switched off, or empty. Closed by a rule about its caves, it says which rule only to a caller who may see every one of them.</param>
/// <param name="Address">Its page's address, only for a caller who may share the link now.</param>
/// <param name="ConfirmedCaves">The names of the caves it was confirmed for, of those the caller may see.</param>
/// <param name="HeldCaves">The names of the caves the repository is not linked to now and whose files it gives out, of those the caller may see.</param>
/// <param name="CaveWithheld">Whether one of the share's caves is one the caller may not see. Nothing more is said of that cave, and <c>Protection</c> is null.</param>
/// <param name="OpenedAt">When a full administrator opened it, or last looked at it again.</param>
/// <param name="UpdatedAt">When it was last changed: an opening sends it back, and is refused when it changed since.</param>
/// <param name="PublishedSinceOpenedAt">For a share that was opened, when the newest file it serves that no full administrator looked at was published; null when there is none. Public already: it marks the share, it does not close it.</param>
/// <param name="Version">The published version it is fixed to; null for a share that follows the newest.</param>
/// <param name="Protection">Who confirmed sharing the files of its protected caves, when, and for which; null when nobody did, or the caller may not see one of the share's caves.</param>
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
    IReadOnlyList<string> HeldCaves,
    bool CaveWithheld,
    IReadOnlyList<PipelineShareItemDto> Items,
    PipelineShareVersionDto? Version,
    PipelineShareProtectionDto? Protection);

/// <summary>The published version a share is fixed to, whose files are kept while it is neither withdrawn nor ended.</summary>
/// <param name="NewerExists">Whether what is published now, for a target it lists, is of a later release.</param>
public sealed record PipelineShareVersionDto(int Publication, int ReleaseNumber, DateTimeOffset PublishedAt, bool NewerExists);

/// <summary>The confirmation that files of protected caves are shared.</summary>
/// <param name="Caves">The caves it stands for: the ones it named, less any found unprotected since.</param>
/// <param name="ConfirmedBy">Who gave it; null once that account is gone, which closes the share.</param>
/// <param name="LapsedAt">When that person was found without the exact location of one of the caves or the right to share it; null while they hold both. The share is closed until somebody confirms it again.</param>
public sealed record PipelineShareProtectionDto(
    IReadOnlyList<string> Caves, PipelineOwnerDto? ConfirmedBy, DateTimeOffset ConfirmedAt, DateTimeOffset? LapsedAt);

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
/// <param name="Publication">The publication whose files the share keeps serving; left out or null, it follows the newest. Chosen when it is made: a change sends the same.</param>
/// <param name="ProtectedCaves">
/// The caves whose location is protected that the maker confirmed, each one, after reading that
/// anybody with the address learns where they are and that a download cannot be taken back. Exactly
/// the protected caves the files belong to; left out, a share of a protected cave is refused.
/// </param>
/// <param name="HeldCaves">
/// The caves the files were made over that the repository is not linked to now, each one the dialog
/// named; left out when there are none.
/// </param>
public sealed record PipelineShareRequest(
    string Title,
    string? Text,
    DateTimeOffset? ExpiresAt,
    IReadOnlyList<PipelineShareItemRequest> Items,
    bool Understood,
    bool Checked,
    IReadOnlyList<Guid> CoveredCaves,
    int? Publication = null,
    IReadOnlyList<Guid>? ProtectedCaves = null,
    IReadOnlyList<Guid>? HeldCaves = null);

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
        RuleFor(x => x.Publication).GreaterThan(0);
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
/// <param name="Fixed">The version it keeps showing; null for one that shows the newest.</param>
/// <param name="Archive">Every file as one zip; null for a single file, or when they are together over the server's limit.</param>
public sealed record PublicBuildShareDto(
    string Title,
    string? Text,
    IReadOnlyList<string> Caves,
    IReadOnlyList<PublicBuildShareItemDto> Items,
    DateTimeOffset? ExpiresAt,
    PublicBuildShareVersionDto? Fixed,
    PublicBuildShareArchiveDto? Archive);

/// <summary>The version a public share keeps showing.</summary>
/// <param name="NewerExists">Whether a later version was published since; it is not reachable from the share.</param>
public sealed record PublicBuildShareVersionDto(int ReleaseNumber, DateTimeOffset PublishedAt, bool NewerExists);

/// <param name="Url">The zip's address. It contains the share's token.</param>
/// <param name="SizeBytes">The files' size together.</param>
public sealed record PublicBuildShareArchiveDto(string Url, long SizeBytes);

/// <summary>One file of a public share.</summary>
/// <param name="Url">The file's stable address: it answers the file the share serves then, tagged by its hash. It contains the share's token.</param>
public sealed record PublicBuildShareItemDto(
    string Slug,
    string Label,
    string FileName,
    long SizeBytes,
    string Sha256,
    int ReleaseNumber,
    DateTimeOffset PublishedAt,
    string Url);
