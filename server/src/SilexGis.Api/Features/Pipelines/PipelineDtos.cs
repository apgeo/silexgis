// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Persistence.Configurations;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>Whether repository builds are offered here, and what a build has to work with.</summary>
/// <param name="Enabled">Whether builds are offered at all; when not, every other pipeline route answers not-found.</param>
/// <param name="CompilerAvailable">Whether builds are compiled, here or by a build worker; without either, or with a compiler that runs unsandboxed, they are archived only.</param>
/// <param name="PollMinutes">How often watched branches are looked at, in minutes; zero when nothing is watched.</param>
/// <param name="LocalRepositories">Whether a repository may be named by a path on the server.</param>
/// <param name="FileSchema">The name the pipeline file's JSON Schema is served under, at <c>/api/v1/pipelines/schema/{name}</c>.</param>
/// <param name="TemplateSchema">The name the JSON Schema of a template's document is served under, at the same route.</param>
/// <param name="PublishEveryBuildOffered">
/// Whether a link may be set to publish every successful build automatically, with nobody looking.
/// Off unless the operator turns it on; publishing after an approval and by hand are always offered.
/// </param>
/// <param name="JoinsOffered">Whether a survey may be joined to a linked repository's project here.</param>
/// <param name="ShellImages">The names of the images a repository's commands may run in; empty, the default, when this server runs none.</param>
public sealed record PipelineStatusDto(
    bool Enabled, bool CompilerAvailable, int PollMinutes, bool LocalRepositories, string FileSchema, string TemplateSchema,
    bool PublishEveryBuildOffered, bool JoinsOffered, IReadOnlyList<string> ShellImages);

/// <summary>A repository linked to a cave. The token is never answered; only whether there is one.</summary>
/// <param name="EveryCommit">
/// Whether its settings compile every commit and make it a version, even one that changes nothing
/// the build reads: the template's input when they take a template's sections, else any target set so.
/// </param>
/// <param name="Owner">Whose link it is: who holds every right on it, and whom automatic builds act as.</param>
/// <param name="Visibility">Who sees it without a grant: only people given rights, its club, or every signed-in account.</param>
/// <param name="CavingGroupId">The caving group it is bound to, whose members work with it through their group's rights.</param>
/// <param name="AudienceWiderThanCave">Its audience reaches people its cave's does not: it was set wider, or the cave was narrowed since.</param>
/// <param name="WatchPausedCode">Why automatic builds are not running though nothing is wrong with the repository, as a stable code; null while they run.</param>
/// <param name="WatchPausedSince">When that pause began.</param>
/// <param name="Can">What the caller may do with it.</param>
/// <param name="Definition">Its settings: a document of the pipeline file's schema, used while the repository has no pipeline file.</param>
/// <param name="Template">The template its settings take their sections from, as name@version; null when they give their own.</param>
/// <param name="TemplateState">
/// About that template: <c>current</c>; <c>newer</c> when a later version is published; <c>retired</c>;
/// <c>missing</c> when it resolves to nothing. Null with <paramref name="Template"/>.
/// </param>
/// <param name="StoreBytes">What its builds' stored files take, each file counted once.</param>
/// <param name="KeptRuns">How many of its builds are kept.</param>
/// <param name="StoreMaxBytes">The space limit a full administrator set for this repository alone; null when it has the installation's.</param>
/// <param name="StoreLimitBytes">The space limit its builds are held to: <paramref name="StoreMaxBytes"/>, else the installation's per-repository limit; null for none.</param>
/// <param name="CanSetStoreLimit">Whether the caller may set <paramref name="StoreMaxBytes"/>: full administrators only.</param>
/// <param name="MaxKeptRuns">How many of its builds may be kept at once.</param>
/// <param name="Publishing">How its releases reach its caves: by hand or automatically, in whose name, and whether that is paused.</param>
/// <param name="AutoPublish">
/// On the answer of a change of where it is fetched from or of its settings, what that did to its
/// automatic publishing: <c>unchanged</c>; <c>switchedOff</c>, because the caller could not publish
/// it themselves and it ran in somebody else's name; <c>takenOver</c>, because the caller could, and
/// it now runs in theirs with nothing agreed to yet. Null on every other answer.
/// </param>
public sealed partial record PipelineProjectDto(
    Guid Id,
    Guid CaveId,
    Guid? CaveSurveyId,
    string Name,
    string RepositoryUrl,
    string Branch,
    string? Username,
    bool HasToken,
    bool Watching,
    bool EveryCommit,
    string? LastSeenCommit,
    DateTimeOffset? LastPolledAt,
    string? PollErrorCode,
    DateTimeOffset CreatedAt,
    PipelineOwnerDto Owner,
    Visibility Visibility,
    Guid? CavingGroupId,
    bool AudienceWiderThanCave,
    string? WatchPausedCode,
    DateTimeOffset? WatchPausedSince,
    PipelineProjectRightsDto Can,
    JsonElement Definition,
    string? Template,
    string? TemplateState,
    long StoreBytes,
    int KeptRuns,
    long? StoreMaxBytes,
    long? StoreLimitBytes,
    bool CanSetStoreLimit,
    int MaxKeptRuns,
    PipelinePublishingDto Publishing,
    string? AutoPublish = null);

/// <summary>How a linked repository's releases reach its caves.</summary>
/// <param name="Mode">
/// <c>manual</c>: each waits for somebody to publish it; <c>afterApproval</c>: one whose change was
/// approved in SilexGIS is published automatically; <c>everyBuild</c>: every successful build is.
/// </param>
/// <param name="By">In whose name automatic publishing runs; null when it publishes by hand or that account is gone.</param>
/// <param name="Since">When automatic publishing was switched on in that name.</param>
/// <param name="Powers">What that account agreed automatic publishing may do, by the powers' names.</param>
/// <param name="PausedCode">Why automatic publishing is publishing nothing until somebody publishes by hand, as a stable code; null while it is not paused.</param>
/// <param name="PausedSince">When that pause began.</param>
public sealed record PipelinePublishingDto(
    PipelinePublishMode Mode,
    PipelineOwnerDto? By,
    DateTimeOffset? Since,
    IReadOnlyList<string> Powers,
    string? PausedCode,
    DateTimeOffset? PausedSince);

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
/// <param name="ProgressCode">The stage it is at, as a code the client words; null when it named none, or one this version does not know.</param>
/// <param name="Resources">What its last attempt used, as far as it was measured; null when nothing was.</param>
/// <param name="Worker">The name of the build worker that ran it; null for a step this server ran, one an earlier result stands in for, and one that has not ended.</param>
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
    bool LogTruncated,
    string? ProgressCode,
    PipelineStepResourcesDto? Resources,
    string? Worker);

/// <summary>
/// What one attempt of a step used, as far as the side that ran it measured: figures about the
/// step's own processes, which say nothing of where a cave is. A figure nobody measured is null.
/// </summary>
/// <param name="Source">Who measured: <c>wait4</c> (the launcher that waited for the step's process), <c>runner</c> (the runner's own clock) or <c>step</c> (the step itself, informational only).</param>
/// <param name="WallMs">How long it ran, in milliseconds.</param>
/// <param name="CpuMs">Processor time, user and kernel together, in milliseconds.</param>
/// <param name="MaxRssBytes">The memory of the largest single process of the step, in bytes — not the sum of its processes.</param>
/// <param name="OutputBytes">The bytes of output stored for it.</param>
/// <param name="KilledBy">
/// Why it was stopped from outside: <c>timeout</c>, <c>cancelled</c>, <c>cpu</c>, <c>file-size</c>,
/// <c>oom</c> or <c>disk</c>; null when it was not. <c>oom</c> says the container the compile ran in
/// ran out of memory while the compile was being ended: in the compile service that container holds
/// nothing but compiles, while where the application compiles in its own container the memory may
/// have been used by anything else running there.
/// </param>
/// <param name="Confinement">What confined it: <c>landlock</c>, <c>bwrap</c> or <c>none</c>; null when not known.</param>
public sealed record PipelineStepResourcesDto(
    string Source, long? WallMs, long? CpuMs, long? MaxRssBytes, long? OutputBytes, string? KilledBy, string? Confinement);

/// <summary>
/// One file a build's step made. No path of the server: <paramref name="Path"/> is the name the
/// step gave it among its outputs, such as <c>files/cave.pdf</c>.
/// </summary>
/// <param name="Id">The id to download it by.</param>
/// <param name="StepId">The step that made it.</param>
/// <param name="Port">The step's output it was made on.</param>
/// <param name="Kind">What it is: <c>therion.output</c>, <c>therion.config</c>, <c>therion.log</c>, <c>therion.inputs</c>, <c>git.snapshot</c> or <c>pipeline.file</c>.</param>
/// <param name="Path">Its name among the step's outputs.</param>
/// <param name="FileName">The name it is downloaded under: the last segment of <paramref name="Path"/>.</param>
/// <param name="SizeBytes">Its size in bytes.</param>
/// <param name="Sha256">The hash of its content, in lower-case hex.</param>
/// <param name="OutputId">The pipeline file's output it is, for a compiled output.</param>
/// <param name="TargetId">The pipeline file's target it belongs to.</param>
/// <param name="Available">Whether its content is still stored.</param>
/// <param name="MaySaveAsDocument">Whether it is a compiled output of a cave the caller may add things to.</param>
public sealed record PipelineArtefactDto(
    Guid Id,
    string StepId,
    string Port,
    string Kind,
    string Path,
    string FileName,
    long SizeBytes,
    string Sha256,
    string? OutputId,
    string? TargetId,
    bool Available,
    bool MaySaveAsDocument);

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
/// <param name="KeptAt">When it was marked to be kept; null when it is not kept. A kept build is never removed automatically.</param>
/// <param name="KeptNote">Why it is kept, in the words of who kept it; null for none.</param>
/// <param name="CanKeep">Whether the caller may keep it, or stop keeping it, now: it has ended and they may build the repository.</param>
/// <param name="TrialScale">
/// For a trial build, the scale it was asked to draw at in place of its settings', as 1 to this;
/// null for an ordinary build. A trial makes no version of the survey and changes nothing.
/// </param>
/// <param name="MapTooLarge">What its compile says of a map too large for a page at its scale, with the scales to try; null when every map was drawn.</param>
/// <param name="CanTryScale">Whether the caller may try a smaller scale now: its map was too large, a scale may fit it, and they may build the repository.</param>
/// <param name="CanUseScale">Whether the caller may take this trial's scale for good: a trial that drew every map, and they may change the link's settings.</param>
/// <param name="JoinTrial">Whether it tries a survey joined to the repository's project: a trial build, which makes no version of the survey, is not run again and is removed with the join.</param>
/// <param name="Checks">What the definition's checks said of it; empty when it asked for none, or they are not made yet.</param>
public sealed partial record PipelineRunDto(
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
    bool Superseded,
    DateTimeOffset? KeptAt,
    string? KeptNote,
    bool CanKeep,
    int? TrialScale,
    PipelineMapTooLargeDto? MapTooLarge,
    bool CanTryScale,
    bool CanUseScale,
    bool JoinTrial,
    IReadOnlyList<PipelineCheckResultDto> Checks);

/// <summary>A map that was too large for one page at the scale a build drew it at, and the scales to try instead.</summary>
/// <param name="DrawnAt">The scale it was drawn at, as 1 to this.</param>
/// <param name="PageLongestM">About how long the page's longest side would have been there, in metres; null when the compile's log did not measure the survey.</param>
/// <param name="MaximalScale">The largest scale Therion said the map fits at, as 1 to this; null when it did not say.</param>
/// <param name="Proposals">Up to three scales at which the map is reckoned to fit, smallest number first.</param>
/// <param name="NoScaleFits">By Therion's own limit the map fits a page at no scale a build draws at: nothing is proposed and no trial is taken.</param>
public sealed record PipelineMapTooLargeDto(
    int DrawnAt, double? PageLongestM, int? MaximalScale, IReadOnlyList<PipelineScaleProposalDto> Proposals, bool NoScaleFits);

/// <summary>A scale to try, with about how large the plan would be there.</summary>
/// <param name="Scale">The scale, as 1 to this.</param>
/// <param name="WidthM">The plan's width on paper, east to west, in metres; null when the survey was not measured.</param>
/// <param name="HeightM">The plan's height on paper, south to north, in metres; null when the survey was not measured.</param>
public sealed record PipelineScaleProposalDto(int Scale, double? WidthM, double? HeightM);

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

/// <summary>Keeps an ended build.</summary>
/// <param name="Note">Why it is kept, such as the survey's state before an expedition; null or blank for none. Replaces the note of a build kept already.</param>
public sealed record KeepPipelineRunRequest(string? Note);

public sealed class KeepPipelineRunRequestValidator : AbstractValidator<KeepPipelineRunRequest>
{
    public KeepPipelineRunRequestValidator()
    {
        RuleFor(x => x.Note).MaximumLength(PipelineRunConfiguration.KeptNoteLength)
            .Must(n => n is null || !n.Any(char.IsControl)).WithMessage("The note holds a control character.");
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
/// stored token when given; <see cref="ClearToken"/> removes it; neither keeps it. The settings are
/// given one way: as a document or as the text of a pipeline file.
/// </summary>
/// <param name="Visibility">
/// Who sees the link without a grant. Left out when linking, the link takes its cave's audience
/// and club; left out when saving, both stay as they are. Never public: no link is shown to a
/// visitor without an account.
/// </param>
/// <param name="CavingGroupId">
/// The caving group the link is bound to; read only with <paramref name="Visibility"/>, except
/// when linking, where it may be given alone. Needed when the audience is a club.
/// </param>
/// <param name="Definition">The settings as a document of the pipeline file's schema, from a form.</param>
/// <param name="DefinitionText">The settings as the text of a pipeline file, read as the file would be.</param>
/// <param name="Hosted">
/// A repository on the installation's own git server, made for the link or one already there, in
/// place of an address; never both.
/// </param>
public sealed record PipelineProjectRequest(
    string Name,
    string RepositoryUrl,
    string Branch,
    string? Username,
    string? Token,
    bool ClearToken,
    bool Watching,
    Visibility? Visibility = null,
    Guid? CavingGroupId = null,
    JsonElement? Definition = null,
    string? DefinitionText = null,
    PipelineHostedSourceRequest? Hosted = null);

public sealed class PipelineProjectRequestValidator : AbstractValidator<PipelineProjectRequest>
{
    public const int MaxTokenLength = 1000;

    /// <summary>Whether the settings are given as a document.</summary>
    public static bool GivesDefinition(PipelineProjectRequest request) =>
        request.Definition is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) };

    /// <summary>In how many ways the settings are given; exactly one is accepted.</summary>
    public static int SettingsGiven(PipelineProjectRequest request) =>
        (GivesDefinition(request) ? 1 : 0) + (request.DefinitionText is not null ? 1 : 0);

    public PipelineProjectRequestValidator(IOptions<PipelineOptions> options, IOptions<GitServerOptions> gitServer)
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(PipelineProjectConfiguration.NameLength)
            .Must(n => n is null || !n.Any(char.IsControl)).WithMessage("The name holds a control character.");
        RuleFor(x => x.RepositoryUrl)
            .Must(u => GitRemote.AllowedUrl(u, options.Value.AllowLocalRepositories))
            // An address of the installation's own git server is the route's to answer, with its
            // own code: a hosted link sends its clone address back unchanged, and anybody else
            // typing one is told to choose the repository instead.
            .When(x => x.Hosted is null && !HostedRepositories.NamesTheServer(gitServer.Value, x.RepositoryUrl))
            .WithMessage(options.Value.AllowLocalRepositories
                ? "Give the repository's https:// address, or a file:// path on this server, with no user name or password in it."
                : "Give the repository's https:// address, with no user name or password in it.");
        RuleFor(x => x.Branch).Must(GitRemote.AllowedBranch)
            .WithMessage("That is not a branch name git accepts here.");
        RuleFor(x => x.Username).MaximumLength(PipelineProjectConfiguration.UsernameLength)
            .Must(u => u is null || !u.Any(c => char.IsControl(c) || c == ':')).WithMessage("The user name holds a character it may not.");
        RuleFor(x => x.Token).MaximumLength(MaxTokenLength)
            .Must(t => t is null || !t.Any(char.IsControl)).WithMessage("The token holds a control character.");
        RuleFor(x => SettingsGiven(x)).Equal(1)
            .OverridePropertyName("definition")
            .WithMessage("Give the settings one way: a definition, or the text of a pipeline file.");
        RuleFor(x => x.Definition)
            .Must(d => d!.Value.ValueKind == JsonValueKind.Object)
            .When(GivesDefinition)
            .WithMessage("The definition must be a JSON object.");
        RuleFor(x => x.Definition)
            .Must(d => Encoding.UTF8.GetByteCount(d!.Value.GetRawText()) <= PipelineFile.MaxBytes)
            .When(GivesDefinition)
            .WithMessage($"The definition is larger than a pipeline file may be ({PipelineFile.MaxBytes} bytes).");
        RuleFor(x => x.DefinitionText)
            .Must(t => Encoding.UTF8.GetByteCount(t!) <= PipelineFile.MaxBytes)
            .When(x => x.DefinitionText is not null)
            .WithMessage($"The text is larger than a pipeline file may be ({PipelineFile.MaxBytes} bytes).");
        RuleFor(x => x.Visibility).IsInEnum()
            .Must(v => v != Domain.Visibility.Public)
            .WithMessage("A linked repository is never shown to a visitor without an account; choose every signed-in account instead.");
        RuleFor(x => x.CavingGroupId).NotNull()
            .When(x => x.Visibility == Domain.Visibility.CavingGroup)
            .WithMessage("Name the caving group whose members see the repository.");
        RuleFor(x => x.CavingGroupId).Must(id => id != Guid.Empty)
            .When(x => x.CavingGroupId is not null)
            .WithMessage("That is not a caving group.");
        RuleFor(x => x.Hosted!.Name).NotEmpty().MaximumLength(GitHostedRepositoryConfiguration.NameLength)
            .When(x => x.Hosted is not null)
            .OverridePropertyName("hosted.name");
    }
}
