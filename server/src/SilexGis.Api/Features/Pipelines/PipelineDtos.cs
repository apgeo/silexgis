// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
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
/// <param name="FileSchema">The name the pipeline file's JSON Schema is served under, at <c>/api/v1/pipelines/schema/{name}</c>.</param>
public sealed record PipelineStatusDto(bool Enabled, bool CompilerAvailable, int PollMinutes, bool LocalRepositories, string FileSchema);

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
/// <param name="StepId">The step's id within the plan, such as <c>fetch</c> or <c>compile.main</c>.</param>
/// <param name="Placement">Where the plan says it runs, such as <c>api</c>.</param>
/// <param name="DependsOn">The ids of the steps it waits for.</param>
/// <param name="TargetId">The pipeline file's target it belongs to, for a step made for one.</param>
/// <param name="Reused">An earlier build's equal result stands in for it, so it was not run.</param>
/// <param name="Cancellable">Whether it can be stopped midway.</param>
/// <param name="ErrorMessage">The fixed sentence for <paramref name="ErrorCode"/>; the step's own words are in its log.</param>
/// <param name="ProgressFraction">How far the running step says it has got, from 0 to 1.</param>
/// <param name="ProgressMessage">A fixed word for the stage it is at.</param>
/// <param name="LogBytes">How long its log is, in bytes.</param>
/// <param name="LogTruncated">Its log reached its limit and the rest was left out.</param>
public sealed record PipelineStepDto(
    string StepId,
    string StepType,
    int Position,
    PipelineStatus Status,
    int Attempt,
    string? ToolVersion,
    string? ErrorCode,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    string? Placement,
    IReadOnlyList<string> DependsOn,
    string? TargetId,
    bool Reused,
    bool Cancellable,
    string? ErrorMessage,
    float? ProgressFraction,
    string? ProgressMessage,
    long LogBytes,
    bool LogTruncated);

/// <summary>Something wrong with the definition a build was to be planned from, at its place in the pipeline file.</summary>
/// <param name="Code">A stable code; the client translates by it.</param>
/// <param name="Message">A sentence in English, written by SilexGIS, for a code the client has no words for.</param>
/// <param name="Line">The line in the pipeline file, from 1; null when the definition did not come from a file.</param>
/// <param name="Column">The column in the pipeline file, from 1; null when the definition did not come from a file.</param>
public sealed record PipelineProblemDto(string Code, string Message, int? Line, int? Column);

/// <summary>Something the reader should know about a build that runs nonetheless, such as there being no compiler.</summary>
public sealed record PipelineWarningDto(string Code, string Message);

/// <summary>One build of a repository, with its steps; the upload it became has the outputs.</summary>
/// <param name="ErrorMessage">The fixed sentence for <paramref name="ErrorCode"/>.</param>
/// <param name="DefinitionSource">Whether it was planned from the project's settings or from the pipeline file of its commit; null until planned.</param>
/// <param name="Template">The template its definition extends; null until planned.</param>
/// <param name="CancelRequested">Somebody asked for it to stop.</param>
/// <param name="RetryOfRunId">The build this one runs again.</param>
/// <param name="RetryFromStep">The step it runs again from.</param>
/// <param name="Problems">Why its definition could not be planned; empty when it could.</param>
/// <param name="Warnings">What its plan says the reader should know.</param>
/// <param name="CanCancel">Whether the caller may stop it now.</param>
/// <param name="CanRetry">Whether the caller may run it again now.</param>
/// <param name="Superseded">A later build of the repository has been made since, so this one cannot be run again.</param>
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
    IReadOnlyList<PipelineStepDto> Steps,
    PipelineDefinitionSource? DefinitionSource,
    string? Template,
    bool CancelRequested,
    Guid? RetryOfRunId,
    string? RetryFromStep,
    IReadOnlyList<PipelineProblemDto> Problems,
    IReadOnlyList<PipelineWarningDto> Warnings,
    bool CanCancel,
    bool CanRetry,
    bool Superseded);

/// <summary>A piece of a step's log: whole chunks from the one holding the offset asked for.</summary>
/// <param name="Offset">Where <paramref name="Text"/> starts in the log, in bytes: at or before the offset asked for.</param>
/// <param name="NextOffset">Where the next piece starts: the offset to ask for next.</param>
/// <param name="Complete">The step has ended and <paramref name="NextOffset"/> is the end of its log.</param>
/// <param name="Truncated">The log reached its limit and the rest was left out.</param>
/// <param name="Text">The log's text from <paramref name="Offset"/>.</param>
public sealed record PipelineStepLogDto(long Offset, long NextOffset, bool Complete, bool Truncated, string Text);

/// <summary>Runs an ended build again.</summary>
/// <param name="FromStep">
/// The step to run again from: it and every step after it are run, and nothing of theirs is
/// reused. Null runs it again from its step of lowest position that failed or was stopped.
/// </param>
public sealed record RetryPipelineRunRequest(string? FromStep);

public sealed class RetryPipelineRunRequestValidator : AbstractValidator<RetryPipelineRunRequest>
{
    public RetryPipelineRunRequestValidator()
    {
        RuleFor(x => x.FromStep)
            .Must(s => s is null || RunPlan.IsStepId(s))
            .WithMessage("That is not the id of a step.");
    }
}

/// <summary>Which piece of a step's log to answer.</summary>
/// <param name="Offset">The byte offset to start at; 0, the start, when not given.</param>
/// <param name="Limit">At most how many bytes to answer beyond the chunk holding the offset; 65,536 when not given.</param>
public sealed record PipelineStepLogQuery(
    [property: FromQuery(Name = "offset")] long? Offset,
    [property: FromQuery(Name = "limit")] int? Limit)
{
    public const int DefaultLimit = 65_536;
    public const int MaxLimit = 262_144;
}

public sealed class PipelineStepLogQueryValidator : AbstractValidator<PipelineStepLogQuery>
{
    public PipelineStepLogQueryValidator()
    {
        RuleFor(x => x.Offset).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Limit).InclusiveBetween(1, PipelineStepLogQuery.MaxLimit);
    }
}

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
