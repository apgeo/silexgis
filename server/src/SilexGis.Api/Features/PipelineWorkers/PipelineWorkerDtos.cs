// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Persistence.Configurations;
using SilexGis.Infrastructure.Pipelines.Workers;

namespace SilexGis.Api.Features.PipelineWorkers;

/// <summary>An account a worker's record names, by the label every page may show of it.</summary>
/// <param name="DisplayName">Null when the account is gone.</param>
public sealed record PipelineWorkerPersonDto(Guid Id, string? DisplayName);

/// <summary>What a worker last said of itself.</summary>
public sealed record PipelineWorkerReportedDto(
    IReadOnlyList<WorkerStepSupport> Steps, WorkerRunnerReport Runner, long? FreeDiskBytes);

/// <summary>A build worker as the administrators' list shows it — never its token, nor its hash.</summary>
/// <param name="TokenPrefix">The token's first characters, so a machine's token file can be matched to its row.</param>
/// <param name="TokenSetBy">Who issued the present token.</param>
/// <param name="Operator">The account that answers for it: it is sent no build this account could not download.</param>
/// <param name="OperatorActive">Whether that account may sign in; without one that may, the worker is offered nothing.</param>
/// <param name="ExactLocations">Whether it may be sent builds of caves under location protection.</param>
/// <param name="SandboxAttested">Whether an administrator vouched that it runs the shipped set-up, unchanged.</param>
/// <param name="OnDemand">It is started when there is work, so its silence does not mean it is lost.</param>
/// <param name="ReuseStoppedAt">When what it built was barred from standing in for a later build; null while it may.</param>
/// <param name="Online">Whether it called recently enough to count as there.</param>
/// <param name="Reported">What it last said of itself; null when it never checked in.</param>
/// <param name="Offers">For each capability, whether it can be offered anything at all, and why not.</param>
/// <param name="NotOffered">Why its last claim left steps for others: reasons with counts, never a cave or a repository.</param>
/// <param name="Holding">How many steps it holds now.</param>
/// <param name="MayEdit">Whether the caller may change it or give it a new token.</param>
public sealed record PipelineWorkerDto(
    Guid Id,
    string Name,
    string TokenPrefix,
    PipelineWorkerPersonDto TokenSetBy,
    DateTimeOffset TokenSetAt,
    IReadOnlyList<string> Capabilities,
    PipelineWorkerPersonDto? Operator,
    bool OperatorActive,
    bool ExactLocations,
    PipelineWorkerPersonDto? ExactLocationsSetBy,
    DateTimeOffset? ExactLocationsSetAt,
    bool SandboxAttested,
    PipelineWorkerPersonDto? SandboxAttestedBy,
    DateTimeOffset? SandboxAttestedAt,
    string? SandboxNote,
    bool OnDemand,
    int MaxConcurrent,
    bool Enabled,
    DateTimeOffset CreatedAt,
    DateTimeOffset? RevokedAt,
    DateTimeOffset? ReuseStoppedAt,
    DateTimeOffset? LastSeenAt,
    bool Online,
    string? Software,
    int? Protocol,
    PipelineWorkerReportedDto? Reported,
    IReadOnlyList<WorkerCapabilityOffer> Offers,
    IReadOnlyList<WorkerNotOffered> NotOffered,
    int Holding,
    bool MayEdit);

/// <summary>The installation's build workers.</summary>
/// <param name="Enabled">Whether workers are switched on in the configuration. A worker can be prepared before.</param>
/// <param name="Prefer">Which side runs a step both this server and a worker could.</param>
/// <param name="Capabilities">What a worker can be let do: what the steps of builds ask for.</param>
/// <param name="Workers">The workers, the withdrawn ones last.</param>
public sealed record PipelineWorkersDto(
    bool Enabled, WorkerPreference Prefer, IReadOnlyList<string> Capabilities, IReadOnlyList<PipelineWorkerDto> Workers);

/// <summary>A worker, and its token: the only answers that hold one are to issuing it and to a new token.</summary>
public sealed record PipelineWorkerTokenDto(PipelineWorkerDto Worker, string Token);

/// <summary>Issue a build worker.</summary>
/// <param name="OperatorUserId">The account that answers for it; the caller when left out.</param>
public sealed record PipelineWorkerIssueRequest(
    string Name,
    IReadOnlyList<string> Capabilities,
    Guid? OperatorUserId = null,
    bool OnDemand = false,
    int MaxConcurrent = 1,
    bool SandboxAttested = false,
    string? SandboxNote = null,
    bool ExactLocations = false);

/// <summary>Change a build worker: only what is given is changed. An empty note clears it.</summary>
public sealed record PipelineWorkerChangeRequest(
    string? Name = null,
    IReadOnlyList<string>? Capabilities = null,
    Guid? OperatorUserId = null,
    bool? OnDemand = null,
    int? MaxConcurrent = null,
    bool? Enabled = null,
    bool? SandboxAttested = null,
    string? SandboxNote = null,
    bool? ExactLocations = null);

internal static class PipelineWorkerRules
{
    /// <summary>More than any worker could be let do, and few enough to answer about.</summary>
    private const int MaxCapabilities = 16;

    public static void Name<T>(IRuleBuilder<T, string?> rule) => rule
        .Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("Give the machine a name, so you can tell it apart later.")
        .MaximumLength(PipelineWorkerConfiguration.NameMaxLength)
        .Must(n => n is null || !n.Any(char.IsControl)).WithMessage("A name is one line of text.");

    public static void Capabilities<T>(IRuleBuilder<T, IReadOnlyList<string>?> rule) => rule
        .Must(c => c is { Count: > 0 and <= MaxCapabilities }).WithMessage($"Name from 1 to {MaxCapabilities} capabilities.")
        .Must(c => c is null || c.All(v => v is { Length: > 0 and <= PipelineWorkerTaskConfiguration.CapabilityLength }))
        .WithMessage("A capability is a short name.");

    public static void Concurrent<T>(IRuleBuilder<T, int?> rule) => rule.InclusiveBetween(1, PipelineWorker.MaxConcurrentLimit);

    public static void Note<T>(IRuleBuilder<T, string?> rule) => rule
        .MaximumLength(PipelineWorkerConfiguration.NoteMaxLength)
        .Must(n => n is null || !n.Contains('\0', StringComparison.Ordinal)).WithMessage("A note is text.");
}

public sealed class PipelineWorkerIssueRequestValidator : AbstractValidator<PipelineWorkerIssueRequest>
{
    public PipelineWorkerIssueRequestValidator()
    {
        PipelineWorkerRules.Name(RuleFor(x => (string?)x.Name));
        PipelineWorkerRules.Capabilities(RuleFor(x => (IReadOnlyList<string>?)x.Capabilities));
        PipelineWorkerRules.Concurrent(RuleFor(x => (int?)x.MaxConcurrent));
        PipelineWorkerRules.Note(RuleFor(x => x.SandboxNote));
    }
}

public sealed class PipelineWorkerChangeRequestValidator : AbstractValidator<PipelineWorkerChangeRequest>
{
    public PipelineWorkerChangeRequestValidator()
    {
        When(x => x.Name is not null, () => PipelineWorkerRules.Name(RuleFor(x => x.Name)));
        When(x => x.Capabilities is not null, () => PipelineWorkerRules.Capabilities(RuleFor(x => x.Capabilities)));
        When(x => x.MaxConcurrent is not null, () => PipelineWorkerRules.Concurrent(RuleFor(x => x.MaxConcurrent)));
        PipelineWorkerRules.Note(RuleFor(x => x.SandboxNote));
    }
}
