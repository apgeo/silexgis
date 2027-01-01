// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using SilexGis.Api.Common;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Publishing;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// A request to publish a release of a linked repository.
/// </summary>
/// <param name="Release">The release's number.</param>
/// <param name="Targets">Only these targets; every target of the release when left out.</param>
/// <param name="Rollback">Must be true when the release is older than what one of the targets named holds now.</param>
/// <param name="Acknowledge">The powers the publisher agrees to: <c>current-model</c>, <c>cave-record</c>, <c>new-map-sheet</c>, <c>new-vector-layer</c>.</param>
public sealed record PipelinePublishRequest(
    int Release,
    IReadOnlyList<string>? Targets = null,
    bool Rollback = false,
    IReadOnlyList<string>? Acknowledge = null);

public sealed class PipelinePublishRequestValidator : AbstractValidator<PipelinePublishRequest>
{
    /// <summary>The most targets one request may name.</summary>
    public const int MaxTargets = 16;

    public PipelinePublishRequestValidator()
    {
        RuleFor(x => x.Release).GreaterThanOrEqualTo(1);
        RuleFor(x => x.Targets)
            .Must(t => t is null || (t.Count is > 0 and <= MaxTargets))
            .WithMessage($"Name between one and {MaxTargets} targets, or leave them out for every target of the release.");
        RuleForEach(x => x.Targets)
            .Must(PipelineNames.IsName)
            .WithMessage("A target's id is a lower-case name: letters, digits and single hyphens.");
        RuleFor(x => x.Acknowledge)
            .Must(a => a is null || a.Count <= PublishPowers.All.Count)
            .WithMessage("Too many acknowledgements.");
        RuleForEach(x => x.Acknowledge)
            .Must(a => a is not null && PublishPowers.All.Contains(a))
            .WithMessage("Unknown acknowledgement.")
            .WithProblemCode(PublishCodes.AcknowledgeUnknown);
    }
}

/// <summary>How a linked repository's releases are to reach its caves.</summary>
/// <param name="Mode"><c>manual</c>, <c>afterApproval</c> or <c>everyBuild</c>.</param>
/// <param name="Acknowledge">
/// For either automatic mode: the powers automatic publishing may use in the caller's name —
/// <c>current-model</c>, <c>cave-record</c>, <c>new-map-sheet</c>, <c>new-vector-layer</c>. Within the
/// bounds automatic publishing keeps whatever is agreed: it takes the current mark and writes the
/// record's figures only where nobody else holds them, and creates nothing after its first publication.
/// </param>
public sealed record PipelinePublishModeRequest(PipelinePublishMode Mode, IReadOnlyList<string>? Acknowledge = null);

public sealed class PipelinePublishModeRequestValidator : AbstractValidator<PipelinePublishModeRequest>
{
    public PipelinePublishModeRequestValidator()
    {
        RuleFor(x => x.Mode).IsInEnum();
        RuleFor(x => x.Acknowledge)
            .Must(a => a is null || a.Count <= PublishPowers.All.Count)
            .WithMessage("Too many acknowledgements.");
        RuleForEach(x => x.Acknowledge)
            .Must(a => a is not null && PublishPowers.All.Contains(a))
            .WithMessage("Unknown acknowledgement.")
            .WithProblemCode(PublishCodes.AcknowledgeUnknown);
    }
}

/// <summary>The query of a publication's preview.</summary>
/// <param name="Targets">Only these targets; every target of the release when left out.</param>
/// <param name="Rollback">Plan it as the rollback it would have to be.</param>
public sealed record PublishPreviewQuery(
    [property: FromQuery(Name = "targets")] string[]? Targets,
    [property: FromQuery(Name = "rollback")] bool? Rollback);

public sealed class PublishPreviewQueryValidator : AbstractValidator<PublishPreviewQuery>
{
    public PublishPreviewQueryValidator()
    {
        RuleFor(x => x.Targets)
            .Must(t => t is null || t.Length <= PipelinePublishRequestValidator.MaxTargets)
            .WithMessage($"Name at most {PipelinePublishRequestValidator.MaxTargets} targets.");
        RuleForEach(x => x.Targets)
            .Must(PipelineNames.IsName)
            .WithMessage("A target's id is a lower-case name: letters, digits and single hyphens.");
    }
}

/// <summary>
/// What publishing a release would do for the caller, as the function that decides what a
/// publication does answers it: nothing is changed by asking.
/// </summary>
/// <param name="ReleaseNumber">The release.</param>
/// <param name="Live">Per target of the release, what is published now.</param>
/// <param name="Rollback">Whether it was planned as a rollback.</param>
/// <param name="Refusal">The stable code when nothing may be published at all.</param>
/// <param name="Actions">Per target and output, what would be done.</param>
/// <param name="CaveRecord">The changes to caves' records.</param>
/// <param name="PowersAsked">What the publisher would have to agree to.</param>
/// <param name="Checks">What the definition's checks said of the release; a failed one does not stop a person from publishing it, unless the definition says so (<paramref name="Refusal"/>).</param>
/// <param name="StagesNeeded">With the refusal <c>pipeline_stage.stage_needed</c>: the stages the release must be moved to first.</param>
public sealed record PublishPreviewDto(
    int ReleaseNumber,
    IReadOnlyList<TargetLiveDto> Live,
    bool Rollback,
    string? Refusal,
    IReadOnlyList<PublishActionDto> Actions,
    IReadOnlyList<CaveRecordChangeDto> CaveRecord,
    IReadOnlyList<PowerAskedDto> PowersAsked,
    IReadOnlyList<PipelineCheckResultDto> Checks,
    IReadOnlyList<string> StagesNeeded);

/// <summary>What one target holds now: the release and the publication that put it there, or nothing.</summary>
public sealed record TargetLiveDto(string TargetId, int? ReleaseNumber, int? PublicationNumber);

/// <summary>
/// A power a publication needs agreed to, and from whom it takes what it takes:
/// <c>nobody</c>, <c>this</c> (this repository), <c>person</c> or <c>repository</c> (another one,
/// named only when the caller may see it).
/// </summary>
/// <param name="Name">The power.</param>
/// <param name="TakenFrom">From whom it takes what it takes.</param>
/// <param name="RepositoryName">The other repository it takes from, when the caller may see it.</param>
/// <param name="CaveProtected">
/// The cave of the target that asks it has a protected location: written into the record, a figure
/// reaches every reader of the record, those who are not shown where the cave is among them.
/// </param>
public sealed record PowerAskedDto(string Name, string? TakenFrom, string? RepositoryName, bool CaveProtected);

/// <summary>
/// One output of one target, as a publication would treat it or did.
/// </summary>
/// <param name="TargetId">The target.</param>
/// <param name="CaveId">The cave it is written into, when known.</param>
/// <param name="CaveName">That cave's name.</param>
/// <param name="OutputId">The output.</param>
/// <param name="Role"><c>model</c>, <c>document</c>, <c>map-sheet</c>, <c>vector-layer</c> or <c>download</c>.</param>
/// <param name="Outcome"><c>create</c>, <c>update</c>, <c>unchanged</c>, <c>withheld</c> or <c>download</c>.</param>
/// <param name="Code">The stable code of a withheld outcome.</param>
/// <param name="EntityId">The thing it writes into, or wrote.</param>
/// <param name="ChangedByHand">The thing holds something else than the repository last wrote there; the publication replaces it.</param>
/// <param name="ChangedSinceRelease">For a thing changed by hand: the release the repository last wrote into it.</param>
/// <param name="Notes">What tending the thing did.</param>
/// <param name="StationLinksLost">Once the model has been read: links to stations it no longer has.</param>
/// <param name="ReadingFailed">Once the model has been read: it could not be.</param>
/// <param name="NotOnCaveDocuments">
/// A document of a cave whose location is protected: it is written, but not added to the cave's
/// documents, where every reader of the cave would see it; the people allowed to see where the cave
/// is reach it through the repository.
/// </param>
/// <param name="OnlyForPlacers">
/// A document, a map sheet or a vector layer that may draw a cave whose location is protected: whatever
/// audience it is given, only people allowed to see exactly where every protected cave of the repository is —
/// for a layer, every cave — are shown it. For everybody else it does not exist. Not said of a document
/// <paramref name="NotOnCaveDocuments"/> is said of.
/// </param>
/// <param name="ReadByFewer">
/// A vector layer that may draw a cave fewer people may read than the cave it is published to: only people
/// who may read every cave of the repository are shown it. Not said where <paramref name="OnlyForPlacers"/> is.
/// </param>
public sealed record PublishActionDto(
    string TargetId,
    Guid? CaveId,
    string? CaveName,
    string OutputId,
    string Role,
    string Outcome,
    string? Code,
    Guid? EntityId,
    bool ChangedByHand,
    int? ChangedSinceRelease,
    SlotNotesDto? Notes,
    int? StationLinksLost,
    bool? ReadingFailed,
    bool NotOnCaveDocuments = false,
    bool OnlyForPlacers = false,
    bool ReadByFewer = false);

/// <summary>What tending a thing of the cave did: narrowed to the cave's audience, detached, attached elsewhere, its tie restored, its version adopted.</summary>
public sealed record SlotNotesDto(bool Narrowed, bool Detached, int AttachedElsewhere, bool TieRestored, Guid? AdoptedFromVersion);

/// <summary>
/// One change of a cave's record: the field (<c>length</c> or <c>depth</c>), in metres, how the
/// two values agree, the code when it is not made, and who wrote the value replaced
/// (<c>nobody</c>, <c>this</c>, <c>person</c> or <c>repository</c>).
/// </summary>
public sealed record CaveRecordChangeDto(
    string TargetId,
    Guid CaveId,
    string Field,
    decimal? Old,
    decimal? New,
    string? Agreement,
    string? Code,
    string? LastWrittenBy);

/// <summary>
/// A publication of a linked repository. <paramref name="Queued"/> while its job has not started.
/// The list leaves <paramref name="Actions"/> and <paramref name="CaveRecord"/> out; the single
/// publication carries them once it has been applied.
/// </summary>
/// <param name="Number">Its number among the link's publications.</param>
/// <param name="ReleaseNumber">The release it publishes.</param>
/// <param name="PreviousReleaseNumber">The release the stage held before it.</param>
/// <param name="Kind"><c>publish</c> or <c>rollback</c>.</param>
/// <param name="Mode"><c>manual</c> or <c>automatic</c>.</param>
/// <param name="Status"><c>applying</c>, <c>applied</c> or <c>failed</c>.</param>
/// <param name="Queued">Its job has not started yet.</param>
/// <param name="ErrorCode">The stable code it failed with.</param>
/// <param name="PublishedBy">The account it was published as.</param>
/// <param name="StartedAt">When its job started.</param>
/// <param name="FinishedAt">When it ended.</param>
/// <param name="Targets">The targets it covers.</param>
/// <param name="Acknowledged">The powers agreed to.</param>
/// <param name="Actions">What each output became.</param>
/// <param name="CaveRecord">What it did to the caves' records.</param>
/// <param name="AutoPublish">On the answer that asked for it: <c>switchedOff</c> when a rollback switched automatic publishing off, else <c>unchanged</c>.</param>
/// <param name="Tag">The tag it leaves in the repository; null where it leaves none.</param>
public sealed record PipelinePublicationDto(
    int Number,
    int ReleaseNumber,
    int? PreviousReleaseNumber,
    string Kind,
    string Mode,
    string Status,
    bool Queued,
    string? ErrorCode,
    PipelineOwnerDto? PublishedBy,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    IReadOnlyList<string> Targets,
    IReadOnlyList<string> Acknowledged,
    IReadOnlyList<PublishActionDto>? Actions,
    IReadOnlyList<CaveRecordChangeDto>? CaveRecord,
    string? AutoPublish = null,
    PublicationTagDto? Tag = null);

/// <summary>The tag a publication leaves on its commit in the repository on the installation's own git server.</summary>
/// <param name="Name">The tag's name.</param>
/// <param name="WrittenAt">When it was written; null until it is.</param>
/// <param name="ErrorCode">Why it is not written yet, or never will be; null while nothing has gone wrong.</param>
public sealed record PublicationTagDto(string Name, DateTimeOffset? WrittenAt, string? ErrorCode);
