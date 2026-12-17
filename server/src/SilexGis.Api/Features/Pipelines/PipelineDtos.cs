// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Persistence.Configurations;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>Whether repository builds are offered here, and what a build has to work with.</summary>
/// <param name="Enabled">Whether builds are offered at all; when not, every other pipeline route answers not-found.</param>
/// <param name="CompilerAvailable">Whether builds are compiled; without a compiler, or with one that runs unsandboxed, they are archived only.</param>
/// <param name="PollMinutes">How often watched branches are looked at, in minutes; zero when nothing is watched.</param>
/// <param name="LocalRepositories">Whether a repository may be named by a path on the server.</param>
public sealed record PipelineStatusDto(bool Enabled, bool CompilerAvailable, int PollMinutes, bool LocalRepositories);

/// <summary>A repository linked to a cave. The token is never answered; only whether there is one.</summary>
public sealed record PipelineProjectDto(
    Guid Id,
    Guid CaveId,
    Guid? CaveSurveyId,
    string Name,
    string RepositoryUrl,
    string Branch,
    string? Username,
    bool HasToken,
    string Thconfig,
    int? Scale,
    bool Watching,
    string? LastSeenCommit,
    DateTimeOffset? LastPolledAt,
    string? PollErrorCode,
    bool Writable,
    DateTimeOffset CreatedAt);

/// <summary>One step of a build.</summary>
public sealed record PipelineStepDto(
    string StepId,
    string StepType,
    int Position,
    PipelineStatus Status,
    int Attempt,
    string? ToolVersion,
    string? ErrorCode,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt);

/// <summary>One build of a repository, with its steps; the upload it became has the log.</summary>
public sealed record PipelineRunDto(
    Guid Id,
    PipelineTrigger Trigger,
    string Ref,
    string? CommitSha,
    PipelineStatus Status,
    string? ErrorCode,
    string? ErrorMessage,
    Guid? SurveyUploadId,
    string? PlanSchema,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    IReadOnlyList<PipelineStepDto> Steps);

/// <summary>
/// A repository to link, or the new settings of a linked one. <see cref="Token"/> replaces the
/// stored token when given; <see cref="ClearToken"/> removes it; neither keeps it.
/// </summary>
public sealed record PipelineProjectRequest(
    string Name,
    string RepositoryUrl,
    string Branch,
    string? Username,
    string? Token,
    bool ClearToken,
    string Thconfig,
    int? Scale,
    bool Watching);

public sealed class PipelineProjectRequestValidator : AbstractValidator<PipelineProjectRequest>
{
    public const int MaxTokenLength = 1000;

    public PipelineProjectRequestValidator(IOptions<PipelineOptions> options)
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(PipelineProjectConfiguration.NameLength)
            .Must(n => n is null || !n.Any(char.IsControl)).WithMessage("The name holds a control character.");
        RuleFor(x => x.RepositoryUrl)
            .Must(u => GitRemote.AllowedUrl(u, options.Value.AllowLocalRepositories))
            .WithMessage(options.Value.AllowLocalRepositories
                ? "Give the repository's https:// address, or a file:// path on this server, with no user name or password in it."
                : "Give the repository's https:// address, with no user name or password in it.");
        RuleFor(x => x.Branch).Must(GitRemote.AllowedBranch)
            .WithMessage("That is not a branch name git accepts here.");
        RuleFor(x => x.Username).MaximumLength(PipelineProjectConfiguration.UsernameLength)
            .Must(u => u is null || !u.Any(c => char.IsControl(c) || c == ':')).WithMessage("The user name holds a character it may not.");
        RuleFor(x => x.Token).MaximumLength(MaxTokenLength)
            .Must(t => t is null || !t.Any(char.IsControl)).WithMessage("The token holds a control character.");
        RuleFor(x => x.Thconfig).Must(t => PipelineDefinition.RelativePath(t) is not null)
            .WithMessage("Give the Therion configuration's path inside the repository, such as 'thconfig' or 'cave/thconfig'.");
        RuleFor(x => x.Scale).InclusiveBetween(PipelineDefinition.MinScale, PipelineDefinition.MaxScale);
    }
}
