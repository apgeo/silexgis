// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>One release of a link, as its list and its page show it.</summary>
/// <param name="Number">Its number within the link, from 1.</param>
/// <param name="SourceRef">The branch or tag the build built.</param>
/// <param name="CommitSha">The commit it was built from.</param>
/// <param name="CommitTime">When that commit was made, when the build read it.</param>
/// <param name="CreatedAt">When it was recorded.</param>
/// <param name="Origin">Where it was built: <c>outside</c> for a build of the link's repository.</param>
/// <param name="ArchiveOnly">It holds no compiled output: the commit was kept as it was, with no compiler.</param>
/// <param name="FilesAvailable">Every file of it is still in the build store, so it can be downloaded and published.</param>
/// <param name="LiveFor">The targets it is Live for: the release of the newest publication that covered each. Empty for most.</param>
/// <param name="IsNewest">It is the link's newest release.</param>
/// <param name="Targets">What each target's compile measured.</param>
/// <param name="Missing">The outputs the definition asked for that its build did not make.</param>
/// <param name="RunId">The build that recorded it, while that build is kept.</param>
/// <param name="Checks">What the definition's checks said of it; empty when it asked for none.</param>
/// <param name="Stages">The named stages of its own definition, and whether it is or could be on each.</param>
public sealed record PipelineReleaseSummaryDto(
    int Number,
    string SourceRef,
    string CommitSha,
    DateTimeOffset? CommitTime,
    DateTimeOffset CreatedAt,
    string Origin,
    bool ArchiveOnly,
    bool FilesAvailable,
    IReadOnlyList<string> LiveFor,
    bool IsNewest,
    IReadOnlyList<ReleaseTargetFiguresDto> Targets,
    IReadOnlyList<ReleaseMissingDto> Missing,
    Guid? RunId,
    IReadOnlyList<PipelineCheckResultDto> Checks,
    IReadOnlyList<ReleaseStageDto> Stages);

/// <summary>
/// What one target's compile measured: the length and the depth of the underground passages of its
/// model, and whether its log says where it is. A member is null when it cannot be told.
/// </summary>
/// <param name="TargetId">The target.</param>
/// <param name="LengthM">The length of the underground passages, in metres, a passage surveyed twice counted once.</param>
/// <param name="DepthM">The height between the highest and the lowest point of those passages, in metres.</param>
/// <param name="Georeferenced">Whether the survey has a coordinate system.</param>
public sealed record ReleaseTargetFiguresDto(string TargetId, decimal? LengthM, decimal? DepthM, bool? Georeferenced);

/// <summary>An output the definition asked of a target that its build did not make.</summary>
/// <param name="TargetId">The target.</param>
/// <param name="OutputId">The output's id.</param>
public sealed record ReleaseMissingDto(string TargetId, string OutputId);

/// <summary>A release with its manifest and the publications it was the subject of.</summary>
/// <param name="Summary">What the list shows of it.</param>
/// <param name="Template">The template its definition took its sections from, as <c>name@version</c>.</param>
/// <param name="DefinitionSource">Where its definition came from: <c>repository</c> or <c>project</c>.</param>
/// <param name="Outputs">Its files, one per output of each target.</param>
/// <param name="Publications">The numbers of the publications that published it, oldest first.</param>
public sealed record PipelineReleaseDto(
    PipelineReleaseSummaryDto Summary,
    string? Template,
    string DefinitionSource,
    IReadOnlyList<ReleaseOutputDto> Outputs,
    IReadOnlyList<int> Publications);

/// <summary>One output of a release: its file and what publishing it does. No corner, path or position.</summary>
/// <param name="TargetId">The target.</param>
/// <param name="OutputId">The output's id.</param>
/// <param name="Export">The catalogue name of the export it is, when it is one.</param>
/// <param name="FileName">The name it is downloaded under.</param>
/// <param name="SizeBytes">Its size, every file of it together.</param>
/// <param name="Sha256">Its hash, the first file's when it has several.</param>
/// <param name="Files">How many files it is.</param>
/// <param name="PublishTo">What publishing it writes: <c>model</c>, <c>document</c>, <c>vector-layer</c>, or <c>none</c> for a download only.</param>
/// <param name="Current">For a model: publishing it makes it the cave's current model.</param>
/// <param name="Overlay">How a map made of it is placed, when the definition says: <c>manual</c>.</param>
public sealed record ReleaseOutputDto(
    string TargetId,
    string OutputId,
    string? Export,
    string FileName,
    long SizeBytes,
    string Sha256,
    int Files,
    string PublishTo,
    bool Current,
    string? Overlay);

/// <summary>Two releases of one link side by side: their outputs by hash, and each target's figures.</summary>
/// <param name="Number">The release asked for.</param>
/// <param name="With">The release it is compared with.</param>
/// <param name="Outputs">Every output of either, by target and id.</param>
/// <param name="Targets">Every target of either, with both releases' figures.</param>
public sealed record PipelineReleaseComparisonDto(
    int Number,
    int With,
    IReadOnlyList<ReleaseOutputComparisonDto> Outputs,
    IReadOnlyList<ReleaseFiguresComparisonDto> Targets);

/// <summary>One output in two releases.</summary>
/// <param name="TargetId">The target.</param>
/// <param name="OutputId">The output's id.</param>
/// <param name="State"><c>equal</c> or <c>different</c> (by hash) when both have it; <c>onlyHere</c> or <c>onlyThere</c> when one has.</param>
/// <param name="SizeBytes">Its size in the release asked for.</param>
/// <param name="WithSizeBytes">Its size in the release it is compared with.</param>
public sealed record ReleaseOutputComparisonDto(string TargetId, string OutputId, string State, long? SizeBytes, long? WithSizeBytes);

/// <summary>One target's figures in two releases, and how they differ.</summary>
/// <param name="TargetId">The target.</param>
/// <param name="Figures">Its figures in the release asked for; null when that release has no such target.</param>
/// <param name="WithFigures">Its figures in the release it is compared with.</param>
/// <param name="LengthChangeM">The length asked for less the length compared with, when both are known.</param>
/// <param name="DepthChangeM">The depth asked for less the depth compared with, when both are known.</param>
public sealed record ReleaseFiguresComparisonDto(
    string TargetId, ReleaseTargetFiguresDto? Figures, ReleaseTargetFiguresDto? WithFigures, decimal? LengthChangeM, decimal? DepthChangeM);

/// <summary>One target of a link: whether its definition still names it, the cave it publishes to, and what is Live for it.</summary>
/// <param name="TargetId">The target.</param>
/// <param name="InDefinition">The link's definition names it now; false for a target only old releases or a kept binding have.</param>
/// <param name="CaveId">
/// The cave it publishes to: the cave it is bound to, else the link's own. Null when it publishes
/// nowhere: the cave it is bound to is in the bin or gone, or it is bound and the definition no
/// longer names it.
/// </param>
/// <param name="CaveName">That cave's name; null with the id.</param>
/// <param name="Bound">It is bound to a cave of its own — a binding kept while the definition does not name it included.</param>
/// <param name="BoundCaveGone">The cave it was bound to is in the bin or no longer there.</param>
/// <param name="LiveReleaseNumber">The release that is Live for it, if any was published.</param>
/// <param name="LivePublicationNumber">The publication that made it Live.</param>
public sealed record PipelineTargetDto(
    string TargetId,
    bool InDefinition,
    Guid? CaveId,
    string? CaveName,
    bool Bound,
    bool BoundCaveGone,
    int? LiveReleaseNumber,
    int? LivePublicationNumber);

/// <summary>What a link shows as Live: its newest applied publication.</summary>
/// <param name="ReleaseNumber">The release it published.</param>
/// <param name="PublicationNumber">Its number.</param>
/// <param name="PublishedAt">When it ended.</param>
/// <param name="Uniform">Every target's Live release is that one; false when targets show different releases, each in the targets' list.</param>
public sealed record PipelineLiveDto(int ReleaseNumber, int PublicationNumber, DateTimeOffset? PublishedAt, bool Uniform);

/// <summary>A publication of a link that is applying.</summary>
/// <param name="Number">The publication's number.</param>
/// <param name="ReleaseNumber">The release it publishes.</param>
/// <param name="Queued">Its job has not started yet.</param>
public sealed record PipelineApplyingDto(int Number, int ReleaseNumber, bool Queued);

/// <summary>A link's newest release.</summary>
/// <param name="Number">Its number.</param>
/// <param name="CommitSha">The commit it was built from.</param>
/// <param name="CreatedAt">When it was recorded.</param>
/// <param name="Waiting">It is newer than what is Live for one of its targets, and no publication of the link is applying.</param>
public sealed record PipelineNewestReleaseDto(int Number, string CommitSha, DateTimeOffset CreatedAt, bool Waiting);

/// <summary>A page of a link's releases, newest first.</summary>
public sealed record PipelineReleasePageQuery(
    [property: FromQuery(Name = "page")] int? Page,
    [property: FromQuery(Name = "pageSize")] int? PageSize);

public sealed class PipelineReleasePageQueryValidator : AbstractValidator<PipelineReleasePageQuery>
{
    public PipelineReleasePageQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, Common.Paging.MaxPageSize);
    }
}

/// <summary>Which target's output a release's file is, when more than one target has that output id.</summary>
public sealed record PipelineReleaseFileQuery(
    [property: FromQuery(Name = "target")] string? Target);

public sealed class PipelineReleaseFileQueryValidator : AbstractValidator<PipelineReleaseFileQuery>
{
    public PipelineReleaseFileQueryValidator()
    {
        RuleFor(x => x.Target).Must(PipelineNames.IsName).When(x => x.Target is not null)
            .WithMessage("Give the target by its id as the pipeline file names it.");
    }
}

/// <summary>"Latest": which target, and whether what is on a stage, or the newest release, is asked for rather than what is published.</summary>
public sealed record PipelineLatestQuery(
    [property: FromQuery(Name = "target")] string? Target,
    [property: FromQuery(Name = "stage")] string? Stage)
{
    /// <summary>The newest release's file instead of the published one.</summary>
    public const string Preview = "preview";
}

public sealed class PipelineLatestQueryValidator : AbstractValidator<PipelineLatestQuery>
{
    public PipelineLatestQueryValidator()
    {
        RuleFor(x => x.Target).Must(PipelineNames.IsName).When(x => x.Target is not null)
            .WithMessage("Give the target by its id as the pipeline file names it.");
        RuleFor(x => x.Stage).Must(s => PipelineNames.IsName(s) && s != PipelineStageNames.Live).When(x => x.Stage is not null)
            .WithMessage("Give preview for the newest release, or the name of a stage of the pipeline file. What is published is asked for without a stage.");
    }
}

/// <summary>The release a release is compared with.</summary>
public sealed record PipelineReleaseCompareQuery(
    [property: FromQuery(Name = "with")] int? With);

public sealed class PipelineReleaseCompareQueryValidator : AbstractValidator<PipelineReleaseCompareQuery>
{
    public PipelineReleaseCompareQueryValidator()
    {
        RuleFor(x => x.With).NotNull().GreaterThanOrEqualTo(1);
    }
}
