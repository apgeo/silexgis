// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>What the caller may do with a linked repository they see; the screens draw every control from these.</summary>
/// <param name="Edit">Change its settings: the name, what is built, watching, who sees it.</param>
/// <param name="EditSource">Change where it is fetched from — the address, the branch, the user name, the token. Needs the right to change the cave as well.</param>
/// <param name="Operate">Stop a build.</param>
/// <param name="Build">Build it now, run a build again, keep one, or try one at another scale. Writes nothing to the cave, so asks nothing of it.</param>
/// <param name="Logs">Read a step's log.</param>
/// <param name="Manage">Give other people rights on it.</param>
/// <param name="HandOver">Make somebody else its owner: managing it, and holding everything its owner holds.</param>
/// <param name="Unlink">Remove the link; the survey it built stays.</param>
/// <param name="Publish">
/// Publish a build into the cave, or roll one back: Publish was given to the caller on the link by
/// a rule — owning it or administering the installation does not give it — and the caller may change
/// the link's cave.
/// </param>
/// <param name="SetAutoPublish">Switch automatic publishing on: as <paramref name="Publish"/>, for every cave the link covers. Switching it off needs <paramref name="Edit"/> only.</param>
public sealed partial record PipelineProjectRightsDto(
    bool Edit, bool EditSource, bool Operate, bool Build, bool Logs, bool Manage, bool HandOver, bool Unlink,
    bool Publish, bool SetAutoPublish);

/// <summary>Whose linked repository it is.</summary>
/// <param name="Name">The name the caller may be shown for that account.</param>
public sealed record PipelineOwnerDto(Guid Id, string Name);

/// <summary>A caving group a linked repository may be bound to.</summary>
public sealed record PipelineCavingGroupDto(Guid Id, string Name);

/// <summary>What the dialog that links a repository to a cave may offer the caller.</summary>
/// <param name="CanLink">Whether the caller may link a repository to this cave: they may change the cave.</param>
/// <param name="CavingGroups">The caller's own caving groups they may bind a link to, by name.</param>
/// <param name="GitServer">What the installation's own git server offers the link; null on an installation without one.</param>
public sealed record PipelineLinkOptionsDto(
    bool CanLink, IReadOnlyList<PipelineCavingGroupDto> CavingGroups, PipelineGitServerOptionsDto? GitServer = null);

/// <summary>Makes another account the owner of a linked repository.</summary>
public sealed record HandOverPipelineProjectRequest(Guid UserId);

public sealed class HandOverPipelineProjectRequestValidator : AbstractValidator<HandOverPipelineProjectRequest>
{
    public HandOverPipelineProjectRequestValidator()
    {
        RuleFor(x => x.UserId).NotEmpty();
    }
}

/// <summary>Makes another account the owner of every linked repository of an account, where the caller may.</summary>
public sealed record HandOverUserPipelineProjectsRequest(Guid ToUserId);

public sealed class HandOverUserPipelineProjectsRequestValidator : AbstractValidator<HandOverUserPipelineProjectsRequest>
{
    public HandOverUserPipelineProjectsRequestValidator()
    {
        RuleFor(x => x.ToUserId).NotEmpty();
    }
}

/// <summary>What a hand-over of every linked repository of an account did.</summary>
/// <param name="Moved">How many now belong to the new owner.</param>
/// <param name="NotMovedUnfit">How many stayed because the new owner could not build them.</param>
/// <param name="NotMovedOutOfReach">How many stayed because the caller may not see them or may not hand them over; the account's owner or a full administrator can.</param>
public sealed record HandOverResultDto(int Moved, int NotMovedUnfit, int NotMovedOutOfReach);

/// <summary>A linked repository an account owns, as the account's administration page lists it.</summary>
public sealed record UserPipelineProjectDto(Guid Id, string Name, Guid CaveId);

/// <summary>The linked repositories an account owns.</summary>
/// <param name="Visible">Those the caller could see, by name.</param>
/// <param name="Others">How many more there are that the caller may not see; never named.</param>
public sealed record UserPipelineProjectsDto(IReadOnlyList<UserPipelineProjectDto> Visible, int Others);
