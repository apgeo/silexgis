// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using SilexGis.Domain.Entities;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// How the installation's queue and its repository builds stand, for the administrators' page.
/// Counts, kinds, ages and the installation's own capabilities: no cave, project, repository or
/// person is named in it.
/// </summary>
/// <param name="Enabled">Whether repository builds are offered; when not, the page says so and the rest is still answered.</param>
/// <param name="Lanes">The queue's lanes, each with its counts.</param>
/// <param name="StepWorkers">How many build steps this application runs at once on this server.</param>
/// <param name="StepsElsewhere">
/// How many more steps may wait for build machines, or run on them, without taking the place of one
/// that runs here; null while steps run on this server alone.
/// </param>
/// <param name="RunningSteps">The build steps running now, by job.</param>
/// <param name="RunningScanSteps">The steps scans are in now. Answered with repository builds switched off too: scans have nothing to do with them.</param>
/// <param name="Compiler">The survey compiler and how it is confined.</param>
/// <param name="Runners">Where build steps run, with what each can hold a step to.</param>
/// <param name="Store">The build store's space and its limits.</param>
/// <param name="Workers">The build machines, by name; empty while steps run on this server alone.</param>
public sealed record PipelineQueueDto(
    bool Enabled,
    IReadOnlyList<PipelineLaneDto> Lanes,
    int StepWorkers,
    int? StepsElsewhere,
    IReadOnlyList<PipelineRunningStepDto> RunningSteps,
    IReadOnlyList<PipelineRunningScanStepDto> RunningScanSteps,
    PipelineCompilerDto Compiler,
    IReadOnlyList<PipelineRunnerDto> Runners,
    PipelineStoreDto Store,
    IReadOnlyList<PipelineQueueWorkerDto> Workers);

/// <summary>A build machine that is not withdrawn, as the queue sees it.</summary>
/// <param name="Name">The name it was given.</param>
/// <param name="Online">Whether it called a moment ago.</param>
/// <param name="OnDemand">Whether it is started when there is work, so that its silence means nothing.</param>
/// <param name="Holding">The steps it holds now.</param>
/// <param name="MaxConcurrent">The most it may hold at once.</param>
public sealed record PipelineQueueWorkerDto(string Name, bool Online, bool OnDemand, int Holding, int MaxConcurrent);

/// <summary>One lane of the queue.</summary>
/// <param name="Lane"><c>general</c>, <c>heavy</c>, <c>scans</c>, <c>render-node</c>, <c>pipeline</c>, <c>publish</c> or <c>git-server</c>.</param>
/// <param name="Queued">Jobs waiting.</param>
/// <param name="Running">Jobs running.</param>
/// <param name="OldestQueuedSeconds">How long the oldest waiting job has waited, in seconds; null when none waits.</param>
/// <param name="FailedLastDay">Jobs that failed in the last day.</param>
public sealed record PipelineLaneDto(string Lane, int Queued, int Running, int? OldestQueuedSeconds, int FailedLastDay);

/// <summary>A build step running now.</summary>
/// <param name="JobId">Its job in the queue.</param>
/// <param name="Attempt">Which attempt of the step it is.</param>
/// <param name="StepType">The kind of step, with its version, such as <c>therion.compile@3</c>.</param>
/// <param name="StartedAt">When the job was claimed.</param>
/// <param name="ProgressCode">The stage the step says it is at, as a code the client words.</param>
/// <param name="ProgressFraction">How far it says it has got, from 0 to 1.</param>
public sealed record PipelineRunningStepDto(
    long JobId, int Attempt, string StepType, DateTimeOffset StartedAt, string? ProgressCode, float? ProgressFraction);

/// <summary>A step of a scan's processing under way now. It names the scan's job and nothing of the scan, its cave or its uploader.</summary>
/// <param name="JobId">The run's job in the queue.</param>
/// <param name="StepId">The step, by its registry id, such as <c>py3dtiles.tile</c>.</param>
/// <param name="Attempt">Which try at the step it is, from 1.</param>
/// <param name="StartedAt">When it was handed to its worker, or begun by the application.</param>
public sealed record PipelineRunningScanStepDto(long JobId, string StepId, int Attempt, DateTimeOffset StartedAt);

/// <summary>The survey compiler as the application sees it.</summary>
/// <param name="Mode"><c>none</c>, <c>local</c> or <c>service</c>.</param>
/// <param name="Available">
/// Whether it can compile now: for a compile service, only while the service's last answer about
/// itself said it can (<paramref name="ServiceState"/>).
/// </param>
/// <param name="Version">The compiler and its version.</param>
/// <param name="Environment">A fingerprint of what it runs in.</param>
/// <param name="Confinement"><c>landlock</c>, <c>bwrap</c> or <c>none</c>.</param>
/// <param name="LandlockAbi">The Landlock ABI the kernel gives, where Landlock confines it.</param>
/// <param name="Scopes">What Landlock fences besides files.</param>
/// <param name="Launcher">Whether compiles are started by the launcher, which measures them.</param>
/// <param name="PathMode">Whether projects are handed over in place rather than sent.</param>
/// <param name="IsolatesCompiles">Whether one compile cannot read, write or signal another running beside it.</param>
/// <param name="Slots">How many compiles the compiler says it honours at once.</param>
/// <param name="Turns">How many compiles the application starts at once: its setting, held to the compiler's slots.</param>
/// <param name="TurnsInUse">How many of those are taken now.</param>
/// <param name="TurnsWaiting">How many compiles wait for one.</param>
/// <param name="ServiceState">
/// For a compile service, what it last answered when asked about itself: <c>not_asked</c>,
/// <c>answered</c>, <c>cannot_compile</c>, <c>unreachable</c> or <c>secret_refused</c>; null for a
/// compiler on this machine.
/// </param>
/// <param name="ServiceStateAgeSeconds">How long ago the service answered so, in seconds; null before its first answer.</param>
public sealed record PipelineCompilerDto(
    string Mode,
    bool Available,
    string? Version,
    string? Environment,
    string Confinement,
    int? LandlockAbi,
    IReadOnlyList<string> Scopes,
    bool Launcher,
    bool PathMode,
    bool IsolatesCompiles,
    int Slots,
    int Turns,
    int TurnsInUse,
    int TurnsWaiting,
    string? ServiceState,
    int? ServiceStateAgeSeconds);

/// <summary>Where build steps run, and what it can hold a step to.</summary>
public sealed record PipelineRunnerDto(
    string Name,
    bool Confined,
    bool PerJobIsolation,
    bool ResourceLimits,
    bool ResourceMetrics,
    bool NetworkIsolation,
    string InputProtection,
    string? ToolVersion);

/// <summary>The build store's space, in bytes, and its limits; a limit of 0 is none.</summary>
/// <param name="NamedBytes">What the kept builds' files take, each stored file counted once.</param>
/// <param name="FreeBytes">Free space on the store's disk.</param>
/// <param name="MinFreeBytes">Below this free space no step is started.</param>
/// <param name="StoreMaxBytes">The most all repositories' builds may take together.</param>
/// <param name="ProjectStoreMaxBytes">The most one repository's builds may take.</param>
/// <param name="LastRetentionAt">When the newest clean-up of the builds ended.</param>
/// <param name="LastRetentionStatus">How it ended: <c>queued</c>, <c>running</c>, <c>succeeded</c> or <c>failed</c>.</param>
public sealed record PipelineStoreDto(
    long NamedBytes,
    long FreeBytes,
    long MinFreeBytes,
    long StoreMaxBytes,
    long ProjectStoreMaxBytes,
    DateTimeOffset? LastRetentionAt,
    string? LastRetentionStatus);

/// <summary>
/// The installation's repository builds, across every cave, for a full administrator: the ones not
/// ended, the newest ended ones, and the repositories whose builds take the most space.
/// </summary>
public sealed record PipelineAdminBuildsDto(
    IReadOnlyList<PipelineAdminBuildDto> Active,
    IReadOnlyList<PipelineAdminBuildDto> Recent,
    IReadOnlyList<PipelineAdminProjectDto> Largest);

/// <summary>One build, named by its repository and its cave.</summary>
/// <param name="CurrentStepType">The kind of step it is at: the running one, else the first waiting.</param>
/// <param name="CaveDeleted">
/// Its cave is deleted: the build stays with its repository until the cave is restored or removed for
/// good, and cannot be opened from the cave meanwhile.
/// </param>
/// <param name="TraceId">
/// Its trace at the operator's collector, by which the activity log finds the request that asked for it;
/// null when no collector was named as it was asked for.
/// </param>
public sealed record PipelineAdminBuildDto(
    Guid RunId,
    Guid ProjectId,
    string ProjectName,
    Guid CaveId,
    string? CaveName,
    PipelineStatus Status,
    PipelineTrigger Trigger,
    string? CurrentStepType,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    string? ErrorCode,
    bool CaveDeleted,
    string? TraceId);

/// <summary>A repository and the space its builds take.</summary>
/// <param name="StoreBytes">What its stored builds' files take, each stored file counted once.</param>
/// <param name="Runs">How many builds of it are stored.</param>
/// <param name="KeptRuns">How many of those are kept by hand, and never removed automatically.</param>
/// <param name="StoreMaxBytes">The space limit set for this repository alone; null when it has the installation's.</param>
/// <param name="StoreLimitBytes">The space limit its builds are held to; null for none.</param>
/// <param name="CaveDeleted">Its cave is deleted: its builds stay, and count, until the cave is restored or removed for good.</param>
public sealed record PipelineAdminProjectDto(
    Guid ProjectId,
    string ProjectName,
    Guid CaveId,
    string? CaveName,
    long StoreBytes,
    int Runs,
    int KeptRuns,
    long? StoreMaxBytes,
    long? StoreLimitBytes,
    bool CaveDeleted);

/// <summary>A space limit for one repository's builds.</summary>
/// <param name="StoreMaxBytes">The most its builds may take, in bytes; null to give it the installation's per-repository limit again.</param>
public sealed record PipelineProjectStoreLimitRequest(long? StoreMaxBytes);

public sealed class PipelineProjectStoreLimitRequestValidator : AbstractValidator<PipelineProjectStoreLimitRequest>
{
    /// <summary>The smallest limit one repository may be given: a mebibyte, below which no build fits.</summary>
    public const long MinBytes = 1024L * 1024;

    /// <summary>The largest: a pebibyte, far beyond any disk, so a typing slip is refused rather than stored.</summary>
    public const long MaxBytes = 1024L * 1024 * 1024 * 1024 * 1024;

    public PipelineProjectStoreLimitRequestValidator()
    {
        RuleFor(x => x.StoreMaxBytes).InclusiveBetween(MinBytes, MaxBytes).When(x => x.StoreMaxBytes is not null);
    }
}

/// <summary>A clean-up of the builds, queued.</summary>
/// <param name="JobId">Its job, to follow.</param>
public sealed record PipelineRetentionQueuedDto(long JobId);

/// <summary>How many ended builds the administrators' list answers.</summary>
/// <param name="Limit">1 to 200; 50 when not given.</param>
public sealed record PipelineAdminBuildsQuery([property: FromQuery(Name = "limit")] int? Limit)
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;
}

public sealed class PipelineAdminBuildsQueryValidator : AbstractValidator<PipelineAdminBuildsQuery>
{
    public PipelineAdminBuildsQueryValidator()
    {
        RuleFor(x => x.Limit).InclusiveBetween(1, PipelineAdminBuildsQuery.MaxLimit);
    }
}
