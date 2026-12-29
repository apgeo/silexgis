// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Joins;

namespace SilexGis.Api.Features.PipelineJoins;

/// <summary>A linked repository a survey may be joined to by the caller.</summary>
/// <param name="ProjectId">The linked repository.</param>
/// <param name="ProjectName">Its name.</param>
/// <param name="Branch">The branch that would be read.</param>
/// <param name="JoinId">The caller's own open join of this survey to it; null when there is none.</param>
public sealed record PipelineJoinTargetDto(Guid ProjectId, string ProjectName, string Branch, Guid? JoinId);

/// <summary>A survey the caller may join to a linked repository's project.</summary>
/// <param name="UploadId">The upload that holds it.</param>
/// <param name="Title">Its title.</param>
/// <param name="VersionAt">When it was sent.</param>
/// <param name="CaveId">Its cave.</param>
/// <param name="CaveName">Its cave's name.</param>
/// <param name="JoinId">The caller's own open join of it to this repository; null when there is none.</param>
public sealed record PipelineJoinUploadDto(Guid UploadId, string Title, DateTimeOffset VersionAt, Guid CaveId, string? CaveName, Guid? JoinId);

/// <summary>Starts joining a survey to the project of a linked repository.</summary>
/// <param name="UploadId">The upload that holds the survey.</param>
/// <param name="ProjectId">The linked repository.</param>
/// <param name="TargetId">The build target whose Therion configuration says where the project begins; null for the first.</param>
public sealed record CreatePipelineJoinRequest(Guid UploadId, Guid ProjectId, string? TargetId = null);

public sealed class CreatePipelineJoinRequestValidator : AbstractValidator<CreatePipelineJoinRequest>
{
    public CreatePipelineJoinRequestValidator()
    {
        RuleFor(x => x.UploadId).NotEmpty();
        RuleFor(x => x.ProjectId).NotEmpty();
        RuleFor(x => x.TargetId).Must(t => t is null || Domain.Pipelines.PipelineNames.IsName(t)).WithMessage("Give the id of a build target.");
    }
}

/// <summary>Reads the branch again for a join and keeps its request.</summary>
/// <param name="TargetId">Another build target to begin at; null to keep the one it has.</param>
public sealed record RefreshPipelineJoinRequest(string? TargetId = null);

public sealed class RefreshPipelineJoinRequestValidator : AbstractValidator<RefreshPipelineJoinRequest>
{
    public RefreshPipelineJoinRequestValidator() =>
        RuleFor(x => x.TargetId).Must(t => t is null || Domain.Pipelines.PipelineNames.IsName(t)).WithMessage("Give the id of a build target.");
}

/// <summary>Changes what a join asks for, and checks it.</summary>
/// <param name="Revision">The join's revision the change was made from; another one is refused as out of date.</param>
/// <param name="Request">The whole request.</param>
public sealed record ChangePipelineJoinRequest(int Revision, JoinRequest Request);

public sealed class ChangePipelineJoinRequestValidator : AbstractValidator<ChangePipelineJoinRequest>
{
    public ChangePipelineJoinRequestValidator() =>
        RuleFor(x => x.Request).NotNull().DependentRules(() => RuleFor(x => x.Request).Custom((request, context) =>
        {
            foreach (var problem in JoinRequestRules.Problems(request))
            {
                context.AddFailure("request." + problem.Field, problem.Message);
            }
        }));
}

/// <summary>A build the join's page shows: which commit it built and the model it made.</summary>
/// <param name="RunId">The build.</param>
/// <param name="Commit">The commit it built, full hexadecimal.</param>
/// <param name="SameCommit">Whether that is the commit the join was prepared from.</param>
/// <param name="ModelArtefactId">The file of the build that holds its model, for the viewer; null when it made none.</param>
/// <param name="ModelFileName">That file's name.</param>
public sealed record PipelineJoinBuildDto(Guid RunId, string? Commit, bool SameCommit, Guid? ModelArtefactId, string? ModelFileName);

/// <summary>The newest trial build of a join.</summary>
/// <param name="RunId">The build.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="ErrorCode">Why it failed; null otherwise.</param>
/// <param name="Current">Whether it was made with the files as they are now.</param>
/// <param name="CreatedAt">When it was asked for.</param>
/// <param name="FinishedAt">When it ended.</param>
/// <param name="ModelArtefactId">The file of the build that holds the joined model; null when it made none.</param>
/// <param name="ModelFileName">That file's name.</param>
public sealed record PipelineJoinTrialDto(
    Guid RunId,
    PipelineStatus Status,
    string? ErrorCode,
    bool Current,
    DateTimeOffset CreatedAt,
    DateTimeOffset? FinishedAt,
    Guid? ModelArtefactId,
    string? ModelFileName);

/// <summary>One person's join of a survey to a linked repository's project, as its maker alone sees it.</summary>
/// <param name="Id">The join.</param>
/// <param name="ProjectId">The linked repository.</param>
/// <param name="ProjectName">Its name.</param>
/// <param name="Branch">The branch read.</param>
/// <param name="UploadId">The upload that holds the survey.</param>
/// <param name="UploadTitle">Its title.</param>
/// <param name="CaveId">The survey's cave.</param>
/// <param name="State">Where the preparing or the checking stands.</param>
/// <param name="ErrorCode">Why it failed; null otherwise.</param>
/// <param name="Commit">The commit it was prepared from, full hexadecimal; null until it was read.</param>
/// <param name="Moved">Whether the branch is known to have newer commits than that.</param>
/// <param name="Revision">Raised by every change; a change names the one it was made from.</param>
/// <param name="Request">What was asked for last; null until anything was.</param>
/// <param name="Reading">What the two surveys hold; null until they were read.</param>
/// <param name="Check">The last check; null until there was one.</param>
/// <param name="CheckCurrent">Whether that check is of the present revision.</param>
/// <param name="Before">The newest successful ordinary build whose model stands for the project; null when there is none.</param>
/// <param name="Trial">The newest trial build; null when there is none.</param>
/// <param name="CanTry">Whether a trial may be started now.</param>
/// <param name="CannotTryCode">Why not, as a code; null when it may.</param>
/// <param name="CanDownload">Whether the changed files may be downloaded now.</param>
/// <param name="RefreshAfter">When the branch may be read again: at most once a minute.</param>
/// <param name="CreatedAt">When it was started.</param>
/// <param name="ExpiresAt">When it is removed, unless it is changed before.</param>
public sealed record PipelineJoinDto(
    Guid Id,
    Guid ProjectId,
    string ProjectName,
    string Branch,
    Guid UploadId,
    string UploadTitle,
    Guid CaveId,
    PipelineJoinState State,
    string? ErrorCode,
    string? Commit,
    bool Moved,
    int Revision,
    JoinRequest? Request,
    JoinReading? Reading,
    JoinCheck? Check,
    bool CheckCurrent,
    PipelineJoinBuildDto? Before,
    PipelineJoinTrialDto? Trial,
    bool CanTry,
    string? CannotTryCode,
    bool CanDownload,
    DateTimeOffset RefreshAfter,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt);

/// <summary>An open join in its maker's list.</summary>
public sealed record PipelineJoinListItemDto(
    Guid Id, Guid ProjectId, string ProjectName, Guid UploadId, string UploadTitle, PipelineJoinState State, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

/// <summary>One station that can be chosen.</summary>
/// <param name="Name">Its full name, which a request names it by, as in <c>12@north.system</c>.</param>
/// <param name="Station">Its own name, as in <c>12</c>.</param>
/// <param name="Survey">The survey it is in, as in <c>north.system</c>; empty at the top level.</param>
/// <param name="Path">The name a compiled model gives it, outermost first, as in <c>system.north.12</c>.</param>
/// <param name="File">The file that holds it.</param>
/// <param name="Hint">Why it is offered first; null for the rest.</param>
public sealed record PipelineJoinStationDto(string Name, string Station, string Survey, string Path, string File, PipelineJoinStationHint? Hint);

/// <summary>A page of stations.</summary>
/// <param name="Items">At most fifty, the suggested ones first.</param>
/// <param name="Next">What to ask for the page after this one with; null at the end.</param>
/// <param name="Total">How many match in all.</param>
public sealed record PipelineJoinStationsDto(IReadOnlyList<PipelineJoinStationDto> Items, long? Next, int Total);

/// <summary>A place the new survey can be read from.</summary>
/// <param name="File">The file the line goes into.</param>
/// <param name="Survey">The survey it goes into, by its full name; empty for the file's own top level.</param>
/// <param name="Reason">
/// Why it is offered: <c>already-ties</c> (it already holds ties for this survey), <c>file-of-ties</c>
/// (it holds ties), <c>survey-itself</c> (the survey of the station), <c>above</c> (a survey above it).
/// </param>
/// <param name="Chosen">Whether it is the one SilexGIS takes when none is chosen.</param>
public sealed record PipelineJoinPlaceDto(string File, string Survey, string Reason, bool Chosen);

/// <summary>What the join changes, as a patch.</summary>
/// <param name="Text">The patch, cut after 256 KiB.</param>
/// <param name="Truncated">Whether it was cut; the download has all of it.</param>
public sealed record PipelineJoinDiffDto(string Text, bool Truncated);

/// <summary>The project before the join, the new survey, and the two joined.</summary>
/// <param name="TrialRunId">The trial compared; null when there is none.</param>
/// <param name="TrialStatus">Where that trial stands; the figures are complete once it succeeded.</param>
/// <param name="TrialCurrent">Whether it was made with the files as they are now.</param>
/// <param name="BeforeRunId">The ordinary build of the same commit it is compared with; null when there is none — nothing else is compared with silently.</param>
/// <param name="Commit">The commit both built.</param>
/// <param name="Figures">The figures; null until the trial succeeded.</param>
public sealed record PipelineJoinComparisonDto(
    Guid? TrialRunId, PipelineStatus? TrialStatus, bool TrialCurrent, Guid? BeforeRunId, string? Commit, JoinComparison? Figures);

/// <summary>The trial build just started.</summary>
/// <param name="RunId">The build.</param>
public sealed record PipelineJoinTrialStartedDto(Guid RunId);
